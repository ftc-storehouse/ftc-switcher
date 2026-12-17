package com.ftcswitcher.remote

import com.ftcswitcher.remote.crypto.Ed25519Crypto
import com.ftcswitcher.remote.data.*
import com.ftcswitcher.remote.terminal.AnsiTerminalBuffer
import com.ftcswitcher.remote.transport.FtcWebSocketClient
import com.ftcswitcher.remote.transport.StunTurnCodec
import com.ftcswitcher.remote.transport.WsEvent
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import okio.ByteString.Companion.toByteString
import org.junit.Assert.*
import org.junit.Test
import java.net.InetAddress
import java.nio.ByteBuffer
import java.nio.ByteOrder

class RemoteV2ProtocolTest {

    private fun hexToBytes(hex: String): ByteArray =
        ByteArray(hex.length / 2) { i -> hex.substring(i * 2, i * 2 + 2).toInt(16).toByte() }

    private fun bytesToHex(bytes: ByteArray): String =
        bytes.joinToString("") { "%02x".format(it) }

    @Test
    fun ed25519MatchesOfficialRfc8032TestVectors() {
        // RFC 8032 Section 7.1 TEST 1 (empty message)
        val sk1 = hexToBytes("9d61b19deffd5a60ba844af492ec2cc44449c5697b326919703bac031cae7f60")
        val expectedPk1 = "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a"
        val expectedSig1 = "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e06522490155" +
            "5fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b"

        val pk1 = Ed25519Crypto.derivePublicKey(sk1)
        assertEquals(expectedPk1, bytesToHex(pk1))
        val sig1 = Ed25519Crypto.sign(sk1, ByteArray(0))
        assertEquals(expectedSig1, bytesToHex(sig1))
        assertTrue(Ed25519Crypto.verify(pk1, ByteArray(0), sig1))
        assertFalse(Ed25519Crypto.verify(pk1, byteArrayOf(1), sig1))

        // RFC 8032 Section 7.1 TEST 2 (1-byte message 0x72)
        val sk2 = hexToBytes("4ccd089b28ff96da9db6c346ec114e0f5b8a319f35aba624da8cf6ed4fb8a6fb")
        val expectedPk2 = "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c"
        val expectedSig2 = "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da" +
            "085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00"

        val pk2 = Ed25519Crypto.derivePublicKey(sk2)
        assertEquals(expectedPk2, bytesToHex(pk2))
        val sig2 = Ed25519Crypto.sign(sk2, byteArrayOf(0x72))
        assertEquals(expectedSig2, bytesToHex(sig2))
        assertTrue(Ed25519Crypto.verify(pk2, byteArrayOf(0x72), sig2))
    }

    @Test
    fun qrParserV2ExtractsAllFourRouteTiers() {
        val uri = "ftcremote://pair?v=2&hostId=pc-aabbccdd&hostName=DEVPC&pub=AAAA&pair=xyz123&udp=38790" +
            "&lan=http%3A%2F%2F192.168.1.25%3A8790" +
            "&vpn=http%3A%2F%2F100.64.10.2%3A8790%2Chttp%3A%2F%2F10.147.20.3%3A8790" +
            "&signal=wss%3A%2F%2Fsignal.example.cn%3A8799%2F%3Ftoken%3Dabc" +
            "&turn=turn%3A1.2.3.4%3A3478" +
            "&public=https%3A%2F%2Fremote.example.cn"

        val parsed = QrPayloadParser.parse(uri)
        assertNotNull(parsed)
        assertEquals("pc-aabbccdd", parsed!!.hostId)
        assertEquals("DEVPC", parsed.hostName)
        assertEquals("xyz123", parsed.pairCode)
        assertEquals("http://192.168.1.25:8790", parsed.lanUrl)
        assertEquals(listOf("http://100.64.10.2:8790", "http://10.147.20.3:8790"), parsed.vpnUrls)
        assertEquals("wss://signal.example.cn:8799/?token=abc", parsed.signalingUrl)
        assertEquals("turn:1.2.3.4:3478", parsed.turnUrl)
        assertEquals("https://remote.example.cn", parsed.publicUrl)
        assertTrue(QrPayloadParser.isVpnMeshUrl("http://100.64.10.2:8790"))
        assertFalse(QrPayloadParser.isLanUrl("http://100.64.10.2:8790"))
    }

    @Test
    fun stunTurnAndEncryptedP2pCodecRoundTrip() {
        val (req, txId) = StunTurnCodec.buildBindingRequest()
        val parsed = StunTurnCodec.parseStunPacket(req)
        assertNotNull(parsed)
        assertEquals(StunTurnCodec.MSG_BINDING_REQUEST, parsed!!.msgType)
        assertArrayEquals(txId, parsed.txId)

        val xorAttr = StunTurnCodec.encodeXorAddress(InetAddress.getByName("114.114.114.114"), 54321)
        val decoded = StunTurnCodec.parseXorAddress(xorAttr)
        assertEquals("114.114.114.114" to 54321, decoded)

        val aesKey = ByteArray(32) { (it * 7 + 3).toByte() }
        val plain = """{"type":"ping","clientTs":12345}""".toByteArray(Charsets.UTF_8)
        val encrypted = StunTurnCodec.encryptP2pPacket(aesKey, 1, plain)
        val decrypted = StunTurnCodec.decryptP2pPacket(aesKey, encrypted)
        assertNotNull(decrypted)
        assertEquals(1.toByte(), decrypted!!.first)
        assertArrayEquals(plain, decrypted.second)
    }

    @Test
    fun videoFrameParserDecodesFtv1Header() {
        val h264Payload = byteArrayOf(0, 0, 0, 1, 0x67, 0x42, 0x00, 0x1E)
        val pkt = ByteArray(24 + h264Payload.size)
        pkt[0] = 'F'.code.toByte(); pkt[1] = 'T'.code.toByte(); pkt[2] = 'V'.code.toByte(); pkt[3] = '1'.code.toByte()
        pkt[4] = 0x03 // KeyFrame + PrivacyWindow
        pkt[5] = VideoFrameParser.CODEC_H264.toByte()
        ByteBuffer.wrap(pkt, 6, 18).order(ByteOrder.LITTLE_ENDIAN)
            .putShort(60).putShort(1280).putShort(720).putInt(42).putLong(987654L)
        System.arraycopy(h264Payload, 0, pkt, 24, h264Payload.size)

        val parsed = VideoFrameParser.parse(pkt)
        assertNotNull(parsed)
        assertTrue(parsed!!.isKeyFrame)
        assertTrue(parsed.isPrivacyWindow)
        assertEquals(VideoFrameParser.CODEC_H264, parsed.codec)
        assertEquals(1280, parsed.width)
        assertEquals(720, parsed.height)
        assertEquals(42L, parsed.seq)
        assertEquals(987654L, parsed.timestampUs)
        assertArrayEquals(h264Payload, parsed.payload)
    }

    @Test
    fun ansiTerminalBufferParsesColorsOverwriteAndClear() {
        val buf = AnsiTerminalBuffer()
        buf.append("\u001B[32mPASS\u001B[0m build ok\r\nloading...\rdone!\n")
        val lines = buf.snapshot()
        assertEquals("PASS build ok", lines[0].plainText)
        assertEquals(0xFF34D399L, lines[0].spans[0].fgColorArgb)
        assertEquals("done!", lines[1].plainText)

        buf.append("\u001B[2Jfresh")
        val afterClear = buf.snapshot()
        assertEquals(1, afterClear.size)
        assertEquals("fresh", afterClear[0].plainText)
    }

    @Test
    fun fourTierRouteFailoverAndEd25519SignedHttpHeaders() = runBlocking {
        val devKp = Ed25519Crypto.generateKeyPair()
        val server = MockWebServer()
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                if (request.path == "/api/health") return MockResponse().setResponseCode(200).setBody("""{"ok":true}""")
                val devId = request.getHeader("X-FTC-DeviceId") ?: ""
                val ts = request.getHeader("X-FTC-Timestamp")?.toLongOrNull() ?: 0L
                val nonce = request.getHeader("X-FTC-Nonce") ?: ""
                val sig = request.getHeader("X-FTC-Signature") ?: ""
                val payload = Ed25519Crypto.buildHttpAuthPayload(request.method ?: "GET", request.path ?: "/", devId, nonce, ts)
                val sigBytes = Ed25519Crypto.decodeBase64Key(sig, 64)
                val valid = devId == "dev-ed1" && sigBytes != null && Ed25519Crypto.verify(devKp.publicKey, payload.toByteArray(Charsets.UTF_8), sigBytes)
                if (!valid) return MockResponse().setResponseCode(401).setBody("""{"error":"unauthorized"}""")
                return MockResponse().setResponseCode(200).setBody("""{"success":true,"message":"clipboard ok"}""")
            }
        }
        server.start()
        try {
            val api = FtcApiClient(enableUdpDiscovery = false)
            val liveUrl = server.url("").toString().trimEnd('/')
            val cfg = SavedConnectionConfig(
                deviceId = "dev-ed1",
                devicePrivateSeedB64 = devKp.privateSeedB64,
                devicePublicKeyB64 = devKp.publicKeyB64,
                lanUrl = "http://127.0.0.1:1", // dead T1 LAN
                vpnUrls = listOf(liveUrl),     // live T2 VPN
                publicUrl = "https://unreachable.invalid",
                routeMode = RouteMode.AUTO_LAN_FIRST
            )
            val resolved = api.resolveBestRoute(cfg)
            assertNotNull(resolved)
            assertEquals(ActiveRouteKind.VPN, resolved!!.kind)
            val res = api.pushClipboard(cfg, "hello from android")
            assertTrue(res.success)
        } finally {
            server.shutdown()
        }
    }

    @Test
    fun webSocketCompletesEd25519MutualHandshakePtyAndVideoFrame() = runBlocking {
        val devKp = Ed25519Crypto.generateKeyPair()
        val hostKp = Ed25519Crypto.generateKeyPair()
        val server = MockWebServer()
        val testNonce = "abc1234567890def"
        val videoPkt = ByteArray(28).apply {
            this[0] = 'F'.code.toByte(); this[1] = 'T'.code.toByte(); this[2] = 'V'.code.toByte(); this[3] = '1'.code.toByte()
            this[4] = 1; this[5] = 1
            ByteBuffer.wrap(this, 6, 18).order(ByteOrder.LITTLE_ENDIAN).putShort(60).putShort(640).putShort(360).putInt(1).putLong(100L)
            this[24] = 0; this[25] = 0; this[26] = 0; this[27] = 1
        }

        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                if (request.path == "/api/health") return MockResponse().setResponseCode(200).setBody("""{"ok":true}""")
                if (request.path == "/ws") {
                    return MockResponse().withWebSocketUpgrade(object : WebSocketListener() {
                        override fun onOpen(webSocket: WebSocket, response: Response) {
                            webSocket.send("""{"type":"auth_challenge","data":{"hostId":"pc-1","hostName":"PC","hostPubKey":"${hostKp.publicKeyB64}","nonce":"$testNonce","ts":1700000000}}""")
                        }

                        override fun onMessage(webSocket: WebSocket, text: String) {
                            if (text.contains("\"auth_response\"")) {
                                webSocket.send("""{"type":"auth_ok","data":{"version":"3.4.0","deviceId":"dev-ws1","hostId":"pc-1","hostPubKey":"${hostKp.publicKeyB64}"}}""")
                                webSocket.send("""{"type":"pty_output","data":{"ptyId":"pty-1","data":"hello-pty","seq":1}}""")
                                webSocket.send(videoPkt.toByteString())
                            }
                        }
                    })
                }
                return MockResponse().setResponseCode(404)
            }
        }
        server.start()
        try {
            val baseUrl = server.url("").toString().trimEnd('/')
            val cfg = SavedConnectionConfig(
                deviceId = "dev-ws1",
                devicePrivateSeedB64 = devKp.privateSeedB64,
                devicePublicKeyB64 = devKp.publicKeyB64,
                hostId = "pc-1",
                hostPublicKeyB64 = hostKp.publicKeyB64,
                lanUrl = baseUrl,
                routeMode = RouteMode.LAN_ONLY
            )
            val api = FtcApiClient(enableUdpDiscovery = false)
            val wsClient = FtcWebSocketClient(api, { cfg })
            val ptyDef = async { withTimeout(5000) { wsClient.events.first { it is WsEvent.PtyOutput } as WsEvent.PtyOutput } }
            val vidDef = async { withTimeout(5000) { wsClient.videoFrames.first() } }
            wsClient.start()
            val ptyEv = ptyDef.await()
            val vidFrame = vidDef.await()
            assertEquals("hello-pty", ptyEv.data)
            assertEquals(640, vidFrame.width)
            assertTrue(vidFrame.isKeyFrame)
            wsClient.stop()
        } finally {
            server.shutdown()
        }
    }

    @Test
    fun clockSkewAutoSyncsAndLegacyPcDoesNotFalseTriggerUnauthorized() = runBlocking {
        val devKp = Ed25519Crypto.generateKeyPair()
        val fakeServerTime = 1_900_000_000L // Far future server clock (> 1 year skew)
        val server = MockWebServer()
        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                if (request.path == "/api/routes") {
                    val ts = request.getHeader("X-FTC-Timestamp")?.toLongOrNull() ?: 0L
                    if (kotlin.math.abs(ts - fakeServerTime) > 120L) {
                        return MockResponse()
                            .setResponseCode(401)
                            .addHeader("X-FTC-Server-Time", fakeServerTime.toString())
                            .setBody("""{"error":"clock_skew"}""")
                    }
                    val devId = request.getHeader("X-FTC-DeviceId") ?: ""
                    val nonce = request.getHeader("X-FTC-Nonce") ?: ""
                    val sig = request.getHeader("X-FTC-Signature") ?: ""
                    val payload = Ed25519Crypto.buildHttpAuthPayload("GET", "/api/routes", devId, nonce, ts)
                    val sigBytes = Ed25519Crypto.decodeBase64Key(sig, 64)
                    val ok = sigBytes != null && Ed25519Crypto.verify(devKp.publicKey, payload.toByteArray(Charsets.UTF_8), sigBytes)
                    return if (ok) {
                        MockResponse()
                            .setResponseCode(200)
                            .addHeader("X-FTC-Server-Time", fakeServerTime.toString())
                            .setBody("""{"hostId":"pc-skew","hostName":"SkewPC"}""")
                    } else {
                        MockResponse().setResponseCode(401)
                    }
                }
                if (request.path == "/api/health") {
                    return MockResponse().setResponseCode(200).setBody("""{"ok":true}""")
                }
                // Simulate pre-v3.4 PC rejecting /ws with 401
                return MockResponse().setResponseCode(401).setBody("""{"error":"unauthorized"}""")
            }
        }
        server.start()
        try {
            val baseUrl = server.url("").toString().trimEnd('/')
            val api = FtcApiClient(enableUdpDiscovery = false)
            val cfgSkew = SavedConnectionConfig(
                deviceId = "dev-skew",
                devicePrivateSeedB64 = devKp.privateSeedB64,
                devicePublicKeyB64 = devKp.publicKeyB64,
                hostPublicKeyB64 = devKp.publicKeyB64,
                lanUrl = baseUrl,
                routeMode = RouteMode.LAN_ONLY
            )
            // First request hits 401 with X-FTC-Server-Time -> auto-syncs offset and retries -> 200 OK!
            val topo = api.getRoutes(cfgSkew)
            assertEquals("pc-skew", topo.hostId)

            // Legacy PC (empty hostPublicKeyB64) returning 401 on /ws must NOT emit WsEvent.Unauthorized!
            val cfgLegacy = SavedConnectionConfig(
                token = "legacy-tok",
                deviceId = "dev-old",
                devicePrivateSeedB64 = devKp.privateSeedB64,
                devicePublicKeyB64 = devKp.publicKeyB64,
                hostPublicKeyB64 = "",
                lanUrl = baseUrl,
                routeMode = RouteMode.LAN_ONLY
            )
            val wsLegacy = FtcWebSocketClient(api, { cfgLegacy })
            val evDef = async { withTimeout(4000) { wsLegacy.events.first { it is WsEvent.Disconnected || it is WsEvent.Unauthorized } } }
            wsLegacy.start()
            val ev = evDef.await()
            assertTrue("Legacy PC 401 on /ws must emit Disconnected, not Unauthorized", ev is WsEvent.Disconnected)
            wsLegacy.stop()
        } finally {
            server.shutdown()
        }
    }
}
