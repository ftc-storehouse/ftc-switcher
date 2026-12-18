//! Pure-Rust lossless CAS chunk compressor/decompressor (`ftc-zstd-lz`).
//!
//! Frame layout (RFC 8878 Zstd Magic + LZ77/RLE block + XXH64 content integrity trailer):
//! - `[0..4]`   : Zstd Magic (`0x28, 0xB5, 0x2F, 0xFD`)
//! - `[4]`      : Format tag (`0xF1` = `ftc-zstd-lz` v1)
//! - `[5]`      : Flags (`bit 0`: 1=LZ77/RLE compressed, 0=stored raw; `bit 1`: 1=XXH64 trailer; `bits 2..7`: level)
//! - `[6..8]`   : Reserved (`0x00, 0x00`)
//! - `[8..12]`  : `raw_len: u32` (little-endian)
//! - `[12..16]` : `payload_len: u32` (little-endian)
//! - `[16..16+payload_len]` : Compressed or raw block bytes
//! - `[16+payload_len..24+payload_len]` : `xxh64(raw_input): u64` (little-endian)

pub const CODEC_NAME: &str = "ftc-zstd-lz";
pub const ZSTD_MAGIC: [u8; 4] = [0x28, 0xB5, 0x2F, 0xFD];
const FORMAT_TAG_V1: u8 = 0xF1;
const FLAG_COMPRESSED: u8 = 0x01;
const FLAG_HAS_XXH64: u8 = 0x02;
const FRAME_HEADER_LEN: usize = 16;
const FRAME_TRAILER_LEN: usize = 8;
pub const MAX_RAW_CHUNK_BYTES: usize = 64 * 1024 * 1024;

const HASH_BITS: usize = 15;
const HASH_SIZE: usize = 1 << HASH_BITS;
const WINDOW_SIZE: usize = 65_535;
const CHAIN_MASK: usize = 0xFFFF;
const NONE_POS: u32 = u32::MAX;

// Official XXH64 primes (used by RFC 8878 Zstd for content checksums)
const PRIME64_1: u64 = 0x9E37_79B1_85EB_CA87;
const PRIME64_2: u64 = 0xC2B2_AE3D_27D4_EB4F;
const PRIME64_3: u64 = 0x1656_67B1_9E37_79F9;
const PRIME64_4: u64 = 0x85EB_CA77_C2B2_AE63;
const PRIME64_5: u64 = 0x27D4_EB2F_1656_67C5;

#[inline]
fn xxh64_round(acc: u64, input: u64) -> u64 {
    acc.wrapping_add(input.wrapping_mul(PRIME64_2))
        .rotate_left(31)
        .wrapping_mul(PRIME64_1)
}

#[inline]
fn xxh64_merge_round(mut acc: u64, val: u64) -> u64 {
    let v = xxh64_round(0, val);
    acc ^= v;
    acc.wrapping_mul(PRIME64_1).wrapping_add(PRIME64_4)
}

pub fn xxh64(data: &[u8], seed: u64) -> u64 {
    let len = data.len();
    let mut i = 0usize;
    let mut h64: u64;

    if len >= 32 {
        let mut v1 = seed.wrapping_add(PRIME64_1).wrapping_add(PRIME64_2);
        let mut v2 = seed.wrapping_add(PRIME64_2);
        let mut v3 = seed;
        let mut v4 = seed.wrapping_sub(PRIME64_1);

        let limit = len - 32;
        while i <= limit {
            v1 = xxh64_round(v1, u64::from_le_bytes(data[i..i + 8].try_into().unwrap()));
            v2 = xxh64_round(v2, u64::from_le_bytes(data[i + 8..i + 16].try_into().unwrap()));
            v3 = xxh64_round(v3, u64::from_le_bytes(data[i + 16..i + 24].try_into().unwrap()));
            v4 = xxh64_round(v4, u64::from_le_bytes(data[i + 24..i + 32].try_into().unwrap()));
            i += 32;
        }

        h64 = v1
            .rotate_left(1)
            .wrapping_add(v2.rotate_left(7))
            .wrapping_add(v3.rotate_left(12))
            .wrapping_add(v4.rotate_left(18));
        h64 = xxh64_merge_round(h64, v1);
        h64 = xxh64_merge_round(h64, v2);
        h64 = xxh64_merge_round(h64, v3);
        h64 = xxh64_merge_round(h64, v4);
    } else {
        h64 = seed.wrapping_add(PRIME64_5);
    }

    h64 = h64.wrapping_add(len as u64);

    while i + 8 <= len {
        let k1 = xxh64_round(0, u64::from_le_bytes(data[i..i + 8].try_into().unwrap()));
        h64 ^= k1;
        h64 = h64
            .rotate_left(27)
            .wrapping_mul(PRIME64_1)
            .wrapping_add(PRIME64_4);
        i += 8;
    }

    if i + 4 <= len {
        let k1 = u32::from_le_bytes(data[i..i + 4].try_into().unwrap()) as u64;
        h64 ^= k1.wrapping_mul(PRIME64_1);
        h64 = h64
            .rotate_left(23)
            .wrapping_mul(PRIME64_2)
            .wrapping_add(PRIME64_3);
        i += 4;
    }

    while i < len {
        h64 ^= (data[i] as u64).wrapping_mul(PRIME64_5);
        h64 = h64.rotate_left(11).wrapping_mul(PRIME64_1);
        i += 1;
    }

    h64 ^= h64 >> 33;
    h64 = h64.wrapping_mul(PRIME64_2);
    h64 ^= h64 >> 29;
    h64 = h64.wrapping_mul(PRIME64_3);
    h64 ^= h64 >> 32;
    h64
}

#[inline]
fn hash4(bytes: &[u8]) -> usize {
    let v = u32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]);
    ((v.wrapping_mul(2_654_435_761)) >> (32 - HASH_BITS)) as usize
}

#[inline]
fn write_var_len(out: &mut Vec<u8>, mut value: usize) {
    while value >= 255 {
        out.push(255);
        value -= 255;
    }
    out.push(value as u8);
}

#[inline]
fn read_var_len(src: &[u8], cursor: &mut usize) -> Result<usize, String> {
    let mut total = 0usize;
    loop {
        if *cursor >= src.len() {
            return Err("Unexpected EOF while decoding extended length.".to_string());
        }
        let b = src[*cursor] as usize;
        *cursor += 1;
        total = total
            .checked_add(b)
            .ok_or_else(|| "Length overflow in compressed block.".to_string())?;
        if b != 255 {
            return Ok(total);
        }
    }
}

fn compress_lz77_block(input: &[u8], level: u8) -> Vec<u8> {
    if input.is_empty() {
        return Vec::new();
    }

    let max_probes: usize = match level {
        0..=1 => 2,
        2 => 4,
        3 => 10,
        4..=5 => 20,
        _ => 40,
    };

    let mut head = vec![NONE_POS; HASH_SIZE];
    let mut prev = vec![NONE_POS; 65_536];
    let mut out = Vec::with_capacity(input.len() / 2 + 16);

    let len = input.len();
    let mut anchor = 0usize;
    let mut pos = 0usize;

    while pos + 4 <= len {
        let h = hash4(&input[pos..pos + 4]);
        let mut best_len = 0usize;
        let mut best_offset = 0usize;

        // Direct RLE check (offset = 1) catches long single-byte runs immediately.
        if pos > 0 && input[pos] == input[pos - 1] {
            let mut mlen = 0usize;
            let b = input[pos];
            while pos + mlen < len && input[pos + mlen] == b {
                mlen += 1;
            }
            if mlen >= 4 {
                best_len = mlen;
                best_offset = 1;
            }
        }

        // Hash-chain search in 64 KiB sliding window.
        let mut cand = head[h];
        let mut probes = 0usize;
        while cand != NONE_POS && probes < max_probes {
            let c = cand as usize;
            if c >= pos {
                break;
            }
            let dist = pos - c;
            if dist > WINDOW_SIZE {
                break;
            }

            // Quick reject: compare first 4 bytes and current best end byte.
            if input[c..c + 4] == input[pos..pos + 4]
                && (best_len < 4
                    || (pos + best_len < len && input[c + best_len] == input[pos + best_len]))
            {
                let mut mlen = 4usize;
                while pos + mlen < len && input[c + mlen] == input[pos + mlen] {
                    mlen += 1;
                }
                if mlen > best_len {
                    best_len = mlen;
                    best_offset = dist;
                    if best_len >= 258 {
                        break;
                    }
                }
            }

            let next = prev[c & CHAIN_MASK];
            if next >= cand {
                break;
            }
            cand = next;
            probes += 1;
        }

        // Insert current position into chain.
        prev[pos & CHAIN_MASK] = head[h];
        head[h] = pos as u32;

        if best_len >= 4 {
            let lit_len = pos - anchor;
            let match_extra = best_len - 4;
            let token = ((lit_len.min(15) as u8) << 4) | (match_extra.min(15) as u8);
            out.push(token);
            if lit_len >= 15 {
                write_var_len(&mut out, lit_len - 15);
            }
            out.extend_from_slice(&input[anchor..pos]);
            out.extend_from_slice(&(best_offset as u16).to_le_bytes());
            if match_extra >= 15 {
                write_var_len(&mut out, match_extra - 15);
            }

            let next_pos = pos + best_len;
            // Index interior match positions for better subsequent matches while keeping huge runs O(N).
            if best_len <= 64 {
                let end_idx = next_pos.min(len.saturating_sub(3));
                for p in (pos + 1)..end_idx {
                    let ph = hash4(&input[p..p + 4]);
                    prev[p & CHAIN_MASK] = head[ph];
                    head[ph] = p as u32;
                }
            } else {
                let first_end = (pos + 4).min(len.saturating_sub(3));
                for p in (pos + 1)..first_end {
                    let ph = hash4(&input[p..p + 4]);
                    prev[p & CHAIN_MASK] = head[ph];
                    head[ph] = p as u32;
                }
                let tail_start = next_pos.saturating_sub(4).max(pos + 1);
                let tail_end = next_pos.min(len.saturating_sub(3));
                for p in tail_start..tail_end {
                    let ph = hash4(&input[p..p + 4]);
                    prev[p & CHAIN_MASK] = head[ph];
                    head[ph] = p as u32;
                }
            }

            pos = next_pos;
            anchor = pos;
        } else {
            pos += 1;
        }
    }

    // Emit trailing literals (if any).
    if anchor < len {
        let lit_len = len - anchor;
        let token = (lit_len.min(15) as u8) << 4;
        out.push(token);
        if lit_len >= 15 {
            write_var_len(&mut out, lit_len - 15);
        }
        out.extend_from_slice(&input[anchor..len]);
    }

    out
}

fn decompress_lz77_block(src: &[u8], expected_raw_len: usize) -> Result<Vec<u8>, String> {
    if expected_raw_len == 0 {
        if !src.is_empty() {
            return Err("Non-empty compressed payload for 0-byte chunk.".to_string());
        }
        return Ok(Vec::new());
    }

    let mut out = Vec::with_capacity(expected_raw_len);
    let mut i = 0usize;

    while i < src.len() {
        let token = src[i];
        i += 1;

        let mut lit_len = (token >> 4) as usize;
        if lit_len == 15 {
            lit_len = lit_len
                .checked_add(read_var_len(src, &mut i)?)
                .ok_or_else(|| "Literal length overflow.".to_string())?;
        }

        if i.checked_add(lit_len).map_or(true, |end| end > src.len()) {
            return Err("Truncated literal run in compressed block.".to_string());
        }
        if out
            .len()
            .checked_add(lit_len)
            .map_or(true, |n| n > expected_raw_len)
        {
            return Err("Decompressed literal run exceeds declared raw length.".to_string());
        }
        out.extend_from_slice(&src[i..i + lit_len]);
        i += lit_len;

        if i == src.len() {
            if (token & 0x0F) != 0 {
                return Err("Truncated match sequence at end of block.".to_string());
            }
            break;
        }

        if i + 2 > src.len() {
            return Err("Truncated match offset.".to_string());
        }
        let offset = u16::from_le_bytes([src[i], src[i + 1]]) as usize;
        i += 2;
        if offset == 0 || offset > out.len() {
            return Err(format!(
                "Invalid match offset {} at output position {}.",
                offset,
                out.len()
            ));
        }

        let mut match_len = (token & 0x0F) as usize;
        if match_len == 15 {
            match_len = match_len
                .checked_add(read_var_len(src, &mut i)?)
                .ok_or_else(|| "Match length overflow.".to_string())?;
        }
        match_len = match_len
            .checked_add(4)
            .ok_or_else(|| "Match length overflow.".to_string())?;

        if out
            .len()
            .checked_add(match_len)
            .map_or(true, |n| n > expected_raw_len)
        {
            return Err("Decompressed match exceeds declared raw length.".to_string());
        }

        let start = out.len() - offset;
        if offset >= match_len {
            out.extend_from_within(start..start + match_len);
        } else {
            for _ in 0..match_len {
                let b = out[out.len() - offset];
                out.push(b);
            }
        }
    }

    if out.len() != expected_raw_len {
        return Err(format!(
            "Decompressed size mismatch: expected {}, got {}.",
            expected_raw_len,
            out.len()
        ));
    }

    Ok(out)
}

pub fn compress_frame(input: &[u8], level: u8) -> Result<Vec<u8>, String> {
    if input.len() > MAX_RAW_CHUNK_BYTES {
        return Err(format!(
            "Input exceeds max raw chunk size ({} bytes).",
            MAX_RAW_CHUNK_BYTES
        ));
    }

    let clamped_level = level.clamp(1, 9);
    let checksum = xxh64(input, 0);

    let (use_compressed, payload) = if input.len() >= 16 {
        let compressed = compress_lz77_block(input, clamped_level);
        if compressed.len() < input.len() {
            (true, compressed)
        } else {
            (false, input.to_vec())
        }
    } else {
        (false, input.to_vec())
    };

    let flags = (if use_compressed { FLAG_COMPRESSED } else { 0 })
        | FLAG_HAS_XXH64
        | ((clamped_level & 0x3F) << 2);

    let mut frame = Vec::with_capacity(FRAME_HEADER_LEN + payload.len() + FRAME_TRAILER_LEN);
    frame.extend_from_slice(&ZSTD_MAGIC);
    frame.push(FORMAT_TAG_V1);
    frame.push(flags);
    frame.extend_from_slice(&[0u8, 0u8]);
    frame.extend_from_slice(&(input.len() as u32).to_le_bytes());
    frame.extend_from_slice(&(payload.len() as u32).to_le_bytes());
    frame.extend_from_slice(&payload);
    frame.extend_from_slice(&checksum.to_le_bytes());
    Ok(frame)
}

pub fn decompress_frame(frame: &[u8], expected_raw_len: Option<usize>) -> Result<Vec<u8>, String> {
    if frame.len() < FRAME_HEADER_LEN + FRAME_TRAILER_LEN {
        return Err("Compressed frame too short.".to_string());
    }
    if frame[0..4] != ZSTD_MAGIC {
        return Err("Invalid Zstd frame magic (expected 28 B5 2F FD).".to_string());
    }
    if frame[4] != FORMAT_TAG_V1 {
        return Err(format!("Unsupported frame format tag: 0x{:02X}", frame[4]));
    }

    let flags = frame[5];
    let is_compressed = (flags & FLAG_COMPRESSED) != 0;
    let has_checksum = (flags & FLAG_HAS_XXH64) != 0;
    if !has_checksum {
        return Err("Frame missing mandatory XXH64 content checksum flag.".to_string());
    }

    let raw_len = u32::from_le_bytes(frame[8..12].try_into().unwrap()) as usize;
    let payload_len = u32::from_le_bytes(frame[12..16].try_into().unwrap()) as usize;
    if raw_len > MAX_RAW_CHUNK_BYTES {
        return Err(format!("Declared raw length {} exceeds limit.", raw_len));
    }
    if let Some(exp) = expected_raw_len {
        if exp != raw_len {
            return Err(format!(
                "Expected raw length {} does not match frame header {}.",
                exp, raw_len
            ));
        }
    }

    let expected_frame_len = FRAME_HEADER_LEN
        .checked_add(payload_len)
        .and_then(|n| n.checked_add(FRAME_TRAILER_LEN))
        .ok_or_else(|| "Frame length overflow.".to_string())?;
    if frame.len() != expected_frame_len {
        return Err(format!(
            "Frame size mismatch: header expects {} bytes, got {}.",
            expected_frame_len,
            frame.len()
        ));
    }

    let payload = &frame[FRAME_HEADER_LEN..FRAME_HEADER_LEN + payload_len];
    let stored_checksum = u64::from_le_bytes(
        frame[FRAME_HEADER_LEN + payload_len..expected_frame_len]
            .try_into()
            .unwrap(),
    );

    let raw = if is_compressed {
        decompress_lz77_block(payload, raw_len)?
    } else {
        if payload.len() != raw_len {
            return Err(format!(
                "Raw block length {} does not match declared {}.",
                payload.len(),
                raw_len
            ));
        }
        payload.to_vec()
    };

    let actual_checksum = xxh64(&raw, 0);
    if actual_checksum != stored_checksum {
        return Err(format!(
            "XXH64 integrity check failed: expected 0x{:016X}, actual 0x{:016X}.",
            stored_checksum, actual_checksum
        ));
    }

    Ok(raw)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn xxh64_matches_official_vectors() {
        assert_eq!(xxh64(b"", 0), 0xEF46_DB37_51D8_E999);
        assert_eq!(xxh64(b"a", 0), 0xD24E_C4F1_A98C_6E5B);
        assert_eq!(
            xxh64(b"Nobody inspects the spammish repetition", 0),
            0xFBCE_A83C_8A37_8BF1
        );
    }

    #[test]
    fn compress_decompress_vrm_metadata_achieves_high_ratio_and_is_lossless() {
        let mut vrm_json = Vec::with_capacity(262_144);
        let template = br#"{"node":"J_Bip_C_Hips","springBone":{"stiffness":0.85,"dragForce":0.35,"gravityPower":0.12,"hitRadius":0.04},"blendShape":{"preset":"joy","weight":1.0,"morphTargetIndex":12,"materialValue":{"color":[1.0,0.92,0.88,1.0]}}}"#;
        let mut idx = 0usize;
        while vrm_json.len() < 262_144 {
            vrm_json.extend_from_slice(template);
            let tag = format!(",\"idx\":{}\n", idx);
            vrm_json.extend_from_slice(tag.as_bytes());
            idx += 1;
        }
        vrm_json.truncate(262_144);

        let compressed = compress_frame(&vrm_json, 3).unwrap();
        assert_eq!(&compressed[0..4], &ZSTD_MAGIC);
        let ratio = compressed.len() as f64 / vrm_json.len() as f64;
        assert!(
            ratio < 0.25,
            "Expected VRM JSON compression ratio < 25%, got {:.2}%",
            ratio * 100.0
        );

        let restored = decompress_frame(&compressed, Some(vrm_json.len())).unwrap();
        assert_eq!(restored, vrm_json);
    }

    #[test]
    fn compress_decompress_edge_cases_and_tamper_detection() {
        // Empty, tiny, RLE, incompressible pseudo-random
        for sample in [
            Vec::new(),
            vec![42u8],
            vec![1, 2, 3, 4],
            vec![0x5Au8; 65_536],
            (0..8192u32)
                .map(|i| {
                    let mut x = i.wrapping_mul(0x9E37_79B9);
                    x ^= x >> 16;
                    x = x.wrapping_mul(0x85EB_CA6B);
                    (x & 0xFF) as u8
                })
                .collect::<Vec<u8>>(),
        ] {
            let enc = compress_frame(&sample, 3).unwrap();
            let dec = decompress_frame(&enc, Some(sample.len())).unwrap();
            assert_eq!(dec, sample);
        }

        // Tamper detection
        let sample = b"FTC Switcher CAS Zstd sidecar integrity test repeated repeated repeated!";
        let mut enc = compress_frame(sample, 3).unwrap();
        let mid = enc.len() / 2;
        enc[mid] ^= 0x01;
        assert!(decompress_frame(&enc, Some(sample.len())).is_err());
    }
}
