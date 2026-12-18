package com.ftcswitcher.remote.ui

import android.app.Application
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.os.Build
import android.os.SystemClock
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.ftcswitcher.remote.FtcRemoteApp
import com.ftcswitcher.remote.data.*
import com.ftcswitcher.remote.service.NotificationHelper
import com.ftcswitcher.remote.service.RemoteKeepAliveService
import com.ftcswitcher.remote.terminal.AnsiLine
import com.ftcswitcher.remote.terminal.AnsiTerminalBuffer
import com.ftcswitcher.remote.terminal.LocalEchoPredictor
import com.ftcswitcher.remote.terminal.PredictionStatus
import com.ftcswitcher.remote.transport.LanDiscoveryClient
import com.ftcswitcher.remote.transport.WsEvent
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.*
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

enum class MainTab(val title: String, val icon: String) {
    AGENTS("AI 指挥", "🤖"),
    TERMINAL("真终端", "⌨️"),
    WINDOWS_ACCOUNTS("窗口与账号", "🪟"),
    SETTINGS("连接", "⚙️")
}

data class MainUiState(
    val config: SavedConnectionConfig = SavedConnectionConfig(),
    val isPairing: Boolean = false,
    val pairError: String? = null,
    val isRefreshing: Boolean = false,
    val wsConnected: Boolean = false,
    val activeRoute: ActiveRouteKind = ActiveRouteKind.NONE,
    val activeBaseUrl: String = "",
    val latencyMs: Long = -1L,
    val activeTab: MainTab = MainTab.AGENTS,
    val remoteState: RemoteState? = null,
    // AI Agent Detail
    val activeSessionId: String? = null,
    val sessionDetail: AgentSessionDetail? = null,
    val sessionLogs: List<AgentLogEntry> = emptyList(),
    val optimisticPrompt: String? = null,
    val waitStartElapsedMs: Long? = null,
    val gitDiff: AgentGitDiff? = null,
    val isDiffLoading: Boolean = false,
    val showNewSessionSheet: Boolean = false,
    val preferredNewProvider: String = "fast",
    val isCreatingSession: Boolean = false,
    val browseResult: DirectoryBrowseResult? = null,
    val isBrowsing: Boolean = false,
    // ConPTY Terminal
    val ptySessions: List<PtySessionSummary> = emptyList(),
    val activePtyId: String? = null,
    val terminalLines: List<AnsiLine> = emptyList(),
    val activePtyEpoch: Long = 0L,
    val ptyPredictedEcho: String = "",
    val ptyPredictionStatus: PredictionStatus = PredictionStatus.ACTIVE,
    // Live 60fps Hardware Screen Stream
    val isLiveDesktopOpen: Boolean = false,
    val streamMode: String = "desktop", // "desktop" | "window"
    val streamTargetWindow: StreamableWindowInfo? = null,
    val streamableWindows: List<StreamableWindowInfo> = emptyList(),
    val streamStats: ScreenStreamStats? = null,
    val trackpadMode: Boolean = true,
    // SR-2 / SR-3 Scoped Auth, Virtual Privacy Display & Iroh Transport
    val authScopes: AuthScopesListPayload? = null,
    val issuedTokensByScope: Map<String, ScopedAuthTokenInfo> = emptyMap(),
    val lastIssuedToken: ScopedAuthTokenInfo? = null,
    val virtualDisplayStatus: VirtualDisplayStatusPayload? = null,
    val lastEmergencyRestore: VirtualDisplayEmergencyRestorePayload? = null,
    val streamTransportStatus: StreamTransportStatusPayload? = null,
    // Approvals & Clipboard
    val pendingApprovals: List<PendingApprovalItem> = emptyList(),
    val lastDesktopClipboard: String = "",
    val isUploadingImage: Boolean = false,
    val toastMessage: String? = null
) {
    val isPaired: Boolean get() = config.isPaired
}

class MainViewModel(application: Application) : AndroidViewModel(application) {
    private val app = application as FtcRemoteApp
    private val store = app.store
    private val api = app.apiClient
    private val ws = app.wsClient

    val videoFrames: SharedFlow<VideoFramePacket> get() = ws.videoFrames

    private val _ui = MutableStateFlow(MainUiState(config = store.load()))
    val ui: StateFlow<MainUiState> = _ui.asStateFlow()

    private val ptyBuffers = LinkedHashMap<String, AnsiTerminalBuffer>()
    private val ptyPredictors = LinkedHashMap<String, LocalEchoPredictor>()
    private var pollJob: Job? = null
    private var toastJob: Job? = null
    private var syncInFlight = false

    init {
        observeWebSocket()
        if (_ui.value.isPaired) {
            bootstrapConnectedSession()
        }
    }

    private fun observeWebSocket() {
        viewModelScope.launch {
            ws.rttMs.collect { ms ->
                if (ms > 0) _ui.update { it.copy(latencyMs = ms) }
            }
        }
        viewModelScope.launch {
            ws.events.collect { ev ->
                when (ev) {
                    is WsEvent.Connected -> {
                        _ui.update {
                            it.copy(
                                config = store.load(),
                                wsConnected = true,
                                activeRoute = ev.routeKind,
                                activeBaseUrl = ev.baseUrl,
                                latencyMs = if (ev.latencyMs > 0) ev.latencyMs else it.latencyMs
                            )
                        }
                        refreshState(force = false, silent = true)
                        ws.sendStreamListWindows()
                        ws.requestStreamTransportStatus()
                        ws.requestVirtualDisplayStatus()
                        if (_ui.value.activeTab == MainTab.SETTINGS) {
                            ws.requestAuthScopesList()
                        }
                        _ui.value.activePtyId?.let { activeId ->
                            ws.sendPtySnapshot(activeId)
                        }
                    }

                    is WsEvent.Disconnected -> {
                        _ui.update { it.copy(wsConnected = false) }
                    }

                    is WsEvent.Unauthorized -> {
                        handleUnauthorized("设备 Ed25519 公钥授权已失效，请重新扫码配对")
                    }

                    is WsEvent.StateChanged -> {
                        refreshState(force = false, silent = true)
                    }

                    is WsEvent.AgentSession -> {
                        val updated = ev.session
                        if (updated != null) {
                            _ui.update { cur ->
                                val st = cur.remoteState ?: return@update cur
                                val list = st.agentSessions.toMutableList()
                                val idx = list.indexOfFirst { it.sessionId == updated.sessionId }
                                if (idx >= 0) list[idx] = updated else list.add(0, updated)
                                val nextDetail = if (cur.activeSessionId == updated.sessionId && cur.sessionDetail != null) {
                                    cur.sessionDetail.copy(
                                        status = updated.status,
                                        turnCount = updated.turnCount,
                                        lastSummary = updated.lastSummary,
                                        lastDurationMs = updated.lastDurationMs,
                                        lastFirstTokenMs = updated.lastFirstTokenMs
                                    )
                                } else cur.sessionDetail
                                cur.copy(
                                    remoteState = st.copy(agentSessions = list),
                                    sessionDetail = nextDetail,
                                    waitStartElapsedMs = if (updated.status != "running" && cur.activeSessionId == updated.sessionId) null else cur.waitStartElapsedMs
                                )
                            }
                        }
                    }

                    is WsEvent.AgentFinished -> {
                        refreshState(force = false, silent = true)
                        if (_ui.value.activeSessionId == ev.sessionId) {
                            syncCurrentSession()
                            _ui.update { it.copy(waitStartElapsedMs = null, optimisticPrompt = null) }
                        }
                        if (!_ui.value.config.keepAliveEnabled && _ui.value.activeSessionId != ev.sessionId && ev.session != null) {
                            val title = if (ev.session.status == "completed") "✅ ${ev.session.title} 已完成" else "⚠️ ${ev.session.title} 已结束"
                            NotificationHelper.notifyAgentEvent(app, ev.sessionId, title, ev.session.lastSummary.ifBlank { "点击查看执行详情" })
                        }
                    }

                    is WsEvent.AgentLog -> {
                        if (_ui.value.activeSessionId == ev.sessionId) applyIncomingLog(ev.log)
                    }

                    is WsEvent.ApprovalRequest -> {
                        _ui.update { cur ->
                            val next = (listOf(ev.approval) + cur.pendingApprovals.filterNot { it.approvalId == ev.approval.approvalId }).take(8)
                            cur.copy(pendingApprovals = next)
                        }
                        if (!_ui.value.config.keepAliveEnabled) {
                            NotificationHelper.notifyApprovalRequest(app, ev.approval)
                        }
                    }

                    is WsEvent.ApprovalResolved -> {
                        NotificationHelper.cancelApprovalNotification(app, ev.approvalId)
                        _ui.update { cur ->
                            cur.copy(pendingApprovals = cur.pendingApprovals.filterNot { it.approvalId == ev.approvalId })
                        }
                        if (ev.message.isNotBlank()) showToast(ev.message)
                    }

                    is WsEvent.CompanionEvent -> {
                        if (ev.text.isNotBlank()) showToast("✦ ${ev.text}")
                    }

                    is WsEvent.PtyOpened -> {
                        if (ev.success && ev.session != null) {
                            val buf = ptyBuffers.getOrPut(ev.session.ptyId) { AnsiTerminalBuffer() }
                            val predictor = ptyPredictors.getOrPut(ev.session.ptyId) { LocalEchoPredictor() }
                            if (ev.scrollback.isNotEmpty()) buf.append(ev.scrollback)
                            predictor.observePromptLine(buf.lastLinePlainText())
                            val predSnap = predictor.snapshot()
                            _ui.update { cur ->
                                val nextList = (listOf(ev.session) + cur.ptySessions.filterNot { it.ptyId == ev.session.ptyId })
                                cur.copy(
                                    ptySessions = nextList,
                                    activePtyId = ev.session.ptyId,
                                    terminalLines = buf.snapshot(),
                                    activePtyEpoch = buf.currentStateEpoch,
                                    ptyPredictedEcho = predSnap.pendingText,
                                    ptyPredictionStatus = predSnap.status
                                )
                            }
                            ws.sendPtySnapshot(ev.session.ptyId)
                        } else if (ev.message.isNotBlank()) {
                            showToast(ev.message)
                        }
                    }

                    is WsEvent.PtyOutput -> {
                        val buf = ptyBuffers.getOrPut(ev.ptyId) { AnsiTerminalBuffer() }
                        val predictor = ptyPredictors.getOrPut(ev.ptyId) { LocalEchoPredictor() }
                        buf.append(ev.data)
                        val predSnap = predictor.onServerOutput(ev.data, buf.lastLinePlainText())
                        if (_ui.value.activePtyId == ev.ptyId) {
                            _ui.update {
                                it.copy(
                                    terminalLines = buf.snapshot(),
                                    activePtyEpoch = buf.currentStateEpoch,
                                    ptyPredictedEcho = predSnap.pendingText,
                                    ptyPredictionStatus = predSnap.status
                                )
                            }
                        }
                    }

                    is WsEvent.PtyScrollback -> {
                        val buf = ptyBuffers.getOrPut(ev.ptyId) { AnsiTerminalBuffer() }
                        val predictor = ptyPredictors.getOrPut(ev.ptyId) { LocalEchoPredictor() }
                        if (buf.currentStateEpoch == 0L) {
                            buf.clear()
                            buf.append(ev.data)
                            val predSnap = predictor.onAuthoritativeSnapshot(buf.lastLinePlainText())
                            if (_ui.value.activePtyId == ev.ptyId) {
                                _ui.update {
                                    it.copy(
                                        terminalLines = buf.snapshot(),
                                        activePtyEpoch = buf.currentStateEpoch,
                                        ptyPredictedEcho = predSnap.pendingText,
                                        ptyPredictionStatus = predSnap.status
                                    )
                                }
                            }
                        }
                    }

                    is WsEvent.PtySnapshot -> {
                        val snap = ev.payload
                        if (snap.success && snap.ptyId.isNotBlank()) {
                            val buf = ptyBuffers.getOrPut(snap.ptyId) { AnsiTerminalBuffer() }
                            val predictor = ptyPredictors.getOrPut(snap.ptyId) { LocalEchoPredictor() }
                            val applied = buf.applySnapshot(snap.ansiFrame, snap.stateEpoch)
                            val predSnap = if (applied) {
                                predictor.onAuthoritativeSnapshot(buf.lastLinePlainText())
                            } else {
                                predictor.snapshot()
                            }
                            if (_ui.value.activePtyId == snap.ptyId) {
                                _ui.update {
                                    it.copy(
                                        terminalLines = buf.snapshot(),
                                        activePtyEpoch = buf.currentStateEpoch,
                                        ptyPredictedEcho = predSnap.pendingText,
                                        ptyPredictionStatus = predSnap.status
                                    )
                                }
                            }
                        } else if (!snap.message.isNullOrBlank()) {
                            showToast(snap.message)
                        }
                    }

                    is WsEvent.PtyExit -> {
                        val buf = ptyBuffers.getOrPut(ev.ptyId) { AnsiTerminalBuffer() }
                        val predictor = ptyPredictors.getOrPut(ev.ptyId) { LocalEchoPredictor() }
                        buf.append("\r\n\u001B[33m[进程已退出，exit=${ev.exitCode}]\u001B[0m\r\n")
                        predictor.reset()
                        _ui.update { cur ->
                            val updated = cur.ptySessions.map { if (it.ptyId == ev.ptyId) it.copy(isAlive = false) else it }
                            cur.copy(
                                ptySessions = updated,
                                terminalLines = if (cur.activePtyId == ev.ptyId) buf.snapshot() else cur.terminalLines,
                                ptyPredictedEcho = if (cur.activePtyId == ev.ptyId) "" else cur.ptyPredictedEcho
                            )
                        }
                    }

                    is WsEvent.AuthScopesList -> {
                        _ui.update { it.copy(authScopes = ev.payload) }
                    }

                    is WsEvent.AuthScopeIssued -> {
                        val p = ev.payload
                        if (p.success && p.token != null) {
                            _ui.update { cur ->
                                cur.copy(
                                    lastIssuedToken = p.token,
                                    issuedTokensByScope = cur.issuedTokensByScope + (p.scope to p.token)
                                )
                            }
                            ws.requestAuthScopesList()
                        }
                        if (p.message.isNotBlank()) showToast(p.message)
                    }

                    is WsEvent.AuthScopeRevoked -> {
                        val p = ev.payload
                        if (p.success) {
                            _ui.update { cur ->
                                val nextMap = if (p.revokeAll) {
                                    cur.issuedTokensByScope - p.scope
                                } else if (!p.tokenId.isNullOrBlank() && cur.issuedTokensByScope[p.scope]?.tokenId == p.tokenId) {
                                    cur.issuedTokensByScope - p.scope
                                } else {
                                    cur.issuedTokensByScope
                                }
                                cur.copy(issuedTokensByScope = nextMap)
                            }
                            ws.requestAuthScopesList()
                        }
                        if (p.message.isNotBlank()) showToast(p.message)
                    }

                    is WsEvent.VirtualDisplayStatus -> {
                        _ui.update { it.copy(virtualDisplayStatus = ev.payload) }
                    }

                    is WsEvent.VirtualDisplayEmergencyRestore -> {
                        val p = ev.payload
                        _ui.update { cur ->
                            val updatedVd = cur.virtualDisplayStatus?.copy(
                                session = cur.virtualDisplayStatus.session.copy(
                                    state = if (p.isFullyClean) "Inactive" else cur.virtualDisplayStatus.session.state,
                                    isActive = !p.isFullyClean && cur.virtualDisplayStatus.session.isActive,
                                    physicalDisplaysBlanked = !p.physicalDisplaysRestored && cur.virtualDisplayStatus.session.physicalDisplaysBlanked
                                ),
                                banner = p.banner
                            )
                            cur.copy(
                                lastEmergencyRestore = p,
                                virtualDisplayStatus = updatedVd ?: cur.virtualDisplayStatus
                            )
                        }
                        showToast(p.message.ifBlank { if (p.success) "已触发实体屏紧急恢复" else "紧急恢复部分异常" })
                        ws.requestVirtualDisplayStatus()
                    }

                    is WsEvent.StreamTransportStatus -> {
                        _ui.update { it.copy(streamTransportStatus = ev.payload) }
                    }

                    is WsEvent.StreamStats -> {
                        _ui.update { it.copy(streamStats = ev.stats) }
                    }

                    is WsEvent.StreamWindows -> {
                        _ui.update { it.copy(streamableWindows = ev.windows) }
                    }

                    is WsEvent.ClipboardData -> {
                        if (ev.success) {
                            copyToAndroidClipboard(ev.text)
                            _ui.update { it.copy(lastDesktopClipboard = ev.text) }
                            showToast("已拉取电脑剪贴板 (${ev.text.length} 字符)")
                        } else {
                            showToast(ev.message.ifBlank { "拉取电脑剪贴板失败" })
                        }
                    }

                    is WsEvent.ActionResult -> {
                        if (ev.message.isNotBlank()) showToast(ev.message)
                    }

                    else -> Unit
                }
            }
        }
    }

    fun onAppForeground() {
        if (!_ui.value.isPaired) return
        if (!ws.isConnected.value) ws.start()
        refreshState(force = false, silent = true)
        if (_ui.value.activeSessionId != null) {
            viewModelScope.launch { syncCurrentSession() }
        }
    }

    private fun bootstrapConnectedSession() {
        viewModelScope.launch {
            val cfg = store.load()
            val resolved = api.resolveBestRoute(cfg)
            if (resolved != null) {
                _ui.update { it.copy(activeBaseUrl = resolved.baseUrl, activeRoute = resolved.kind, latencyMs = resolved.latencyMs) }
            }
            runCatching { api.getAuthMe(cfg) }.onSuccess { me ->
                me.topology?.let { store.mergeTopology(it) }
                    ?: store.updateDiscoveredUrls(me.publicUrl, me.lanUrl)
                _ui.update { it.copy(config = store.load()) }
            }.onFailure { err ->
                if (err is UnauthorizedException) {
                    handleUnauthorized(err.message ?: "设备授权已失效")
                    return@launch
                }
            }
            refreshState(force = false, silent = false)
            ws.start()
            if (store.load().keepAliveEnabled) {
                runCatching { RemoteKeepAliveService.start(app) }
            }
        }
    }

    // ==================== Lifelong Ed25519 QR Pairing & LAN Discovery ====================

    fun discoverLanHostForPairing(onFound: (String) -> Unit) {
        viewModelScope.launch {
            showToast("正在扫描局域网内的电脑端…")
            val found = LanDiscoveryClient.discoverHost(timeoutMs = 800)
            if (found != null && found.lanUrl.isNotBlank()) {
                onFound(found.lanUrl)
                showToast("✓ 已发现 ${found.hostName} (${found.lanUrl}, ${found.latencyMs}ms)")
            } else {
                showToast("未在当前局域网发现电脑端，请确认桌面端已启动手机服务")
            }
        }
    }

    fun handleQrScanned(rawText: String) {
        val parsed = QrPayloadParser.parse(rawText)
        if (parsed == null) {
            showToast("无法识别二维码内容，请扫描 FTC Switcher 桌面端二维码")
            return
        }
        val cur = store.load()
        if (parsed.pairCode.isBlank()) {
            if (cur.isPaired) {
                val updated = cur.copy(
                    lanUrl = parsed.lanUrl.ifBlank { cur.lanUrl },
                    vpnUrls = (parsed.vpnUrls + cur.vpnUrls).distinct(),
                    signalingUrl = parsed.signalingUrl.ifBlank { cur.signalingUrl },
                    turnUrl = parsed.turnUrl.ifBlank { cur.turnUrl },
                    publicUrl = parsed.publicUrl.ifBlank { cur.publicUrl },
                    hostId = parsed.hostId.ifBlank { cur.hostId },
                    hostPublicKeyB64 = parsed.hostPublicKey.ifBlank { cur.hostPublicKeyB64 }
                )
                store.save(updated)
                _ui.update { it.copy(config = updated) }
                showToast("已同步多路由连接地址，正在自动择优切换…")
                ws.restart()
                refreshState(force = true, silent = false)
                parsed.sessionId?.let { openSession(it) }
            } else {
                _ui.update { it.copy(pairError = "该二维码不含配对码，请在桌面端刷新二维码或输入 6 位 PIN") }
            }
            return
        }
        pairWithParsedPayload(parsed)
    }

    fun pairWithServer(rawUrl: String, code: String, deviceName: String = defaultDeviceName()) {
        val parsed = QrPayloadParser.parse(rawUrl)
        if (parsed == null) {
            _ui.update { it.copy(pairError = "请输入有效的电脑端地址（如 http://192.168.1.10:8790）") }
            return
        }
        pairWithParsedPayload(parsed.copy(pairCode = code.trim()), deviceName)
    }

    private fun pairWithParsedPayload(parsed: ParsedQrPayload, deviceName: String = defaultDeviceName()) {
        val cleanCode = parsed.pairCode.trim()
        if (cleanCode.isBlank()) {
            _ui.update { it.copy(pairError = "请输入 6 位 PIN 或扫描桌面端配对二维码") }
            return
        }
        viewModelScope.launch {
            _ui.update { it.copy(isPairing = true, pairError = null) }
            val kp = store.ensureDeviceKeyPair()
            val candidates = listOf(parsed.lanUrl) + parsed.vpnUrls + listOf(parsed.publicUrl, parsed.baseUrl)
            val orderedUrls = candidates.map { QrPayloadParser.normalizeBaseUrl(it) }.filter { it.isNotBlank() }.distinct()
            var lastErr: Throwable? = null
            var pairResp: PairResponse? = null
            var usedBase = ""

            for (url in orderedUrls) {
                try {
                    val r = api.pair(url, cleanCode, deviceName, kp.publicKeyB64)
                    if (r.success) {
                        pairResp = r
                        usedBase = url
                        break
                    }
                    lastErr = IllegalStateException(r.message ?: "配对失败")
                } catch (e: Throwable) {
                    lastErr = e
                }
            }

            if (pairResp == null) {
                _ui.update { it.copy(isPairing = false, pairError = lastErr?.message ?: "连接电脑失败，请确认同一局域网或穿透地址可用") }
                return@launch
            }

            val cur = store.load()
            val topo = pairResp.topology
            val nextCfg = cur.copy(
                token = pairResp.token,
                deviceId = pairResp.deviceId,
                deviceLabel = pairResp.label.ifBlank { deviceName },
                devicePrivateSeedB64 = kp.privateSeedB64,
                devicePublicKeyB64 = kp.publicKeyB64,
                hostId = pairResp.hostId.ifBlank { topo?.hostId ?: parsed.hostId },
                hostName = pairResp.hostName.ifBlank { topo?.hostName ?: parsed.hostName },
                hostPublicKeyB64 = pairResp.hostPubKey.ifBlank { topo?.hostPublicKey ?: parsed.hostPublicKey },
                hostFingerprint = pairResp.hostFingerprint.ifBlank { topo?.hostFingerprint ?: "" },
                lanUrl = topo?.lanUrl?.takeIf { it.isNotBlank() } ?: parsed.lanUrl.ifBlank { if (QrPayloadParser.isLanUrl(usedBase)) usedBase else cur.lanUrl },
                discoveryUdpPort = topo?.discoveryUdpPort ?: parsed.discoveryUdpPort,
                vpnUrls = (topo?.vpnEndpoints?.map { it.baseUrl }.orEmpty() + parsed.vpnUrls).filter { it.isNotBlank() }.distinct(),
                signalingUrl = topo?.signalingUrl?.takeIf { it.isNotBlank() } ?: parsed.signalingUrl.ifBlank { cur.signalingUrl },
                turnUrl = topo?.turnUrl?.takeIf { it.isNotBlank() } ?: parsed.turnUrl.ifBlank { cur.turnUrl },
                turnUsername = topo?.turnUsername?.takeIf { it.isNotBlank() } ?: cur.turnUsername,
                publicUrl = topo?.namedTunnelUrl?.takeIf { it.isNotBlank() } ?: parsed.publicUrl.ifBlank { if (!QrPayloadParser.isLanUrl(usedBase) && !QrPayloadParser.isVpnMeshUrl(usedBase)) usedBase else cur.publicUrl },
                keepAliveEnabled = true
            )
            store.save(nextCfg)
            _ui.update { it.copy(config = nextCfg, isPairing = false, pairError = null) }
            if (pairResp.ed25519Enabled && nextCfg.hostPublicKeyB64.isNotBlank()) {
                showToast("✓ Ed25519 持久配对成功！后续切网自动续连，终身免扫码")
            } else {
                showToast("已配对旧版桌面端（建议重启桌面端升级至 v3.4 启用 Ed25519 与 60fps 实景）")
            }
            bootstrapConnectedSession()
            parsed.sessionId?.let { openSession(it) }
        }
    }

    // ==================== Navigation, State & Account Switching ====================

    fun selectTab(tab: MainTab) {
        _ui.update { it.copy(activeTab = tab) }
        if (tab == MainTab.TERMINAL && _ui.value.activePtyId == null) {
            val existing = _ui.value.ptySessions.firstOrNull { it.isAlive }
            if (existing != null) selectPty(existing.ptyId) else openNewPty()
        } else if (tab == MainTab.WINDOWS_ACCOUNTS) {
            refreshStreamWindows()
        } else if (tab == MainTab.SETTINGS && ws.isConnected.value) {
            requestStreamTransportStatus()
            requestVirtualDisplayStatus()
            requestAuthScopesList()
        }
    }

    fun refreshState(force: Boolean = false, silent: Boolean = false) {
        val cfg = store.load()
        if (!cfg.isPaired) return
        viewModelScope.launch {
            if (!silent) _ui.update { it.copy(isRefreshing = true) }
            try {
                val st = api.getState(cfg, force = force)
                _ui.update { cur ->
                    val mergedPtys = if (st.ptySessions.isNotEmpty()) st.ptySessions else cur.ptySessions
                    cur.copy(
                        isRefreshing = false,
                        remoteState = st,
                        ptySessions = mergedPtys,
                        pendingApprovals = st.pendingApprovals,
                        activeBaseUrl = api.activeBaseUrl.ifBlank { cur.activeBaseUrl },
                        activeRoute = if (ws.isConnected.value) ws.activeRoute.value else api.activeRouteKind,
                        latencyMs = if (ws.rttMs.value > 0) ws.rttMs.value else api.lastLatencyMs
                    )
                }
                st.remoteInfo.let { info ->
                    val vpns = info.vpnUrls.map { it.baseUrl }.filter { it.isNotBlank() }
                    if (vpns.isNotEmpty() || !info.lanUrl.isNullOrBlank() || !info.publicUrl.isNullOrBlank()) {
                        val cur = store.load()
                        store.save(cur.copy(
                            lanUrl = info.lanUrl?.takeIf { it.isNotBlank() } ?: cur.lanUrl,
                            vpnUrls = (vpns + cur.vpnUrls).distinct(),
                            publicUrl = info.publicUrl?.takeIf { it.isNotBlank() } ?: cur.publicUrl
                        ))
                    }
                }
            } catch (e: UnauthorizedException) {
                handleUnauthorized(e.message ?: "授权已失效")
            } catch (e: Exception) {
                _ui.update { it.copy(isRefreshing = false) }
                if (!silent) showToast(e.message ?: "刷新失败")
            }
        }
    }

    fun switchAntigravity(accountKey: String) = runAction("正在切换反重力账号…") { api.switchAntigravity(store.load(), accountKey) }
    fun switchAntigravityNext() = runAction("正在切换至最高额度备用号…") { api.switchAntigravityNext(store.load()) }
    fun switchCodex(mode: String, providerId: String? = null, accountKey: String? = null) =
        runAction("正在切换 Codex…") { api.switchCodex(store.load(), mode, providerId, accountKey) }
    fun triggerCloudSync() = runAction("正在触发电脑端谷歌云同步…") { api.cloudSync(store.load(), "auto") }
    fun multiInstanceAction(action: String, instanceId: String) =
        runAction(if (action == "launch") "正在启动隔离实例…" else "正在停止隔离实例…") { api.multiInstanceAction(store.load(), action, instanceId) }
    fun packRelay(workspace: String, prompt: String?) = runAction("正在打包脱敏 HANDOFF.md…") { api.packRelay(store.load(), workspace, prompt) }

    fun respondApproval(approvalId: String, action: String) {
        viewModelScope.launch {
            NotificationHelper.cancelApprovalNotification(app, approvalId)
            if (ws.isConnected.value) {
                ws.sendApprovalResponse(approvalId, action)
            } else {
                runCatching { api.respondApproval(store.load(), approvalId, action) }
                    .onSuccess { showToast(it.message) }
                    .onFailure { showToast(it.message ?: "审批发送失败") }
            }
            _ui.update { cur -> cur.copy(pendingApprovals = cur.pendingApprovals.filterNot { it.approvalId == approvalId }) }
        }
    }

    // ==================== ConPTY Real Terminal Actions ====================

    fun openNewPty(workingDir: String? = null, shell: String? = null) {
        val wd = workingDir ?: _ui.value.remoteState?.recentWorkspaces?.firstOrNull()
        if (!ws.sendPtyOpen(workingDir = wd, shell = shell, cols = 92, rows = 28)) {
            showToast("WebSocket 连接中，请稍候重试打开终端")
        }
    }

    fun selectPty(ptyId: String) {
        val buf = ptyBuffers.getOrPut(ptyId) { AnsiTerminalBuffer() }
        val predictor = ptyPredictors.getOrPut(ptyId) { LocalEchoPredictor() }
        predictor.observePromptLine(buf.lastLinePlainText())
        val predSnap = predictor.snapshot()
        _ui.update {
            it.copy(
                activePtyId = ptyId,
                terminalLines = buf.snapshot(),
                activePtyEpoch = buf.currentStateEpoch,
                ptyPredictedEcho = predSnap.pendingText,
                ptyPredictionStatus = predSnap.status
            )
        }
        ws.sendPtyAttach(ptyId)
        ws.sendPtySnapshot(ptyId)
    }

    fun requestPtySnapshot(ptyId: String? = _ui.value.activePtyId) {
        val targetId = ptyId ?: return
        if (!ws.sendPtySnapshot(targetId)) {
            showToast("WebSocket 未连接，无法拉取终端快照")
        }
    }

    fun sendPtyInput(data: String) {
        val id = _ui.value.activePtyId ?: return
        val buf = ptyBuffers.getOrPut(id) { AnsiTerminalBuffer() }
        val predictor = ptyPredictors.getOrPut(id) { LocalEchoPredictor() }
        predictor.onLocalInput(data, buf.lastLinePlainText())
        val predSnap = predictor.snapshot()
        _ui.update {
            it.copy(
                ptyPredictedEcho = predSnap.pendingText,
                ptyPredictionStatus = predSnap.status
            )
        }
        // Always send exact unmodified input to desktop ConPTY
        ws.sendPtyInput(id, data)
    }

    fun closePty(ptyId: String) {
        ws.sendPtyClose(ptyId)
        ptyBuffers.remove(ptyId)
        ptyPredictors.remove(ptyId)
        _ui.update { cur ->
            val rem = cur.ptySessions.filterNot { it.ptyId == ptyId }
            val nextId = if (cur.activePtyId == ptyId) rem.firstOrNull()?.ptyId else cur.activePtyId
            val nextBuf = nextId?.let { ptyBuffers[it] }
            val nextPred = nextId?.let { ptyPredictors[it]?.snapshot() }
            cur.copy(
                ptySessions = rem,
                activePtyId = nextId,
                terminalLines = nextBuf?.snapshot() ?: emptyList(),
                activePtyEpoch = nextBuf?.currentStateEpoch ?: 0L,
                ptyPredictedEcho = nextPred?.pendingText.orEmpty(),
                ptyPredictionStatus = nextPred?.status ?: PredictionStatus.ACTIVE
            )
        }
    }

    // ==================== SR-2 / SR-3 Scoped Auth, Virtual Privacy Display & Iroh Transport ====================

    fun requestAuthScopesList() {
        if (!ws.requestAuthScopesList()) {
            showToast("WebSocket 未连接，无法拉取授权作用域")
        }
    }

    fun issueAuthScopeToken(
        scope: String,
        ttlSeconds: Long = 3600L,
        subjectLabel: String? = null,
        subjectPublicKey: String? = null,
        capabilities: Long? = null
    ) {
        val label = subjectLabel ?: _ui.value.config.deviceLabel.ifBlank { defaultDeviceName() }
        val pubKey = subjectPublicKey ?: _ui.value.config.devicePublicKeyB64.takeIf { it.isNotBlank() }
        if (!ws.issueAuthScopeToken(scope, ttlSeconds, label, pubKey, capabilities)) {
            showToast("WebSocket 未连接，无法签发 $scope 令牌")
        }
    }

    fun revokeAuthScope(
        scope: String,
        tokenId: String? = null,
        revokeAll: Boolean = false,
        reason: String? = null,
        subjectPublicKey: String? = null
    ) {
        if (!ws.revokeAuthScope(scope, tokenId, revokeAll, reason, subjectPublicKey)) {
            showToast("WebSocket 未连接，无法撤销 $scope 授权")
        }
    }

    fun requestVirtualDisplayStatus() {
        ws.requestVirtualDisplayStatus()
    }

    fun triggerVirtualDisplayEmergencyRestore() {
        if (!ws.triggerVirtualDisplayEmergencyRestore()) {
            showToast("WebSocket 未连接，请在电脑端使用快捷键恢复实体屏")
        } else {
            showToast("正在执行一键紧急恢复实体屏…")
        }
    }

    fun requestStreamTransportStatus() {
        ws.requestStreamTransportStatus()
    }

    fun refreshSr2Sr3Status() {
        if (!ws.isConnected.value) {
            showToast("WebSocket 重连中，请稍候刷新")
            return
        }
        ws.requestStreamTransportStatus()
        ws.requestVirtualDisplayStatus()
        ws.requestAuthScopesList()
    }

    // ==================== On-Demand 60fps Hardware Live Desktop Control ====================

    fun refreshStreamWindows() {
        if (ws.isConnected.value) {
            ws.sendStreamListWindows()
        } else {
            viewModelScope.launch {
                runCatching { api.listStreamWindows(store.load()) }.onSuccess { resp ->
                    _ui.update { it.copy(streamableWindows = resp.windows, streamStats = resp.stats) }
                }
            }
        }
    }

    fun openLiveDesktop(window: StreamableWindowInfo? = null, fps: Int = 60, maxWidth: Int = 1280) {
        val mode = if (window != null) "window" else "desktop"
        _ui.update {
            it.copy(
                isLiveDesktopOpen = true,
                streamMode = mode,
                streamTargetWindow = window
            )
        }
        ws.sendStreamStart(mode = mode, hwnd = window?.hwnd ?: 0L, fps = fps, maxWidth = maxWidth, bitrateKbps = 2800)
        ws.sendStreamListWindows()
        ws.requestStreamTransportStatus()
        ws.requestVirtualDisplayStatus()
    }

    fun switchLiveStreamTarget(window: StreamableWindowInfo?, fps: Int = 60, maxWidth: Int = 1280) {
        val mode = if (window != null) "window" else "desktop"
        _ui.update { it.copy(streamMode = mode, streamTargetWindow = window) }
        ws.sendStreamStart(mode = mode, hwnd = window?.hwnd ?: 0L, fps = fps, maxWidth = maxWidth, bitrateKbps = 2800)
    }

    fun closeLiveDesktop(jumpToTerminal: Boolean = false) {
        ws.sendStreamStop()
        _ui.update {
            it.copy(
                isLiveDesktopOpen = false,
                streamStats = null,
                activeTab = if (jumpToTerminal) MainTab.TERMINAL else it.activeTab
            )
        }
        if (jumpToTerminal && _ui.value.activePtyId == null) {
            openNewPty()
        }
    }

    fun setTrackpadMode(enabled: Boolean) = _ui.update { it.copy(trackpadMode = enabled) }
    fun requestStreamKeyFrame() { ws.sendStreamKeyFrame() }
    fun sendMouse(action: String, nx: Double, ny: Double, button: String = "left", wheelDelta: Int = 0) {
        ws.sendMouseInput(action, nx, ny, button, wheelDelta)
    }
    fun sendKey(vk: Int, ctrl: Boolean = false, alt: Boolean = false, shift: Boolean = false, win: Boolean = false) {
        ws.sendKeyInput(vk, ctrl, alt, shift, win)
    }
    fun sendDesktopText(text: String) {
        if (text.isNotBlank()) ws.sendTextInput(text)
    }

    // ==================== Cross-Device Clipboard & Photo/Image Upload ====================

    fun pullDesktopClipboard() {
        if (ws.isConnected.value) {
            ws.sendClipboardPull()
        } else {
            viewModelScope.launch {
                runCatching { api.pullClipboard(store.load()) }.onSuccess { res ->
                    if (res.success) {
                        copyToAndroidClipboard(res.text)
                        _ui.update { it.copy(lastDesktopClipboard = res.text) }
                        showToast("已拉取电脑剪贴板")
                    } else showToast(res.message)
                }
            }
        }
    }

    fun pushAndroidClipboardToDesktop() {
        val cm = app.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
        val text = cm?.primaryClip?.getItemAt(0)?.coerceToText(app)?.toString().orEmpty()
        if (text.isEmpty()) {
            showToast("手机剪贴板为空")
            return
        }
        if (ws.isConnected.value) {
            ws.sendClipboardPush(text)
        } else {
            viewModelScope.launch {
                runCatching { api.pushClipboard(store.load(), text) }
                    .onSuccess { showToast(it.message) }
                    .onFailure { showToast(it.message ?: "推送失败") }
            }
        }
    }

    fun uploadImageToDesktop(imageBytes: ByteArray, fileName: String, target: String = "both", workspace: String? = null) {
        viewModelScope.launch {
            _ui.update { it.copy(isUploadingImage = true) }
            try {
                val effectiveWs = workspace ?: _ui.value.sessionDetail?.effectiveWorkingDir
                    ?: _ui.value.remoteState?.recentWorkspaces?.firstOrNull()
                val res = api.uploadImage(store.load(), imageBytes, fileName, target, effectiveWs)
                showToast(if (res.success) "✓ ${res.message}" else "✗ ${res.message}")
            } catch (e: Exception) {
                showToast("传图失败：${e.message}")
            } finally {
                _ui.update { it.copy(isUploadingImage = false) }
            }
        }
    }

    private fun copyToAndroidClipboard(text: String) {
        try {
            val cm = app.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager
            cm?.setPrimaryClip(ClipData.newPlainText("FTC Desktop Clipboard", text))
        } catch (_: Exception) {
        }
    }

    // ==================== AI Agent Sessions ====================

    fun openNewSessionSheet(preferredProvider: String = "fast") {
        _ui.update { it.copy(showNewSessionSheet = true, preferredNewProvider = preferredProvider, browseResult = null) }
    }

    fun closeNewSessionSheet() = _ui.update { it.copy(showNewSessionSheet = false) }

    fun browseDirectory(path: String?) {
        viewModelScope.launch {
            _ui.update { it.copy(isBrowsing = true) }
            try {
                val res = api.browseDirectory(store.load(), path)
                _ui.update { it.copy(isBrowsing = false, browseResult = res) }
            } catch (e: Exception) {
                _ui.update { it.copy(isBrowsing = false) }
                showToast(e.message ?: "浏览目录失败")
            }
        }
    }

    fun createSession(provider: String, workspace: String, useWorktree: Boolean, turboMode: Boolean, permissionMode: String, model: String?, initialPrompt: String?) {
        if (workspace.isBlank()) { showToast("请先选择或填写工作目录"); return }
        viewModelScope.launch {
            _ui.update { it.copy(isCreatingSession = true) }
            try {
                val res = api.createSession(store.load(), CreateSessionRequest(provider, workspace.trim(), useWorktree, turboMode, permissionMode, model?.trim()?.ifBlank { null }, initialPrompt?.trim()?.ifBlank { null }))
                _ui.update { it.copy(isCreatingSession = false, showNewSessionSheet = false) }
                showToast(res.message.ifBlank { "会话已创建" })
                refreshState(force = false, silent = true)
                res.session?.let { openSession(it.sessionId, showWaitIfRunning = !initialPrompt.isNullOrBlank()) }
            } catch (e: Exception) {
                _ui.update { it.copy(isCreatingSession = false) }
                showToast(e.message ?: "创建会话失败")
            }
        }
    }

    fun openSession(sessionId: String, showWaitIfRunning: Boolean = false) {
        _ui.update {
            it.copy(
                activeSessionId = sessionId,
                sessionDetail = null,
                sessionLogs = emptyList(),
                gitDiff = null,
                optimisticPrompt = null,
                waitStartElapsedMs = if (showWaitIfRunning) SystemClock.elapsedRealtime() else null
            )
        }
        viewModelScope.launch {
            try {
                val detail = api.getSessionDetail(store.load(), sessionId, afterSeq = 0)
                _ui.update { cur ->
                    if (cur.activeSessionId != sessionId) cur
                    else cur.copy(
                        sessionDetail = detail,
                        sessionLogs = detail.logs,
                        waitStartElapsedMs = if (detail.status == "running") (cur.waitStartElapsedMs ?: SystemClock.elapsedRealtime()) else null
                    )
                }
                startSessionPollingIfNeeded()
            } catch (e: Exception) {
                showToast(e.message ?: "加载会话失败")
            }
        }
    }

    fun closeSessionDetail() {
        pollJob?.cancel(); pollJob = null
        _ui.update { it.copy(activeSessionId = null, sessionDetail = null, sessionLogs = emptyList(), gitDiff = null, optimisticPrompt = null, waitStartElapsedMs = null) }
    }

    fun sendTurn(promptRaw: String) {
        val sid = _ui.value.activeSessionId ?: return
        val prompt = promptRaw.trim()
        if (prompt.isEmpty()) return
        val now = SystemClock.elapsedRealtime()
        _ui.update { it.copy(optimisticPrompt = prompt, waitStartElapsedMs = now, sessionDetail = it.sessionDetail?.copy(status = "running")) }
        startSessionPollingIfNeeded()
        viewModelScope.launch {
            try {
                api.sendTurn(store.load(), sid, prompt)
            } catch (e: Exception) {
                _ui.update { it.copy(optimisticPrompt = null, waitStartElapsedMs = null) }
                showToast(e.message ?: "发送失败")
            }
        }
    }

    fun stopCurrentSession() {
        val sid = _ui.value.activeSessionId ?: return
        viewModelScope.launch {
            runCatching { api.stopSession(store.load(), sid) }
                .onSuccess { showToast(it.message.ifBlank { "已发送停止信号" }); syncCurrentSession() }
                .onFailure { showToast(it.message ?: "停止失败") }
        }
    }

    fun deleteCurrentSession() {
        val sid = _ui.value.activeSessionId ?: return
        viewModelScope.launch {
            runCatching { api.deleteSession(store.load(), sid, removeWorktree = true) }
                .onSuccess { showToast(it.message.ifBlank { "会话已删除" }); closeSessionDetail(); refreshState(force = false, silent = true) }
                .onFailure { showToast(it.message ?: "删除失败") }
        }
    }

    fun loadCurrentGitDiff() {
        val sid = _ui.value.activeSessionId ?: return
        viewModelScope.launch {
            _ui.update { it.copy(isDiffLoading = true) }
            try {
                val diff = api.getGitDiff(store.load(), sid)
                _ui.update { it.copy(isDiffLoading = false, gitDiff = diff) }
            } catch (e: Exception) {
                _ui.update { it.copy(isDiffLoading = false) }
                showToast(e.message ?: "加载 Diff 失败")
            }
        }
    }

    private fun startSessionPollingIfNeeded() {
        if (pollJob?.isActive == true) return
        pollJob = viewModelScope.launch {
            while (isActive) {
                val st = _ui.value
                if (st.activeSessionId == null) break
                val isRunning = st.sessionDetail?.status == "running" || st.waitStartElapsedMs != null
                if (!isRunning) break
                delay(900L)
                syncCurrentSession()
            }
        }
    }

    private suspend fun syncCurrentSession() {
        val sid = _ui.value.activeSessionId ?: return
        if (syncInFlight) return
        syncInFlight = true
        try {
            val lastSeq = _ui.value.sessionLogs.lastOrNull()?.seq ?: 0L
            val detail = api.getSessionDetail(store.load(), sid, afterSeq = lastSeq)
            if (_ui.value.activeSessionId != sid) return
            detail.logs.forEach { applyIncomingLog(it) }
            _ui.update { cur ->
                cur.copy(
                    sessionDetail = detail.copy(logs = cur.sessionLogs),
                    waitStartElapsedMs = if (detail.status != "running") null else cur.waitStartElapsedMs,
                    optimisticPrompt = if (detail.status != "running") null else cur.optimisticPrompt
                )
            }
        } catch (_: Exception) {
        } finally {
            syncInFlight = false
        }
    }

    private fun applyIncomingLog(log: AgentLogEntry) {
        _ui.update { cur ->
            val list = cur.sessionLogs.toMutableList()
            val idx = list.indexOfFirst { it.seq == log.seq }
            if (idx >= 0) list[idx] = log else list.add(log)
            val clearOptimistic = log.kind == "user" && cur.optimisticPrompt != null && log.text.trim() == cur.optimisticPrompt.trim()
            val stopWait = log.kind == "assistant" || log.kind == "stderr"
            cur.copy(
                sessionLogs = list,
                optimisticPrompt = if (clearOptimistic) null else cur.optimisticPrompt,
                waitStartElapsedMs = if (stopWait) null else cur.waitStartElapsedMs
            )
        }
    }

    // ==================== Settings & 4-Tier Route Management ====================

    fun updateRouteSettings(
        lanUrl: String,
        vpnUrlsRaw: String,
        signalingUrl: String,
        turnUrl: String,
        turnUsername: String,
        turnPassword: String,
        publicUrl: String,
        routeMode: RouteMode
    ) {
        val cur = store.load()
        val vpns = vpnUrlsRaw.split(',', '\n', ' ').map { QrPayloadParser.normalizeBaseUrl(it) }.filter { it.isNotBlank() }.distinct()
        val updated = cur.copy(
            lanUrl = QrPayloadParser.normalizeBaseUrl(lanUrl),
            vpnUrls = vpns,
            signalingUrl = signalingUrl.trim(),
            turnUrl = turnUrl.trim(),
            turnUsername = turnUsername.trim(),
            turnPassword = turnPassword.trim(),
            publicUrl = QrPayloadParser.normalizeBaseUrl(publicUrl),
            routeMode = routeMode
        )
        store.save(updated)
        _ui.update { it.copy(config = updated) }
        showToast("已保存四级穿透配置，正在自动重连最优线路…")
        ws.restart()
        refreshState(force = true, silent = false)
    }

    fun setKeepAliveEnabled(enabled: Boolean) {
        val updated = store.load().copy(keepAliveEnabled = enabled)
        store.save(updated)
        _ui.update { it.copy(config = updated) }
        if (enabled && updated.isPaired) {
            runCatching { RemoteKeepAliveService.start(app) }
                .onSuccess { showToast("已开启后台轻量化保活与锁屏一键审批通知") }
                .onFailure { showToast("启动后台保活失败：${it.message}") }
        } else {
            runCatching { RemoteKeepAliveService.stop(app) }
            showToast("已关闭后台保活服务")
        }
    }

    fun sendTestApprovalNotification() {
        val ok = NotificationHelper.notifyApprovalRequest(
            app,
            PendingApprovalItem(
                approvalId = "demo-${System.currentTimeMillis()}",
                title = "⚡ 测试锁屏一键审批",
                summary = "电脑端 Codex 请求执行命令：dotnet test --filter Mobile。可直接在锁屏/通知栏点允许、拒绝或切备用号！",
                source = "demo"
            )
        )
        showToast(if (ok) "已弹出高优先级锁屏审批测试通知" else "请先在系统设置中授予通知权限")
    }

    fun sendTestWebhookNotify() = runAction("正在测试外部 Webhook 推送…") { api.sendTestNotify(store.load()) }

    fun logoutDevice() {
        viewModelScope.launch {
            runCatching { api.logout(store.load()) }
            handleUnauthorized("已注销本机 Ed25519 授权")
        }
    }

    private fun handleUnauthorized(message: String) {
        pollJob?.cancel(); pollJob = null
        ws.stop()
        runCatching { RemoteKeepAliveService.stop(app) }
        store.clearAuth()
        _ui.value = MainUiState(config = store.load(), pairError = message)
    }

    private fun runAction(progressHint: String, block: suspend () -> ActionResponse) {
        viewModelScope.launch {
            showToast(progressHint)
            try {
                val res = block()
                showToast(res.message.ifBlank { if (res.success) "操作成功" else "操作失败" })
                refreshState(force = false, silent = true)
            } catch (e: UnauthorizedException) {
                handleUnauthorized(e.message ?: "授权已失效")
            } catch (e: Exception) {
                showToast(e.message ?: "执行失败")
            }
        }
    }

    fun showToast(msg: String) {
        toastJob?.cancel()
        _ui.update { it.copy(toastMessage = msg) }
        toastJob = viewModelScope.launch {
            delay(3200L)
            _ui.update { if (it.toastMessage == msg) it.copy(toastMessage = null) else it }
        }
    }

    override fun onCleared() {
        pollJob?.cancel()
        if (_ui.value.isLiveDesktopOpen) ws.sendStreamStop()
        if (!_ui.value.config.keepAliveEnabled) ws.stop()
        super.onCleared()
    }

    companion object {
        fun defaultDeviceName(): String {
            val brand = Build.MANUFACTURER?.trim().orEmpty()
            val model = Build.MODEL?.trim().orEmpty()
            return if (model.startsWith(brand, ignoreCase = true)) model.ifBlank { "Android 旗舰端" }
            else "$brand $model".trim().ifBlank { "Android 旗舰端" }
        }
    }
}
