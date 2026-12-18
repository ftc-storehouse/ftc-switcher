//! Zero-dependency JSON value parser/serializer, RFC 4648 Base64 codec, and
//! `IrohSidecarIpcEnvelope` wire format compatible with C# `IrohSidecarContract.cs`.

use std::collections::BTreeMap;

#[derive(Debug, Clone, PartialEq)]
pub enum JsonValue {
    Null,
    Bool(bool),
    Number(f64),
    Int(i64),
    String(String),
    Array(Vec<JsonValue>),
    Object(Vec<(String, JsonValue)>),
}

impl JsonValue {
    pub fn as_str(&self) -> Option<&str> {
        match self {
            JsonValue::String(s) => Some(s.as_str()),
            _ => None,
        }
    }

    pub fn as_bool(&self) -> Option<bool> {
        match self {
            JsonValue::Bool(b) => Some(*b),
            _ => None,
        }
    }

    pub fn as_i64(&self) -> Option<i64> {
        match self {
            JsonValue::Int(v) => Some(*v),
            JsonValue::Number(v) if v.is_finite() => Some(*v as i64),
            _ => None,
        }
    }

    pub fn as_u64(&self) -> Option<u64> {
        match self {
            JsonValue::Int(v) if *v >= 0 => Some(*v as u64),
            JsonValue::Number(v) if v.is_finite() && *v >= 0.0 => Some(*v as u64),
            _ => None,
        }
    }

    pub fn get_ci(&self, key: &str) -> Option<&JsonValue> {
        match self {
            JsonValue::Object(entries) => entries
                .iter()
                .find(|(k, _)| k.eq_ignore_ascii_case(key))
                .map(|(_, v)| v),
            _ => None,
        }
    }

    pub fn get_str(&self, key: &str) -> Option<&str> {
        self.get_ci(key).and_then(JsonValue::as_str)
    }

    pub fn get_bool(&self, key: &str) -> Option<bool> {
        self.get_ci(key).and_then(JsonValue::as_bool)
    }

    pub fn get_i64(&self, key: &str) -> Option<i64> {
        self.get_ci(key).and_then(JsonValue::as_i64)
    }

    pub fn get_u64(&self, key: &str) -> Option<u64> {
        self.get_ci(key).and_then(JsonValue::as_u64)
    }

    pub fn to_json_string(&self) -> String {
        let mut out = String::new();
        self.write_json(&mut out);
        out
    }

    fn write_json(&self, out: &mut String) {
        match self {
            JsonValue::Null => out.push_str("null"),
            JsonValue::Bool(true) => out.push_str("true"),
            JsonValue::Bool(false) => out.push_str("false"),
            JsonValue::Int(v) => out.push_str(&v.to_string()),
            JsonValue::Number(v) => {
                if v.is_finite() {
                    out.push_str(&v.to_string());
                } else {
                    out.push_str("null");
                }
            }
            JsonValue::String(s) => write_escaped_string(s, out),
            JsonValue::Array(items) => {
                out.push('[');
                for (idx, item) in items.iter().enumerate() {
                    if idx > 0 {
                        out.push(',');
                    }
                    item.write_json(out);
                }
                out.push(']');
            }
            JsonValue::Object(entries) => {
                out.push('{');
                for (idx, (k, v)) in entries.iter().enumerate() {
                    if idx > 0 {
                        out.push(',');
                    }
                    write_escaped_string(k, out);
                    out.push(':');
                    v.write_json(out);
                }
                out.push('}');
            }
        }
    }
}

pub fn write_escaped_string(s: &str, out: &mut String) {
    out.push('"');
    for ch in s.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\x08' => out.push_str("\\b"),
            '\x0C' => out.push_str("\\f"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => {
                out.push_str(&format!("\\u{:04x}", c as u32));
            }
            c => out.push(c),
        }
    }
    out.push('"');
}

struct Parser<'a> {
    bytes: &'a [u8],
    pos: usize,
}

impl<'a> Parser<'a> {
    fn new(input: &'a str) -> Self {
        Self {
            bytes: input.as_bytes(),
            pos: 0,
        }
    }

    fn skip_ws(&mut self) {
        while self.pos < self.bytes.len() {
            match self.bytes[self.pos] {
                b' ' | b'\t' | b'\r' | b'\n' => self.pos += 1,
                _ => break,
            }
        }
    }

    fn peek(&self) -> Option<u8> {
        self.bytes.get(self.pos).copied()
    }

    fn parse_value(&mut self, depth: usize) -> Result<JsonValue, String> {
        if depth > 64 {
            return Err("JSON nesting depth exceeded.".to_string());
        }
        self.skip_ws();
        match self.peek() {
            Some(b'n') => self.parse_null(),
            Some(b't') | Some(b'f') => self.parse_bool(),
            Some(b'"') => self.parse_string().map(JsonValue::String),
            Some(b'[') => self.parse_array(depth + 1),
            Some(b'{') => self.parse_object(depth + 1),
            Some(b'-') | Some(b'0'..=b'9') => self.parse_number(),
            Some(b) => Err(format!("Unexpected byte 0x{:02X} at pos {}", b, self.pos)),
            None => Err("Unexpected EOF while parsing JSON.".to_string()),
        }
    }

    fn parse_null(&mut self) -> Result<JsonValue, String> {
        if self.bytes[self.pos..].starts_with(b"null") {
            self.pos += 4;
            Ok(JsonValue::Null)
        } else {
            Err(format!("Invalid literal at pos {}", self.pos))
        }
    }

    fn parse_bool(&mut self) -> Result<JsonValue, String> {
        if self.bytes[self.pos..].starts_with(b"true") {
            self.pos += 4;
            Ok(JsonValue::Bool(true))
        } else if self.bytes[self.pos..].starts_with(b"false") {
            self.pos += 5;
            Ok(JsonValue::Bool(false))
        } else {
            Err(format!("Invalid boolean at pos {}", self.pos))
        }
    }

    fn parse_hex4(&mut self) -> Result<u16, String> {
        if self.pos + 4 > self.bytes.len() {
            return Err("Truncated \\uXXXX escape.".to_string());
        }
        let s = std::str::from_utf8(&self.bytes[self.pos..self.pos + 4])
            .map_err(|_| "Invalid UTF-8 in \\u escape.".to_string())?;
        let v = u16::from_str_radix(s, 16)
            .map_err(|_| format!("Invalid hex escape \\u{}", s))?;
        self.pos += 4;
        Ok(v)
    }

    fn parse_string(&mut self) -> Result<String, String> {
        if self.peek() != Some(b'"') {
            return Err(format!("Expected '\"' at pos {}", self.pos));
        }
        self.pos += 1;
        let mut out = String::new();
        while self.pos < self.bytes.len() {
            let b = self.bytes[self.pos];
            if b == b'"' {
                self.pos += 1;
                return Ok(out);
            }
            if b == b'\\' {
                self.pos += 1;
                if self.pos >= self.bytes.len() {
                    return Err("Unterminated escape sequence.".to_string());
                }
                let esc = self.bytes[self.pos];
                self.pos += 1;
                match esc {
                    b'"' => out.push('"'),
                    b'\\' => out.push('\\'),
                    b'/' => out.push('/'),
                    b'b' => out.push('\x08'),
                    b'f' => out.push('\x0C'),
                    b'n' => out.push('\n'),
                    b'r' => out.push('\r'),
                    b't' => out.push('\t'),
                    b'u' => {
                        let code = self.parse_hex4()?;
                        if (0xD800..=0xDBFF).contains(&code) {
                            if self.pos + 2 > self.bytes.len()
                                || self.bytes[self.pos] != b'\\'
                                || self.bytes[self.pos + 1] != b'u'
                            {
                                return Err("Missing low surrogate in \\u escape.".to_string());
                            }
                            self.pos += 2;
                            let low = self.parse_hex4()?;
                            if !(0xDC00..=0xDFFF).contains(&low) {
                                return Err("Invalid low surrogate in \\u escape.".to_string());
                            }
                            let cp = 0x10000
                                + (((code as u32 - 0xD800) << 10) | (low as u32 - 0xDC00));
                            let ch = char::from_u32(cp)
                                .ok_or_else(|| "Invalid Unicode code point.".to_string())?;
                            out.push(ch);
                        } else {
                            let ch = char::from_u32(code as u32)
                                .ok_or_else(|| "Invalid Unicode scalar value.".to_string())?;
                            out.push(ch);
                        }
                    }
                    other => return Err(format!("Unknown JSON escape \\{}", other as char)),
                }
            } else {
                // Consume plain UTF-8 slice up to next '"' or '\\'.
                let start = self.pos;
                while self.pos < self.bytes.len() {
                    let c = self.bytes[self.pos];
                    if c == b'"' || c == b'\\' {
                        break;
                    }
                    self.pos += 1;
                }
                let slice = std::str::from_utf8(&self.bytes[start..self.pos])
                    .map_err(|_| "Invalid UTF-8 inside JSON string.".to_string())?;
                out.push_str(slice);
            }
        }
        Err("Unterminated JSON string.".to_string())
    }

    fn parse_number(&mut self) -> Result<JsonValue, String> {
        let start = self.pos;
        if self.peek() == Some(b'-') {
            self.pos += 1;
        }
        let mut is_float = false;
        while let Some(b) = self.peek() {
            match b {
                b'0'..=b'9' => self.pos += 1,
                b'.' | b'e' | b'E' | b'+' | b'-' => {
                    is_float = true;
                    self.pos += 1;
                }
                _ => break,
            }
        }
        let s = std::str::from_utf8(&self.bytes[start..self.pos])
            .map_err(|_| "Invalid UTF-8 in JSON number.".to_string())?;
        if !is_float {
            if let Ok(v) = s.parse::<i64>() {
                return Ok(JsonValue::Int(v));
            }
        }
        let f = s
            .parse::<f64>()
            .map_err(|_| format!("Invalid JSON number: {}", s))?;
        Ok(JsonValue::Number(f))
    }

    fn parse_array(&mut self, depth: usize) -> Result<JsonValue, String> {
        self.pos += 1; // '['
        let mut items = Vec::new();
        self.skip_ws();
        if self.peek() == Some(b']') {
            self.pos += 1;
            return Ok(JsonValue::Array(items));
        }
        loop {
            items.push(self.parse_value(depth)?);
            self.skip_ws();
            match self.peek() {
                Some(b',') => self.pos += 1,
                Some(b']') => {
                    self.pos += 1;
                    return Ok(JsonValue::Array(items));
                }
                _ => return Err(format!("Expected ',' or ']' in array at pos {}", self.pos)),
            }
        }
    }

    fn parse_object(&mut self, depth: usize) -> Result<JsonValue, String> {
        self.pos += 1; // '{'
        let mut entries = Vec::new();
        self.skip_ws();
        if self.peek() == Some(b'}') {
            self.pos += 1;
            return Ok(JsonValue::Object(entries));
        }
        loop {
            self.skip_ws();
            let key = self.parse_string()?;
            self.skip_ws();
            if self.peek() != Some(b':') {
                return Err(format!("Expected ':' after object key at pos {}", self.pos));
            }
            self.pos += 1;
            let val = self.parse_value(depth)?;
            entries.push((key, val));
            self.skip_ws();
            match self.peek() {
                Some(b',') => self.pos += 1,
                Some(b'}') => {
                    self.pos += 1;
                    return Ok(JsonValue::Object(entries));
                }
                _ => return Err(format!("Expected ',' or '}}' in object at pos {}", self.pos)),
            }
        }
    }
}

pub fn parse_json(input: &str) -> Result<JsonValue, String> {
    let trimmed = input.trim_start_matches('\u{FEFF}');
    let mut p = Parser::new(trimmed);
    let val = p.parse_value(0)?;
    p.skip_ws();
    if p.pos != p.bytes.len() {
        return Err(format!("Trailing characters after JSON at pos {}", p.pos));
    }
    Ok(val)
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct IpcEnvelope {
    pub msg_type: String,
    pub session_id: Option<String>,
    pub node_id: Option<String>,
    pub path_id: Option<String>,
    pub payload_json: Option<String>,
    pub timestamp_unix_ms: i64,
}

impl IpcEnvelope {
    pub fn from_json_line(line: &str) -> Result<Self, String> {
        let root = parse_json(line)?;
        let msg_type = root
            .get_str("Type")
            .ok_or_else(|| "IPC envelope missing 'Type' field.".to_string())?
            .to_string();
        let session_id = root.get_str("SessionId").map(ToString::to_string);
        let node_id = root.get_str("NodeId").map(ToString::to_string);
        let path_id = root.get_str("PathId").map(ToString::to_string);
        let payload_json = root.get_str("PayloadJson").map(ToString::to_string);
        let timestamp_unix_ms = root.get_i64("TimestampUnixMs").unwrap_or(0);
        Ok(Self {
            msg_type,
            session_id,
            node_id,
            path_id,
            payload_json,
            timestamp_unix_ms,
        })
    }

    pub fn to_json_line(&self) -> String {
        let mut fields: Vec<(String, JsonValue)> = Vec::with_capacity(6);
        fields.push(("Type".to_string(), JsonValue::String(self.msg_type.clone())));
        fields.push((
            "SessionId".to_string(),
            self.session_id
                .as_ref()
                .map(|s| JsonValue::String(s.clone()))
                .unwrap_or(JsonValue::Null),
        ));
        fields.push((
            "NodeId".to_string(),
            self.node_id
                .as_ref()
                .map(|s| JsonValue::String(s.clone()))
                .unwrap_or(JsonValue::Null),
        ));
        fields.push((
            "PathId".to_string(),
            self.path_id
                .as_ref()
                .map(|s| JsonValue::String(s.clone()))
                .unwrap_or(JsonValue::Null),
        ));
        fields.push((
            "PayloadJson".to_string(),
            self.payload_json
                .as_ref()
                .map(|s| JsonValue::String(s.clone()))
                .unwrap_or(JsonValue::Null),
        ));
        fields.push((
            "TimestampUnixMs".to_string(),
            JsonValue::Int(self.timestamp_unix_ms),
        ));
        JsonValue::Object(fields).to_json_string()
    }
}

pub fn obj(entries: Vec<(&str, JsonValue)>) -> JsonValue {
    JsonValue::Object(
        entries
            .into_iter()
            .map(|(k, v)| (k.to_string(), v))
            .collect(),
    )
}

pub fn now_unix_ms() -> i64 {
    use std::time::{SystemTime, UNIX_EPOCH};
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

// ==================== RFC 4648 Base64 Codec ====================

const B64_TABLE: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

pub fn base64_encode(input: &[u8]) -> String {
    if input.is_empty() {
        return String::new();
    }
    let mut out = String::with_capacity(input.len().div_ceil(3) * 4);
    let mut i = 0usize;
    while i + 3 <= input.len() {
        let n = ((input[i] as u32) << 16) | ((input[i + 1] as u32) << 8) | (input[i + 2] as u32);
        out.push(B64_TABLE[((n >> 18) & 0x3F) as usize] as char);
        out.push(B64_TABLE[((n >> 12) & 0x3F) as usize] as char);
        out.push(B64_TABLE[((n >> 6) & 0x3F) as usize] as char);
        out.push(B64_TABLE[(n & 0x3F) as usize] as char);
        i += 3;
    }
    let rem = input.len() - i;
    if rem == 1 {
        let n = (input[i] as u32) << 16;
        out.push(B64_TABLE[((n >> 18) & 0x3F) as usize] as char);
        out.push(B64_TABLE[((n >> 12) & 0x3F) as usize] as char);
        out.push('=');
        out.push('=');
    } else if rem == 2 {
        let n = ((input[i] as u32) << 16) | ((input[i + 1] as u32) << 8);
        out.push(B64_TABLE[((n >> 18) & 0x3F) as usize] as char);
        out.push(B64_TABLE[((n >> 12) & 0x3F) as usize] as char);
        out.push(B64_TABLE[((n >> 6) & 0x3F) as usize] as char);
        out.push('=');
    }
    out
}

#[inline]
fn decode_b64_char(b: u8) -> Option<u8> {
    match b {
        b'A'..=b'Z' => Some(b - b'A'),
        b'a'..=b'z' => Some(b - b'a' + 26),
        b'0'..=b'9' => Some(b - b'0' + 52),
        b'+' | b'-' => Some(62),
        b'/' | b'_' => Some(63),
        _ => None,
    }
}

pub fn base64_decode(input: &str) -> Result<Vec<u8>, String> {
    let bytes: Vec<u8> = input
        .bytes()
        .filter(|b| !matches!(b, b' ' | b'\t' | b'\r' | b'\n'))
        .collect();
    if bytes.is_empty() {
        return Ok(Vec::new());
    }
    let mut padded = bytes;
    while padded.len() % 4 != 0 {
        padded.push(b'=');
    }

    let mut out = Vec::with_capacity((padded.len() / 4) * 3);
    for chunk in padded.chunks_exact(4) {
        let c0 = decode_b64_char(chunk[0])
            .ok_or_else(|| "Invalid Base64 character in position 0.".to_string())?;
        let c1 = decode_b64_char(chunk[1])
            .ok_or_else(|| "Invalid Base64 character in position 1.".to_string())?;

        if chunk[2] == b'=' {
            if chunk[3] != b'=' {
                return Err("Invalid Base64 padding.".to_string());
            }
            out.push((c0 << 2) | (c1 >> 4));
        } else {
            let c2 = decode_b64_char(chunk[2])
                .ok_or_else(|| "Invalid Base64 character in position 2.".to_string())?;
            if chunk[3] == b'=' {
                out.push((c0 << 2) | (c1 >> 4));
                out.push((c1 << 4) | (c2 >> 2));
            } else {
                let c3 = decode_b64_char(chunk[3])
                    .ok_or_else(|| "Invalid Base64 character in position 3.".to_string())?;
                out.push((c0 << 2) | (c1 >> 4));
                out.push((c1 << 4) | (c2 >> 2));
                out.push((c2 << 6) | c3);
            }
        }
    }
    Ok(out)
}

#[allow(dead_code)]
pub fn map_to_object(map: BTreeMap<String, JsonValue>) -> JsonValue {
    JsonValue::Object(map.into_iter().collect())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn json_envelope_roundtrip_with_nested_escaped_payload() {
        let inner = obj(vec![
            ("msg", JsonValue::String("hello \"quoted\" \\ 中文\nline2".to_string())),
            ("ok", JsonValue::Bool(true)),
            ("count", JsonValue::Int(42)),
        ])
        .to_json_string();

        let env = IpcEnvelope {
            msg_type: "path_migrated".to_string(),
            session_id: Some("sess-123".to_string()),
            node_id: Some("a".repeat(64)),
            path_id: Some("p-5g-2".to_string()),
            payload_json: Some(inner.clone()),
            timestamp_unix_ms: 1_700_000_000_123,
        };

        let line = env.to_json_line();
        assert!(!line.contains('\n'), "IPC JSON line must be single-line");
        let parsed = IpcEnvelope::from_json_line(&line).unwrap();
        assert_eq!(parsed, env);

        let payload_val = parse_json(parsed.payload_json.as_deref().unwrap()).unwrap();
        assert_eq!(
            payload_val.get_str("msg"),
            Some("hello \"quoted\" \\ 中文\nline2")
        );
        assert_eq!(payload_val.get_bool("ok"), Some(true));
        assert_eq!(payload_val.get_i64("count"), Some(42));
    }

    #[test]
    fn json_parses_camelcase_and_unicode_escapes() {
        let raw = r#"{"type":"ping","sessionId":"req-1","payloadJson":"{\"note\":\"\u4e2d\u6587\"}","timestampUnixMs":999}"#;
        let env = IpcEnvelope::from_json_line(raw).unwrap();
        assert_eq!(env.msg_type, "ping");
        assert_eq!(env.session_id.as_deref(), Some("req-1"));
        assert_eq!(env.timestamp_unix_ms, 999);
        let p = parse_json(env.payload_json.as_deref().unwrap()).unwrap();
        assert_eq!(p.get_str("note"), Some("中文"));
    }

    #[test]
    fn base64_roundtrip_all_alignments() {
        for len in [0usize, 1, 2, 3, 4, 5, 17, 1024] {
            let data: Vec<u8> = (0..len).map(|i| ((i * 73 + 19) & 0xFF) as u8).collect();
            let enc = base64_encode(&data);
            let dec = base64_decode(&enc).unwrap();
            assert_eq!(dec, data);
        }
    }
}
