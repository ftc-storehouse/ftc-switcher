//! Real UDP socket transport with `FTDG` fragmentation/forwarding and live path migration.

use crate::datagram::{fragment_frame, FtdgHeader, HEADER_SIZE};
use std::io::ErrorKind;
use std::net::{SocketAddr, UdpSocket};
use std::os::windows::io::AsRawSocket;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

const SOL_SOCKET: i32 = 0xFFFF;
const SO_SNDBUF: i32 = 0x1001;
const SO_RCVBUF: i32 = 0x1002;
const WSAECONNRESET: i32 = 10054;
const WSAETIMEDOUT: i32 = 10060;
const SOCKET_BUF_BYTES: i32 = 1024 * 1024;

#[link(name = "ws2_32")]
extern "system" {
    fn setsockopt(s: usize, level: i32, optname: i32, optval: *const i8, optlen: i32) -> i32;
}

fn configure_udp_socket(sock: &UdpSocket) {
    let _ = sock.set_read_timeout(Some(Duration::from_millis(25)));
    let raw = sock.as_raw_socket() as usize;
    let buf_size = SOCKET_BUF_BYTES;
    unsafe {
        let _ = setsockopt(
            raw,
            SOL_SOCKET,
            SO_RCVBUF,
            (&buf_size as *const i32) as *const i8,
            std::mem::size_of::<i32>() as i32,
        );
        let _ = setsockopt(
            raw,
            SOL_SOCKET,
            SO_SNDBUF,
            (&buf_size as *const i32) as *const i8,
            std::mem::size_of::<i32>() as i32,
        );
    }
}

struct UdpInner {
    socket: Arc<UdpSocket>,
    local_addr: SocketAddr,
    path_id: String,
    generation: u64,
    migrations: u64,
}

#[derive(Debug, Clone, Copy)]
pub struct UdpStatsSnapshot {
    pub local_addr: SocketAddr,
    pub tx_datagrams: u64,
    pub tx_frames: u64,
    pub rx_datagrams: u64,
    pub migrations: u64,
}

pub struct UdpTransport {
    inner: Arc<Mutex<UdpInner>>,
    active_rx_gen: Arc<AtomicU64>,
    shutdown: Arc<AtomicBool>,
    tx_datagrams: Arc<AtomicU64>,
    tx_frames: Arc<AtomicU64>,
    rx_datagrams: Arc<AtomicU64>,
    rx_thread: Mutex<Option<JoinHandle<()>>>,
}

impl UdpTransport {
    pub fn bind(bind_addr: &str) -> Result<Self, String> {
        let sock = UdpSocket::bind(bind_addr)
            .map_err(|e| format!("Failed to bind UDP socket on '{}': {}", bind_addr, e))?;
        configure_udp_socket(&sock);
        let local_addr = sock
            .local_addr()
            .map_err(|e| format!("Failed to inspect UDP local_addr: {}", e))?;

        let inner = Arc::new(Mutex::new(UdpInner {
            socket: Arc::new(sock),
            local_addr,
            path_id: "udp-0".to_string(),
            generation: 1,
            migrations: 0,
        }));

        Ok(Self {
            inner,
            active_rx_gen: Arc::new(AtomicU64::new(0)),
            shutdown: Arc::new(AtomicBool::new(false)),
            tx_datagrams: Arc::new(AtomicU64::new(0)),
            tx_frames: Arc::new(AtomicU64::new(0)),
            rx_datagrams: Arc::new(AtomicU64::new(0)),
            rx_thread: Mutex::new(None),
        })
    }

    pub fn local_addr(&self) -> SocketAddr {
        self.inner.lock().unwrap().local_addr
    }

    pub fn path_id(&self) -> String {
        self.inner.lock().unwrap().path_id.clone()
    }

    pub fn stats(&self) -> UdpStatsSnapshot {
        let guard = self.inner.lock().unwrap();
        UdpStatsSnapshot {
            local_addr: guard.local_addr,
            tx_datagrams: self.tx_datagrams.load(Ordering::Relaxed),
            tx_frames: self.tx_frames.load(Ordering::Relaxed),
            rx_datagrams: self.rx_datagrams.load(Ordering::Relaxed),
            migrations: guard.migrations,
        }
    }

    pub fn start_receiver<F>(&self, on_datagram: F)
    where
        F: Fn(SocketAddr, SocketAddr, &str, FtdgHeader, &[u8]) + Send + 'static,
    {
        let inner = Arc::clone(&self.inner);
        let active_rx_gen = Arc::clone(&self.active_rx_gen);
        let shutdown = Arc::clone(&self.shutdown);
        let rx_datagrams = Arc::clone(&self.rx_datagrams);

        let handle = thread::spawn(move || {
            let mut buf = vec![0u8; 65_536];
            let mut cur_gen = 0u64;
            let mut cur_sock: Option<Arc<UdpSocket>> = None;
            let mut cur_local: Option<SocketAddr> = None;
            let mut cur_path_id = String::new();

            while !shutdown.load(Ordering::Acquire) {
                {
                    let guard = inner.lock().unwrap();
                    if guard.generation != cur_gen || cur_sock.is_none() {
                        cur_sock = Some(Arc::clone(&guard.socket));
                        cur_local = Some(guard.local_addr);
                        cur_path_id = guard.path_id.clone();
                        cur_gen = guard.generation;
                        active_rx_gen.store(cur_gen, Ordering::Release);
                    }
                }

                let sock = cur_sock.as_ref().unwrap();
                match sock.recv_from(&mut buf) {
                    Ok((n, remote_addr)) => {
                        if n >= HEADER_SIZE {
                            if let Some(hdr) = FtdgHeader::try_read(&buf[..n]) {
                                rx_datagrams.fetch_add(1, Ordering::Relaxed);
                                if let Some(local) = cur_local {
                                    on_datagram(remote_addr, local, &cur_path_id, hdr, &buf[..n]);
                                }
                            }
                        }
                    }
                    Err(e) => {
                        let kind = e.kind();
                        let raw = e.raw_os_error().unwrap_or(0);
                        if matches!(
                            kind,
                            ErrorKind::WouldBlock
                                | ErrorKind::TimedOut
                                | ErrorKind::ConnectionReset
                                | ErrorKind::Interrupted
                        ) || raw == WSAECONNRESET
                            || raw == WSAETIMEDOUT
                        {
                            continue;
                        }
                        if shutdown.load(Ordering::Acquire) {
                            break;
                        }
                        thread::sleep(Duration::from_millis(5));
                    }
                }
            }
        });

        *self.rx_thread.lock().unwrap() = Some(handle);
        // Wait briefly until receiver loop latches generation 1.
        let deadline = Instant::now() + Duration::from_millis(300);
        while self.active_rx_gen.load(Ordering::Acquire) == 0 && Instant::now() < deadline {
            thread::sleep(Duration::from_millis(2));
        }
    }

    pub fn send_frame(
        &self,
        target_udp: &str,
        frame_seq: u64,
        payload: &[u8],
        is_key_frame: bool,
        max_datagram_bytes: usize,
        timestamp_us: i64,
        channel: u8,
        extra_flags: u8,
    ) -> Result<(usize, usize), String> {
        let target: SocketAddr = target_udp
            .parse()
            .map_err(|e| format!("Invalid targetUdp '{}': {}", target_udp, e))?;
        let fragments = fragment_frame(
            frame_seq,
            payload,
            is_key_frame,
            max_datagram_bytes,
            timestamp_us,
            channel,
            extra_flags,
        )?;

        let sock = Arc::clone(&self.inner.lock().unwrap().socket);
        let mut total_bytes = 0usize;
        for (idx, pkt) in fragments.iter().enumerate() {
            let sent = sock
                .send_to(pkt, target)
                .map_err(|e| format!("UDP send_to({}) failed on fragment {}: {}", target, idx, e))?;
            total_bytes += sent;
            self.tx_datagrams.fetch_add(1, Ordering::Relaxed);
        }
        self.tx_frames.fetch_add(1, Ordering::Relaxed);
        Ok((fragments.len(), total_bytes))
    }

    pub fn migrate_path(
        &self,
        new_bind_addr: &str,
        new_path_id: Option<String>,
    ) -> Result<(SocketAddr, SocketAddr, String, u64), String> {
        let new_sock = UdpSocket::bind(new_bind_addr)
            .map_err(|e| format!("Failed to bind new UDP socket on '{}': {}", new_bind_addr, e))?;
        configure_udp_socket(&new_sock);
        let new_addr = new_sock
            .local_addr()
            .map_err(|e| format!("Failed to read migrated UDP local_addr: {}", e))?;
        let new_sock_arc = Arc::new(new_sock);

        let (old_addr, target_gen, final_path_id, migrations) = {
            let mut guard = self.inner.lock().unwrap();
            let old_addr = guard.local_addr;
            guard.migrations += 1;
            guard.generation += 1;
            let pid = new_path_id
                .filter(|s| !s.trim().is_empty())
                .unwrap_or_else(|| format!("udp-{}", guard.migrations));
            guard.socket = Arc::clone(&new_sock_arc);
            guard.local_addr = new_addr;
            guard.path_id = pid.clone();
            (old_addr, guard.generation, pid, guard.migrations)
        };

        // Wake the receiver thread immediately so it drops the old socket and switches to new_sock.
        let _ = new_sock_arc.send_to(b"WAKE", old_addr);

        let has_rx = self.rx_thread.lock().unwrap().is_some();
        if has_rx {
            let deadline = Instant::now() + Duration::from_millis(400);
            while self.active_rx_gen.load(Ordering::Acquire) < target_gen
                && Instant::now() < deadline
            {
                thread::sleep(Duration::from_millis(2));
            }
        }

        Ok((old_addr, new_addr, final_path_id, migrations))
    }

    pub fn shutdown(&self) {
        self.shutdown.store(true, Ordering::Release);
        let (sock, local_addr) = {
            let guard = self.inner.lock().unwrap();
            (Arc::clone(&guard.socket), guard.local_addr)
        };
        let _ = sock.send_to(b"WAKE", local_addr);
        if let Some(handle) = self.rx_thread.lock().unwrap().take() {
            let _ = handle.join();
        }
    }
}

impl Drop for UdpTransport {
    fn drop(&mut self) {
        self.shutdown();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::datagram::{DEFAULT_MAX_DATAGRAM_BYTES, FLAG_NONE, VIDEO_CHANNEL};
    use std::sync::mpsc;

    #[test]
    fn real_dual_udp_sockets_send_receive_and_migrate() {
        let node_a = UdpTransport::bind("127.0.0.1:0").unwrap();
        let node_b = UdpTransport::bind("127.0.0.1:0").unwrap();
        let (tx, rx) = mpsc::channel::<(FtdgHeader, Vec<u8>)>();

        node_b.start_receiver(move |_remote, _local, _path_id, hdr, raw| {
            let _ = tx.send((hdr, raw.to_vec()));
        });

        let payload: Vec<u8> = (0..12_000).map(|i| ((i * 17 + 3) & 0xFF) as u8).collect();
        let target1 = node_b.local_addr().to_string();
        let (frag_count, _) = node_a
            .send_frame(
                &target1,
                77,
                &payload,
                true,
                DEFAULT_MAX_DATAGRAM_BYTES,
                555_000,
                VIDEO_CHANNEL,
                FLAG_NONE,
            )
            .unwrap();

        let mut received = vec![None; frag_count];
        for _ in 0..frag_count {
            let (hdr, raw) = rx.recv_timeout(Duration::from_secs(3)).unwrap();
            assert_eq!(hdr.frame_seq, 77);
            assert!(hdr.is_key_frame());
            received[hdr.fragment_index as usize] = Some(raw[HEADER_SIZE..].to_vec());
        }
        let rebuilt: Vec<u8> = received.into_iter().flatten().flatten().collect();
        assert_eq!(rebuilt, payload);

        // Migrate Node B UDP socket to a fresh OS port
        let (old_addr, new_addr, _pid, mig_count) =
            node_b.migrate_path("127.0.0.1:0", Some("p-5g".to_string())).unwrap();
        assert_ne!(old_addr, new_addr);
        assert_eq!(mig_count, 1);

        let payload2 = b"post-migration-frame-payload-ok".to_vec();
        node_a
            .send_frame(
                &new_addr.to_string(),
                78,
                &payload2,
                false,
                DEFAULT_MAX_DATAGRAM_BYTES,
                556_000,
                VIDEO_CHANNEL,
                FLAG_NONE,
            )
            .unwrap();
        let (hdr2, raw2) = rx.recv_timeout(Duration::from_secs(3)).unwrap();
        assert_eq!(hdr2.frame_seq, 78);
        assert_eq!(&raw2[HEADER_SIZE..], payload2.as_slice());

        node_a.shutdown();
        node_b.shutdown();
    }
}
