package com.ftcswitcher.remote.data

import com.ftcswitcher.remote.crypto.Ed25519Crypto
import com.ftcswitcher.remote.transport.LanDiscoveryClient
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import okhttp3.ConnectionPool
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.IOException
import java.net.URLEncoder
import java.security.SecureRandom
import java.util.Base64
import java.util.concurrent.TimeUnit

class UnauthorizedException(message: String = "设备授权已失效，请重新扫码配对") : IOException(message)
class ApiErrorException(val statusCode: Int, message: String) : IOException(message)

data class RouteResolution(
    val baseUrl: String,
    val kind: ActiveRouteKind,
    val latencyMs: Long
)

/**
 * 4-Tier Route-Aware HTTP API Client with lifelong stateless Ed25519 request signing
 * (+ Bearer fallback for backward compatibility).
 * Route priority: T1 LAN (UDP discovery + direct) -> T2 Tailscale/ZeroTier VPN -> T4 Fixed Named Tunnel (443 WSS/HTTPS).
 * (T3 ICE/STUN P2P + TURN is orchestrated seamlessly alongside WebSocket in FtcWebSocketClient.)
 */
class FtcApiClient(
    private val http: OkHttpClient = defaultOkHttpClient(),
    private val enableUdpDiscovery: Boolean = true
) {
    private val jsonMediaType = "application/json; charset=utf-8".toMediaType()
    private val rng = SecureRandom()

    private val fastProbeHttp: OkHttpClient = http.newBuilder()
        .connectTimeout(1500, TimeUnit.MILLISECONDS)
        .readTimeout(1800, TimeUnit.MILLISECONDS)
        .writeTimeout(1500, TimeUnit.MILLISECONDS)
        .retryOnConnectionFailure(false)
        .build()

    @Volatile var activeBaseUrl: String = ""
        private set

    @Volatile var activeRouteKind: ActiveRouteKind = ActiveRouteKind.NONE
        private set

    @Volatile var lastLatencyMs: Long = -1L
        private set

    @Volatile var serverClockOffsetSec: Long = 0L
        private set

    fun rawHttpClient(): OkHttpClient = http

    fun updateServerClockOffset(serverUnixSec: Long) {
        if (serverUnixSec <= 1_600_000_000L) return
        val localSec = System.currentTimeMillis() / 1000L
        serverClockOffsetSec = serverUnixSec - localSec
    }

    private fun learnServerTimeHeader(resp: okhttp3.Response): Long {
        val hdr = resp.header("X-FTC-Server-Time")?.toLongOrNull() ?: 0L
        if (hdr > 1_600_000_000L) updateServerClockOffset(hdr)
        return hdr
    }

    companion object {
        fun defaultOkHttpClient(): OkHttpClient = OkHttpClient.Builder()
            .connectionPool(ConnectionPool(8, 5, TimeUnit.MINUTES))
            .connectTimeout(6, TimeUnit.SECONDS)
            .readTimeout(25, TimeUnit.SECONDS)
            .writeTimeout(25, TimeUnit.SECONDS)
            .retryOnConnectionFailure(true)
            .build()
    }

    fun candidateUrls(config: SavedConnectionConfig): List<Pair<String, ActiveRouteKind>> {
        val lan = QrPayloadParser.normalizeBaseUrl(config.lanUrl)
        val vpns = config.vpnUrls.map { QrPayloadParser.normalizeBaseUrl(it) }.filter { it.isNotBlank() }.distinct()
        val pub = QrPayloadParser.normalizeBaseUrl(config.publicUrl)

        return when (config.routeMode) {
            RouteMode.LAN_ONLY -> listOfNotNull(lan.takeIf { it.isNotBlank() }?.let { it to ActiveRouteKind.LAN })
            RouteMode.VPN_ONLY -> vpns.map { it to ActiveRouteKind.VPN }
            RouteMode.P2P_ONLY -> emptyList()
            RouteMode.TUNNEL_ONLY -> listOfNotNull(pub.takeIf { it.isNotBlank() }?.let { it to ActiveRouteKind.TUNNEL })
            RouteMode.AUTO_LAN_FIRST -> buildList {
                if (lan.isNotBlank()) add(lan to ActiveRouteKind.LAN)
                vpns.forEach { v -> if (none { it.first == v }) add(v to ActiveRouteKind.VPN) }
                if (pub.isNotBlank() && none { it.first == pub }) add(pub to ActiveRouteKind.TUNNEL)
            }
        }
    }

    suspend fun resolveBestRoute(config: SavedConnectionConfig): RouteResolution? = withContext(Dispatchers.IO) {
        val candidates = candidateUrls(config).toMutableList()

        // Tier 1 live UDP discovery (1-3ms) to detect PC even if DHCP IP changed!
        if (enableUdpDiscovery && (config.routeMode == RouteMode.AUTO_LAN_FIRST || config.routeMode == RouteMode.LAN_ONLY)) {
            val found = LanDiscoveryClient.discoverHost(
                targetHostId = config.hostId.ifBlank { "*" },
                expectedHostPubKeyB64 = config.hostPublicKeyB64,
                udpPort = config.discoveryUdpPort,
                timeoutMs = 380
            )
            if (found != null && found.lanUrl.isNotBlank()) {
                val norm = QrPayloadParser.normalizeBaseUrl(found.lanUrl)
                candidates.removeAll { it.first == norm }
                candidates.add(0, norm to ActiveRouteKind.LAN)
            }
        }

        if (candidates.isEmpty()) return@withContext null

        for ((url, kind) in candidates) {
            val probeClient = if (candidates.size > 1 && kind != ActiveRouteKind.TUNNEL) fastProbeHttp else http
            val startNs = System.nanoTime()
            try {
                val req = Request.Builder().url("$url/api/health").get().build()
                probeClient.newCall(req).execute().use { resp ->
                    learnServerTimeHeader(resp)
                    if (resp.isSuccessful) {
                        val ms = ((System.nanoTime() - startNs) / 1_000_000L).coerceAtLeast(1L)
                        activeBaseUrl = url
                        activeRouteKind = kind
                        lastLatencyMs = ms
                        return@withContext RouteResolution(url, kind, ms)
                    }
                }
            } catch (_: Exception) {
            }
        }

        val fallback = candidates.last()
        activeBaseUrl = fallback.first
        activeRouteKind = fallback.second
        RouteResolution(fallback.first, fallback.second, -1L)
    }

    suspend fun pair(baseUrl: String, code: String, deviceName: String, publicKeyB64: String = ""): PairResponse =
        withContext(Dispatchers.IO) {
            val cleanBase = QrPayloadParser.normalizeBaseUrl(baseUrl)
            val bodyStr = FtcJson.encodeToString(PairRequest(code = code.trim(), deviceName = deviceName.trim(), publicKey = publicKeyB64.trim()))
            val req = Request.Builder()
                .url("$cleanBase/api/pair")
                .post(bodyStr.toRequestBody(jsonMediaType))
                .build()
            http.newCall(req).execute().use { resp ->
                learnServerTimeHeader(resp)
                val text = resp.body?.string().orEmpty()
                if (!resp.isSuccessful) {
                    val err = runCatching { FtcJson.decodeFromString<PairResponse>(text).message }.getOrNull()
                    throw ApiErrorException(resp.code, err ?: "配对失败 (HTTP ${resp.code})")
                }
                val parsed = FtcJson.decodeFromString<PairResponse>(text)
                if (parsed.serverTs > 0L) updateServerClockOffset(parsed.serverTs)
                parsed
            }
        }

    suspend fun getAuthMe(config: SavedConnectionConfig): AuthMeResponse = requestJson(config, "GET", "/api/auth/me")
    suspend fun getRoutes(config: SavedConnectionConfig): RouteTopology = requestJson(config, "GET", "/api/routes")
    suspend fun logout(config: SavedConnectionConfig): ActionResponse = requestJson(config, "POST", "/api/auth/logout", "{}")

    suspend fun getState(config: SavedConnectionConfig, force: Boolean = false): RemoteState {
        val path = if (force) "/api/state?force=1" else "/api/state"
        return requestJson(config, "GET", path)
    }

    suspend fun switchAntigravity(config: SavedConnectionConfig, accountKey: String): ActionResponse =
        requestJson(config, "POST", "/api/ag/switch", buildJsonObject { put("accountKey", accountKey) }.toString())

    suspend fun switchAntigravityNext(config: SavedConnectionConfig): ActionResponse =
        requestJson(config, "POST", "/api/ag/switch-next", "{}")

    suspend fun switchCodex(
        config: SavedConnectionConfig,
        mode: String,
        providerId: String? = null,
        accountKey: String? = null
    ): ActionResponse = requestJson(
        config, "POST", "/api/codex/switch",
        buildJsonObject {
            put("mode", mode)
            if (!providerId.isNullOrBlank()) put("providerId", providerId)
            if (!accountKey.isNullOrBlank()) put("accountKey", accountKey)
        }.toString()
    )

    suspend fun cloudSync(config: SavedConnectionConfig, direction: String = "auto"): ActionResponse =
        requestJson(config, "POST", "/api/cloud/sync", buildJsonObject { put("direction", direction) }.toString())

    suspend fun multiInstanceAction(config: SavedConnectionConfig, action: String, instanceId: String): ActionResponse =
        requestJson(config, "POST", "/api/multi/$action", buildJsonObject { put("instanceId", instanceId) }.toString())

    suspend fun packRelay(config: SavedConnectionConfig, workspace: String, prompt: String?): ActionResponse =
        requestJson(config, "POST", "/api/relay/pack", buildJsonObject {
            put("workspace", workspace)
            if (!prompt.isNullOrBlank()) put("prompt", prompt)
        }.toString())

    suspend fun sendTestNotify(config: SavedConnectionConfig): ActionResponse =
        requestJson(config, "POST", "/api/notify/test", "{}")

    suspend fun listStreamWindows(config: SavedConnectionConfig): StreamWindowsResponse =
        requestJson(config, "GET", "/api/stream/windows")

    suspend fun pullClipboard(config: SavedConnectionConfig): ClipboardResponse =
        requestJson(config, "GET", "/api/clipboard")

    suspend fun pushClipboard(config: SavedConnectionConfig, text: String): ActionResponse =
        requestJson(config, "POST", "/api/clipboard", buildJsonObject { put("text", text) }.toString())

    suspend fun uploadImage(
        config: SavedConnectionConfig,
        imageBytes: ByteArray,
        fileName: String,
        target: String = "both", // "clipboard" | "workspace" | "both"
        workspace: String? = null
    ): ImageTransferResult = requestJson(
        config, "POST", "/api/transfer/image",
        buildJsonObject {
            put("base64", Base64.getEncoder().encodeToString(imageBytes))
            put("fileName", fileName)
            put("target", target)
            if (!workspace.isNullOrBlank()) put("workspace", workspace)
        }.toString()
    )

    suspend fun respondApproval(config: SavedConnectionConfig, approvalId: String, action: String): ActionResponse {
        val enc = URLEncoder.encode(approvalId, "UTF-8")
        return requestJson(config, "POST", "/api/approvals/$enc/respond", buildJsonObject { put("action", action) }.toString())
    }

    suspend fun browseDirectory(config: SavedConnectionConfig, path: String?): DirectoryBrowseResult {
        val encoded = URLEncoder.encode(path.orEmpty(), "UTF-8")
        return requestJson(config, "GET", "/api/workspaces?browse=$encoded")
    }

    suspend fun createSession(config: SavedConnectionConfig, req: CreateSessionRequest): CreateSessionResponse =
        requestJson(config, "POST", "/api/agents/sessions", FtcJson.encodeToString(req))

    suspend fun getSessionDetail(config: SavedConnectionConfig, sessionId: String, afterSeq: Long = 0): AgentSessionDetail {
        val enc = URLEncoder.encode(sessionId, "UTF-8")
        val q = if (afterSeq > 0) "?afterSeq=$afterSeq" else ""
        return requestJson(config, "GET", "/api/agents/sessions/$enc$q")
    }

    suspend fun sendTurn(config: SavedConnectionConfig, sessionId: String, prompt: String): ActionResponse {
        val enc = URLEncoder.encode(sessionId, "UTF-8")
        return requestJson(config, "POST", "/api/agents/sessions/$enc/send", buildJsonObject { put("prompt", prompt) }.toString())
    }

    suspend fun stopSession(config: SavedConnectionConfig, sessionId: String): ActionResponse {
        val enc = URLEncoder.encode(sessionId, "UTF-8")
        return requestJson(config, "POST", "/api/agents/sessions/$enc/stop", "{}")
    }

    suspend fun deleteSession(config: SavedConnectionConfig, sessionId: String, removeWorktree: Boolean = true): ActionResponse {
        val enc = URLEncoder.encode(sessionId, "UTF-8")
        return requestJson(config, "POST", "/api/agents/sessions/$enc/delete", buildJsonObject { put("removeWorktree", removeWorktree) }.toString())
    }

    suspend fun getGitDiff(config: SavedConnectionConfig, sessionId: String): AgentGitDiff {
        val enc = URLEncoder.encode(sessionId, "UTF-8")
        return requestJson(config, "GET", "/api/agents/sessions/$enc/diff")
    }

    fun attachAuthHeaders(builder: Request.Builder, config: SavedConnectionConfig, method: String, pathAndQuery: String) {
        val seed = Ed25519Crypto.decodeBase64Key(config.devicePrivateSeedB64, 32)
        if (config.deviceId.isNotBlank() && seed != null) {
            val ts = (System.currentTimeMillis() / 1000L) + serverClockOffsetSec
            val nonce = ByteArray(10).also { rng.nextBytes(it) }.joinToString("") { "%02x".format(it) }
            val payload = Ed25519Crypto.buildHttpAuthPayload(method, pathAndQuery, config.deviceId, nonce, ts)
            val sig = Ed25519Crypto.signUtf8Base64Url(seed, payload)
            builder.header("X-FTC-DeviceId", config.deviceId)
                .header("X-FTC-Timestamp", ts.toString())
                .header("X-FTC-Nonce", nonce)
                .header("X-FTC-Signature", sig)
        }
        if (config.token.isNotBlank()) {
            builder.header("Authorization", "Bearer ${config.token}")
        }
    }

    private suspend inline fun <reified T> requestJson(
        config: SavedConnectionConfig,
        method: String,
        path: String,
        jsonBody: String? = null
    ): T = withContext(Dispatchers.IO) {
        val targets = buildOrderedTargets(config)
        if (targets.isEmpty()) throw IOException("未配置电脑端连接地址")

        var lastError: IOException? = null
        for ((index, target) in targets.withIndex()) {
            val (base, kind) = target
            val hasMore = index < targets.lastIndex
            val clientToUse = if (hasMore && kind != ActiveRouteKind.TUNNEL) fastProbeHttp else http

            for (attempt in 0..1) {
                val reqBuilder = Request.Builder().url("$base$path")
                attachAuthHeaders(reqBuilder, config, method, path)
                when (method.uppercase()) {
                    "POST" -> reqBuilder.post((jsonBody ?: "{}").toRequestBody(jsonMediaType))
                    "DELETE" -> reqBuilder.delete()
                    else -> reqBuilder.get()
                }

                val startNs = System.nanoTime()
                try {
                    val prevOffset = serverClockOffsetSec
                    clientToUse.newCall(reqBuilder.build()).execute().use { resp ->
                        val srvTime = learnServerTimeHeader(resp)
                        val raw = resp.body?.string().orEmpty()
                        val ms = ((System.nanoTime() - startNs) / 1_000_000L).coerceAtLeast(1L)
                        if (resp.code == 401) {
                            // If server time header reveals PC/phone clock skew > 30s, immediately sync offset and retry once!
                            if (attempt == 0 && srvTime > 0L && kotlin.math.abs(serverClockOffsetSec - prevOffset) > 30L) {
                                return@use
                            }
                            throw UnauthorizedException("设备授权已失效，请重新扫码配对")
                        }
                        if (!resp.isSuccessful) {
                            val errMsg = runCatching { FtcJson.decodeFromString<ActionResponse>(raw).message }
                                .getOrNull()?.takeIf { it.isNotBlank() } ?: "请求失败 (HTTP ${resp.code})"
                            throw ApiErrorException(resp.code, errMsg)
                        }
                        activeBaseUrl = base
                        activeRouteKind = kind
                        lastLatencyMs = ms
                        return@withContext FtcJson.decodeFromString<T>(raw)
                    }
                } catch (e: UnauthorizedException) {
                    throw e
                } catch (e: ApiErrorException) {
                    throw e
                } catch (e: IOException) {
                    lastError = e
                    break
                }
            }
        }
        throw lastError ?: IOException("无法连接到桌面端 FTC Switcher")
    }

    private fun buildOrderedTargets(config: SavedConnectionConfig): List<Pair<String, ActiveRouteKind>> {
        val all = candidateUrls(config)
        val cur = activeBaseUrl
        if (cur.isBlank()) return all
        val matched = all.firstOrNull { it.first == cur } ?: return all
        return listOf(matched) + all.filterNot { it.first == cur }
    }
}
