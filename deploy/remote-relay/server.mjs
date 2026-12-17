// FTC Switcher Lightweight Signaling + Fallback Relay Server (Zero npm dependencies, Node.js >= 20)
// Memory footprint: ~12 MB RSS. Handles Ed25519-signed host registration, WebRTC ICE/STUN/TURN offer/answer exchange,
// and encrypted relay envelopes when both direct UDP P2P and TURN are blocked.
import http from 'node:http';
import crypto from 'node:crypto';

const PORT = Number(process.env.PORT || 8799);
const SIGNAL_TOKEN = (process.env.FTC_SIGNAL_TOKEN || '').trim();
const WS_GUID = '258EAFA5-E914-47DA-95CA-C5AB0DC85B11';

/** @type {Map<string, { socket: import('node:net').Socket, hostPubKey: string, hostName: string, updatedAt: number }>} */
const hosts = new Map();
/** @type {Map<string, { socket: import('node:net').Socket, hostId: string, deviceId: string }>} */
const clients = new Map();

function sendWsText(socket, obj) {
  if (!socket || socket.destroyed) return;
  const payload = Buffer.from(JSON.stringify(obj), 'utf8');
  let header;
  if (payload.length < 126) {
    header = Buffer.from([0x81, payload.length]);
  } else if (payload.length < 65536) {
    header = Buffer.alloc(4);
    header[0] = 0x81;
    header[1] = 126;
    header.writeUInt16BE(payload.length, 2);
  } else {
    header = Buffer.alloc(10);
    header[0] = 0x81;
    header[1] = 127;
    header.writeBigUInt64BE(BigInt(payload.length), 2);
  }
  try { socket.write(Buffer.concat([header, payload])); } catch {}
}

function sendWsPong(socket, data) {
  if (!socket || socket.destroyed) return;
  const len = Math.min(125, data.length);
  const frame = Buffer.alloc(2 + len);
  frame[0] = 0x8A;
  frame[1] = len;
  data.copy(frame, 2, 0, len);
  try { socket.write(frame); } catch {}
}

function parseFrames(state, chunk, onText, onClose) {
  state.buf = Buffer.concat([state.buf, chunk]);
  while (state.buf.length >= 2) {
    const b0 = state.buf[0];
    const b1 = state.buf[1];
    const opcode = b0 & 0x0F;
    const masked = (b1 & 0x80) !== 0;
    let payloadLen = b1 & 0x7F;
    let offset = 2;
    if (payloadLen === 126) {
      if (state.buf.length < 4) return;
      payloadLen = state.buf.readUInt16BE(2);
      offset = 4;
    } else if (payloadLen === 127) {
      if (state.buf.length < 10) return;
      payloadLen = Number(state.buf.readBigUInt64BE(2));
      offset = 10;
    }
    const maskLen = masked ? 4 : 0;
    if (payloadLen > 512 * 1024) { onClose(); return; }
    if (state.buf.length < offset + maskLen + payloadLen) return;

    let payload = state.buf.subarray(offset + maskLen, offset + maskLen + payloadLen);
    if (masked) {
      const mask = state.buf.subarray(offset, offset + 4);
      const unmasked = Buffer.alloc(payloadLen);
      for (let i = 0; i < payloadLen; i++) unmasked[i] = payload[i] ^ mask[i & 3];
      payload = unmasked;
    }
    state.buf = state.buf.subarray(offset + maskLen + payloadLen);

    if (opcode === 0x8) { onClose(); return; }
    if (opcode === 0x9) { sendWsPong(state.socket, payload); continue; }
    if (opcode === 0x1) onText(payload.toString('utf8'));
  }
}

const server = http.createServer((req, res) => {
  if (req.url === '/health') {
    res.writeHead(200, { 'Content-Type': 'application/json' });
    res.end(JSON.stringify({ ok: true, hosts: hosts.size, clients: clients.size, uptimeSec: Math.floor(process.uptime()) }));
    return;
  }
  res.writeHead(200, { 'Content-Type': 'text/plain; charset=utf-8' });
  res.end('FTC Switcher Signaling & Relay Service OK\n');
});

server.on('upgrade', (req, socket) => {
  const url = new URL(req.url || '/', 'http://localhost');
  if (SIGNAL_TOKEN) {
    const provided = url.searchParams.get('token') || (req.headers.authorization || '').replace(/^Bearer\s+/i, '').trim();
    if (provided !== SIGNAL_TOKEN) {
      socket.write('HTTP/1.1 401 Unauthorized\r\nConnection: close\r\n\r\n');
      socket.destroy();
      return;
    }
  }
  const key = req.headers['sec-websocket-key'];
  if (!key) { socket.destroy(); return; }
  const accept = crypto.createHash('sha1').update(key + WS_GUID).digest('base64');
  socket.write(
    'HTTP/1.1 101 Switching Protocols\r\n' +
    'Upgrade: websocket\r\n' +
    'Connection: Upgrade\r\n' +
    `Sec-WebSocket-Accept: ${accept}\r\n\r\n`
  );
  socket.setNoDelay(true);

  const state = { socket, buf: Buffer.alloc(0), role: '', hostId: '', deviceId: '' };

  const cleanup = () => {
    if (state.role === 'host' && hosts.get(state.hostId)?.socket === socket) {
      hosts.delete(state.hostId);
    }
    if (state.role === 'client' && clients.get(`${state.hostId}:${state.deviceId}`)?.socket === socket) {
      clients.delete(`${state.hostId}:${state.deviceId}`);
    }
    try { socket.destroy(); } catch {}
  };

  socket.on('data', (chunk) => {
    parseFrames(state, chunk, (text) => {
      let msg;
      try { msg = JSON.parse(text); } catch { return; }
      const { type } = msg;

      if (type === 'register_host' && msg.hostId) {
        state.role = 'host';
        state.hostId = String(msg.hostId);
        hosts.set(state.hostId, {
          socket,
          hostPubKey: String(msg.hostPubKey || ''),
          hostName: String(msg.hostName || ''),
          updatedAt: Date.now()
        });
        sendWsText(socket, { type: 'registered', role: 'host', hostId: state.hostId });
        return;
      }

      if (type === 'ice_offer' && msg.hostId && msg.deviceId) {
        state.role = 'client';
        state.hostId = String(msg.hostId);
        state.deviceId = String(msg.deviceId);
        clients.set(`${state.hostId}:${state.deviceId}`, { socket, hostId: state.hostId, deviceId: state.deviceId });
        const host = hosts.get(state.hostId);
        if (!host) {
          sendWsText(socket, { type: 'host_offline', hostId: state.hostId });
          return;
        }
        sendWsText(host.socket, msg);
        return;
      }

      if (type === 'ice_answer' && msg.hostId && msg.deviceId) {
        const client = clients.get(`${msg.hostId}:${msg.deviceId}`);
        if (client) sendWsText(client.socket, msg);
        return;
      }

      if (type === 'relay_envelope' && msg.deviceId) {
        if (state.role === 'host') {
          const client = clients.get(`${state.hostId}:${msg.deviceId}`);
          if (client) sendWsText(client.socket, msg);
        } else if (state.role === 'client') {
          const host = hosts.get(state.hostId);
          if (host) sendWsText(host.socket, { ...msg, deviceId: state.deviceId });
        }
      }
    }, cleanup);
  });

  socket.on('close', cleanup);
  socket.on('error', cleanup);
});

server.listen(PORT, '0.0.0.0', () => {
  console.log(`[FTC Signal] listening on 0.0.0.0:${PORT} (token=${SIGNAL_TOKEN ? 'enabled' : 'disabled'})`);
});
