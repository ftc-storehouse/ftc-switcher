package com.ftcswitcher.remote

import com.ftcswitcher.remote.crypto.Ed25519Crypto
import com.ftcswitcher.remote.data.*
import com.ftcswitcher.remote.terminal.AnsiSpan
import com.ftcswitcher.remote.terminal.AnsiTerminalBuffer
import com.ftcswitcher.remote.terminal.LocalEchoPredictor
import com.ftcswitcher.remote.terminal.PredictionStatus
import com.ftcswitcher.remote.transport.FtcWebSocketClient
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
import org.junit.Assert.*
import org.junit.Test
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.CopyOnWriteArrayList

class Sr2Sr3ProtocolTest {

    private fun buildFtv1Packet(
        codec: Int,
        flags: Int,
        payload: ByteArray,
        fps: Int = 60,
        width: Int = 1920,
        height: Int = 1080,
        seq: Int = 1,
        timestampUs: Long = 123456L
    ): ByteArray {
        val pkt = ByteArray(VideoFrameParser.HEADER_SIZE + payload.size)
        pkt[0] = 'F'.code.toByte()
        pkt[1] = 'T'.code.toByte()
        pkt[2] = 'V'.code.toByte()
        pkt[3] = '1'.code.toByte()
        pkt[4] = flags.toByte()
        pkt[5] = codec.toByte()
        ByteBuffer.wrap(pkt, 6, 18).order(ByteOrder.LITTLE_ENDIAN)
            .putShort(fps.toShort())
            .putShort(width.toShort())
            .putShort(height.toShort())
            .putInt(seq)
            .putLong(timestampUs)
        System.arraycopy(payload, 0, pkt, VideoFrameParser.HEADER_SIZE, payload.size)
        return pkt
    }

    @Test
    fun ftv1ParsesH264JpegHevcAv1AndMapsMimeAndKeyFrameHeaders() {
        assertEquals("H.264", VideoFrameParser.codecDisplayName(VideoFrameParser.CODEC_H264))
        assertEquals("JPEG", VideoFrameParser.codecDisplayName(VideoFrameParser.CODEC_JPEG))
        assertEquals("HEVC", VideoFrameParser.codecDisplayName(VideoFrameParser.CODEC_HEVC))
        assertEquals("AV1", VideoFrameParser.codecDisplayName(VideoFrameParser.CODEC_AV1))

        assertEquals("video/avc", VideoFrameParser.codecMimeType(VideoFrameParser.CODEC_H264))
        assertNull(VideoFrameParser.codecMimeType(VideoFrameParser.CODEC_JPEG))
        assertEquals("video/hevc", VideoFrameParser.codecMimeType(VideoFrameParser.CODEC_HEVC))
        assertEquals("video/av01", VideoFrameParser.codecMimeType(VideoFrameParser.CODEC_AV1))

        // H.264 SPS (NAL type 7) vs non-IDR slice (NAL type 1)
        val h264Sps = byteArrayOf(0, 0, 0, 1, 0x67, 0x42, 0x00, 0x1E)
        val h264Delta = byteArrayOf(0, 0, 0, 1, 0x41, 0x9A.toByte(), 0x01, 0x02)
        val parsedH264 = VideoFrameParser.parse(buildFtv1Packet(VideoFrameParser.CODEC_H264, 0x00, h264Sps))!!
        assertEquals("H.264", parsedH264.codecName)
        assertEquals("video/avc", parsedH264.mimeType)
        assertTrue(parsedH264.isHardwareVideoCodec)
        assertTrue(parsedH264.hasKeyFrameHeader)
        assertFalse(VideoFrameParser.containsKeyFrameHeader(VideoFrameParser.CODEC_H264, h264Delta))

        // JPEG fallback
        val jpegPayload = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xD9.toByte())
        val parsedJpeg = VideoFrameParser.parse(buildFtv1Packet(VideoFrameParser.CODEC_JPEG, 0x01, jpegPayload))!!
        assertEquals("JPEG", parsedJpeg.codecName)
        assertNull(parsedJpeg.mimeType)
        assertFalse(parsedJpeg.isHardwareVideoCodec)
        assertTrue(parsedJpeg.hasKeyFrameHeader)

        // HEVC VPS (nalType=32 -> 0x40), IDR_W_RADL (nalType=19 -> 0x26), TRAIL_R (nalType=1 -> 0x02)
        val hevcVps = byteArrayOf(0, 0, 0, 1, 0x40, 0x01, 0x0C, 0x01)
        val hevcIdr = byteArrayOf(0, 0, 1, 0x26, 0x01, 0xAF.toByte())
        val hevcTrail = byteArrayOf(0, 0, 0, 1, 0x02, 0x01, 0x55, 0x66)
        val parsedHevc = VideoFrameParser.parse(buildFtv1Packet(VideoFrameParser.CODEC_HEVC, 0x00, hevcVps, seq = 7))!!
        assertEquals(VideoFrameParser.CODEC_HEVC, parsedHevc.codec)
        assertEquals("HEVC", parsedHevc.codecName)
        assertEquals("video/hevc", parsedHevc.mimeType)
        assertTrue(parsedHevc.hasKeyFrameHeader)
        assertTrue(VideoFrameParser.containsKeyFrameHeader(VideoFrameParser.CODEC_HEVC, hevcIdr))
        assertFalse(VideoFrameParser.containsKeyFrameHeader(VideoFrameParser.CODEC_HEVC, hevcTrail))

        // AV1 Temporal Delimiter (0x12, size=0x00) + OBU_SEQUENCE_HEADER (0x0A, size=0x04, ...)
        val av1Key = byteArrayOf(0x12, 0x00, 0x0A, 0x04, 0x00, 0x00, 0x00, 0x00)
        // AV1 OBU_FRAME (type=6 -> 0x32, size=0x02, payload) without sequence header
        val av1Delta = byteArrayOf(0x32, 0x02, 0x20, 0x00)
        val parsedAv1 = VideoFrameParser.parse(buildFtv1Packet(VideoFrameParser.CODEC_AV1, 0x00, av1Key, seq = 9))!!
        assertEquals(VideoFrameParser.CODEC_AV1, parsedAv1.codec)
        assertEquals("AV1", parsedAv1.codecName)
        assertEquals("video/av01", parsedAv1.mimeType)
        assertTrue(parsedAv1.hasKeyFrameHeader)
        assertFalse(VideoFrameParser.containsKeyFrameHeader(VideoFrameParser.CODEC_AV1, av1Delta))
    }

    @Test
    fun ansiTerminalBufferSupports256ColorTrueColorInverseAndMonotonicEpochSnapshot() {
        val buf = AnsiTerminalBuffer()
        // 256-color fg=196 (red 0xFFFF0000), bg=21 (blue 0xFF0000FF)
        buf.append("\u001B[38;5;196;48;5;21mCUBE\u001B[0m ")
        // TrueColor 24-bit fg=(12,34,56), bg=(100,150,200)
        buf.append("\u001B[38;2;12;34;56;48;2;100;150;200mRGB\u001B[0m ")
        // ISO colon TrueColor + inverse video + reset
        buf.append("\u001B[38:2:0:17:34:51;7mINV\u001B[27mNORM\u001B[0m")

        val line0 = buf.snapshot().first()
        assertEquals("CUBE RGB INVNORM", line0.plainText)
        assertEquals(0xFFFF0000L, line0.spans[0].fgColorArgb)
        assertEquals(0xFF0000FFL, line0.spans[0].bgColorArgb)

        val rgbSpan = line0.spans.first { it.text == "RGB" }
        assertEquals(0xFF0C2238L, rgbSpan.fgColorArgb)
        assertEquals(0xFF6496C8L, rgbSpan.bgColorArgb)

        val invSpan = line0.spans.first { it.text == "INV" }
        assertTrue(invSpan.inverse)
        assertEquals(0xFF112233L, invSpan.fgColorArgb)
        assertEquals(AnsiSpan.DEFAULT_BG_ARGB, invSpan.effectiveFgColorArgb())
        assertEquals(0xFF112233L, invSpan.effectiveBgColorArgb())

        val normSpan = line0.spans.first { it.text == "NORM" }
        assertFalse(normSpan.inverse)
        assertEquals(0xFF112233L, normSpan.effectiveFgColorArgb())

        // 256-color grayscale index 232 -> (8,8,8)
        assertEquals(0xFF080808L, AnsiTerminalBuffer.xterm256ToArgb(232))

        // Atomic monotonic epoch snapshot replacement
        val frameEpoch10 = "\u001B[0m\u001B[3J\u001B[2J\u001B[H\u001B[38;2;255;128;0mEpoch10\u001B[0m\r\nPS C:\\repo> \u001B[2;13H\u001B[?25h"
        assertTrue(buf.applySnapshot(frameEpoch10, 10L))
        assertEquals(10L, buf.currentStateEpoch)
        val snap10 = buf.snapshot()
        assertEquals(2, snap10.size)
        assertEquals("Epoch10", snap10[0].plainText)
        assertEquals(0xFFFF8000L, snap10[0].spans[0].fgColorArgb)
        assertEquals("PS C:\\repo> ", snap10[1].plainText)

        // Out-of-order stale snapshot (epoch 8) and duplicate (epoch 10) must be rejected without mutating buffer
        assertFalse(buf.applySnapshot("STALE-8", 8L))
        assertFalse(buf.applySnapshot("DUP-10", 10L))
        assertFalse(buf.applySnapshot("NEG", -1L))
        assertEquals(10L, buf.currentStateEpoch)
        assertEquals("Epoch10", buf.snapshot()[0].plainText)

        // Advancing epoch (epoch 15) atomically replaces buffer
        assertTrue(buf.applySnapshot("\u001B[0m\u001B[2J\u001B[HFresh15", 15L))
        assertEquals(15L, buf.currentStateEpoch)
        assertEquals(1, buf.snapshot().size)
        assertEquals("Fresh15", buf.snapshot()[0].plainText)
    }

    @Test
    fun localEchoPredictorPredictsEliminatesRollsBackAndDisablesOnPasswordPrompts() {
        var nowMs = 1_000L
        val predictor = LocalEchoPredictor(timeoutMs = 2_500L, clockMs = { nowMs })
        val normalPrompt = "PS C:\\Users\\dev> "

        // 1. Predict local typing and eliminate incrementally on matching server echo
        assertTrue(predictor.onLocalInput("g", normalPrompt))
        assertTrue(predictor.onLocalInput("i", normalPrompt))
        assertTrue(predictor.onLocalInput("t", normalPrompt))
        assertEquals("git", predictor.pendingText())

        val partial = predictor.onServerOutput("gi", normalPrompt + "gi")
        assertEquals("t", partial.pendingText)
        assertEquals(2L, partial.confirmedCount)
        assertEquals(0L, partial.rollbackCount)

        val done = predictor.onServerOutput("t", normalPrompt + "git")
        assertEquals("", done.pendingText)
        assertEquals(3L, done.confirmedCount)
        assertEquals(0L, done.rollbackCount)

        // 2. Command line submission predicts printable prefix and confirms cleanly
        assertTrue(predictor.onLocalInput("ls\r", normalPrompt))
        assertEquals("ls", predictor.pendingText())
        val afterCmd = predictor.onServerOutput("ls\r\nREADME.md\r\n", normalPrompt)
        assertEquals("", afterCmd.pendingText)
        assertEquals(5L, afterCmd.confirmedCount)
        assertEquals(0L, afterCmd.rollbackCount)

        // 3. Mismatch triggers immediate rollback
        assertTrue(predictor.onLocalInput("abc", normalPrompt))
        assertEquals("abc", predictor.pendingText())
        val mismatch = predictor.onServerOutput("xyz", normalPrompt + "xyz")
        assertEquals("", mismatch.pendingText)
        assertEquals(1L, mismatch.rollbackCount)
        assertEquals("mismatch", mismatch.lastRollbackReason)

        // 4. Timeout triggers automatic rollback
        assertTrue(predictor.onLocalInput("dir", normalPrompt))
        assertEquals("dir", predictor.pendingText())
        nowMs += 3_000L
        val timedOut = predictor.snapshot()
        assertEquals("", timedOut.pendingText)
        assertEquals(2L, timedOut.rollbackCount)
        assertEquals("timeout", timedOut.lastRollbackReason)

        // 5. Password / secret prompts strictly disable prediction
        val passwordPrompts = listOf(
            "Password: ",
            "[sudo] password for alice: ",
            "请输入密码：",
            "\u001B[33mEnter passphrase:\u001B[0m "
        )
        for (prompt in passwordPrompts) {
            assertTrue("Expected password prompt detection for: $prompt", LocalEchoPredictor.isPasswordPromptLine(prompt))
            assertFalse(predictor.onLocalInput("SuperSecret123", prompt))
            assertEquals("", predictor.pendingText())
            assertEquals(PredictionStatus.PASSWORD_SUPPRESSED, predictor.snapshot().status)
        }

        // 6. Control sequences are never predicted
        predictor.onAuthoritativeSnapshot(normalPrompt)
        assertEquals(PredictionStatus.ACTIVE, predictor.snapshot().status)
        assertFalse(predictor.onLocalInput("\u0003", normalPrompt))
        assertFalse(predictor.onLocalInput("\u001B[A", normalPrompt))
        assertEquals("", predictor.pendingText())
    }

    @Test
    fun sr2Sr3WsDtoDecodingMatchesDesktopServerSchema() {
        val ptySnap = FtcJson.decodeFromString<PtySnapshotPayload>(
            """{"success":true,"ptyId":"pty-99","ansiFrame":"\u001b[0mhello","stateEpoch":42,"cols":100,"rows":30}"""
        )
        assertTrue(ptySnap.success)
        assertEquals("pty-99", ptySnap.ptyId)
        assertEquals(42L, ptySnap.stateEpoch)
        assertEquals(100, ptySnap.cols)

        val scopes = FtcJson.decodeFromString<AuthScopesListPayload>(
            """{
              "success": true,
              "revocationEpoch": 5,
              "rollbackDetectedOnLoad": false,
              "scopes": [
                {"scope":"remote_control","issuerKeyId":"kid-rc","publicKeyBase64":"AAAA","allowedCapabilities":31,"allowedCapabilitiesText":"RemoteControlAll","minValidRevocationEpoch":2,"revokedTokenCount":1},
                {"scope":"p2p_sync","issuerKeyId":"kid-sync","publicKeyBase64":"BBBB","allowedCapabilities":3840,"allowedCapabilitiesText":"P2pSyncAll","minValidRevocationEpoch":1,"revokedTokenCount":0},
                {"scope":"pet_visitor","issuerKeyId":"kid-pet","publicKeyBase64":"CCCC","allowedCapabilities":458752,"allowedCapabilitiesText":"PetVisitorAll","minValidRevocationEpoch":1,"revokedTokenCount":0}
              ],
              "revokedTokens": [{"tokenId":"tok-old","scope":"remote_control","revokedAtEpoch":4,"revokedAtUnixSec":1766000000,"reason":"rotated"}]
            }"""
        )
        assertTrue(scopes.success)
        assertEquals(5L, scopes.revocationEpoch)
        assertEquals(3, scopes.scopes.size)
        assertEquals("kid-rc", scopes.scopes[0].issuerKeyId)
        assertEquals("tok-old", scopes.revokedTokens[0].tokenId)

        val issued = FtcJson.decodeFromString<AuthScopeIssuedPayload>(
            """{
              "success": true,
              "scope": "p2p_sync",
              "revocationEpoch": 5,
              "token": {
                "version": 1,
                "tokenId": "tok-sync-1",
                "scope": "p2p_sync",
                "issuerKeyId": "kid-sync",
                "subjectPublicKeyBase64": "SUBJ",
                "subjectLabel": "Pixel 9",
                "capabilities": 3840,
                "issuedAtUnixSec": 1766000000,
                "expiresAtUnixSec": 1766003600,
                "issuedRevocationEpoch": 5,
                "signatureBase64": "SIG"
              },
              "message": "ok"
            }"""
        )
        assertTrue(issued.success)
        assertEquals("tok-sync-1", issued.token?.tokenId)
        assertEquals(3840L, issued.token?.capabilities)

        val revoked = FtcJson.decodeFromString<AuthScopeRevokedPayload>(
            """{"success":true,"scope":"p2p_sync","tokenId":"tok-sync-1","revokeAll":false,"revocationEpoch":6,"minValidRevocationEpoch":1,"message":"revoked"}"""
        )
        assertTrue(revoked.success)
        assertEquals(6L, revoked.revocationEpoch)
        assertEquals("tok-sync-1", revoked.tokenId)

        val vdStatus = FtcJson.decodeFromString<VirtualDisplayStatusPayload>(
            """{
              "success": true,
              "driver": {"status":"Available","kind":"SudoVDA","driverName":"SudoVDA","detectedCount":1,"requiresManualInstall":false,"message":"ready"},
              "session": {"state":"Active","isActive":true,"sessionId":"vd-1","virtualDisplayId":"DISPLAY2","physicalDisplaysBlanked":true,"migratedWindowCount":3},
              "banner": {"isVisible":true,"canDismiss":false,"systemNoticeRequired":true,"sessionId":"vd-1","physicalDisplaysBlanked":true,"migratedWindowCount":3,"driverName":"SudoVDA","emergencyRestoreHotkeyHint":"Ctrl+Alt+Shift+R","statusMessage":"隐私虚拟屏激活"}
            }"""
        )
        assertTrue(vdStatus.success)
        assertTrue(vdStatus.isPrivacyActive)
        assertFalse(vdStatus.banner.canDismiss)
        assertEquals(3, vdStatus.session.migratedWindowCount)

        val vdRestore = FtcJson.decodeFromString<VirtualDisplayEmergencyRestorePayload>(
            """{
              "success": true,
              "reason": "EmergencyRestoreHotkey",
              "sessionId": "vd-1",
              "physicalDisplaysWereBlanked": true,
              "physicalDisplaysRestored": true,
              "totalWindowsInLedger": 3,
              "restoredWindowCount": 3,
              "failedWindowCount": 0,
              "virtualDisplayDestroyed": true,
              "isFullyClean": true,
              "errors": [],
              "message": "已恢复实体屏",
              "banner": {"isVisible":false,"canDismiss":false,"physicalDisplaysBlanked":false}
            }"""
        )
        assertTrue(vdRestore.isFullyClean)
        assertTrue(vdRestore.physicalDisplaysRestored)
        assertEquals(3, vdRestore.restoredWindowCount)

        val quic = FtcJson.decodeFromString<StreamTransportStatusPayload>(
            """{"success":true,"nodeId":"aabb","shortNodeId":"aabb","transportMode":"IrohQuicDirect","sidecarState":"Running","isWebSocketFallback":false,"sidecarDeployed":true}"""
        )
        val derp = FtcJson.decodeFromString<StreamTransportStatusPayload>(
            """{"success":true,"transportMode":"IrohDerpRelay","sidecarState":"Running","isWebSocketFallback":false}"""
        )
        val wsFallback = FtcJson.decodeFromString<StreamTransportStatusPayload>(
            """{"success":true,"transportMode":"WebSocketFallback","sidecarState":"FallbackWebSocket","isWebSocketFallback":true}"""
        )
        assertEquals("Iroh QUIC", quic.transportDisplayLabel)
        assertEquals("Iroh DERP", derp.transportDisplayLabel)
        assertEquals("WS 兜底", wsFallback.transportDisplayLabel)
    }

    @Test
    fun webSocketClientRoundTripsSr2Sr3CommandsAndEvents() = runBlocking {
        val devKp = Ed25519Crypto.generateKeyPair()
        val hostKp = Ed25519Crypto.generateKeyPair()
        val receivedTypes = CopyOnWriteArrayList<String>()
        val server = MockWebServer()

        server.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                if (request.path == "/api/health") return MockResponse().setResponseCode(200).setBody("""{"ok":true}""")
                if (request.path == "/ws") {
                    return MockResponse().withWebSocketUpgrade(object : WebSocketListener() {
                        override fun onOpen(webSocket: WebSocket, response: Response) {
                            webSocket.send("""{"type":"auth_challenge","data":{"hostId":"pc-sr3","hostName":"SR3","hostPubKey":"${hostKp.publicKeyB64}","nonce":"nonce-sr3","ts":1766000000}}""")
                        }

                        override fun onMessage(webSocket: WebSocket, text: String) {
                            when {
                                text.contains("\"auth_response\"") -> {
                                    webSocket.send("""{"type":"auth_ok","data":{"version":"3.5.0","deviceId":"dev-sr3","hostId":"pc-sr3","hostPubKey":"${hostKp.publicKeyB64}"}}""")
                                }
                                text.contains("\"pty_snapshot\"") -> {
                                    receivedTypes.add("pty_snapshot")
                                    webSocket.send("""{"type":"pty_snapshot","data":{"success":true,"ptyId":"pty-1","ansiFrame":"\u001b[38;5;196mOK\u001b[0m","stateEpoch":7,"cols":92,"rows":28}}""")
                                }
                                text.contains("\"stream_transport_status\"") -> {
                                    receivedTypes.add("stream_transport_status")
                                    webSocket.send("""{"type":"stream_transport_status","data":{"success":true,"nodeId":"0123456789abcdef","shortNodeId":"0123456789ab","transportMode":"IrohQuicDirect","sidecarState":"Running","isWebSocketFallback":false,"sidecarDeployed":true}}""")
                                }
                                text.contains("\"vdisplay_status\"") -> {
                                    receivedTypes.add("vdisplay_status")
                                    webSocket.send("""{"type":"vdisplay_status","data":{"success":true,"driver":{"status":"Available","kind":"SudoVDA","driverName":"SudoVDA"},"session":{"state":"Active","isActive":true,"physicalDisplaysBlanked":true,"migratedWindowCount":1},"banner":{"isVisible":true,"canDismiss":false,"physicalDisplaysBlanked":true}}}""")
                                }
                                text.contains("\"vdisplay_emergency_restore\"") -> {
                                    receivedTypes.add("vdisplay_emergency_restore")
                                    webSocket.send("""{"type":"vdisplay_emergency_restore","data":{"success":true,"physicalDisplaysRestored":true,"isFullyClean":true,"message":"restored"}}""")
                                }
                                text.contains("\"auth_scopes_list\"") -> {
                                    receivedTypes.add("auth_scopes_list")
                                    webSocket.send("""{"type":"auth_scopes_list","data":{"success":true,"revocationEpoch":3,"scopes":[{"scope":"remote_control","issuerKeyId":"kid-1","minValidRevocationEpoch":1,"revokedTokenCount":0}]}}""")
                                }
                                text.contains("\"auth_scope_issue\"") -> {
                                    receivedTypes.add("auth_scope_issue")
                                    webSocket.send("""{"type":"auth_scope_issued","data":{"success":true,"scope":"pet_visitor","revocationEpoch":3,"token":{"tokenId":"tok-pet-1","scope":"pet_visitor","issuerKeyId":"kid-pet","capabilities":458752},"message":"issued"}}""")
                                }
                                text.contains("\"auth_scope_revoke\"") -> {
                                    receivedTypes.add("auth_scope_revoke")
                                    webSocket.send("""{"type":"auth_scope_revoked","data":{"success":true,"scope":"pet_visitor","tokenId":"tok-pet-1","revocationEpoch":4,"minValidRevocationEpoch":1,"message":"revoked"}}""")
                                }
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
                deviceId = "dev-sr3",
                devicePrivateSeedB64 = devKp.privateSeedB64,
                devicePublicKeyB64 = devKp.publicKeyB64,
                hostId = "pc-sr3",
                hostPublicKeyB64 = hostKp.publicKeyB64,
                lanUrl = baseUrl,
                routeMode = RouteMode.LAN_ONLY
            )
            val api = FtcApiClient(enableUdpDiscovery = false)
            val wsClient = FtcWebSocketClient(api, { cfg })

            val connectedDef = async { withTimeout(5000) { wsClient.events.first { it is WsEvent.Connected } } }
            wsClient.start()
            connectedDef.await()

            val snapDef = async { withTimeout(5000) { wsClient.events.first { it is WsEvent.PtySnapshot } as WsEvent.PtySnapshot } }
            val transportDef = async { withTimeout(5000) { wsClient.events.first { it is WsEvent.StreamTransportStatus } as WsEvent.StreamTransportStatus } }
            val vdDef = async { withTimeout(5000) { wsClient.events.first { it is WsEvent.VirtualDisplayStatus } as WsEvent.VirtualDisplayStatus } }
            val restoreDef = async { withTimeout(5000) { wsClient.events.first { it is WsEvent.VirtualDisplayEmergencyRestore } as WsEvent.VirtualDisplayEmergencyRestore } }
            val scopesDef = async { withTimeout(5000) { wsClient.events.first { it is WsEvent.AuthScopesList } as WsEvent.AuthScopesList } }
            val issuedDef = async { withTimeout(5000) { wsClient.events.first { it is WsEvent.AuthScopeIssued } as WsEvent.AuthScopeIssued } }
            val revokedDef = async { withTimeout(5000) { wsClient.events.first { it is WsEvent.AuthScopeRevoked } as WsEvent.AuthScopeRevoked } }

            assertTrue(wsClient.sendPtySnapshot("pty-1"))
            assertTrue(wsClient.requestStreamTransportStatus())
            assertTrue(wsClient.requestVirtualDisplayStatus())
            assertTrue(wsClient.triggerVirtualDisplayEmergencyRestore())
            assertTrue(wsClient.requestAuthScopesList())
            assertTrue(wsClient.issueAuthScopeToken("pet_visitor", ttlSeconds = 1800))
            assertTrue(wsClient.revokeAuthScope("pet_visitor", tokenId = "tok-pet-1", reason = "test"))

            assertEquals(7L, snapDef.await().payload.stateEpoch)
            assertEquals("Iroh QUIC", transportDef.await().payload.transportDisplayLabel)
            assertTrue(vdDef.await().payload.isPrivacyActive)
            assertTrue(restoreDef.await().payload.isFullyClean)
            assertEquals(3L, scopesDef.await().payload.revocationEpoch)
            assertEquals("tok-pet-1", issuedDef.await().payload.token?.tokenId)
            assertEquals(4L, revokedDef.await().payload.revocationEpoch)

            wsClient.stop()
        } finally {
            server.shutdown()
        }
    }

    @Test
    fun crdtMemorySyncStoreMergesOfflineEditsDeterministicallyAndEnforcesIrreversibleTombstones() {
        val phone = CrdtMemorySyncStore(deviceId = "android-phone-b", docId = "mem-doc-1")
        val desktop = CrdtMemorySyncStore(deviceId = "desktop-pc-a", docId = "mem-doc-1")

        // 1. Disjoint offline edits + same-timestamp tie-break (lexicographic deviceId: "desktop-pc-a" > "android-phone-b")
        assertTrue(phone.put("pref.theme", "dark-amoled", title = "Theme", timestampMs = 1000L).success)
        assertTrue(desktop.put("pref.editor", "neovim", title = "Editor", timestampMs = 1000L).success)

        // Same key edited offline at identical physical timestamp -> deterministic deviceId tie-breaker
        assertTrue(phone.put("pref.language", "zh-CN (phone)", timestampMs = 2000L).success)
        assertTrue(desktop.put("pref.language", "zh-CN (desktop)", timestampMs = 2000L).success)

        // Key to be revoked on phone while edited with a NEWER timestamp on desktop
        assertTrue(phone.put("note.obsolete", "old value", timestampMs = 1500L).success)
        phone.delete("note.obsolete", reason = "user-revoked", timestampMs = 2500L)
        assertTrue(desktop.put("note.obsolete", "newer offline edit", timestampMs = 9999L).success)

        // Merge in both directions -> verify commutativity & identical canonical stateHash
        val resPhone = phone.merge(desktop)
        val resDesktop = desktop.merge(phone)

        assertEquals(phone.computeStateHash(), desktop.computeStateHash())
        assertEquals("desktop-pc-a", phone.get("pref.language")?.timestamp?.deviceId)
        assertEquals("zh-CN (desktop)", phone.get("pref.language")?.content)
        assertEquals("zh-CN (desktop)", desktop.get("pref.language")?.content)
        assertEquals("dark-amoled", desktop.get("pref.theme")?.content)
        assertEquals("neovim", phone.get("pref.editor")?.content)

        // Irreversible tombstone wins even against newer timestamp (9999L > 2500L)
        assertTrue(resPhone.suppressedResurrectionKeys.contains("note.obsolete"))
        assertTrue(resDesktop.appliedTombstoneKeys.contains("note.obsolete"))
        assertNull(phone.get("note.obsolete"))
        assertNull(desktop.get("note.obsolete"))
        assertTrue(phone.isRevoked("note.obsolete"))
        assertTrue(desktop.isRevoked("note.obsolete"))

        // Local resurrection attempt after tombstone must be strictly blocked
        val resurrectAttempt = phone.put("note.obsolete", "try-resurrect", timestampMs = 20_000L)
        assertFalse(resurrectAttempt.success)
        assertTrue(resurrectAttempt.blockedByTombstone)

        // Idempotent re-merge produces changed == false
        val idempotent = phone.merge(desktop)
        assertFalse(idempotent.changed)

        // 2. JSON snapshot serialization round-trip & integrity check
        val json = phone.toJson()
        val restored = CrdtMemorySyncStore.fromJson(json, localDeviceId = "tablet-c")
        assertEquals(phone.computeStateHash(), restored.computeStateHash())
        assertEquals("zh-CN (desktop)", restored.get("pref.language")?.content)
        assertTrue(restored.isRevoked("note.obsolete"))

        // Tampered JSON fails stateHash verification
        val tamperedJson = json.replace("dark-amoled", "tampered-value")
        var integrityFailed = false
        try {
            CrdtMemorySyncStore.fromJson(tamperedJson)
        } catch (_: IllegalArgumentException) {
            integrityFailed = true
        }
        assertTrue("Tampered CRDT snapshot JSON must be rejected", integrityFailed)

        // 3. Forbidden calibration / credential / device-local keys strictly blocked
        val forbiddenKeys = listOf(
            "local.calibration.dpi",
            "stage-calibration.json",
            "auth.refresh_token",
            "openai_api_key",
            "user_password",
            "device_private_key",
            "adapter_luid",
            "machine_guid",
            ".env"
        )
        for (badKey in forbiddenKeys) {
            val wr = phone.put(badKey, "should-not-store")
            assertFalse("Forbidden key must be blocked: $badKey", wr.success)
            assertTrue("Expected blockedByKeyPolicy for: $badKey", wr.blockedByKeyPolicy)
        }
        // SessionEphemeral tier blocked
        val ephRes = phone.put("note.temp", "ephemeral", tier = "SessionEphemeral")
        assertFalse(ephRes.success)
        assertTrue(ephRes.blockedByKeyPolicy)

        // Legitimate personal memory keys remain allowed
        assertTrue(phone.put("pref.python_env", "uv + ruff").success)
        assertTrue(phone.put("note.author", "concise chinese style").success)
    }
}
