package com.ftcswitcher.remote

import com.ftcswitcher.remote.data.ActiveRouteKind
import com.ftcswitcher.remote.data.FtcApiClient
import com.ftcswitcher.remote.data.FtcSseClient
import com.ftcswitcher.remote.data.QrPayloadParser
import com.ftcswitcher.remote.data.RouteMode
import com.ftcswitcher.remote.data.SavedConnectionConfig
import com.ftcswitcher.remote.data.SseEvent
import com.ftcswitcher.remote.data.UnauthorizedException
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test

class PairingAndProtocolTest {

    @Test
    fun qrParserHandlesTunnelLanAndDeepLink() {
        val p1 = QrPayloadParser.parse("https://fast-demo.trycloudflare.com/?pair=abcdef123456&session=s1")
        assertNotNull(p1)
        assertEquals("https://fast-demo.trycloudflare.com", p1!!.baseUrl)
        assertEquals("abcdef123456", p1.pairCode)
        assertEquals("s1", p1.sessionId)
        assertFalse(QrPayloadParser.isLanUrl(p1.baseUrl))

        val p2 = QrPayloadParser.parse("http://192.168.1.42:8790/?pair=835923")
        assertNotNull(p2)
        assertEquals("http://192.168.1.42:8790", p2!!.baseUrl)
        assertEquals("835923", p2.pairCode)
        assertTrue(QrPayloadParser.isLanUrl(p2.baseUrl))

        val p3 = QrPayloadParser.parse("ftcremote://pair?url=https%3A%2F%2Fmy.domain.com&pair=999111")
        assertNotNull(p3)
        assertEquals("https://my.domain.com", p3!!.baseUrl)
        assertEquals("999111", p3.pairCode)

        assertEquals("http://192.168.1.5:8790", QrPayloadParser.normalizeBaseUrl("192.168.1.5:8790/"))
        assertEquals("https://demo.trycloudflare.com", QrPayloadParser.normalizeBaseUrl("demo.trycloudflare.com/"))
    }

    @Test
    fun apiClientPairsDecodesStateAndFailsOverFromDeadLanToTunnel() = runBlocking {
        val server = MockWebServer()
        server.start()
        try {
            val baseUrl = server.url("").toString().trimEnd('/')

            // 1. Pair response
            server.enqueue(
                MockResponse()
                    .setResponseCode(200)
                    .setBody("""{"success":true,"token":"tok_abc123","deviceId":"dev01","label":"Test Phone"}""")
            )
            // 2. State response
            server.enqueue(
                MockResponse()
                    .setResponseCode(200)
                    .setBody(
                        """
                        {
                          "timestampUtc": "2026-12-16T06:00:00Z",
                          "remoteInfo": {"version":"2.2.0","port":8790,"publicUrl":"$baseUrl","lanUrl":"http://127.0.0.1:1","pairedDeviceCount":1,"notifyConfigured":true,"notifyChannel":"飞书机器人卡片"},
                          "antigravity": {"isDesktopRunning":true,"isHealthy":true,"activeAccount":{"accountKey":"a1","email":"u@example.com","tier":"PRO"},"activeQuota":{"fiveHourRemainingPercent":82.5,"weeklyRemainingPercent":90.0,"isExhausted":false},"savedAccounts":[]},
                          "codex": {"activeMode":"gateway","activeProviderId":"company-gw","activeModel":"sensitive-domestic","isDesktopRunning":false,"isHealthy":true,"account":{"isLoggedIn":false},"savedAccounts":[],"gateways":[{"providerId":"company-gw","displayName":"Company GW","baseUrl":"http://192.168.1.4:4000/v1","statusText":"OK"}]},
                          "tokenUsage": {"antigravity":{"totalFormatted":"1.2M","turns":42,"cacheHitRatePercent":65.0},"codex":{"totalFormatted":"320K","turns":12}},
                          "multiInstances": [],
                          "agentClis": [{"id":"fast","label":"⚡ 极速直连","shortLabel":"极速直连","installed":true,"accentColor":"#06b6d4"}],
                          "agentSessions": [{"sessionId":"sess01","title":"⚡ 极速直连 · repo","provider":"fast","providerLabel":"⚡ 极速直连","workspacePath":"C:\\repo","effectiveWorkingDir":"C:\\repo","isWorktree":false,"turboMode":true,"status":"completed","turnCount":2,"lastSummary":"完成","lastDurationMs":1300,"lastFirstTokenMs":950,"logCount":4}],
                          "antigravityDesktopSessions": [],
                          "recentWorkspaces": ["C:\\repo"]
                        }
                        """.trimIndent()
                    )
            )
            // 3. 401 unauthorized test
            server.enqueue(MockResponse().setResponseCode(401).setBody("""{"success":false,"message":"unauthorized"}"""))

            val api = FtcApiClient()
            val pairResp = api.pair(baseUrl, "123456", "Pixel 9")
            assertTrue(pairResp.success)
            assertEquals("tok_abc123", pairResp.token)

            // Configure dead LAN URL + working Tunnel URL -> verify automatic failover!
            val cfg = SavedConnectionConfig(
                token = pairResp.token,
                deviceId = pairResp.deviceId,
                deviceLabel = pairResp.label,
                lanUrl = "http://127.0.0.1:1",
                publicUrl = baseUrl,
                routeMode = RouteMode.AUTO_LAN_FIRST
            )

            val st = api.getState(cfg, force = false)
            assertEquals("2.2.0", st.remoteInfo.version)
            assertEquals("u@example.com", st.antigravity.activeAccount?.email)
            assertEquals("sensitive-domestic", st.codex.activeModel)
            assertEquals(1, st.agentSessions.size)
            assertEquals("sess01", st.agentSessions[0].sessionId)
            assertEquals(ActiveRouteKind.TUNNEL, api.activeRouteKind)

            val pairReq = server.takeRequest()
            assertEquals("/api/pair", pairReq.path)
            val stateReq = server.takeRequest()
            assertEquals("/api/state", stateReq.path)
            assertEquals("Bearer tok_abc123", stateReq.getHeader("Authorization"))

            var got401 = false
            try {
                api.getState(cfg)
            } catch (_: UnauthorizedException) {
                got401 = true
            }
            assertTrue("Expected UnauthorizedException on HTTP 401", got401)
        } finally {
            server.shutdown()
        }
    }

    @Test
    fun sseClientReceivesChunkedAgentLogAndFinishedEvents() = runBlocking {
        val server = MockWebServer()
        server.start()
        try {
            val baseUrl = server.url("").toString().trimEnd('/')
            val sseBody = buildString {
                append(": " + " ".repeat(128) + "\n\n")
                append("event: hello\ndata: {\"ok\":true,\"deviceId\":\"dev01\"}\n\n")
                append("event: agent_log\ndata: {\"sessionId\":\"s1\",\"coalesced\":false,\"log\":{\"seq\":5,\"kind\":\"assistant\",\"text\":\"你好，世界！\",\"timestampUtc\":\"2026-12-16T06:00:00Z\"}}\n\n")
                append("event: agent_finished\ndata: {\"sessionId\":\"s1\",\"session\":{\"sessionId\":\"s1\",\"title\":\"Fast\",\"provider\":\"fast\",\"providerLabel\":\"极速直连\",\"status\":\"completed\",\"turnCount\":1,\"lastSummary\":\"你好，世界！\"}}\n\n")
            }
            server.enqueue(
                MockResponse()
                    .setResponseCode(200)
                    .addHeader("Content-Type", "text/event-stream; charset=utf-8")
                    .setChunkedBody(sseBody, 64)
            )

            val cfg = SavedConnectionConfig(
                token = "tok_sse",
                publicUrl = baseUrl,
                routeMode = RouteMode.TUNNEL_ONLY
            )
            val api = FtcApiClient()
            val sse = FtcSseClient(api) { cfg }

            val logDeferred = async(start = CoroutineStart.UNDISPATCHED) {
                withTimeout(5000L) {
                    sse.events.first { it is SseEvent.AgentLog } as SseEvent.AgentLog
                }
            }
            val finDeferred = async(start = CoroutineStart.UNDISPATCHED) {
                withTimeout(5000L) {
                    sse.events.first { it is SseEvent.AgentFinished } as SseEvent.AgentFinished
                }
            }

            sse.start()
            val logEv = logDeferred.await()
            val finEv = finDeferred.await()
            sse.stop()

            val sseReq = server.takeRequest()
            assertEquals("/api/events", sseReq.path)
            assertEquals("Bearer tok_sse", sseReq.getHeader("Authorization"))
            assertEquals("s1", logEv.sessionId)
            assertEquals("你好，世界！", logEv.log.text)
            assertEquals("completed", finEv.session?.status)
        } finally {
            server.shutdown()
        }
    }
}
