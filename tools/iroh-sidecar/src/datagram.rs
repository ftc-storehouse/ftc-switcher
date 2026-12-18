//! Exact 32-byte little-endian `FTDG` QUIC-Datagram header and fragmenter,
//! byte-for-byte compatible with C# `IrohDatagramHeader` and `IrohDatagramFrameFragmenter`.

pub const HEADER_SIZE: usize = 32;
pub const MAGIC: &[u8; 4] = b"FTDG";
pub const CURRENT_VERSION: u8 = 1;
pub const VIDEO_CHANNEL: u8 = 0;

pub const DEFAULT_MAX_DATAGRAM_BYTES: usize = 1200;
pub const MIN_MAX_DATAGRAM_BYTES: usize = HEADER_SIZE + 1;
pub const MAX_PAYLOAD_BYTES_PER_FRAME: usize = 8 * 1024 * 1024;

pub const FLAG_NONE: u8 = 0;
pub const FLAG_KEY_FRAME: u8 = 1 << 0;
pub const FLAG_END_OF_FRAME: u8 = 1 << 1;
#[allow(dead_code)]
pub const FLAG_PRIORITY_CONTROL: u8 = 1 << 2;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct FtdgHeader {
    pub version: u8,
    pub flags: u8,
    pub channel: u8,
    pub frame_seq: u64,
    pub fragment_index: u16,
    pub fragment_count: u16,
    pub total_payload_length: u32,
    pub timestamp_us: i64,
}

impl FtdgHeader {
    pub fn is_key_frame(&self) -> bool {
        (self.flags & FLAG_KEY_FRAME) != 0
    }

    pub fn is_end_of_frame(&self) -> bool {
        (self.flags & FLAG_END_OF_FRAME) != 0
    }

    pub fn write_to(&self, dst: &mut [u8]) -> Result<(), String> {
        if dst.len() < HEADER_SIZE {
            return Err(format!(
                "Destination buffer must be at least {} bytes, got {}",
                HEADER_SIZE,
                dst.len()
            ));
        }
        dst[0..4].copy_from_slice(MAGIC);
        dst[4] = self.version;
        dst[5] = self.flags;
        dst[6] = self.channel;
        dst[7] = 0; // reserved
        dst[8..16].copy_from_slice(&self.frame_seq.to_le_bytes());
        dst[16..18].copy_from_slice(&self.fragment_index.to_le_bytes());
        dst[18..20].copy_from_slice(&self.fragment_count.to_le_bytes());
        dst[20..24].copy_from_slice(&self.total_payload_length.to_le_bytes());
        dst[24..32].copy_from_slice(&self.timestamp_us.to_le_bytes());
        Ok(())
    }

    pub fn try_read(src: &[u8]) -> Option<Self> {
        if src.len() < HEADER_SIZE {
            return None;
        }
        if &src[0..4] != MAGIC {
            return None;
        }
        let version = src[4];
        if version != CURRENT_VERSION {
            return None;
        }
        let flags = src[5];
        let channel = src[6];
        let frame_seq = u64::from_le_bytes(src[8..16].try_into().ok()?);
        let fragment_index = u16::from_le_bytes(src[16..18].try_into().ok()?);
        let fragment_count = u16::from_le_bytes(src[18..20].try_into().ok()?);
        let total_payload_length = u32::from_le_bytes(src[20..24].try_into().ok()?);
        let timestamp_us = i64::from_le_bytes(src[24..32].try_into().ok()?);

        if fragment_count == 0 || fragment_index >= fragment_count || total_payload_length == 0 {
            return None;
        }

        Some(Self {
            version,
            flags,
            channel,
            frame_seq,
            fragment_index,
            fragment_count,
            total_payload_length,
            timestamp_us,
        })
    }
}

pub fn fragment_frame(
    frame_seq: u64,
    payload: &[u8],
    is_key_frame: bool,
    max_datagram_bytes: usize,
    timestamp_us: i64,
    channel: u8,
    extra_flags: u8,
) -> Result<Vec<Vec<u8>>, String> {
    if payload.is_empty() {
        return Err("Frame payload cannot be empty.".to_string());
    }
    if payload.len() > MAX_PAYLOAD_BYTES_PER_FRAME {
        return Err(format!(
            "Frame payload exceeds {} bytes.",
            MAX_PAYLOAD_BYTES_PER_FRAME
        ));
    }
    if max_datagram_bytes < MIN_MAX_DATAGRAM_BYTES {
        return Err(format!(
            "Max datagram size must be at least {} bytes.",
            MIN_MAX_DATAGRAM_BYTES
        ));
    }

    let max_chunk = max_datagram_bytes - HEADER_SIZE;
    let frag_count = payload.len().div_ceil(max_chunk);
    if frag_count > u16::MAX as usize {
        return Err(format!(
            "Frame requires {} fragments, exceeding u16::MAX.",
            frag_count
        ));
    }

    let mut base_flags = extra_flags & !FLAG_END_OF_FRAME;
    if is_key_frame {
        base_flags |= FLAG_KEY_FRAME;
    }

    let mut datagrams = Vec::with_capacity(frag_count);
    let mut offset = 0usize;
    for i in 0..frag_count {
        let chunk_len = max_chunk.min(payload.len() - offset);
        let flags = if i + 1 == frag_count {
            base_flags | FLAG_END_OF_FRAME
        } else {
            base_flags
        };
        let header = FtdgHeader {
            version: CURRENT_VERSION,
            flags,
            channel,
            frame_seq,
            fragment_index: i as u16,
            fragment_count: frag_count as u16,
            total_payload_length: payload.len() as u32,
            timestamp_us,
        };
        let mut packet = vec![0u8; HEADER_SIZE + chunk_len];
        header.write_to(&mut packet)?;
        packet[HEADER_SIZE..].copy_from_slice(&payload[offset..offset + chunk_len]);
        datagrams.push(packet);
        offset += chunk_len;
    }

    Ok(datagrams)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ftdg_header_binary_layout_matches_csharp_contract() {
        let hdr = FtdgHeader {
            version: CURRENT_VERSION,
            flags: FLAG_KEY_FRAME | FLAG_END_OF_FRAME,
            channel: VIDEO_CHANNEL,
            frame_seq: 0x0102_0304_0506_0708,
            fragment_index: 3,
            fragment_count: 10,
            total_payload_length: 40_960,
            timestamp_us: -123_456_789,
        };

        let mut buf = [0xAAu8; HEADER_SIZE];
        hdr.write_to(&mut buf).unwrap();

        assert_eq!(&buf[0..4], b"FTDG");
        assert_eq!(buf[4], 1);
        assert_eq!(buf[5], FLAG_KEY_FRAME | FLAG_END_OF_FRAME);
        assert_eq!(buf[6], 0);
        assert_eq!(buf[7], 0);
        assert_eq!(&buf[8..16], &0x0102_0304_0506_0708u64.to_le_bytes());
        assert_eq!(&buf[16..18], &3u16.to_le_bytes());
        assert_eq!(&buf[18..20], &10u16.to_le_bytes());
        assert_eq!(&buf[20..24], &40_960u32.to_le_bytes());
        assert_eq!(&buf[24..32], &(-123_456_789i64).to_le_bytes());

        let parsed = FtdgHeader::try_read(&buf).expect("header should parse");
        assert_eq!(parsed, hdr);
        assert!(parsed.is_key_frame());
        assert!(parsed.is_end_of_frame());
    }

    #[test]
    fn ftdg_fragment_and_reassemble_roundtrip() {
        let payload: Vec<u8> = (0..40_960).map(|i| ((i * 31 + 7) & 0xFF) as u8).collect();
        let frags = fragment_frame(
            1001,
            &payload,
            true,
            DEFAULT_MAX_DATAGRAM_BYTES,
            987_654_321,
            VIDEO_CHANNEL,
            FLAG_NONE,
        )
        .unwrap();

        assert_eq!(frags.len(), 36);
        let mut rebuilt = Vec::with_capacity(payload.len());
        for (idx, pkt) in frags.iter().enumerate() {
            assert!(pkt.len() <= DEFAULT_MAX_DATAGRAM_BYTES);
            let h = FtdgHeader::try_read(pkt).unwrap();
            assert_eq!(h.frame_seq, 1001);
            assert_eq!(h.fragment_index as usize, idx);
            assert_eq!(h.fragment_count as usize, frags.len());
            assert_eq!(h.total_payload_length as usize, payload.len());
            assert_eq!(h.timestamp_us, 987_654_321);
            assert!(h.is_key_frame());
            assert_eq!(h.is_end_of_frame(), idx + 1 == frags.len());
            rebuilt.extend_from_slice(&pkt[HEADER_SIZE..]);
        }
        assert_eq!(rebuilt, payload);
    }

    #[test]
    fn ftdg_rejects_malformed_headers() {
        assert!(FtdgHeader::try_read(&[0u8; 16]).is_none());
        let mut bad_magic = [0u8; HEADER_SIZE];
        bad_magic[0..4].copy_from_slice(b"NOPE");
        assert!(FtdgHeader::try_read(&bad_magic).is_none());

        let mut bad_ver = [0u8; HEADER_SIZE];
        bad_ver[0..4].copy_from_slice(b"FTDG");
        bad_ver[4] = 99;
        assert!(FtdgHeader::try_read(&bad_ver).is_none());

        let mut bad_idx = [0u8; HEADER_SIZE];
        bad_idx[0..4].copy_from_slice(b"FTDG");
        bad_idx[4] = 1;
        bad_idx[16..18].copy_from_slice(&5u16.to_le_bytes());
        bad_idx[18..20].copy_from_slice(&5u16.to_le_bytes());
        bad_idx[20..24].copy_from_slice(&100u32.to_le_bytes());
        assert!(FtdgHeader::try_read(&bad_idx).is_none());
    }
}
