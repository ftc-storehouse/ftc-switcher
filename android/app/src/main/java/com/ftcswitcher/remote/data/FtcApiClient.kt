package com.ftcswitcher.remote.data

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import okhttp3.ConnectionPool
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.io.IOException
import java.net.URLEncoder
import java.util.concurrent.TimeUnit

class UnauthorizedException(message: String = "授权已失效，请重新扫码配对。") : Exception(message)

class ApiErrorException(val statusCode: Int, message: String) : Exception(message)

data class RouteResolution(
    val baseUrl: String,
    val kind: ActiveRouteKind,
    val latencyMs: Long
)

class FtcApiClient(
    baseClient: OkHttpClient = defaultOkHttpClient()
) {
    private val http: OkHttpClient = baseClient
    private val fastProbeHttp: OkHttpClient = baseClient.newBuilder()
        .connectTimeout(1500, TimeUnit.MILLISECONDS)
        .readTimeout(1800, TimeUnit.MILLISECONDS)
        .writeTimeout(1500, TimeUnit.MILLISECONDS)
        .retryOnConnectionFailure(false)
        .build()

    @Volatile
    var activeBaseUrl: String = ""
        private set

    @Volatile
    var activeRouteKind: ActiveRouteKind = ActiveRouteKind.NONE
        private set

    @Volatile
    var lastLatencyMs: Long = -1L
        private set

    fun rawHttpClient(): OkHttpClient = http

    fun candidateUrls(config: SavedConnectionConfig): List<Pair<String, ActiveRouteKind>> {
        val lan = QrPayloadParser.normalizeBaseUrl(config.lanUrl)
        val pub = QrPayloadParser.normalizeBaseUrl(config.publicUrl)
        val list = mutableListOf<Pair<String, ActiveRouteKind>>()
        when (config.routeMode) {
            RouteMode.LAN_ONLY -> {
                if (lan.isNotBlank()) list += lan to ActiveRouteKind.LAN
                else if (pub.isNotBlank()) list += pub to ActiveRouteKind.TUNNEL
            }
            RouteMode.TUNNEL_ONLY -> {
                if (pub.isNotBlank()) list += pub to ActiveRouteKind.TUNNEL
                else if (lan.isNotBlank()) list += lan to ActiveRouteKind.LAN
            }
            RouteMode.AUTO_LAN_FIRST -> {
                if (lan.isNotBlank()) list += lan to ActiveRouteKind.LAN
                if (pub.isNotBlank() && pub != lan) list += pub to ActiveRouteKind.TUNNEL
            }
        }
        return list
    }

    suspend fun resolveBestRoute(config: SavedConnectionConfig): RouteResolution? = withContext(Dispatchers.IO) {
        val candidates = candidateUrls(config)
        if (candidates.isEmpty()) {
            activeBaseUrl = ""
            activeRouteKind = ActiveRouteKind.NONE
            return@withContext null
        }

        // Fast-probe LAN first when in AUTO mode; if healthy within 1.5s use ~2ms LAN direct!
        for ((idx, pair) in candidates.withIndex()) {
            val (url, kind) = pair
            val client = if (kind == ActiveRouteKind.LAN && candidates.size > 1 && idx == 0) fastProbeHttp else http
            val t0 = System.nanoTime()
            try {
                val req = Request.Builder()
                    .url("$url/api/health")
                    .get()
                    .build()
                client.newCall(req).execute().use { resp ->
                    if (resp.isSuccessful) {
                        val ms = ((System.nanoTime() - t0) / 1_000_000L).coerceAtLeast(1L)
                        activeBaseUrl = url
                        activeRouteKind = kind
                        lastLatencyMs = ms
                        return@withContext RouteResolution(url, kind, ms)
                    }
                }
            } catch (_: IOException) {
                // Fall through to next candidate
            }
        }

        // Neither responded to health right now; still set primary fallback so caller gets a meaningful error
        val fallback = candidates.last()
        activeBaseUrl = fallback.first
        activeRouteKind = fallback.second
        null
    }

    suspend fun pair(baseUrl: String, code: String, deviceName: String): PairResponse = withContext(Dispatchers.IO) {
        val cleanBase = QrPayloadParser.normalizeBaseUrl(baseUrl)
        if (cleanBase.isBlank()) throw ApiErrorException(400, "请输入有效的服务器地址。")
        val payload = FtcJson.encodeToString(PairRequest(code = code.trim(), deviceName = deviceName.trim()))
        val body = payload.toRequestBody(JSON_MEDIA_TYPE)
        val req = Request.Builder()
            .url("$cleanBase/api/pair")
            .post(body)
            .header("Accept", "application/json")
            .build()
        val t0 = System.nanoTime()
        http.newCall(req).execute().use { resp ->
            val txt = resp.body?.string().orEmpty()
            lastLatencyMs = ((System.nanoTime() - t0) / 1_000_000L).coerceAtLeast(1L)
            val parsed = runCatching { FtcJson.decodeFromString<PairResponse>(txt) }.getOrNull()
            if (!resp.isSuccessful) {
                throw ApiErrorException(resp.code, parsed?.message?.ifBlank { null } ?: "配对失败 (HTTP ${resp.code})")
            }
            activeBaseUrl = cleanBase
            activeRouteKind = if (QrPayloadParser.isLanUrl(cleanBase)) ActiveRouteKind.LAN else ActiveRouteKind.TUNNEL
            parsed ?: throw ApiErrorException(500, "服务器返回格式异常")
        }
    }

    suspend fun getAuthMe(config: SavedConnectionConfig): AuthMeResponse =
        requestJson(config, "GET", "/api/auth/me")

    suspend fun logout(config: SavedConnectionConfig): ActionResponse =
        requestJson(config, "POST", "/api/auth/logout", "{}")

    suspend fun getState(config: SavedConnectionConfig, force: Boolean = false): RemoteState =
        requestJson(config, "GET", if (force) "/api/state?force=1" else "/api/state")

    suspend fun switchAntigravity(config: SavedConnectionConfig, accountKey: String): ActionResponse =
        requestJson(
            config, "POST", "/api/ag/switch",
            buildJsonObject { put("accountKey", JsonPrimitive(accountKey)) }.toString()
        )

    suspend fun switchAntigravityNext(config: SavedConnectionConfig): ActionResponse =
        requestJson(config, "POST", "/api/ag/switch-next", "{}")

    suspend fun switchCodex(
        config: SavedConnectionConfig,
        mode: String,
        providerId: String? = null,
        accountKey: String? = null
    ): ActionResponse {
        val body = buildJsonObject {
            put("mode", JsonPrimitive(mode))
            if (!providerId.isNullOrBlank()) put("providerId", JsonPrimitive(providerId))
            if (!accountKey.isNullOrBlank()) put("accountKey", JsonPrimitive(accountKey))
        }.toString()
        return requestJson(config, "POST", "/api/codex/switch", body)
    }

    suspend fun multiInstanceAction(config: SavedConnectionConfig, action: String, instanceId: String): ActionResponse =
        requestJson(
            config, "POST", "/api/multi/$action",
            buildJsonObject { put("instanceId", JsonPrimitive(instanceId)) }.toString()
        )

    suspend fun packRelay(config: SavedConnectionConfig, workspace: String, prompt: String): ActionResponse =
        requestJson(
            config, "POST", "/api/relay/pack",
            buildJsonObject {
                put("workspace", JsonPrimitive(workspace))
                if (prompt.isNotBlank()) put("prompt", JsonPrimitive(prompt))
            }.toString()
        )

    suspend fun sendTestNotify(config: SavedConnectionConfig): ActionResponse =
        requestJson(config, "POST", "/api/notify/test", "{}")

    suspend fun browseDirectory(config: SavedConnectionConfig, path: String): DirectoryBrowseResult {
        val encoded = URLEncoder.encode(path, "UTF-8")
        return requestJson(config, "GET", "/api/workspaces?browse=$encoded")
    }

    suspend fun createSession(config: SavedConnectionConfig, req: CreateSessionRequest): CreateSessionResponse =
        requestJson(config, "POST", "/api/agents/sessions", FtcJson.encodeToString(req))

    suspend fun getSessionDetail(config: SavedConnectionConfig, sessionId: String, afterSeq: Long = 0L): AgentSessionDetail {
        val enc = URLEncoder.encode(sessionId, "UTF-8")
        val suffix = if (afterSeq > 0) "?afterSeq=$afterSeq" else ""
        return requestJson(config, "GET", "/api/agents/sessions/$enc$suffix")
    }

    suspend fun sendTurn(config: SavedConnectionConfig, sessionId: String, prompt: String): ActionResponse {
        val enc = URLEncoder.encode(sessionId, "UTF-8")
        val body = buildJsonObject { put("prompt", JsonPrimitive(prompt)) }.toString()
        return requestJson(config, "POST", "/api/agents/sessions/$enc/send", body)
    }

    suspend fun stopSession(config: SavedConnectionConfig, sessionId: String): ActionResponse {
        val enc = URLEncoder.encode(sessionId, "UTF-8")
        return requestJson(config, "POST", "/api/agents/sessions/$enc/stop", "{}")
    }

    suspend fun deleteSession(config: SavedConnectionConfig, sessionId: String, removeWorktree: Boolean = true): ActionResponse {
        val enc = URLEncoder.encode(sessionId, "UTF-8")
        val body = buildJsonObject { put("removeWorktree", JsonPrimitive(removeWorktree)) }.toString()
        return requestJson(config, "POST", "/api/agents/sessions/$enc/delete", body)
    }

    suspend fun getGitDiff(config: SavedConnectionConfig, sessionId: String): AgentGitDiff {
        val enc = URLEncoder.encode(sessionId, "UTF-8")
        return requestJson(config, "GET", "/api/agents/sessions/$enc/diff")
    }

    private suspend inline fun <reified T> requestJson(
        config: SavedConnectionConfig,
        method: String,
        path: String,
        jsonBody: String? = null
    ): T = withContext(Dispatchers.IO) {
        val ordered = buildOrderedTargets(config)
        if (ordered.isEmpty()) throw IOException("尚未配置服务器地址，请先扫码配对。")

        var lastIo: IOException? = null
        for ((index, target) in ordered.withIndex()) {
            val (base, kind) = target
            // Use fast connect timeout if trying LAN while a Tunnel fallback exists
            val client = if (kind == ActiveRouteKind.LAN && ordered.size > 1 && index == 0) fastProbeHttp else http
            val reqBuilder = Request.Builder()
                .url("$base$path")
                .header("Accept", "application/json")
            if (config.token.isNotBlank()) {
                reqBuilder.header("Authorization", "Bearer ${config.token}")
            }
            if (method == "POST") {
                reqBuilder.post((jsonBody ?: "{}").toRequestBody(JSON_MEDIA_TYPE))
            } else {
                reqBuilder.get()
            }

            val t0 = System.nanoTime()
            try {
                client.newCall(reqBuilder.build()).execute().use { resp ->
                    val txt = resp.body?.string().orEmpty()
                    val elapsed = ((System.nanoTime() - t0) / 1_000_000L).coerceAtLeast(1L)
                    if (resp.code == 401) {
                        throw UnauthorizedException(extractErrorMessage(txt) ?: "授权已失效，请重新扫码配对。")
                    }
                    if (!resp.isSuccessful) {
                        throw ApiErrorException(resp.code, extractErrorMessage(txt) ?: "请求失败 (HTTP ${resp.code})")
                    }
                    activeBaseUrl = base
                    activeRouteKind = kind
                    lastLatencyMs = elapsed
                    return@withContext FtcJson.decodeFromString<T>(txt)
                }
            } catch (e: IOException) {
                lastIo = e
                // Automatically fail over to the next route (e.g. LAN -> Tunnel)
            }
        }
        throw lastIo ?: IOException("无法连接到桌面端 FTC Switcher")
    }

    private fun buildOrderedTargets(config: SavedConnectionConfig): List<Pair<String, ActiveRouteKind>> {
        val candidates = candidateUrls(config)
        val cur = activeBaseUrl
        if (cur.isBlank() || candidates.size <= 1) return candidates
        val activePair = candidates.firstOrNull { it.first == cur } ?: return candidates
        return listOf(activePair) + candidates.filter { it.first != cur }
    }

    private fun extractErrorMessage(body: String): String? {
        if (body.isBlank()) return null
        return runCatching {
            val obj = FtcJson.decodeFromString<JsonObject>(body)
            (obj["message"] as? JsonPrimitive)?.content?.takeIf { it.isNotBlank() }
        }.getOrNull()
    }

    companion object {
        private val JSON_MEDIA_TYPE = "application/json; charset=utf-8".toMediaType()

        fun defaultOkHttpClient(): OkHttpClient = OkHttpClient.Builder()
            .connectionPool(ConnectionPool(8, 5, TimeUnit.MINUTES))
            .connectTimeout(6, TimeUnit.SECONDS)
            .readTimeout(25, TimeUnit.SECONDS)
            .writeTimeout(15, TimeUnit.SECONDS)
            .retryOnConnectionFailure(true)
            .build()
    }
}
