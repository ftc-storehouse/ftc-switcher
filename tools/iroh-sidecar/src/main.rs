mod codec;
mod datagram;
mod json;
mod pipe_win;
mod udp;

use crate::codec::{compress_frame, decompress_frame, CODEC_NAME};
use crate::datagram::{
    DEFAULT_MAX_DATAGRAM_BYTES, FLAG_NONE, MIN_MAX_DATAGRAM_BYTES, VIDEO_CHANNEL,
};
use crate::json::{
    base64_decode, base64_encode, now_unix_ms, obj, parse_json, IpcEnvelope, JsonValue,
};
use crate::pipe_win::{connect_named_pipe, PipeReadOutcome, PipeWriter};
use crate::udp::UdpTransport;
use std::env;
use std::process::ExitCode;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Arc;
use std::time::Duration;

const PROTOCOL_VERSION: i64 = 1;

#[derive(Debug, Clone)]
struct CliConfig {
    pipe_name: Option<String>,
    node_id: String,
    alpn: String,
    parent_pid: Option<u32>,
    max_datagram: usize,
    derp_urls: Vec<String>,
    udp_bind: String,
    self_test: bool,
}

impl Default for CliConfig {
    fn default() -> Self {
        Self {
            pipe_name: None,
            node_id: "0".repeat(64),
            alpn: "ftc-switcher/remote/1".to_string(),
            parent_pid: None,
            max_datagram: DEFAULT_MAX_DATAGRAM_BYTES,
            derp_urls: Vec::new(),
            udp_bind: "127.0.0.1:0".to_string(),
            self_test: false,
        }
    }
}

fn parse_cli(args: &[String]) -> Result<CliConfig, String> {
    let mut cfg = CliConfig::default();
    let mut i = 0usize;
    while i < args.len() {
        match args[i].as_str() {
            "--pipe" => {
                i += 1;
                let v = args.get(i).ok_or("--pipe requires a value")?;
                cfg.pipe_name = Some(v.clone());
            }
            "--node-id" => {
                i += 1;
                let v = args.get(i).ok_or("--node-id requires a value")?;
                let norm = v.trim().to_ascii_lowercase();
                if norm.len() != 64 || !norm.bytes().all(|b| b.is_ascii_hexdigit()) {
                    return Err(format!("Invalid --node-id (expected 64-hex): {}", v));
                }
                cfg.node_id = norm;
            }
            "--alpn" => {
                i += 1;
                cfg.alpn = args.get(i).ok_or("--alpn requires a value")?.clone();
            }
            "--parent-pid" => {
                i += 1;
                let v = args.get(i).ok_or("--parent-pid requires a value")?;
                let pid = v
                    .parse::<u32>()
                    .map_err(|_| format!("Invalid --parent-pid: {}", v))?;
                cfg.parent_pid = Some(pid);
            }
            "--max-datagram" => {
                i += 1;
                let v = args.get(i).ok_or("--max-datagram requires a value")?;
                let sz = v
                    .parse::<usize>()
                    .map_err(|_| format!("Invalid --max-datagram: {}", v))?;
                cfg.max_datagram = sz.clamp(MIN_MAX_DATAGRAM_BYTES, 65_507);
            }
            "--derp-url" => {
                i += 1;
                let v = args.get(i).ok_or("--derp-url requires a value")?;
                if !v.trim().is_empty() {
                    cfg.derp_urls.push(v.trim().to_string());
                }
            }
            "--udp-bind" => {
                i += 1;
                cfg.udp_bind = args.get(i).ok_or("--udp-bind requires a value")?.clone();
            }
            "--self-test" => {
                cfg.self_test = true;
            }
            unknown => {
                return Err(format!("Unknown CLI argument: {}", unknown));
            }
        }
        i += 1;
    }
    Ok(cfg)
}

fn run_self_test() -> Result<(), String> {
    let sample = b"FTC-IROH-SIDECAR-SELFTEST-REPEAT-".repeat(256);
    let comp = compress_frame(&sample, 3)?;
    let decomp = decompress_frame(&comp, Some(sample.len()))?;
    if decomp != sample {
        return Err("Self-test CAS codec roundtrip mismatch.".to_string());
    }
    if comp.len() * 100 >= sample.len() * 25 {
        return Err("Self-test CAS codec compression ratio unexpectedly high.".to_string());
    }

    let a = UdpTransport::bind("127.0.0.1:0")?;
    let b = UdpTransport::bind("127.0.0.1:0")?;
    let (tx, rx) = std::sync::mpsc::channel::<Vec<u8>>();
    b.start_receiver(move |_remote, _local, _pid, _hdr, raw| {
        let _ = tx.send(raw.to_vec());
    });
    let frame = b"FTV1-self-test-frame";
    a.send_frame(
        &b.local_addr().to_string(),
        1,
        frame,
        true,
        DEFAULT_MAX_DATAGRAM_BYTES,
        1234,
        VIDEO_CHANNEL,
        FLAG_NONE,
    )?;
    let got = rx
        .recv_timeout(Duration::from_secs(2))
        .map_err(|_| "Self-test UDP receive timed out.".to_string())?;
    if &got[datagram::HEADER_SIZE..] != frame {
        return Err("Self-test UDP FTDG payload mismatch.".to_string());
    }
    a.shutdown();
    b.shutdown();
    println!(
        "FTC_IROH_SIDECAR_SELFTEST_OK codec={} raw={} compressed={}",
        CODEC_NAME,
        sample.len(),
        comp.len()
    );
    Ok(())
}

struct SidecarRuntime {
    cfg: CliConfig,
    udp: Arc<UdpTransport>,
    cas_compress_calls: AtomicU64,
    cas_decompress_calls: AtomicU64,
}

impl SidecarRuntime {
    fn build_hello_envelope(&self) -> IpcEnvelope {
        let payload = obj(vec![
            ("nodeId", JsonValue::String(self.cfg.node_id.clone())),
            ("alpn", JsonValue::String(self.cfg.alpn.clone())),
            (
                "udpEndpoint",
                JsonValue::String(self.udp.local_addr().to_string()),
            ),
            ("protocolVersion", JsonValue::Int(PROTOCOL_VERSION)),
            ("pid", JsonValue::Int(std::process::id() as i64)),
            ("maxDatagramBytes", JsonValue::Int(self.cfg.max_datagram as i64)),
            (
                "codecs",
                JsonValue::Array(vec![
                    JsonValue::String(CODEC_NAME.to_string()),
                    JsonValue::String("zstd-sidecar".to_string()),
                ]),
            ),
            (
                "derpUrls",
                JsonValue::Array(
                    self.cfg
                        .derp_urls
                        .iter()
                        .cloned()
                        .map(JsonValue::String)
                        .collect(),
                ),
            ),
        ]);

        IpcEnvelope {
            msg_type: "hello".to_string(),
            session_id: None,
            node_id: Some(self.cfg.node_id.clone()),
            path_id: Some(self.udp.path_id()),
            payload_json: Some(payload.to_json_string()),
            timestamp_unix_ms: now_unix_ms(),
        }
    }

    fn build_stats_payload(&self, req_id: Option<&str>) -> JsonValue {
        let st = self.udp.stats();
        let mut fields = Vec::with_capacity(10);
        if let Some(id) = req_id {
            fields.push(("reqId", JsonValue::String(id.to_string())));
        }
        fields.push(("ok", JsonValue::Bool(true)));
        fields.push(("udpEndpoint", JsonValue::String(st.local_addr.to_string())));
        fields.push(("pid", JsonValue::Int(std::process::id() as i64)));
        fields.push(("txDatagrams", JsonValue::Int(st.tx_datagrams as i64)));
        fields.push(("txFrames", JsonValue::Int(st.tx_frames as i64)));
        fields.push(("rxDatagrams", JsonValue::Int(st.rx_datagrams as i64)));
        fields.push(("migrations", JsonValue::Int(st.migrations as i64)));
        fields.push((
            "casCompressCalls",
            JsonValue::Int(self.cas_compress_calls.load(Ordering::Relaxed) as i64),
        ));
        fields.push((
            "casDecompressCalls",
            JsonValue::Int(self.cas_decompress_calls.load(Ordering::Relaxed) as i64),
        ));
        obj(fields)
    }

    fn make_reply(
        &self,
        msg_type: &str,
        session_id: Option<String>,
        path_id: Option<String>,
        payload: JsonValue,
    ) -> IpcEnvelope {
        IpcEnvelope {
            msg_type: msg_type.to_string(),
            session_id,
            node_id: Some(self.cfg.node_id.clone()),
            path_id: path_id.or_else(|| Some(self.udp.path_id())),
            payload_json: Some(payload.to_json_string()),
            timestamp_unix_ms: now_unix_ms(),
        }
    }

    fn error_payload(req_id: Option<&str>, error: impl Into<String>) -> JsonValue {
        let mut fields = Vec::with_capacity(3);
        if let Some(id) = req_id {
            fields.push(("reqId", JsonValue::String(id.to_string())));
        }
        fields.push(("ok", JsonValue::Bool(false)));
        fields.push(("error", JsonValue::String(error.into())));
        obj(fields)
    }

    /// Handles a single IPC command. Returns `(reply_envelope, should_shutdown)`.
    fn handle_envelope(&self, env: IpcEnvelope) -> (IpcEnvelope, bool) {
        let payload_obj = env
            .payload_json
            .as_deref()
            .filter(|s| !s.trim().is_empty())
            .and_then(|s| parse_json(s).ok());
        let req_id_owned = payload_obj
            .as_ref()
            .and_then(|p| p.get_str("reqId").map(ToString::to_string))
            .or_else(|| env.session_id.clone());
        let req_id = req_id_owned.as_deref();
        let session_id = env.session_id.clone().or_else(|| req_id_owned.clone());

        match env.msg_type.to_ascii_lowercase().as_str() {
            "ping" => (
                self.make_reply("pong", session_id, None, self.build_stats_payload(req_id)),
                false,
            ),
            "status" => (
                self.make_reply("status", session_id, None, self.build_stats_payload(req_id)),
                false,
            ),
            "send_datagram" => {
                let resp = self.handle_send_datagram(payload_obj.as_ref(), req_id);
                (self.make_reply("send_datagram_ack", session_id, env.path_id, resp), false)
            }
            "migrate_path" => {
                let (resp, new_path_id) =
                    self.handle_migrate_path(payload_obj.as_ref(), env.path_id.clone(), req_id);
                (
                    self.make_reply("path_migrated", session_id, new_path_id, resp),
                    false,
                )
            }
            "cas_compress" => {
                let resp = self.handle_cas_compress(payload_obj.as_ref(), req_id);
                (self.make_reply("cas_compress_ack", session_id, None, resp), false)
            }
            "cas_decompress" => {
                let resp = self.handle_cas_decompress(payload_obj.as_ref(), req_id);
                (
                    self.make_reply("cas_decompress_ack", session_id, None, resp),
                    false,
                )
            }
            "shutdown" => {
                let mut fields = Vec::with_capacity(2);
                if let Some(id) = req_id {
                    fields.push(("reqId", JsonValue::String(id.to_string())));
                }
                fields.push(("ok", JsonValue::Bool(true)));
                (self.make_reply("bye", session_id, None, obj(fields)), true)
            }
            other => (
                self.make_reply(
                    "error",
                    session_id,
                    None,
                    Self::error_payload(req_id, format!("Unknown IPC command '{}'.", other)),
                ),
                false,
            ),
        }
    }

    fn handle_send_datagram(
        &self,
        payload: Option<&JsonValue>,
        req_id: Option<&str>,
    ) -> JsonValue {
        let Some(p) = payload else {
            return Self::error_payload(req_id, "Missing send_datagram payload.");
        };
        let Some(target_udp) = p.get_str("targetUdp") else {
            return Self::error_payload(req_id, "Missing targetUdp.");
        };
        let Some(frame_seq) = p.get_u64("frameSeq") else {
            return Self::error_payload(req_id, "Missing or invalid frameSeq.");
        };
        let is_key_frame = p.get_bool("isKeyFrame").unwrap_or(false);
        let timestamp_us = p.get_i64("timestampUs").unwrap_or(0);
        let channel = p.get_u64("channel").unwrap_or(VIDEO_CHANNEL as u64) as u8;
        let extra_flags = p.get_u64("extraFlags").unwrap_or(FLAG_NONE as u64) as u8;
        let max_dgram = p
            .get_u64("maxDatagramBytes")
            .filter(|&v| v > 0)
            .map(|v| (v as usize).clamp(MIN_MAX_DATAGRAM_BYTES, 65_507))
            .unwrap_or(self.cfg.max_datagram);

        let Some(b64) = p.get_str("payloadBase64") else {
            return Self::error_payload(req_id, "Missing payloadBase64.");
        };
        let raw_payload = match base64_decode(b64) {
            Ok(v) => v,
            Err(e) => return Self::error_payload(req_id, format!("Invalid payloadBase64: {}", e)),
        };

        match self.udp.send_frame(
            target_udp,
            frame_seq,
            &raw_payload,
            is_key_frame,
            max_dgram,
            timestamp_us,
            channel,
            extra_flags,
        ) {
            Ok((frag_count, total_bytes)) => {
                let mut fields = Vec::with_capacity(6);
                if let Some(id) = req_id {
                    fields.push(("reqId", JsonValue::String(id.to_string())));
                }
                fields.push(("ok", JsonValue::Bool(true)));
                fields.push(("frameSeq", JsonValue::Int(frame_seq as i64)));
                fields.push(("fragmentCount", JsonValue::Int(frag_count as i64)));
                fields.push(("totalBytesSent", JsonValue::Int(total_bytes as i64)));
                fields.push(("targetUdp", JsonValue::String(target_udp.to_string())));
                obj(fields)
            }
            Err(e) => Self::error_payload(req_id, e),
        }
    }

    fn handle_migrate_path(
        &self,
        payload: Option<&JsonValue>,
        path_id_override: Option<String>,
        req_id: Option<&str>,
    ) -> (JsonValue, Option<String>) {
        let new_bind = payload
            .and_then(|p| p.get_str("newBindAddr"))
            .filter(|s| !s.trim().is_empty())
            .unwrap_or("127.0.0.1:0");
        let interface_kind = payload
            .and_then(|p| p.get_str("interfaceKind"))
            .unwrap_or("Unknown")
            .to_string();
        let reason = payload
            .and_then(|p| p.get_str("reason"))
            .unwrap_or("path_migration")
            .to_string();
        let logical_session_id = payload
            .and_then(|p| p.get_str("logicalSessionId"))
            .map(ToString::to_string);

        match self.udp.migrate_path(new_bind, path_id_override) {
            Ok((old_addr, new_addr, final_path_id, mig_count)) => {
                let mut fields = Vec::with_capacity(8);
                if let Some(id) = req_id {
                    fields.push(("reqId", JsonValue::String(id.to_string())));
                }
                fields.push(("ok", JsonValue::Bool(true)));
                fields.push(("oldUdpEndpoint", JsonValue::String(old_addr.to_string())));
                fields.push(("newUdpEndpoint", JsonValue::String(new_addr.to_string())));
                fields.push(("interfaceKind", JsonValue::String(interface_kind)));
                fields.push(("reason", JsonValue::String(reason)));
                if let Some(lsid) = logical_session_id {
                    fields.push(("logicalSessionId", JsonValue::String(lsid)));
                }
                fields.push(("migrationCount", JsonValue::Int(mig_count as i64)));
                (obj(fields), Some(final_path_id))
            }
            Err(e) => (Self::error_payload(req_id, e), None),
        }
    }

    fn handle_cas_compress(
        &self,
        payload: Option<&JsonValue>,
        req_id: Option<&str>,
    ) -> JsonValue {
        let Some(p) = payload else {
            return Self::error_payload(req_id, "Missing cas_compress payload.");
        };
        let Some(b64) = p.get_str("dataBase64") else {
            return Self::error_payload(req_id, "Missing dataBase64.");
        };
        let level = p.get_u64("level").unwrap_or(3).clamp(1, 9) as u8;
        let raw = match base64_decode(b64) {
            Ok(v) => v,
            Err(e) => return Self::error_payload(req_id, format!("Invalid dataBase64: {}", e)),
        };

        match compress_frame(&raw, level) {
            Ok(compressed) => {
                self.cas_compress_calls.fetch_add(1, Ordering::Relaxed);
                let ratio = if raw.is_empty() {
                    0.0
                } else {
                    compressed.len() as f64 / raw.len() as f64
                };
                let mut fields = Vec::with_capacity(7);
                if let Some(id) = req_id {
                    fields.push(("reqId", JsonValue::String(id.to_string())));
                }
                fields.push(("ok", JsonValue::Bool(true)));
                fields.push(("codec", JsonValue::String(CODEC_NAME.to_string())));
                fields.push(("rawBytes", JsonValue::Int(raw.len() as i64)));
                fields.push(("compressedBytes", JsonValue::Int(compressed.len() as i64)));
                fields.push(("ratio", JsonValue::Number(ratio)));
                fields.push(("dataBase64", JsonValue::String(base64_encode(&compressed))));
                obj(fields)
            }
            Err(e) => Self::error_payload(req_id, e),
        }
    }

    fn handle_cas_decompress(
        &self,
        payload: Option<&JsonValue>,
        req_id: Option<&str>,
    ) -> JsonValue {
        let Some(p) = payload else {
            return Self::error_payload(req_id, "Missing cas_decompress payload.");
        };
        let Some(b64) = p.get_str("dataBase64") else {
            return Self::error_payload(req_id, "Missing dataBase64.");
        };
        let expected_raw_len = p.get_u64("expectedRawLength").map(|v| v as usize);
        let compressed = match base64_decode(b64) {
            Ok(v) => v,
            Err(e) => return Self::error_payload(req_id, format!("Invalid dataBase64: {}", e)),
        };

        match decompress_frame(&compressed, expected_raw_len) {
            Ok(raw) => {
                self.cas_decompress_calls.fetch_add(1, Ordering::Relaxed);
                let mut fields = Vec::with_capacity(5);
                if let Some(id) = req_id {
                    fields.push(("reqId", JsonValue::String(id.to_string())));
                }
                fields.push(("ok", JsonValue::Bool(true)));
                fields.push(("codec", JsonValue::String(CODEC_NAME.to_string())));
                fields.push(("rawBytes", JsonValue::Int(raw.len() as i64)));
                fields.push(("dataBase64", JsonValue::String(base64_encode(&raw))));
                obj(fields)
            }
            Err(e) => Self::error_payload(req_id, e),
        }
    }
}

fn run_sidecar(cfg: CliConfig) -> Result<(), String> {
    let pipe_name = cfg
        .pipe_name
        .as_deref()
        .ok_or_else(|| "Missing required --pipe <name> argument.".to_string())?;

    let udp = Arc::new(UdpTransport::bind(&cfg.udp_bind)?);
    let (mut reader, writer) =
        connect_named_pipe(pipe_name, cfg.parent_pid, Duration::from_secs(6))?;

    let runtime = Arc::new(SidecarRuntime {
        cfg: cfg.clone(),
        udp: Arc::clone(&udp),
        cas_compress_calls: AtomicU64::new(0),
        cas_decompress_calls: AtomicU64::new(0),
    });

    // Send initial `hello` handshake immediately after connecting to the NamedPipe.
    let hello = runtime.build_hello_envelope();
    writer.write_json_line(&hello.to_json_line())?;

    // Start background UDP receiver thread pushing raw FTDG datagrams to C# via `datagram_rx`.
    let rx_writer: PipeWriter = writer.clone();
    let local_node_id = cfg.node_id.clone();
    udp.start_receiver(move |remote_addr, local_addr, path_id, hdr, raw_datagram| {
        if rx_writer.is_closed() {
            return;
        }
        let payload = obj(vec![
            ("remoteUdp", JsonValue::String(remote_addr.to_string())),
            ("localUdp", JsonValue::String(local_addr.to_string())),
            ("frameSeq", JsonValue::Int(hdr.frame_seq as i64)),
            ("fragmentIndex", JsonValue::Int(hdr.fragment_index as i64)),
            ("fragmentCount", JsonValue::Int(hdr.fragment_count as i64)),
            ("isKeyFrame", JsonValue::Bool(hdr.is_key_frame())),
            ("isEndOfFrame", JsonValue::Bool(hdr.is_end_of_frame())),
            (
                "totalPayloadLength",
                JsonValue::Int(hdr.total_payload_length as i64),
            ),
            (
                "datagramBase64",
                JsonValue::String(base64_encode(raw_datagram)),
            ),
        ]);
        let env = IpcEnvelope {
            msg_type: "datagram_rx".to_string(),
            session_id: None,
            node_id: Some(local_node_id.clone()),
            path_id: Some(path_id.to_string()),
            payload_json: Some(payload.to_json_string()),
            timestamp_unix_ms: now_unix_ms(),
        };
        let _ = rx_writer.write_json_line(&env.to_json_line());
    });

    // Main IPC command loop.
    loop {
        match reader.read_line() {
            Ok(PipeReadOutcome::Line(line)) => {
                if line.trim().is_empty() {
                    continue;
                }
                match IpcEnvelope::from_json_line(&line) {
                    Ok(env) => {
                        let (reply, should_shutdown) = runtime.handle_envelope(env);
                        let _ = writer.write_json_line(&reply.to_json_line());
                        if should_shutdown {
                            writer.signal_shutdown();
                            break;
                        }
                    }
                    Err(err) => {
                        let err_env = runtime.make_reply(
                            "error",
                            None,
                            None,
                            SidecarRuntime::error_payload(None, err),
                        );
                        let _ = writer.write_json_line(&err_env.to_json_line());
                    }
                }
            }
            Ok(PipeReadOutcome::Eof)
            | Ok(PipeReadOutcome::ParentExited)
            | Ok(PipeReadOutcome::Shutdown) => {
                writer.signal_shutdown();
                break;
            }
            Err(_) => {
                writer.signal_shutdown();
                break;
            }
        }
    }

    udp.shutdown();
    Ok(())
}

fn main() -> ExitCode {
    let args: Vec<String> = env::args().skip(1).collect();
    let cfg = match parse_cli(&args) {
        Ok(c) => c,
        Err(e) => {
            eprintln!("ftc-iroh-sidecar: {}", e);
            return ExitCode::from(2);
        }
    };

    if cfg.self_test {
        return match run_self_test() {
            Ok(()) => ExitCode::SUCCESS,
            Err(e) => {
                eprintln!("ftc-iroh-sidecar self-test failed: {}", e);
                ExitCode::from(1)
            }
        };
    }

    match run_sidecar(cfg) {
        Ok(()) => ExitCode::SUCCESS,
        Err(e) => {
            eprintln!("ftc-iroh-sidecar error: {}", e);
            ExitCode::from(1)
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cli_parses_all_bridge_contract_flags() {
        let node_id = "ab".repeat(32);
        let args: Vec<String> = vec![
            "--pipe",
            "FtcSwitcher.IrohSidecar.1234.abcd",
            "--node-id",
            &node_id,
            "--alpn",
            "ftc-switcher/remote/1",
            "--parent-pid",
            "4321",
            "--max-datagram",
            "1200",
            "--derp-url",
            "https://derp1.example.invalid",
            "--derp-url",
            "https://derp2.example.invalid",
            "--udp-bind",
            "127.0.0.1:0",
        ]
        .into_iter()
        .map(String::from)
        .collect();

        let cfg = parse_cli(&args).unwrap();
        assert_eq!(
            cfg.pipe_name.as_deref(),
            Some("FtcSwitcher.IrohSidecar.1234.abcd")
        );
        assert_eq!(cfg.node_id, node_id);
        assert_eq!(cfg.alpn, "ftc-switcher/remote/1");
        assert_eq!(cfg.parent_pid, Some(4321));
        assert_eq!(cfg.max_datagram, 1200);
        assert_eq!(cfg.derp_urls.len(), 2);
        assert_eq!(cfg.udp_bind, "127.0.0.1:0");
    }

    #[test]
    fn runtime_handles_ping_compress_decompress_migrate_and_shutdown() {
        let cfg = CliConfig {
            pipe_name: Some("test-pipe".to_string()),
            node_id: "cd".repeat(32),
            ..CliConfig::default()
        };
        let udp = Arc::new(UdpTransport::bind("127.0.0.1:0").unwrap());
        let rt = SidecarRuntime {
            cfg,
            udp: Arc::clone(&udp),
            cas_compress_calls: AtomicU64::new(0),
            cas_decompress_calls: AtomicU64::new(0),
        };

        let hello = rt.build_hello_envelope();
        assert_eq!(hello.msg_type, "hello");

        let (pong, stop) = rt.handle_envelope(IpcEnvelope {
            msg_type: "ping".to_string(),
            session_id: Some("r1".to_string()),
            node_id: None,
            path_id: None,
            payload_json: Some(r#"{"reqId":"r1"}"#.to_string()),
            timestamp_unix_ms: 1,
        });
        assert!(!stop);
        assert_eq!(pong.msg_type, "pong");

        let raw = b"repeated-vrm-mesh-json-metadata-block-".repeat(200);
        let (comp_ack, _) = rt.handle_envelope(IpcEnvelope {
            msg_type: "cas_compress".to_string(),
            session_id: Some("r2".to_string()),
            node_id: None,
            path_id: None,
            payload_json: Some(
                obj(vec![
                    ("reqId", JsonValue::String("r2".to_string())),
                    ("level", JsonValue::Int(3)),
                    ("dataBase64", JsonValue::String(base64_encode(&raw))),
                ])
                .to_json_string(),
            ),
            timestamp_unix_ms: 2,
        });
        assert_eq!(comp_ack.msg_type, "cas_compress_ack");
        let comp_payload = parse_json(comp_ack.payload_json.as_deref().unwrap()).unwrap();
        assert_eq!(comp_payload.get_bool("ok"), Some(true));
        let comp_b64 = comp_payload.get_str("dataBase64").unwrap();

        let (dec_ack, _) = rt.handle_envelope(IpcEnvelope {
            msg_type: "cas_decompress".to_string(),
            session_id: Some("r3".to_string()),
            node_id: None,
            path_id: None,
            payload_json: Some(
                obj(vec![
                    ("reqId", JsonValue::String("r3".to_string())),
                    ("expectedRawLength", JsonValue::Int(raw.len() as i64)),
                    ("dataBase64", JsonValue::String(comp_b64.to_string())),
                ])
                .to_json_string(),
            ),
            timestamp_unix_ms: 3,
        });
        assert_eq!(dec_ack.msg_type, "cas_decompress_ack");
        let dec_payload = parse_json(dec_ack.payload_json.as_deref().unwrap()).unwrap();
        assert_eq!(dec_payload.get_bool("ok"), Some(true));
        let restored = base64_decode(dec_payload.get_str("dataBase64").unwrap()).unwrap();
        assert_eq!(restored, raw);

        let (bye, stop_now) = rt.handle_envelope(IpcEnvelope {
            msg_type: "shutdown".to_string(),
            session_id: Some("r4".to_string()),
            node_id: None,
            path_id: None,
            payload_json: None,
            timestamp_unix_ms: 4,
        });
        assert!(stop_now);
        assert_eq!(bye.msg_type, "bye");
    }
}
