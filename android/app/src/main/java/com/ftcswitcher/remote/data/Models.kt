package com.ftcswitcher.remote.data

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.net.URI
import java.net.URLDecoder

val FtcJson = Json {
    ignoreUnknownKeys = true
    isLenient = true
    coerceInputValues = true
    encodeDefaults = true
}

enum class RouteMode(val code: String, val label: String) {
    AUTO_LAN_FIRST("auto", "自动（局域网优先，外网切隧道）"),
    LAN_ONLY("lan", "仅局域网 / Tailscale"),
    TUNNEL_ONLY("tunnel", "仅 Cloudflare 公网隧道");

    companion object {
        fun fromCode(code: String?): RouteMode =
            entries.firstOrNull { it.code == code } ?: AUTO_LAN_FIRST
    }
}

enum class ActiveRouteKind(val label: String) {
    NONE("未连接"),
    LAN("局域网直连"),
    TUNNEL("Cloudflare 隧道")
}

data class ParsedQrPayload(
    val baseUrl: String,
    val pairCode: String = "",
    val sessionId: String? = null
)

object QrPayloadParser {
    fun normalizeBaseUrl(raw: String): String {
        var s = raw.trim()
        if (s.isEmpty()) return ""
        if (!s.startsWith("http://", ignoreCase = true) && !s.startsWith("https://", ignoreCase = true)) {
            s = if (s.startsWith("192.168.") || s.startsWith("10.") || s.startsWith("127.") ||
                s.startsWith("172.") || s.startsWith("100.") || s.contains(":879")
            ) {
                "http://$s"
            } else {
                "https://$s"
            }
        }
        return s.trimEnd('/')
    }

    fun isLanUrl(url: String): Boolean {
        return try {
            val host = URI(normalizeBaseUrl(url)).host?.lowercase() ?: return false
            host == "localhost" ||
                host == "127.0.0.1" ||
                host.startsWith("192.168.") ||
                host.startsWith("10.") ||
                host.startsWith("100.") ||
                host.endsWith(".local") ||
                host.matches(Regex("^172\\.(1[6-9]|2[0-9]|3[0-1])\\..*"))
        } catch (_: Exception) {
            false
        }
    }

    fun parse(rawInput: String): ParsedQrPayload? {
        val text = rawInput.trim()
        if (text.isEmpty()) return null
        return try {
            val uri = URI(text)
            val scheme = uri.scheme?.lowercase() ?: return null
            if (scheme == "ftcremote") {
                val q = parseQuery(uri.rawQuery)
                val targetUrl = normalizeBaseUrl(q["url"] ?: return null)
                ParsedQrPayload(
                    baseUrl = targetUrl,
                    pairCode = q["pair"] ?: q["code"] ?: "",
                    sessionId = q["session"]
                )
            } else if (scheme == "http" || scheme == "https") {
                val host = uri.host ?: return null
                val portPart = if (uri.port > 0) ":${uri.port}" else ""
                val base = "$scheme://$host$portPart"
                val q = parseQuery(uri.rawQuery)
                ParsedQrPayload(
                    baseUrl = base,
                    pairCode = q["pair"] ?: q["code"] ?: "",
                    sessionId = q["session"]
                )
            } else {
                null
            }
        } catch (_: Exception) {
            null
        }
    }

    private fun parseQuery(rawQuery: String?): Map<String, String> {
        if (rawQuery.isNullOrBlank()) return emptyMap()
        val map = linkedMapOf<String, String>()
        for (part in rawQuery.split('&')) {
            if (part.isBlank()) continue
            val idx = part.indexOf('=')
            if (idx > 0) {
                val k = URLDecoder.decode(part.substring(0, idx), "UTF-8")
                val v = URLDecoder.decode(part.substring(idx + 1), "UTF-8")
                map[k] = v
            }
        }
        return map
    }
}

@Serializable
data class PairRequest(
    val code: String,
    val deviceName: String
)

@Serializable
data class PairResponse(
    val success: Boolean = false,
    val token: String = "",
    val deviceId: String = "",
    val label: String = "",
    val message: String = ""
)

@Serializable
data class AuthMeResponse(
    val ok: Boolean = false,
    val deviceId: String = "",
    val label: String = "",
    val publicUrl: String? = null,
    val lanUrl: String? = null
)

@Serializable
data class ActionResponse(
    val success: Boolean = false,
    val message: String = "",
    val activeEmail: String? = null,
    val pid: Int? = null,
    val handoffPath: String? = null,
    val estimatedTokens: Int? = null,
    val redactedSecretCount: Int? = null,
    val channel: String? = null
)

@Serializable
data class RemoteState(
    val timestampUtc: String = "",
    val remoteInfo: RemoteInfo = RemoteInfo(),
    val antigravity: AntigravityState = AntigravityState(),
    val codex: CodexState = CodexState(),
    val tokenUsage: TokenUsageState = TokenUsageState(),
    val multiInstances: List<MultiInstanceItem> = emptyList(),
    val agentClis: List<AgentCliInfo> = emptyList(),
    val agentSessions: List<AgentSessionSummary> = emptyList(),
    val antigravityDesktopSessions: List<AntigravityDesktopSession> = emptyList(),
    val recentWorkspaces: List<String> = emptyList()
)

@Serializable
data class RemoteInfo(
    val version: String = "2.2.0",
    val port: Int = 8790,
    val publicUrl: String? = null,
    val lanUrl: String? = null,
    val pairedDeviceCount: Int = 0,
    val notifyConfigured: Boolean = false,
    val notifyChannel: String = ""
)

@Serializable
data class QuotaInfo(
    val fiveHourRemainingPercent: Double? = null,
    val weeklyRemainingPercent: Double? = null,
    val isExhausted: Boolean = false
)

@Serializable
data class AntigravityActiveAccount(
    val accountKey: String = "",
    val email: String = "",
    val tier: String? = null
)

@Serializable
data class AntigravitySavedAccount(
    val accountKey: String = "",
    val email: String = "",
    val tier: String? = null,
    val isSelected: Boolean = false,
    val isForbidden: Boolean = false,
    val fiveHourRemainingPercent: Double? = null
)

@Serializable
data class AntigravityState(
    val isDesktopRunning: Boolean = false,
    val isHealthy: Boolean = false,
    val activeAccount: AntigravityActiveAccount? = null,
    val activeQuota: QuotaInfo? = null,
    val savedAccounts: List<AntigravitySavedAccount> = emptyList()
)

@Serializable
data class CodexAccountInfo(
    val isLoggedIn: Boolean = false,
    val email: String? = null,
    val statusText: String? = null,
    val selectedAccountKey: String? = null
)

@Serializable
data class CodexSavedAccount(
    val accountKey: String = "",
    val displayLabel: String = "",
    val email: String? = null,
    val isSelected: Boolean = false,
    val fiveHourRemainingPercent: Double? = null
)

@Serializable
data class CodexGatewayItem(
    val providerId: String = "",
    val displayName: String? = null,
    val baseUrl: String? = null,
    val statusText: String? = null
)

@Serializable
data class CodexState(
    val activeMode: String = "chatgpt",
    val activeProviderId: String? = null,
    val activeModel: String? = null,
    val isDesktopRunning: Boolean = false,
    val isHealthy: Boolean = false,
    val account: CodexAccountInfo = CodexAccountInfo(),
    val activeQuota: QuotaInfo? = null,
    val savedAccounts: List<CodexSavedAccount> = emptyList(),
    val gateways: List<CodexGatewayItem> = emptyList()
)

@Serializable
data class TokenUsageBucket(
    val totalFormatted: String = "0",
    val turns: Int = 0,
    val cacheHitRatePercent: Double? = null
)

@Serializable
data class TokenUsageState(
    val antigravity: TokenUsageBucket? = null,
    val codex: TokenUsageBucket? = null
)

@Serializable
data class MultiInstanceItem(
    val instanceId: String = "",
    val appKind: String = "",
    val name: String = "",
    val bindingSummary: String? = null,
    val isRunning: Boolean = false,
    val runningPid: Int? = null
)

@Serializable
data class AgentCliInfo(
    val id: String = "",
    val label: String = "",
    val shortLabel: String = "",
    val installed: Boolean = false,
    val accentColor: String = "#3b82f6"
)

@Serializable
data class AgentSessionSummary(
    val sessionId: String = "",
    val title: String = "",
    val provider: String = "",
    val providerLabel: String = "",
    val workspacePath: String = "",
    val effectiveWorkingDir: String = "",
    val isWorktree: Boolean = false,
    val worktreeBranch: String? = null,
    val permissionMode: String = "autoedit",
    val turboMode: Boolean = true,
    val model: String = "",
    val externalSessionId: String? = null,
    val status: String = "idle",
    val turnCount: Int = 0,
    val lastExitCode: Int? = null,
    val lastSummary: String = "",
    val lastDurationMs: Long = 0,
    val lastFirstTokenMs: Long = 0,
    val logCount: Int = 0,
    val createdUtc: String = "",
    val updatedUtc: String = ""
)

@Serializable
data class AgentLogEntry(
    val seq: Long = 0,
    val kind: String = "assistant",
    val text: String = "",
    val timestampUtc: String = ""
)

@Serializable
data class AgentSessionDetail(
    val sessionId: String = "",
    val title: String = "",
    val provider: String = "",
    val providerLabel: String = "",
    val workspacePath: String = "",
    val effectiveWorkingDir: String = "",
    val isWorktree: Boolean = false,
    val worktreeBranch: String? = null,
    val permissionMode: String = "autoedit",
    val turboMode: Boolean = true,
    val model: String = "",
    val externalSessionId: String? = null,
    val status: String = "idle",
    val turnCount: Int = 0,
    val lastExitCode: Int? = null,
    val lastSummary: String = "",
    val lastDurationMs: Long = 0,
    val lastFirstTokenMs: Long = 0,
    val createdUtc: String = "",
    val updatedUtc: String = "",
    val logs: List<AgentLogEntry> = emptyList()
)

@Serializable
data class CreateSessionRequest(
    val provider: String,
    val workspace: String,
    val useWorktree: Boolean = false,
    val turboMode: Boolean = true,
    val permissionMode: String = "autoedit",
    val model: String = "",
    val initialPrompt: String = ""
)

@Serializable
data class CreateSessionResponse(
    val success: Boolean = false,
    val message: String = "",
    val session: AgentSessionDetail? = null
)

@Serializable
data class AgentGitDiff(
    val isGitRepo: Boolean = false,
    val branch: String = "",
    val workingDir: String = "",
    val statusShort: String = "",
    val diffStat: String = "",
    val unifiedDiff: String = "",
    val truncated: Boolean = false,
    val error: String? = null
)

@Serializable
data class DirectoryEntry(
    val name: String = "",
    val path: String = ""
)

@Serializable
data class DirectoryBrowseResult(
    val currentPath: String = "",
    val parentPath: String? = null,
    val directories: List<DirectoryEntry> = emptyList()
)

@Serializable
data class AntigravityDesktopSession(
    val conversationId: String = "",
    val title: String = "",
    val workspace: String? = null,
    val updatedLocal: String = ""
)

@Serializable
data class SseAgentLogPayload(
    val sessionId: String = "",
    val coalesced: Boolean = false,
    val log: AgentLogEntry? = null
)

@Serializable
data class SseAgentSessionPayload(
    val sessionId: String = "",
    val session: AgentSessionSummary? = null
)
