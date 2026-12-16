package com.ftcswitcher.remote.ui

import android.app.Application
import android.os.Build
import android.os.SystemClock
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.ftcswitcher.remote.FtcRemoteApp
import com.ftcswitcher.remote.data.ActiveRouteKind
import com.ftcswitcher.remote.data.AgentGitDiff
import com.ftcswitcher.remote.data.AgentLogEntry
import com.ftcswitcher.remote.data.AgentSessionDetail
import com.ftcswitcher.remote.data.AgentSessionSummary
import com.ftcswitcher.remote.data.CreateSessionRequest
import com.ftcswitcher.remote.data.DirectoryBrowseResult
import com.ftcswitcher.remote.data.QrPayloadParser
import com.ftcswitcher.remote.data.RemoteState
import com.ftcswitcher.remote.data.RouteMode
import com.ftcswitcher.remote.data.SavedConnectionConfig
import com.ftcswitcher.remote.data.SseEvent
import com.ftcswitcher.remote.data.UnauthorizedException
import com.ftcswitcher.remote.service.NotificationHelper
import com.ftcswitcher.remote.service.RemoteKeepAliveService
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

enum class MainTab(val title: String, val icon: String) {
    SWITCH("切号额度", "⚡"),
    AGENTS("Agent监工", "🤖"),
    MULTI("多开接力", "🪟"),
    SETTINGS("设置", "⚙️")
}

data class MainUiState(
    val config: SavedConnectionConfig = SavedConnectionConfig(),
    val isPairing: Boolean = false,
    val pairError: String? = null,
    val isRefreshing: Boolean = false,
    val sseConnected: Boolean = false,
    val activeRoute: ActiveRouteKind = ActiveRouteKind.NONE,
    val activeBaseUrl: String = "",
    val latencyMs: Long = -1L,
    val activeTab: MainTab = MainTab.SWITCH,
    val remoteState: RemoteState? = null,
    val activeSessionId: String? = null,
    val sessionDetail: AgentSessionDetail? = null,
    val sessionLogs: List<AgentLogEntry> = emptyList(),
    val optimisticPrompt: String? = null,
    val waitStartElapsedMs: Long = 0L,
    val gitDiff: AgentGitDiff? = null,
    val isDiffLoading: Boolean = false,
    val showNewSessionSheet: Boolean = false,
    val preferredNewProvider: String = "fast",
    val isCreatingSession: Boolean = false,
    val browseResult: DirectoryBrowseResult? = null,
    val isBrowsing: Boolean = false,
    val toastMessage: String? = null
) {
    val isPaired: Boolean get() = config.isPaired
}

class MainViewModel(application: Application) : AndroidViewModel(application) {
    private val app = application as FtcRemoteApp
    private val store = app.store
    private val api = app.apiClient
    private val sse = app.sseClient

    private val _ui = MutableStateFlow(MainUiState(config = store.load()))
    val ui: StateFlow<MainUiState> = _ui.asStateFlow()

    private var syncPollJob: Job? = null
    private var syncInFlight = false
    private var toastJob: Job? = null

    init {
        observeSseEvents()
        if (_ui.value.isPaired) {
            bootstrapConnectedSession()
        }
    }

    private fun observeSseEvents() {
        viewModelScope.launch {
            sse.events.collect { ev ->
                when (ev) {
                    is SseEvent.Connected -> {
                        _ui.update {
                            it.copy(
                                sseConnected = true,
                                activeRoute = api.activeRouteKind,
                                activeBaseUrl = api.activeBaseUrl,
                                latencyMs = api.lastLatencyMs
                            )
                        }
                        if (_ui.value.activeSessionId != null) {
                            syncCurrentSession()
                        }
                    }
                    is SseEvent.Disconnected -> {
                        _ui.update { it.copy(sseConnected = false) }
                    }
                    is SseEvent.Unauthorized -> {
                        handleUnauthorized("桌面端已注销本机授权，请重新扫码配对。")
                    }
                    is SseEvent.StateChanged -> {
                        refreshState(force = false, silent = true)
                    }
                    is SseEvent.AgentSession -> {
                        ev.session?.let { upsertSessionSummary(it) }
                        if (_ui.value.activeSessionId == ev.sessionId && ev.session != null) {
                            applySessionSummaryToDetail(ev.session)
                            if (ev.session.status == "running") ensureSessionSyncPoll()
                        }
                    }
                    is SseEvent.AgentFinished -> {
                        ev.session?.let { s ->
                            upsertSessionSummary(s)
                            val label = if (s.status == "completed") "已完成" else "已结束"
                            showToast("🤖 ${s.title}：$label")
                            if (!_ui.value.config.keepAliveEnabled && _ui.value.activeSessionId != ev.sessionId) {
                                NotificationHelper.notifyAgentEvent(
                                    app,
                                    ev.sessionId,
                                    "${if (s.status == "completed") "✅" else "⚠️"} ${s.title} $label",
                                    s.lastSummary.ifBlank { "点击查看详情" }
                                )
                            }
                        }
                        if (_ui.value.activeSessionId == ev.sessionId) {
                            _ui.update { it.copy(waitStartElapsedMs = 0L) }
                            ev.session?.let { applySessionSummaryToDetail(it) }
                            syncCurrentSession()
                        }
                    }
                    is SseEvent.AgentLog -> {
                        if (_ui.value.activeSessionId == ev.sessionId) {
                            applyIncomingLog(ev.log)
                        }
                    }
                }
            }
        }
    }

    private fun bootstrapConnectedSession() {
        viewModelScope.launch {
            val cfg = store.load()
            _ui.update { it.copy(config = cfg) }
            if (!cfg.isPaired) return@launch
            api.resolveBestRoute(cfg)
            updateRouteUi()
            try {
                val me = api.getAuthMe(cfg)
                store.updateDiscoveredUrls(me.publicUrl, me.lanUrl)
                _ui.update { it.copy(config = store.load()) }
                refreshState(force = false, silent = true)
                sse.start()
                if (store.load().keepAliveEnabled) {
                    RemoteKeepAliveService.start(app)
                }
            } catch (e: UnauthorizedException) {
                handleUnauthorized(e.message ?: "授权已失效，请重新扫码配对。")
            } catch (e: Exception) {
                // Keep paired state (user may be temporarily offline or tunnel URL rotated)
                showToast("连接暂不可达：${e.message ?: "请检查网络或重新扫码更新隧道地址"}")
                sse.start()
            }
        }
    }

    fun onAppForeground() {
        val cfg = store.load()
        if (!cfg.isPaired) return
        viewModelScope.launch {
            refreshState(force = false, silent = true)
            if (_ui.value.activeSessionId != null) {
                syncCurrentSession()
            }
            if (!sse.isConnected.value) {
                sse.restart()
            }
        }
    }

    fun selectTab(tab: MainTab) {
        _ui.update { it.copy(activeTab = tab) }
    }

    fun handleQrScanned(rawText: String) {
        val parsed = QrPayloadParser.parse(rawText)
        if (parsed == null) {
            showToast("无法识别二维码内容，请扫描 FTC Switcher 桌面端二维码。")
            return
        }
        val currentCfg = store.load()
        if (parsed.pairCode.isNotBlank()) {
            pairWithServer(parsed.baseUrl, parsed.pairCode, defaultDeviceName(), openSessionAfter = parsed.sessionId)
        } else if (currentCfg.isPaired) {
            // Update LAN or Tunnel URL seamlessly without losing device token
            val updated = if (QrPayloadParser.isLanUrl(parsed.baseUrl)) {
                currentCfg.copy(lanUrl = parsed.baseUrl)
            } else {
                currentCfg.copy(publicUrl = parsed.baseUrl)
            }
            store.save(updated)
            _ui.update { it.copy(config = updated) }
            showToast("已更新连接地址，正在重连…")
            sse.restart()
            bootstrapConnectedSession()
            parsed.sessionId?.let { openSession(it) }
        } else {
            _ui.update { it.copy(pairError = "二维码不含配对码，请输入桌面端 6 位 PIN。") }
        }
    }

    fun pairWithServer(
        rawUrl: String,
        code: String,
        deviceName: String = defaultDeviceName(),
        openSessionAfter: String? = null
    ) {
        val normalizedUrl = QrPayloadParser.normalizeBaseUrl(rawUrl)
        if (normalizedUrl.isBlank()) {
            _ui.update { it.copy(pairError = "请填写桌面端地址或扫描二维码。") }
            return
        }
        if (code.trim().isBlank()) {
            _ui.update { it.copy(pairError = "请输入 6 位配对 PIN 或扫描桌面端二维码。") }
            return
        }
        viewModelScope.launch {
            _ui.update { it.copy(isPairing = true, pairError = null) }
            try {
                val res = api.pair(normalizedUrl, code.trim(), deviceName.ifBlank { defaultDeviceName() })
                if (!res.success || res.token.isBlank()) {
                    _ui.update { it.copy(isPairing = false, pairError = res.message.ifBlank { "配对失败" }) }
                    return@launch
                }
                val isLan = QrPayloadParser.isLanUrl(normalizedUrl)
                val prev = store.load()
                val nextCfg = prev.copy(
                    token = res.token,
                    deviceId = res.deviceId,
                    deviceLabel = res.label,
                    lanUrl = if (isLan) normalizedUrl else prev.lanUrl,
                    publicUrl = if (!isLan) normalizedUrl else prev.publicUrl
                )
                store.save(nextCfg)
                _ui.update { it.copy(config = nextCfg, isPairing = false, pairError = null) }

                // Discover complementary LAN / Tunnel URL from server automatically
                runCatching { api.getAuthMe(nextCfg) }.getOrNull()?.let { me ->
                    store.updateDiscoveredUrls(me.publicUrl, me.lanUrl)
                    _ui.update { it.copy(config = store.load()) }
                }

                showToast("✓ 配对成功：${res.label}")
                refreshState(force = true, silent = true)
                sse.restart()
                if (!openSessionAfter.isNullOrBlank()) {
                    selectTab(MainTab.AGENTS)
                    openSession(openSessionAfter)
                }
            } catch (e: Exception) {
                _ui.update { it.copy(isPairing = false, pairError = e.message ?: "配对请求失败") }
            }
        }
    }

    fun refreshState(force: Boolean = false, silent: Boolean = false) {
        val cfg = store.load()
        if (!cfg.isPaired) return
        viewModelScope.launch {
            if (!silent) _ui.update { it.copy(isRefreshing = true) }
            try {
                val st = api.getState(cfg, force = force)
                store.updateDiscoveredUrls(st.remoteInfo.publicUrl, st.remoteInfo.lanUrl)
                _ui.update {
                    it.copy(
                        config = store.load(),
                        remoteState = st,
                        isRefreshing = false,
                        activeRoute = api.activeRouteKind,
                        activeBaseUrl = api.activeBaseUrl,
                        latencyMs = api.lastLatencyMs
                    )
                }
                if (force && !silent) showToast("已刷新最新状态")
            } catch (e: UnauthorizedException) {
                _ui.update { it.copy(isRefreshing = false) }
                handleUnauthorized(e.message ?: "授权已失效")
            } catch (e: Exception) {
                _ui.update { it.copy(isRefreshing = false) }
                if (!silent) showToast("刷新失败：${e.message}")
            }
        }
    }

    // ==================== Tab 1: Account Switching ====================

    fun switchAntigravity(accountKey: String) = runAction("正在切换反重力账号…") { cfg ->
        val r = api.switchAntigravity(cfg, accountKey)
        showToast(r.message.ifBlank { "切换完成" })
        refreshState(force = true, silent = true)
    }

    fun switchAntigravityNext() = runAction("正在切换到最高额度备用号…") { cfg ->
        val r = api.switchAntigravityNext(cfg)
        showToast(r.message.ifBlank { "切换完成" })
        refreshState(force = true, silent = true)
    }

    fun switchCodex(mode: String, providerId: String? = null, accountKey: String? = null) = runAction("正在切换 Codex…") { cfg ->
        val r = api.switchCodex(cfg, mode, providerId, accountKey)
        showToast(r.message.ifBlank { "切换完成" })
        refreshState(force = true, silent = true)
    }

    // ==================== Tab 3: Multi-Instance & Relay ====================

    fun multiInstanceAction(action: String, instanceId: String) = runAction(
        if (action == "launch") "正在启动多开实例…" else "正在停止多开实例…"
    ) { cfg ->
        val r = api.multiInstanceAction(cfg, action, instanceId)
        showToast(r.message.ifBlank { "操作完成" })
        refreshState(force = true, silent = true)
    }

    fun packRelay(workspace: String, prompt: String) {
        if (workspace.isBlank()) {
            showToast("请填写项目目录")
            return
        }
        runAction("正在打包 HANDOFF.md…") { cfg ->
            val r = api.packRelay(cfg, workspace.trim(), prompt.trim())
            val tok = r.estimatedTokens ?: 0
            showToast("✓ 已写入 HANDOFF.md（~$tok tokens）")
        }
    }

    // ==================== Tab 2: Agents & Session Detail ====================

    fun openNewSessionSheet(preferredProvider: String = "fast") {
        val clis = _ui.value.remoteState?.agentClis.orEmpty()
        val resolved = when {
            clis.any { it.id == preferredProvider && it.installed } -> preferredProvider
            else -> clis.firstOrNull { it.installed }?.id ?: preferredProvider
        }
        _ui.update {
            it.copy(
                showNewSessionSheet = true,
                preferredNewProvider = resolved,
                browseResult = null
            )
        }
    }

    fun closeNewSessionSheet() {
        _ui.update { it.copy(showNewSessionSheet = false, browseResult = null) }
    }

    fun browseDirectory(path: String) {
        val cfg = store.load()
        if (!cfg.isPaired) return
        viewModelScope.launch {
            _ui.update { it.copy(isBrowsing = true) }
            try {
                val res = api.browseDirectory(cfg, path)
                _ui.update { it.copy(browseResult = res, isBrowsing = false) }
            } catch (e: Exception) {
                _ui.update { it.copy(isBrowsing = false) }
                showToast("读取目录失败：${e.message}")
            }
        }
    }

    fun createSession(
        provider: String,
        workspace: String,
        permissionMode: String,
        turboMode: Boolean,
        useWorktree: Boolean,
        model: String,
        initialPrompt: String
    ) {
        if (workspace.isBlank()) {
            showToast("请先选择项目工作目录")
            return
        }
        val cfg = store.load()
        if (!cfg.isPaired) return
        viewModelScope.launch {
            _ui.update { it.copy(isCreatingSession = true) }
            try {
                val res = api.createSession(
                    cfg,
                    CreateSessionRequest(
                        provider = provider,
                        workspace = workspace.trim(),
                        useWorktree = useWorktree,
                        turboMode = turboMode,
                        permissionMode = permissionMode,
                        model = model.trim(),
                        initialPrompt = initialPrompt.trim()
                    )
                )
                _ui.update { it.copy(isCreatingSession = false, showNewSessionSheet = false, browseResult = null) }
                refreshState(force = false, silent = true)
                val sid = res.session?.sessionId
                if (!sid.isNullOrBlank()) {
                    openSession(sid, showWaitIfRunning = initialPrompt.isNotBlank())
                } else {
                    showToast(res.message.ifBlank { "会话已创建" })
                }
            } catch (e: UnauthorizedException) {
                _ui.update { it.copy(isCreatingSession = false) }
                handleUnauthorized(e.message ?: "授权已失效")
            } catch (e: Exception) {
                _ui.update { it.copy(isCreatingSession = false) }
                showToast("创建失败：${e.message}")
            }
        }
    }

    fun openSession(sessionId: String, showWaitIfRunning: Boolean = false) {
        val cfg = store.load()
        if (!cfg.isPaired) return
        stopSessionSyncPoll()
        _ui.update {
            it.copy(
                activeTab = MainTab.AGENTS,
                activeSessionId = sessionId,
                sessionDetail = null,
                sessionLogs = emptyList(),
                optimisticPrompt = null,
                waitStartElapsedMs = if (showWaitIfRunning) SystemClock.elapsedRealtime() else 0L,
                gitDiff = null
            )
        }
        viewModelScope.launch {
            try {
                val detail = api.getSessionDetail(cfg, sessionId)
                if (_ui.value.activeSessionId != sessionId) return@launch
                val running = detail.status == "running"
                _ui.update {
                    it.copy(
                        sessionDetail = detail,
                        sessionLogs = detail.logs,
                        waitStartElapsedMs = if (running) {
                            if (it.waitStartElapsedMs > 0L) it.waitStartElapsedMs else SystemClock.elapsedRealtime()
                        } else 0L
                    )
                }
                if (running) ensureSessionSyncPoll()
            } catch (e: UnauthorizedException) {
                handleUnauthorized(e.message ?: "授权已失效")
            } catch (e: Exception) {
                showToast("加载会话失败：${e.message}")
            }
        }
    }

    fun closeSessionDetail() {
        stopSessionSyncPoll()
        _ui.update {
            it.copy(
                activeSessionId = null,
                sessionDetail = null,
                sessionLogs = emptyList(),
                optimisticPrompt = null,
                waitStartElapsedMs = 0L,
                gitDiff = null
            )
        }
    }

    fun sendTurn(promptRaw: String) {
        val sid = _ui.value.activeSessionId ?: return
        val prompt = promptRaw.trim()
        if (prompt.isEmpty()) return
        val cfg = store.load()
        if (!cfg.isPaired) return

        // 0ms optimistic render + live stopwatch
        _ui.update { st ->
            st.copy(
                optimisticPrompt = prompt,
                waitStartElapsedMs = SystemClock.elapsedRealtime(),
                sessionDetail = st.sessionDetail?.copy(status = "running")
            )
        }

        viewModelScope.launch {
            try {
                api.sendTurn(cfg, sid, prompt)
                ensureSessionSyncPoll()
            } catch (e: UnauthorizedException) {
                _ui.update { it.copy(optimisticPrompt = null, waitStartElapsedMs = 0L) }
                handleUnauthorized(e.message ?: "授权已失效")
            } catch (e: Exception) {
                _ui.update { st ->
                    st.copy(
                        optimisticPrompt = null,
                        waitStartElapsedMs = 0L,
                        sessionDetail = st.sessionDetail?.copy(status = "idle")
                    )
                }
                showToast("发送失败：${e.message}")
            }
        }
    }

    fun stopCurrentSession() {
        val sid = _ui.value.activeSessionId ?: return
        runAction("正在终止任务…") { cfg ->
            val r = api.stopSession(cfg, sid)
            showToast(r.message.ifBlank { "已停止" })
            syncCurrentSession()
        }
    }

    fun deleteCurrentSession() {
        val sid = _ui.value.activeSessionId ?: return
        runAction("正在删除会话…") { cfg ->
            val r = api.deleteSession(cfg, sid, removeWorktree = true)
            showToast(r.message.ifBlank { "已删除" })
            closeSessionDetail()
            refreshState(force = true, silent = true)
        }
    }

    fun loadCurrentGitDiff() {
        val sid = _ui.value.activeSessionId ?: return
        val cfg = store.load()
        if (!cfg.isPaired) return
        viewModelScope.launch {
            _ui.update { it.copy(isDiffLoading = true) }
            try {
                val diff = api.getGitDiff(cfg, sid)
                if (_ui.value.activeSessionId == sid) {
                    _ui.update { it.copy(gitDiff = diff, isDiffLoading = false) }
                }
            } catch (e: Exception) {
                _ui.update { it.copy(isDiffLoading = false) }
                showToast("读取 Diff 失败：${e.message}")
            }
        }
    }

    private fun ensureSessionSyncPoll() {
        if (syncPollJob?.isActive == true) return
        syncPollJob = viewModelScope.launch {
            while (isActive && _ui.value.activeSessionId != null) {
                delay(800L)
                syncCurrentSession()
            }
        }
    }

    private fun stopSessionSyncPoll() {
        syncPollJob?.cancel()
        syncPollJob = null
    }

    fun syncCurrentSession() {
        val sid = _ui.value.activeSessionId ?: return
        if (syncInFlight) return
        val cfg = store.load()
        if (!cfg.isPaired) return
        syncInFlight = true
        viewModelScope.launch {
            try {
                val lastSeq = _ui.value.sessionLogs.lastOrNull()?.seq ?: 0L
                val d = api.getSessionDetail(cfg, sid, afterSeq = lastSeq)
                if (_ui.value.activeSessionId != sid) return@launch
                _ui.update { st ->
                    val mergedDetail = st.sessionDetail?.copy(
                        status = d.status,
                        turnCount = d.turnCount,
                        lastSummary = d.lastSummary,
                        lastDurationMs = d.lastDurationMs,
                        lastFirstTokenMs = d.lastFirstTokenMs
                    ) ?: d
                    st.copy(sessionDetail = mergedDetail)
                }
                d.logs.forEach { applyIncomingLog(it) }
                if (d.status != "running") {
                    _ui.update { it.copy(waitStartElapsedMs = 0L, optimisticPrompt = null) }
                    stopSessionSyncPoll()
                    refreshState(force = false, silent = true)
                }
            } catch (_: Exception) {
                // Swallow transient poll failures
            } finally {
                syncInFlight = false
            }
        }
    }

    private fun applyIncomingLog(log: AgentLogEntry) {
        _ui.update { st ->
            var nextOpt = st.optimisticPrompt
            if (log.kind == "user" && nextOpt != null && log.text == nextOpt) {
                nextOpt = null
            }
            val nextWait = if (log.kind == "assistant" || log.kind == "stderr") 0L else st.waitStartElapsedMs
            val current = st.sessionLogs.toMutableList()
            val idx = current.indexOfFirst { it.seq == log.seq }
            if (idx >= 0) {
                current[idx] = log
            } else {
                current.add(log)
            }
            st.copy(
                sessionLogs = current,
                optimisticPrompt = nextOpt,
                waitStartElapsedMs = nextWait
            )
        }
    }

    private fun upsertSessionSummary(summary: AgentSessionSummary) {
        _ui.update { st ->
            val rs = st.remoteState ?: return@update st
            val list = rs.agentSessions.toMutableList()
            val idx = list.indexOfFirst { it.sessionId == summary.sessionId }
            if (idx >= 0) list[idx] = summary else list.add(0, summary)
            st.copy(remoteState = rs.copy(agentSessions = list))
        }
    }

    private fun applySessionSummaryToDetail(summary: AgentSessionSummary) {
        _ui.update { st ->
            val cur = st.sessionDetail ?: return@update st
            if (cur.sessionId != summary.sessionId) return@update st
            st.copy(
                sessionDetail = cur.copy(
                    title = summary.title,
                    status = summary.status,
                    turnCount = summary.turnCount,
                    lastSummary = summary.lastSummary,
                    lastDurationMs = summary.lastDurationMs,
                    lastFirstTokenMs = summary.lastFirstTokenMs
                )
            )
        }
    }

    // ==================== Tab 4: Settings & Connection ====================

    fun updateRouteSettings(lanUrl: String, publicUrl: String, routeMode: RouteMode) {
        val next = store.load().copy(
            lanUrl = QrPayloadParser.normalizeBaseUrl(lanUrl),
            publicUrl = QrPayloadParser.normalizeBaseUrl(publicUrl),
            routeMode = routeMode
        )
        store.save(next)
        _ui.update { it.copy(config = next) }
        viewModelScope.launch {
            val resolved = api.resolveBestRoute(next)
            updateRouteUi()
            sse.restart()
            if (resolved != null) {
                showToast("✓ 已切换至 ${resolved.kind.label} (${resolved.latencyMs}ms)")
                refreshState(force = false, silent = true)
            } else {
                showToast("已保存线路配置，正在尝试重连…")
            }
        }
    }

    fun setKeepAliveEnabled(enabled: Boolean) {
        val next = store.load().copy(keepAliveEnabled = enabled)
        store.save(next)
        _ui.update { it.copy(config = next) }
        if (enabled) {
            RemoteKeepAliveService.start(app)
            showToast("已开启后台保活通知（锁屏也能收原生提醒）")
        } else {
            RemoteKeepAliveService.stop(app)
            showToast("已关闭后台保活服务")
        }
    }

    fun sendTestWebhookNotify() = runAction("正在发送桌面端 Webhook 测试…") { cfg ->
        val r = api.sendTestNotify(cfg)
        showToast(r.message.ifBlank { "已发送" })
    }

    fun sendTestLocalNotification() {
        val ok = NotificationHelper.notifyAgentEvent(
            app,
            _ui.value.remoteState?.agentSessions?.firstOrNull()?.sessionId,
            "📱 FTC Remote 原生通知测试",
            "本机安卓系统通知通道正常！Agent 任务完成时将立即弹出提醒。"
        )
        showToast(if (ok) "✓ 已发送安卓原生通知" else "未获得通知权限，请在系统设置中允许 FTC Remote 通知")
    }

    fun logoutDevice() {
        val cfg = store.load()
        viewModelScope.launch {
            runCatching { api.logout(cfg) }
            handleUnauthorized("已注销本机授权。")
        }
    }

    private fun handleUnauthorized(message: String) {
        stopSessionSyncPoll()
        sse.stop()
        RemoteKeepAliveService.stop(app)
        store.clearAuth()
        _ui.update {
            MainUiState(
                config = store.load(),
                pairError = message
            )
        }
    }

    private fun updateRouteUi() {
        _ui.update {
            it.copy(
                activeRoute = api.activeRouteKind,
                activeBaseUrl = api.activeBaseUrl,
                latencyMs = api.lastLatencyMs
            )
        }
    }

    private fun runAction(pendingMsg: String, block: suspend (SavedConnectionConfig) -> Unit) {
        val cfg = store.load()
        if (!cfg.isPaired) return
        showToast(pendingMsg)
        viewModelScope.launch {
            try {
                block(cfg)
            } catch (e: UnauthorizedException) {
                handleUnauthorized(e.message ?: "授权已失效")
            } catch (e: Exception) {
                showToast("操作失败：${e.message}")
            }
        }
    }

    fun showToast(msg: String) {
        _ui.update { it.copy(toastMessage = msg) }
        toastJob?.cancel()
        toastJob = viewModelScope.launch {
            delay(3000L)
            _ui.update { if (it.toastMessage == msg) it.copy(toastMessage = null) else it }
        }
    }

    fun defaultDeviceName(): String {
        val brand = Build.MANUFACTURER.orEmpty().trim()
        val model = Build.MODEL.orEmpty().trim()
        val full = if (model.startsWith(brand, ignoreCase = true)) model else "$brand $model".trim()
        return full.ifBlank { "Android 手机" }
    }

    override fun onCleared() {
        stopSessionSyncPoll()
        if (!store.load().keepAliveEnabled) {
            sse.stop()
        }
        super.onCleared()
    }
}
