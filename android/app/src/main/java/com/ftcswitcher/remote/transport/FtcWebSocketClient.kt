package com.ftcswitcher.remote.transport

import com.ftcswitcher.remote.crypto.Ed25519Crypto
import com.ftcswitcher.remote.data.*
import kotlinx.coroutines.*
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.flow.*
import kotlinx.serialization.json.*
import okhttp3.*
import okio.ByteString
import java.util.concurrent.TimeUnit

sealed class WsEvent {
    data class Connected(val routeKind: ActiveRouteKind, val baseUrl: String, val latencyMs: Long, val topology: RouteTopology?) : WsEvent()
    data class Disconnected(val reason: String) : WsEvent()
    data object Unauthorized : WsEvent()
    data object StateChanged : WsEvent()
    data class AgentLog(val sessionId: String, val coalesced: Boolean, val log: AgentLogEntry) : WsEvent()
    data class AgentSession(val sessionId: String, val session: AgentSessionSummary?) : WsEvent()
    data class AgentFinished(val sessionId: String, val session: AgentSessionSummary?) : WsEvent()
    data class AgentCompletedAlert(val sessionId: String, val title: String, val succeeded: Boolean, val summary: String) : WsEvent()
    data class ApprovalRequest(val approval: PendingApprovalItem) : WsEvent()
    data class ApprovalResolved(val approvalId: String, val action: String, val success: Boolean, val message: String) : WsEvent()
    data class CompanionEvent(val state: String, val text: String) : WsEvent()
    data class PtyOpened(val success: Boolean, val message: String, val session: PtySessionSummary?, val scrollback: String) : WsEvent()
    data class PtyOutput(val ptyId: String, val data: String, val seq: Long) : WsEvent()
    data class PtyExit(val ptyId: String, val exitCode: Int) : WsEvent()
    data class PtyScrollback(val ptyId: String, val data: String) : WsEvent()
    data class PtySnapshot(val payload: PtySnapshotPayload) : WsEvent()
    data class AuthScopesList(val payload: AuthScopesListPayload) : WsEvent()
    data class AuthScopeIssued(val payload: AuthScopeIssuedPayload) : WsEvent()
    data class AuthScopeRevoked(val payload: AuthScopeRevokedPayload) : WsEvent()
    data class VirtualDisplayStatus(val payload: VirtualDisplayStatusPayload) : WsEvent()
    data class VirtualDisplayEmergencyRestore(val payload: VirtualDisplayEmergencyRestorePayload) : WsEvent()
    data class StreamTransportStatus(val payload: StreamTransportStatusPayload) : WsEvent()
    data class StreamStats(val stats: ScreenStreamStats) : WsEvent()
    data class StreamWindows(val windows: List<StreamableWindowInfo>) : WsEvent()
    data class ClipboardData(val success: Boolean, val text: String, val message: String) : WsEvent()
    data class ActionResult(val action: String, val success: Boolean, val message: String) : WsEvent()
}

/**
 * Full-Duplex 4-Tier Realtime Client:
 * - Auto-selects optimal transport: T1 LAN WS -> T2 Tailscale/ZeroTier WS -> T3 WebRTC ICE/STUN P2P / TURN -> T4 Fixed Named Tunnel 443 WSS.
 * - Mutual Ed25519 challenge-response authentication (lifelong pairing across Wi-Fi / 5G switches).
 * - Carries JSON control/ConPTY/approvals/clipboard + binary 60fps H.264 FTV1 video stream (bounded drop-oldest buffer).
 */
class FtcWebSocketClient(
    private val apiClient: FtcApiClient,
    private val configProvider: () -> SavedConnectionConfig,
    private val onTopologyLearned: (RouteTopology) -> Unit = {}
) {
    private val wsHttp = OkHttpClient.Builder()
        .connectTimeout(6, TimeUnit.SECONDS)
        .readTimeout(0, TimeUnit.SECONDS)
        .writeTimeout(15, TimeUnit.SECONDS)
        .pingInterval(15, TimeUnit.SECONDS)
        .build()

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val _events = MutableSharedFlow<WsEvent>(extraBufferCapacity = 256, onBufferOverflow = BufferOverflow.DROP_OLDEST)
    val events: SharedFlow<WsEvent> = _events.asSharedFlow()

    private val _videoFrames = MutableSharedFlow<VideoFramePacket>(extraBufferCapacity = 4, onBufferOverflow = BufferOverflow.DROP_OLDEST)
    val videoFrames: SharedFlow<VideoFramePacket> = _videoFrames.asSharedFlow()

    private val _isConnected = MutableStateFlow(false)
    val isConnected: StateFlow<Boolean> = _isConnected.asStateFlow()

    private val _activeRoute = MutableStateFlow(ActiveRouteKind.NONE)
    val activeRoute: StateFlow<ActiveRouteKind> = _activeRoute.asStateFlow()

    private val _rttMs = MutableStateFlow(-1L)
    val rttMs: StateFlow<Long> = _rttMs.asStateFlow()

    private var webSocket: WebSocket? = null
    private var p2pClient: IceP2pClient? = null
    private var connectJob: Job? = null
    private var pingJob: Job? = null
    @Volatile private var started = false
    @Volatile private var reconnectDelayMs = 1200L
    @Volatile private var currentBaseUrl = ""
    @Volatile private var usingP2pTransport = false

    @Synchronized
    fun start() {
        if (started) return
        started = true
        reconnectDelayMs = 1200L
        connectNow(forceRouteProbe = true)
    }

    @Synchronized
    fun restart() {
        stop()
        start()
    }

    /** Called by Android ConnectivityManager.NetworkCallback on Wi-Fi <-> 5G switch for instant route re-optimization. */
    @Synchronized
    fun onNetworkChanged() {
        if (!started) return
        reconnectDelayMs = 800L
        connectNow(forceRouteProbe = true)
    }

    @Synchronized
    fun stop() {
        started = false
        connectJob?.cancel(); connectJob = null
        pingJob?.cancel(); pingJob = null
        try { webSocket?.close(1000, "client_stop") } catch (_: Exception) {}
        webSocket = null
        p2pClient?.close(); p2pClient = null
        usingP2pTransport = false
        _isConnected.value = false
        _activeRoute.value = ActiveRouteKind.NONE
    }

    private fun connectNow(forceRouteProbe: Boolean) {
        connectJob?.cancel()
        pingJob?.cancel()
        try { webSocket?.cancel() } catch (_: Exception) {}
        webSocket = null
        p2pClient?.close()
        usingP2pTransport = false

        connectJob = scope.launch {
            val cfg = configProvider()
            if (!cfg.isPaired) {
                _isConnected.value = false
                return@launch
            }

            // Tier 1 (LAN) & Tier 2 (Tailscale/ZeroTier) first
            val resolved = if (forceRouteProbe || apiClient.activeBaseUrl.isBlank()) {
                apiClient.resolveBestRoute(cfg)
            } else {
                RouteResolution(apiClient.activeBaseUrl, apiClient.activeRouteKind, apiClient.lastLatencyMs)
            }

            val directLanOrVpn = resolved != null && (resolved.kind == ActiveRouteKind.LAN || resolved.kind == ActiveRouteKind.VPN) && resolved.latencyMs > 0
            if (directLanOrVpn) {
                openWebSocket(cfg, resolved!!.baseUrl, resolved.kind, resolved.latencyMs)
                return@launch
            }

            // Tier 3: Try WebRTC ICE/STUN UDP P2P -> auto TURN relay before falling back to Tier 4 Named Tunnel
            if ((cfg.routeMode == RouteMode.AUTO_LAN_FIRST || cfg.routeMode == RouteMode.P2P_ONLY) && cfg.signalingUrl.isNotBlank()) {
                val p2p = IceP2pClient(
                    httpClient = wsHttp,
                    onControlText = { text -> handleIncomingJson(text, cfg, null, _activeRoute.value) },
                    onVideoBinary = { bytes -> VideoFrameParser.parse(bytes)?.let { _videoFrames.tryEmit(it) } },
                    onStateChanged = { ok, kind, ms ->
                        _isConnected.value = ok
                        _activeRoute.value = kind
                        _rttMs.value = ms
                        if (ok) _events.tryEmit(WsEvent.Connected(kind, cfg.signalingUrl, ms, null))
                    }
                )
                p2pClient = p2p
                if (p2p.connect(cfg)) {
                    usingP2pTransport = true
                    reconnectDelayMs = 1200L
                    startPingLoop()
                    return@launch
                }
                p2p.close()
                p2pClient = null
            }

            // Tier 4: Fixed Cloudflare Named Tunnel (443 WSS) or best available HTTP endpoint
            val targetBase = resolved?.baseUrl?.takeIf { it.isNotBlank() }
                ?: apiClient.candidateUrls(cfg).lastOrNull()?.first
                ?: return@launch
            val targetKind = resolved?.kind ?: ActiveRouteKind.TUNNEL
            openWebSocket(cfg, targetBase, targetKind, resolved?.latencyMs ?: -1L)
        }
    }

    private fun openWebSocket(cfg: SavedConnectionConfig, baseUrl: String, routeKind: ActiveRouteKind, initialLatencyMs: Long) {
        currentBaseUrl = baseUrl
        val wsUrl = baseUrl.replace("https://", "wss://", true).replace("http://", "ws://", true) + "/ws"
        val reqBuilder = Request.Builder().url(wsUrl)
        // Use interactive mutual Ed25519 challenge-response when paired with v3.4 host (hostPublicKey present);
        // attach Bearer header for pre-v3.4 legacy PC compatibility.
        val hostSupportsEd25519 = cfg.hasEd25519Identity && cfg.hostPublicKeyB64.isNotBlank()
        if (!hostSupportsEd25519 && cfg.token.isNotBlank()) {
            reqBuilder.header("Authorization", "Bearer ${cfg.token}")
        }

        webSocket = wsHttp.newWebSocket(reqBuilder.build(), object : WebSocketListener() {
            override fun onOpen(webSocket: WebSocket, response: Response) {
                if (initialLatencyMs > 0) _rttMs.value = initialLatencyMs
            }

            override fun onMessage(webSocket: WebSocket, text: String) {
                handleIncomingJson(text, cfg, webSocket, routeKind)
            }

            override fun onMessage(webSocket: WebSocket, bytes: ByteString) {
                VideoFrameParser.parse(bytes.toByteArray())?.let { _videoFrames.tryEmit(it) }
            }

            override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
                _isConnected.value = false
                pingJob?.cancel()
                _events.tryEmit(WsEvent.Disconnected(reason.ifBlank { "closed($code)" }))
                scheduleReconnect()
            }

            override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                _isConnected.value = false
                pingJob?.cancel()
                val code = response?.code ?: 0
                if (code == 401) {
                    if (!hostSupportsEd25519) {
                        // Older PC (< v3.4) does not support /ws: keep REST session alive instead of wiping pairing!
                        _events.tryEmit(WsEvent.Disconnected("legacy_pc_no_ws"))
                        return
                    }
                    started = false
                    _events.tryEmit(WsEvent.Unauthorized)
                    return
                }
                if (code == 404 && !hostSupportsEd25519) {
                    _events.tryEmit(WsEvent.Disconnected("legacy_pc_no_ws"))
                    return
                }
                _events.tryEmit(WsEvent.Disconnected(t.message ?: "ws_error"))
                scheduleReconnect()
            }
        })
    }

    private fun handleIncomingJson(text: String, cfg: SavedConnectionConfig, ws: WebSocket?, routeKind: ActiveRouteKind) {
        val root = try { FtcJson.parseToJsonElement(text).jsonObject } catch (_: Exception) { return }
        val type = root["type"]?.jsonPrimitive?.contentOrNull ?: return
        val data = root["data"]?.let { if (it is JsonObject) it else root } ?: root

        when (type) {
            "auth_challenge" -> {
                val nonce = data["nonce"]?.jsonPrimitive?.contentOrNull ?: ""
                val hostId = data["hostId"]?.jsonPrimitive?.contentOrNull ?: cfg.hostId
                val serverTs = data["ts"]?.jsonPrimitive?.longOrNull ?: 0L
                if (serverTs > 0L) apiClient.updateServerClockOffset(serverTs)
                // Echo server challenge timestamp so Ed25519 handshake succeeds even if phone/PC clocks differ!
                val ts = if (serverTs > 0L) serverTs else ((System.currentTimeMillis() / 1000L) + apiClient.serverClockOffsetSec)
                val seed = Ed25519Crypto.decodeBase64Key(cfg.devicePrivateSeedB64, 32)
                if (seed != null && cfg.deviceId.isNotBlank()) {
                    val payload = Ed25519Crypto.buildAuthPayload("client_ws", hostId, cfg.deviceId, nonce, ts)
                    val sig = Ed25519Crypto.signUtf8Base64Url(seed, payload)
                    val resp = buildJsonObject {
                        put("type", "auth_response")
                        put("data", buildJsonObject {
                            put("deviceId", cfg.deviceId)
                            put("ts", ts)
                            put("sig", sig)
                            if (cfg.hostPublicKeyB64.isBlank() && cfg.token.isNotBlank()) {
                                put("token", cfg.token)
                            }
                        })
                    }
                    ws?.send(resp.toString())
                } else if (cfg.token.isNotBlank()) {
                    val resp = buildJsonObject {
                        put("type", "auth_response")
                        put("data", buildJsonObject { put("token", cfg.token) })
                    }
                    ws?.send(resp.toString())
                }
            }

            "auth_ok" -> {
                val topo = data["topology"]?.let { runCatching { FtcJson.decodeFromJsonElement<RouteTopology>(it) }.getOrNull() }
                if (topo != null) onTopologyLearned(topo)
                _isConnected.value = true
                _activeRoute.value = routeKind
                reconnectDelayMs = 1200L
                _events.tryEmit(WsEvent.Connected(routeKind, currentBaseUrl, _rttMs.value, topo))
                data["pendingApprovals"]?.jsonArray?.forEach { el ->
                    runCatching { FtcJson.decodeFromJsonElement<PendingApprovalItem>(el) }.getOrNull()
                        ?.let { _events.tryEmit(WsEvent.ApprovalRequest(it)) }
                }
                startPingLoop()
            }

            "auth_error" -> {
                started = false
                _isConnected.value = false
                _events.tryEmit(WsEvent.Unauthorized)
            }

            "pong" -> {
                val clientTs = data["clientTs"]?.jsonPrimitive?.longOrNull ?: 0L
                if (clientTs > 0) {
                    _rttMs.value = (System.currentTimeMillis() - clientTs).coerceAtLeast(1L)
                }
            }

            "state_changed" -> _events.tryEmit(WsEvent.StateChanged)

            "agent_log" -> {
                runCatching { FtcJson.decodeFromJsonElement<SseAgentLogPayload>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.AgentLog(it.sessionId, it.coalesced, it.log))
                }
            }

            "agent_session" -> {
                runCatching { FtcJson.decodeFromJsonElement<SseAgentSessionPayload>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.AgentSession(it.sessionId, it.session))
                }
            }

            "agent_finished" -> {
                runCatching { FtcJson.decodeFromJsonElement<SseAgentSessionPayload>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.AgentFinished(it.sessionId, it.session))
                }
            }

            "agent_completed_alert" -> {
                _events.tryEmit(
                    WsEvent.AgentCompletedAlert(
                        sessionId = data["sessionId"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        title = data["title"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        succeeded = data["succeeded"]?.jsonPrimitive?.booleanOrNull ?: true,
                        summary = data["summary"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    )
                )
            }

            "approval_request" -> {
                runCatching { FtcJson.decodeFromJsonElement<PendingApprovalItem>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.ApprovalRequest(it))
                }
            }

            "approval_resolved" -> {
                _events.tryEmit(
                    WsEvent.ApprovalResolved(
                        approvalId = data["approvalId"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        action = data["action"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        success = data["success"]?.jsonPrimitive?.booleanOrNull ?: true,
                        message = data["message"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    )
                )
            }

            "companion_event" -> {
                _events.tryEmit(
                    WsEvent.CompanionEvent(
                        state = data["state"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        text = data["text"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    )
                )
            }

            "pty_opened" -> {
                val sess = data["session"]?.let { runCatching { FtcJson.decodeFromJsonElement<PtySessionSummary>(it) }.getOrNull() }
                _events.tryEmit(
                    WsEvent.PtyOpened(
                        success = data["success"]?.jsonPrimitive?.booleanOrNull ?: false,
                        message = data["message"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        session = sess,
                        scrollback = data["scrollback"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    )
                )
            }

            "pty_output" -> {
                _events.tryEmit(
                    WsEvent.PtyOutput(
                        ptyId = data["ptyId"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        data = data["data"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        seq = data["seq"]?.jsonPrimitive?.longOrNull ?: 0L
                    )
                )
            }

            "pty_scrollback" -> {
                _events.tryEmit(
                    WsEvent.PtyScrollback(
                        ptyId = data["ptyId"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        data = data["data"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    )
                )
            }

            "pty_exit" -> {
                _events.tryEmit(
                    WsEvent.PtyExit(
                        ptyId = data["ptyId"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        exitCode = data["exitCode"]?.jsonPrimitive?.intOrNull ?: 0
                    )
                )
            }

            "pty_snapshot" -> {
                runCatching { FtcJson.decodeFromJsonElement<PtySnapshotPayload>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.PtySnapshot(it))
                }
            }

            "auth_scopes_list" -> {
                runCatching { FtcJson.decodeFromJsonElement<AuthScopesListPayload>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.AuthScopesList(it))
                }
            }

            "auth_scope_issued" -> {
                runCatching { FtcJson.decodeFromJsonElement<AuthScopeIssuedPayload>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.AuthScopeIssued(it))
                }
            }

            "auth_scope_revoked" -> {
                runCatching { FtcJson.decodeFromJsonElement<AuthScopeRevokedPayload>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.AuthScopeRevoked(it))
                }
            }

            "vdisplay_status" -> {
                runCatching { FtcJson.decodeFromJsonElement<VirtualDisplayStatusPayload>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.VirtualDisplayStatus(it))
                }
            }

            "vdisplay_emergency_restore" -> {
                runCatching { FtcJson.decodeFromJsonElement<VirtualDisplayEmergencyRestorePayload>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.VirtualDisplayEmergencyRestore(it))
                }
            }

            "stream_transport_status" -> {
                runCatching { FtcJson.decodeFromJsonElement<StreamTransportStatusPayload>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.StreamTransportStatus(it))
                }
            }

            "stream_stats" -> {
                runCatching { FtcJson.decodeFromJsonElement<ScreenStreamStats>(data) }.getOrNull()?.let {
                    _events.tryEmit(WsEvent.StreamStats(it))
                }
            }

            "stream_windows" -> {
                val wins = data["windows"]?.jsonArray?.mapNotNull {
                    runCatching { FtcJson.decodeFromJsonElement<StreamableWindowInfo>(it) }.getOrNull()
                } ?: emptyList()
                _events.tryEmit(WsEvent.StreamWindows(wins))
            }

            "clipboard_data" -> {
                _events.tryEmit(
                    WsEvent.ClipboardData(
                        success = data["success"]?.jsonPrimitive?.booleanOrNull ?: false,
                        text = data["text"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        message = data["message"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    )
                )
            }

            "action_result" -> {
                _events.tryEmit(
                    WsEvent.ActionResult(
                        action = data["action"]?.jsonPrimitive?.contentOrNull.orEmpty(),
                        success = data["success"]?.jsonPrimitive?.booleanOrNull ?: false,
                        message = data["message"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    )
                )
            }
        }
    }

    private fun startPingLoop() {
        pingJob?.cancel()
        pingJob = scope.launch {
            while (isActive && _isConnected.value) {
                sendCommand("ping", buildJsonObject { put("clientTs", System.currentTimeMillis()) })
                delay(5000L)
            }
        }
    }

    private fun scheduleReconnect() {
        if (!started) return
        val delayMs = reconnectDelayMs
        reconnectDelayMs = (reconnectDelayMs * 2).coerceAtMost(8000L)
        connectJob?.cancel()
        connectJob = scope.launch {
            delay(delayMs)
            if (started) connectNow(forceRouteProbe = true)
        }
    }

    // ==================== Full-Duplex Outbound Control Commands ====================

    fun sendCommand(type: String, data: JsonObject = buildJsonObject {}): Boolean {
        val payload = buildJsonObject {
            put("type", type)
            put("data", data)
        }.toString()
        if (usingP2pTransport && p2pClient?.isConnected == true) {
            p2pClient?.sendControlJson(payload)
            return true
        }
        return webSocket?.send(payload) == true
    }

    fun sendPtyOpen(workingDir: String? = null, shell: String? = null, cols: Int = 92, rows: Int = 28) =
        sendCommand("pty_open", buildJsonObject {
            if (!workingDir.isNullOrBlank()) put("workingDir", workingDir)
            if (!shell.isNullOrBlank()) put("shell", shell)
            put("cols", cols)
            put("rows", rows)
        })

    fun sendPtyAttach(ptyId: String) = sendCommand("pty_attach", buildJsonObject { put("ptyId", ptyId) })
    fun sendPtySnapshot(ptyId: String) = sendCommand("pty_snapshot", buildJsonObject { put("ptyId", ptyId) })
    fun sendPtyInput(ptyId: String, data: String) = sendCommand("pty_input", buildJsonObject { put("ptyId", ptyId); put("data", data) })
    fun sendPtyResize(ptyId: String, cols: Int, rows: Int) = sendCommand("pty_resize", buildJsonObject { put("ptyId", ptyId); put("cols", cols); put("rows", rows) })
    fun sendPtyClose(ptyId: String) = sendCommand("pty_close", buildJsonObject { put("ptyId", ptyId) })

    // SR-2 / SR-3 Scoped Ed25519 Auth, Virtual Privacy Display & Iroh Transport commands
    fun requestAuthScopesList() = sendCommand("auth_scopes_list")

    fun issueAuthScopeToken(
        scope: String,
        ttlSeconds: Long = 3600L,
        subjectLabel: String? = null,
        subjectPublicKey: String? = null,
        capabilities: Long? = null
    ) = sendCommand("auth_scope_issue", buildJsonObject {
        put("scope", scope)
        put("ttlSeconds", ttlSeconds)
        if (!subjectLabel.isNullOrBlank()) put("subjectLabel", subjectLabel)
        if (!subjectPublicKey.isNullOrBlank()) put("subjectPublicKey", subjectPublicKey)
        if (capabilities != null) put("capabilities", capabilities)
    })

    fun revokeAuthScope(
        scope: String,
        tokenId: String? = null,
        revokeAll: Boolean = false,
        reason: String? = null,
        subjectPublicKey: String? = null
    ) = sendCommand("auth_scope_revoke", buildJsonObject {
        put("scope", scope)
        if (!tokenId.isNullOrBlank()) put("tokenId", tokenId)
        if (revokeAll) put("revokeAll", true)
        if (!reason.isNullOrBlank()) put("reason", reason)
        if (!subjectPublicKey.isNullOrBlank()) put("subjectPublicKey", subjectPublicKey)
    })

    fun requestVirtualDisplayStatus() = sendCommand("vdisplay_status")
    fun triggerVirtualDisplayEmergencyRestore() = sendCommand("vdisplay_emergency_restore")
    fun requestStreamTransportStatus() = sendCommand("stream_transport_status")

    fun sendStreamListWindows() = sendCommand("stream_list_windows")
    fun sendStreamStart(mode: String = "desktop", hwnd: Long = 0L, fps: Int = 60, maxWidth: Int = 1280, bitrateKbps: Int = 2500) =
        sendCommand("stream_start", buildJsonObject {
            put("mode", mode)
            put("hwnd", hwnd)
            put("fps", fps)
            put("maxWidth", maxWidth)
            put("bitrateKbps", bitrateKbps)
        })
    fun sendStreamStop() = sendCommand("stream_stop")
    fun sendStreamKeyFrame() = sendCommand("stream_keyframe")

    fun sendMouseInput(action: String, normX: Double, normY: Double, button: String = "left", wheelDelta: Int = 0) =
        sendCommand("input_mouse", buildJsonObject {
            put("action", action)
            put("x", normX.coerceIn(0.0, 1.0))
            put("y", normY.coerceIn(0.0, 1.0))
            put("button", button)
            if (wheelDelta != 0) put("wheelDelta", wheelDelta)
        })

    fun sendKeyInput(vk: Int, ctrl: Boolean = false, alt: Boolean = false, shift: Boolean = false, win: Boolean = false) =
        sendCommand("input_key", buildJsonObject {
            put("vk", vk)
            if (ctrl) put("ctrl", true)
            if (alt) put("alt", true)
            if (shift) put("shift", true)
            if (win) put("win", true)
        })

    fun sendTextInput(text: String) = sendCommand("input_text", buildJsonObject { put("text", text) })
    fun sendApprovalResponse(approvalId: String, action: String) =
        sendCommand("approval_respond", buildJsonObject { put("approvalId", approvalId); put("action", action) })
    fun sendSwitchAntigravityNext() = sendCommand("switch_ag_next")
    fun sendClipboardPull() = sendCommand("clipboard_pull")
    fun sendClipboardPush(text: String) = sendCommand("clipboard_push", buildJsonObject { put("text", text) })
}
