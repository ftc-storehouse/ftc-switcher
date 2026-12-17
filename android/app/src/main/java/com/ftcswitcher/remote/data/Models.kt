package com.ftcswitcher.remote.data

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import java.net.URI
import java.net.URLDecoder
import java.nio.ByteBuffer
import java.nio.ByteOrder

val FtcJson = Json {
    ignoreUnknownKeys = true
    isLenient = true
    coerceInputValues = true
    encodeDefaults = true
}

enum class RouteMode(val code: String, val label: String) {
    AUTO_LAN_FIRST("auto", "四级自动择优"),
    LAN_ONLY("lan", "仅局域网直连"),
    VPN_ONLY("vpn", "仅 Tailscale / ZeroTier"),
    P2P_ONLY("p2p", "仅 P2P / TURN"),
    TUNNEL_ONLY("tunnel", "仅固定域名 443 WSS");

    companion object {
        fun fromCode(code: String?): RouteMode = entries.firstOrNull { it.code == code } ?: AUTO_LAN_FIRST
    }
}

enum class ActiveRouteKind(val label: String, val tier: Int) {
    NONE("未连接", 0),
    LAN("T1 局域网", 1),
    VPN("T2 虚拟内网", 2),
    P2P("T3 P2P 直连", 3),
    TURN("T3 TURN 中继", 3),
    TUNNEL("T4 固定 443 WSS", 4)
}

data class ParsedQrPayload(
    val baseUrl: String,
    val pairCode: String = "",
    val sessionId: String? = null,
    val hostId: String = "",
    val hostName: String = "",
    val hostPublicKey: String = "",
    val lanUrl: String = "",
    val vpnUrls: List<String> = emptyList(),
    val signalingUrl: String = "",
    val turnUrl: String = "",
    val publicUrl: String = "",
    val discoveryUdpPort: Int = 38790
)

object QrPayloadParser {
    fun normalizeBaseUrl(raw: String): String {
        val trimmed = raw.trim().trimEnd('/')
        if (trimmed.isEmpty()) return ""
        val withScheme = if (trimmed.startsWith("http://", ignoreCase = true) || trimmed.startsWith("https://", ignoreCase = true)) {
            trimmed
        } else if (trimmed.startsWith("ws://", ignoreCase = true)) {
            "http://" + trimmed.substring(5)
        } else if (trimmed.startsWith("wss://", ignoreCase = true)) {
            "https://" + trimmed.substring(6)
        } else if (trimmed.startsWith("192.168.") || trimmed.startsWith("10.") || trimmed.startsWith("127.") ||
            trimmed.startsWith("172.") || trimmed.startsWith("100.") || trimmed.contains(":879")
        ) {
            "http://$trimmed"
        } else {
            "https://$trimmed"
        }
        return withScheme.trimEnd('/')
    }

    fun isLanUrl(url: String): Boolean {
        val host = extractHost(url) ?: return false
        if (host == "localhost" || host == "127.0.0.1" || host.endsWith(".local")) return true
        if (host.startsWith("192.168.") || host.startsWith("10.")) return true
        val parts = host.split('.')
        if (parts.size == 4 && parts[0] == "172") {
            val second = parts[1].toIntOrNull() ?: return false
            return second in 16..31
        }
        return false
    }

    fun isVpnMeshUrl(url: String): Boolean {
        val host = extractHost(url) ?: return false
        val parts = host.split('.')
        if (parts.size == 4 && parts[0] == "100") {
            val second = parts[1].toIntOrNull() ?: return false
            if (second in 64..127) return true
        }
        return host.endsWith(".ts.net")
    }

    private fun extractHost(url: String): String? = try {
        URI(normalizeBaseUrl(url)).host?.lowercase()
    } catch (_: Exception) {
        null
    }

    fun parse(rawInput: String): ParsedQrPayload? {
        val trimmed = rawInput.trim()
        if (trimmed.isEmpty()) return null

        if (trimmed.startsWith("ftcremote://", ignoreCase = true)) {
            val uri = try { URI(trimmed) } catch (_: Exception) { return null }
            val query = parseQuery(uri.rawQuery)
            val pair = query["pair"] ?: query["code"] ?: ""
            val sess = query["session"]
            val lan = normalizeBaseUrl(query["lan"] ?: "")
            val vpn = (query["vpn"] ?: "")
                .split(',')
                .map { normalizeBaseUrl(it) }
                .filter { it.isNotBlank() }
            val pub = normalizeBaseUrl(query["public"] ?: "")
            val legacyUrl = normalizeBaseUrl(query["url"] ?: "")
            val signal = (query["signal"] ?: "").trim()
            val turn = (query["turn"] ?: "").trim()
            val udp = query["udp"]?.toIntOrNull() ?: 38790

            val bestBase = listOf(lan, vpn.firstOrNull() ?: "", pub, legacyUrl).firstOrNull { it.isNotBlank() } ?: ""
            if (bestBase.isBlank() && signal.isBlank()) return null

            val resolvedLan = if (lan.isNotBlank()) lan else if (isLanUrl(legacyUrl)) legacyUrl else ""
            val resolvedPub = if (pub.isNotBlank()) pub else if (!isLanUrl(legacyUrl) && !isVpnMeshUrl(legacyUrl)) legacyUrl else ""
            return ParsedQrPayload(
                baseUrl = bestBase,
                pairCode = pair,
                sessionId = sess,
                hostId = query["hostId"] ?: "",
                hostName = query["hostName"] ?: "",
                hostPublicKey = query["pub"] ?: "",
                lanUrl = resolvedLan,
                vpnUrls = vpn,
                signalingUrl = signal,
                turnUrl = turn,
                publicUrl = resolvedPub,
                discoveryUdpPort = udp
            )
        }

        val normalized = normalizeBaseUrl(trimmed)
        val uri = try { URI(normalized) } catch (_: Exception) { return null }
        val host = uri.host ?: return null
        val portPart = if (uri.port > 0) ":${uri.port}" else ""
        val base = "${uri.scheme}://$host$portPart"
        val query = parseQuery(uri.rawQuery)
        val pair = query["pair"] ?: query["code"] ?: ""
        val sess = query["session"]
        return ParsedQrPayload(
            baseUrl = base,
            pairCode = pair,
            sessionId = sess,
            lanUrl = if (isLanUrl(base)) base else "",
            vpnUrls = if (isVpnMeshUrl(base)) listOf(base) else emptyList(),
            publicUrl = if (!isLanUrl(base) && !isVpnMeshUrl(base)) base else ""
        )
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

// ==================== Binary Video Frame (FTV1 24-byte header) ====================

data class VideoFramePacket(
    val flags: Int,
    val codec: Int, // 1 = H.264 Annex-B, 2 = JPEG fallback
    val targetFps: Int,
    val width: Int,
    val height: Int,
    val seq: Long,
    val timestampUs: Long,
    val payload: ByteArray
) {
    val isKeyFrame: Boolean get() = (flags and 0x01) != 0
    val isPrivacyWindow: Boolean get() = (flags and 0x02) != 0
}

object VideoFrameParser {
    const val HEADER_SIZE = 24
    const val CODEC_H264 = 1
    const val CODEC_JPEG = 2

    fun parse(raw: ByteArray): VideoFramePacket? {
        if (raw.size <= HEADER_SIZE) return null
        if (raw[0] != 'F'.code.toByte() || raw[1] != 'T'.code.toByte() ||
            raw[2] != 'V'.code.toByte() || raw[3] != '1'.code.toByte()
        ) return null
        val bb = ByteBuffer.wrap(raw, 4, HEADER_SIZE - 4).order(ByteOrder.LITTLE_ENDIAN)
        val flags = bb.get().toInt() and 0xFF
        val codec = bb.get().toInt() and 0xFF
        val fps = bb.short.toInt() and 0xFFFF
        val width = bb.short.toInt() and 0xFFFF
        val height = bb.short.toInt() and 0xFFFF
        val seq = bb.int.toLong() and 0xFFFFFFFFL
        val tsUs = bb.long
        val payload = raw.copyOfRange(HEADER_SIZE, raw.size)
        return VideoFramePacket(flags, codec, fps, width, height, seq, tsUs, payload)
    }
}

// ==================== API & WebSocket Serializable Models ====================

@Serializable
data class VpnEndpointInfo(
    val kind: String = "",
    val interfaceName: String = "",
    val ipAddress: String = "",
    val baseUrl: String = ""
)

@Serializable
data class RouteTopology(
    val hostId: String = "",
    val hostName: String = "",
    val hostPublicKey: String = "",
    val hostFingerprint: String = "",
    val port: Int = 8790,
    val lanIp: String? = null,
    val lanUrl: String? = null,
    val vpnEndpoints: List<VpnEndpointInfo> = emptyList(),
    val signalingUrl: String? = null,
    val stunServers: List<String> = emptyList(),
    val turnUrl: String? = null,
    val turnUsername: String? = null,
    val turnConfigured: Boolean = false,
    val namedTunnelUrl: String? = null,
    val namedTunnelActive: Boolean = false,
    val discoveryUdpPort: Int = 38790
)

@Serializable
data class PairRequest(
    val code: String,
    val deviceName: String,
    val publicKey: String = ""
)

@Serializable
data class PairResponse(
    val success: Boolean = false,
    val token: String = "",
    val deviceId: String = "",
    val label: String = "",
    val ed25519Enabled: Boolean = false,
    val hostId: String = "",
    val hostName: String = "",
    val hostPubKey: String = "",
    val hostFingerprint: String = "",
    val serverTs: Long = 0L,
    val topology: RouteTopology? = null,
    val message: String? = null
)

@Serializable
data class AuthMeResponse(
    val ok: Boolean = false,
    val deviceId: String = "",
    val label: String = "",
    val ed25519: Boolean = false,
    val publicUrl: String? = null,
    val lanUrl: String? = null,
    val topology: RouteTopology? = null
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
data class RemoteInfo(
    val version: String = "3.4.0",
    val hostId: String = "",
    val hostName: String = "",
    val hostFingerprint: String = "",
    val port: Int = 8790,
    val publicUrl: String? = null,
    val lanUrl: String? = null,
    val vpnUrls: List<VpnEndpointInfo> = emptyList(),
    val signalingUrl: String? = null,
    val signalingConnected: Boolean = false,
    val turnConfigured: Boolean = false,
    val wsClients: Int = 0,
    val activePtys: Int = 0,
    val isStreaming: Boolean = false,
    val pairedDeviceCount: Int = 0,
    val notifyConfigured: Boolean = false,
    val notifyChannel: String = ""
)

@Serializable
data class CompanionInfo(
    val characterName: String = "",
    val portraitId: String = ""
)

@Serializable
data class CloudSyncInfo(
    val signedIn: Boolean = false,
    val email: String? = null,
    val syncAccounts: Boolean = false,
    val isRunning: Boolean = false,
    val lastSyncUtc: String? = null,
    val lastSummary: String? = null
)

@Serializable
data class QuotaInfo(
    val fiveHourRemainingPercent: Double? = null,
    val weeklyRemainingPercent: Double? = null,
    val geminiWeeklyRemainingPercent: Double? = null,
    val claudeWeeklyRemainingPercent: Double? = null,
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
    val fiveHourRemainingPercent: Double? = null,
    val geminiWeeklyRemainingPercent: Double? = null,
    val claudeWeeklyRemainingPercent: Double? = null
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
    val statusText: String = "",
    val selectedAccountKey: String? = null
)

@Serializable
data class CodexSavedAccount(
    val accountKey: String = "",
    val displayLabel: String = "",
    val email: String? = null,
    val isSelected: Boolean = false,
    val fiveHourRemainingPercent: Double? = null,
    val weeklyRemainingPercent: Double? = null
)

@Serializable
data class CodexGatewayItem(
    val providerId: String = "",
    val displayName: String = "",
    val baseUrl: String = "",
    val statusText: String = ""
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
    val cacheHitRatePercent: Double = 0.0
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
    val bindingSummary: String = "",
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
    val kind: String = "system",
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
    val model: String? = null,
    val initialPrompt: String? = null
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
data class DirectoryEntry(val name: String = "", val path: String = "")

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
data class PtySessionSummary(
    val ptyId: String = "",
    val title: String = "",
    val shell: String = "",
    val workingDir: String = "",
    val cols: Int = 100,
    val rows: Int = 30,
    val isAlive: Boolean = true,
    val pid: Int = 0,
    val createdUtc: String = ""
)

@Serializable
data class PendingApprovalItem(
    val approvalId: String = "",
    val title: String = "",
    val summary: String = "",
    val source: String = "agent",
    val sessionId: String? = null,
    val ptyId: String? = null,
    val createdUtc: String = "",
    val resolved: Boolean = false,
    val resolution: String? = null
)

@Serializable
data class StreamableWindowInfo(
    val hwnd: Long = 0,
    val title: String = "",
    val processName: String = "",
    val width: Int = 0,
    val height: Int = 0,
    val isAiIde: Boolean = false
)

@Serializable
data class ScreenStreamStats(
    val isStreaming: Boolean = false,
    val mode: String = "desktop",
    val targetHwnd: Long = 0,
    val captureBackend: String = "",
    val encoderBackend: String = "",
    val codec: Int = 1,
    val width: Int = 0,
    val height: Int = 0,
    val actualFps: Double = 0.0,
    val bitrateKbps: Int = 2500,
    val framesSent: Long = 0
)

@Serializable
data class StreamWindowsResponse(
    val windows: List<StreamableWindowInfo> = emptyList(),
    val stats: ScreenStreamStats? = null
)

@Serializable
data class ClipboardResponse(
    val success: Boolean = false,
    val text: String = "",
    val message: String = ""
)

@Serializable
data class ImageTransferResult(
    val success: Boolean = false,
    val message: String = "",
    val savedPath: String? = null,
    val copiedToClipboard: Boolean = false,
    val sizeBytes: Int = 0
)

@Serializable
data class RemoteState(
    val timestampUtc: String = "",
    val remoteInfo: RemoteInfo = RemoteInfo(),
    val companion: CompanionInfo = CompanionInfo(),
    val cloudSync: CloudSyncInfo = CloudSyncInfo(),
    val antigravity: AntigravityState = AntigravityState(),
    val codex: CodexState = CodexState(),
    val tokenUsage: TokenUsageState = TokenUsageState(),
    val multiInstances: List<MultiInstanceItem> = emptyList(),
    val agentClis: List<AgentCliInfo> = emptyList(),
    val agentSessions: List<AgentSessionSummary> = emptyList(),
    val ptySessions: List<PtySessionSummary> = emptyList(),
    val pendingApprovals: List<PendingApprovalItem> = emptyList(),
    val antigravityDesktopSessions: List<AntigravityDesktopSession> = emptyList(),
    val recentWorkspaces: List<String> = emptyList()
)

@Serializable
data class SseAgentLogPayload(
    val sessionId: String = "",
    val coalesced: Boolean = false,
    val log: AgentLogEntry = AgentLogEntry()
)

@Serializable
data class SseAgentSessionPayload(
    val sessionId: String = "",
    val session: AgentSessionSummary? = null
)
