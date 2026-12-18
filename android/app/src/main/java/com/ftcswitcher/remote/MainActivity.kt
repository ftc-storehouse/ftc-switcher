package com.ftcswitcher.remote

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.ftcswitcher.remote.service.NotificationHelper
import com.ftcswitcher.remote.ui.MainTab
import com.ftcswitcher.remote.ui.MainUiState
import com.ftcswitcher.remote.ui.MainViewModel
import com.ftcswitcher.remote.ui.QrCaptureActivity
import com.ftcswitcher.remote.ui.components.*
import com.ftcswitcher.remote.ui.screens.*
import com.ftcswitcher.remote.ui.theme.FtcColors
import com.ftcswitcher.remote.ui.theme.FtcRemoteTheme
import com.ftcswitcher.remote.voice.VoiceInputController
import com.ftcswitcher.remote.voice.VoiceUiState
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions
import java.io.File

class MainActivity : ComponentActivity() {
    private val vm: MainViewModel by viewModels()
    private lateinit var voiceController: VoiceInputController
    private var pendingVoiceCallback: ((String) -> Unit)? = null
    private var pendingCameraFile: File? = null

    private val notifPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { }

    private val audioPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { granted ->
        val cb = pendingVoiceCallback
        pendingVoiceCallback = null
        if (granted && cb != null) voiceController.startListening(cb)
        else if (!granted) vm.showToast("需要麦克风权限才能使用原生语音输入")
    }

    private val qrLauncher = registerForActivityResult(ScanContract()) { result ->
        val text = result?.contents
        if (!text.isNullOrBlank()) vm.handleQrScanned(text)
    }

    private val pickImageLauncher = registerForActivityResult(
        ActivityResultContracts.PickVisualMedia()
    ) { uri: Uri? ->
        if (uri != null) uploadUriToDesktop(uri, "mobile-photo.jpg")
    }

    private val takePhotoLauncher = registerForActivityResult(
        ActivityResultContracts.TakePicture()
    ) { ok ->
        val file = pendingCameraFile
        pendingCameraFile = null
        if (ok && file != null && file.exists()) {
            val bytes = runCatching { file.readBytes() }.getOrNull()
            if (bytes != null && bytes.isNotEmpty()) {
                vm.uploadImageToDesktop(bytes, file.name, target = "both")
            }
            runCatching { file.delete() }
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        voiceController = VoiceInputController(this)

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            if (ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                notifPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
            }
        }

        handleIncomingIntent(intent)

        setContent {
            FtcRemoteTheme {
                val state by vm.ui.collectAsStateWithLifecycle()
                val voiceState by voiceController.state.collectAsStateWithLifecycle()

                LaunchedEffect(voiceState.error) {
                    voiceState.error?.let { vm.showToast(it) }
                }

                Box(modifier = Modifier.fillMaxSize().background(FtcColors.Bg)) {
                    if (!state.isPaired) {
                        PairScreen(
                            initialUrl = state.config.lanUrl.ifBlank { state.config.publicUrl },
                            deviceFingerprint = state.config.deviceFingerprint,
                            isPairing = state.isPairing,
                            errorText = state.pairError,
                            onScanQr = { launchQrScanner() },
                            onDiscoverLan = { onFound -> vm.discoverLanHostForPairing(onFound) },
                            onPair = { url, code -> vm.pairWithServer(url, code) }
                        )
                    } else {
                        MainDashboard(
                            state = state,
                            voiceState = voiceState,
                            vm = vm,
                            onScanQr = { launchQrScanner() },
                            onTakePhoto = { launchCameraCapture() },
                            onPickImage = { launchGalleryPicker() },
                            onStartVoice = { cb -> startVoiceWithPermission(cb) },
                            onStopVoice = { voiceController.stopAndCommit() }
                        )
                    }

                    // Overlay 1: AI Session Detail Screen
                    if (state.isPaired && state.activeSessionId != null && !state.isLiveDesktopOpen) {
                        SessionDetailScreen(
                            detail = state.sessionDetail,
                            logs = state.sessionLogs,
                            optimisticPrompt = state.optimisticPrompt,
                            waitStartElapsedMs = state.waitStartElapsedMs ?: 0L,
                            gitDiff = state.gitDiff,
                            isDiffLoading = state.isDiffLoading,
                            onBack = { vm.closeSessionDetail() },
                            onSendTurn = { vm.sendTurn(it) },
                            onStop = { vm.stopCurrentSession() },
                            onDelete = { vm.deleteCurrentSession() },
                            onLoadDiff = { vm.loadCurrentGitDiff() },
                            onCopiedToast = { vm.showToast(it) },
                            voiceState = voiceState,
                            onStartVoice = { cb -> startVoiceWithPermission(cb) },
                            onStopVoice = { voiceController.stopAndCommit() },
                            onPickImage = { launchGalleryPicker() }
                        )
                    }

                    // Overlay 2: Fullscreen 60fps Hardware MediaCodec Live Desktop Control
                    if (state.isPaired && state.isLiveDesktopOpen) {
                        LiveDesktopScreen(
                            videoFrames = vm.videoFrames,
                            streamMode = state.streamMode,
                            targetWindow = state.streamTargetWindow,
                            windows = state.streamableWindows,
                            stats = state.streamStats,
                            routeKind = state.activeRoute,
                            latencyMs = state.latencyMs,
                            trackpadMode = state.trackpadMode,
                            voiceState = voiceState,
                            transportStatus = state.streamTransportStatus,
                            virtualDisplayStatus = state.virtualDisplayStatus,
                            onEmergencyRestorePhysicalDisplay = { vm.triggerVirtualDisplayEmergencyRestore() },
                            onToggleTrackpadMode = { vm.setTrackpadMode(it) },
                            onSwitchStreamTarget = { win -> vm.switchLiveStreamTarget(win) },
                            onRequestKeyFrame = { vm.requestStreamKeyFrame() },
                            onMouseEvent = { a, x, y, b, w -> vm.sendMouse(a, x, y, b, w) },
                            onKeyEvent = { vk, c, a, s, w -> vm.sendKey(vk, c, a, s, w) },
                            onSendText = { vm.sendDesktopText(it) },
                            onQuickSwitchAccount = { vm.switchAntigravityNext() },
                            onPickImage = { launchGalleryPicker() },
                            onStartVoice = { cb -> startVoiceWithPermission(cb) },
                            onStopVoice = { voiceController.stopAndCommit() },
                            onBackToTerminal = { vm.closeLiveDesktop(jumpToTerminal = true) },
                            onClose = { vm.closeLiveDesktop(jumpToTerminal = false) }
                        )
                    }

                    // Overlay 3: New Agent Session Bottom Sheet
                    if (state.showNewSessionSheet) {
                        NewSessionSheet(
                            clis = state.remoteState?.agentClis.orEmpty(),
                            recentWorkspaces = state.remoteState?.recentWorkspaces.orEmpty(),
                            initialProvider = state.preferredNewProvider,
                            isCreating = state.isCreatingSession,
                            browseResult = state.browseResult,
                            isBrowsing = state.isBrowsing,
                            onDismiss = { vm.closeNewSessionSheet() },
                            onBrowse = { vm.browseDirectory(it) },
                            onCreate = { prov, ws, perm, turbo, wt, model, prompt ->
                                vm.createSession(prov, ws, wt, turbo, perm, model, prompt)
                            }
                        )
                    }

                    // Top Floating Toast Pill
                    state.toastMessage?.let { toast ->
                        Surface(
                            modifier = Modifier
                                .align(Alignment.TopCenter)
                                .statusBarsPadding()
                                .padding(top = 56.dp, start = 20.dp, end = 20.dp),
                            shape = RoundedCornerShape(999.dp),
                            color = FtcColors.CardAlt,
                            border = BorderStroke(1.dp, FtcColors.Accent.copy(alpha = 0.65f)),
                            shadowElevation = 6.dp
                        ) {
                            Text(
                                text = toast,
                                color = FtcColors.Text,
                                fontSize = 12.sp,
                                fontWeight = FontWeight.Medium,
                                modifier = Modifier.padding(horizontal = 16.dp, vertical = 8.dp)
                            )
                        }
                    }
                }
            }
        }
    }

    override fun onResume() {
        super.onResume()
        vm.onAppForeground()
    }

    override fun onDestroy() {
        voiceController.destroy()
        super.onDestroy()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleIncomingIntent(intent)
    }

    private fun handleIncomingIntent(intent: Intent?) {
        if (intent == null) return
        val sessionId = intent.getStringExtra(NotificationHelper.EXTRA_OPEN_SESSION_ID)
        if (!sessionId.isNullOrBlank()) {
            vm.selectTab(MainTab.AGENTS)
            vm.openSession(sessionId)
            return
        }
        val data = intent.dataString
        if (!data.isNullOrBlank() && data.startsWith("ftcremote://", ignoreCase = true)) {
            vm.handleQrScanned(data)
        }
    }

    private fun startVoiceWithPermission(onResult: (String) -> Unit) {
        if (ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED) {
            voiceController.startListening(onResult)
        } else {
            pendingVoiceCallback = onResult
            audioPermissionLauncher.launch(Manifest.permission.RECORD_AUDIO)
        }
    }

    private fun launchGalleryPicker() {
        pickImageLauncher.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
    }

    private fun launchCameraCapture() {
        try {
            val dir = File(cacheDir, "camera_uploads").apply { mkdirs() }
            val file = File(dir, "cam-${System.currentTimeMillis()}.jpg")
            pendingCameraFile = file
            val uri = FileProvider.getUriForFile(this, "${packageName}.fileprovider", file)
            takePhotoLauncher.launch(uri)
        } catch (e: Exception) {
            vm.showToast("无法打开相机：${e.message}")
        }
    }

    private fun uploadUriToDesktop(uri: Uri, defaultName: String) {
        try {
            val bytes = contentResolver.openInputStream(uri)?.use { it.readBytes() }
            if (bytes == null || bytes.isEmpty()) {
                vm.showToast("读取图片失败")
                return
            }
            vm.uploadImageToDesktop(bytes, defaultName, target = "both")
        } catch (e: Exception) {
            vm.showToast("读取图片失败：${e.message}")
        }
    }

    private fun launchQrScanner() {
        val opts = ScanOptions().apply {
            setCaptureActivity(QrCaptureActivity::class.java)
            setDesiredBarcodeFormats(ScanOptions.QR_CODE)
            setPrompt("扫描桌面端 FTC Switcher 配对二维码（一次终身免扫）")
            setBeepEnabled(true)
            setOrientationLocked(true)
        }
        qrLauncher.launch(opts)
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun MainDashboard(
    state: MainUiState,
    voiceState: VoiceUiState,
    vm: MainViewModel,
    onScanQr: () -> Unit,
    onTakePhoto: () -> Unit,
    onPickImage: () -> Unit,
    onStartVoice: ((String) -> Unit) -> Unit,
    onStopVoice: () -> Unit
) {
    val ag = state.remoteState?.antigravity
    val activeRole = state.remoteState?.companion?.characterName?.takeIf { it.isNotBlank() }
        ?: ag?.activeAccount?.email?.substringBefore('@')
        ?: "FTC 主机"
    val active5h = ag?.activeQuota?.fiveHourRemainingPercent
    val routeLabel = buildString {
        append(state.activeRoute.label)
        if (state.latencyMs > 0) append(" ${state.latencyMs}ms")
    }

    Scaffold(
        containerColor = FtcColors.Bg,
        topBar = {
            Surface(color = FtcColors.Surface, tonalElevation = 2.dp) {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .statusBarsPadding()
                        .padding(horizontal = 12.dp, vertical = 8.dp),
                    verticalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    // Row 1: Role + Online Status + Route/RTT + 1-Tap Switch + 1-Tap 60fps Live Desktop!
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        StatusDot(online = state.wsConnected)
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = "$activeRole · ${if (active5h != null) "5h ${active5h.toInt()}%" else "在线"}",
                                color = FtcColors.Text,
                                fontSize = 14.sp,
                                fontWeight = FontWeight.Bold,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                            Text(
                                text = "$routeLabel${if (state.wsConnected) " · WS 实时" else " · 自动续连中"}",
                                color = if (state.wsConnected) FtcColors.FastSoft else FtcColors.WarnSoft,
                                fontSize = 10.5.sp,
                                maxLines = 1
                            )
                        }
                        SmallActionButton("⚡ 切号", FtcColors.Ag) { vm.switchAntigravityNext() }
                        SmallActionButton("👁 实景", FtcColors.Accent) { vm.openLiveDesktop(null) }
                    }

                    // Slim live quota strip at top
                    if (active5h != null) {
                        QuotaProgressBar(active5h, FtcColors.Ag)
                    }
                }
            }
        },
        bottomBar = {
            NavigationBar(
                containerColor = FtcColors.Surface,
                tonalElevation = 4.dp,
                modifier = Modifier.navigationBarsPadding()
            ) {
                MainTab.entries.forEach { tab ->
                    NavigationBarItem(
                        selected = state.activeTab == tab,
                        onClick = { vm.selectTab(tab) },
                        icon = { Text(tab.icon, fontSize = 18.sp) },
                        label = { Text(tab.title, fontSize = 11.sp, maxLines = 1) },
                        colors = NavigationBarItemDefaults.colors(
                            selectedIconColor = Color.White,
                            selectedTextColor = FtcColors.Accent,
                            indicatorColor = FtcColors.Accent.copy(alpha = 0.2f),
                            unselectedTextColor = FtcColors.Muted
                        )
                    )
                }
            }
        }
    ) { innerPadding ->
        Box(
            modifier = Modifier
                .fillMaxSize()
                .padding(innerPadding)
        ) {
            when (state.activeTab) {
                MainTab.AGENTS -> {
                    PullToRefreshBox(
                        isRefreshing = state.isRefreshing,
                        onRefresh = { vm.refreshState(force = true) },
                        modifier = Modifier.fillMaxSize()
                    ) {
                        AgentsScreen(
                            state = state.remoteState,
                            pendingApprovals = state.pendingApprovals,
                            voiceState = voiceState,
                            onNewSession = { vm.openNewSessionSheet(it) },
                            onOpenSession = { vm.openSession(it) },
                            onRespondApproval = { id, act -> vm.respondApproval(id, act) },
                            onOpenTerminal = { vm.selectTab(MainTab.TERMINAL) },
                            onOpenLiveDesktop = { vm.openLiveDesktop(null) },
                            onStartVoiceQuickPrompt = { _ ->
                                onStartVoice { spoken ->
                                    val activeSess = state.remoteState?.agentSessions?.firstOrNull()
                                    if (activeSess != null) {
                                        vm.openSession(activeSess.sessionId)
                                        vm.sendTurn(spoken)
                                    } else {
                                        vm.openNewSessionSheet("fast")
                                        vm.showToast("已识别语音：$spoken")
                                    }
                                }
                            },
                            onStopVoice = onStopVoice,
                            onPickImage = onPickImage
                        )
                    }
                }

                MainTab.TERMINAL -> {
                    TerminalScreen(
                        ptySessions = state.ptySessions,
                        activePtyId = state.activePtyId,
                        terminalLines = state.terminalLines,
                        pendingApprovals = state.pendingApprovals,
                        wsConnected = state.wsConnected,
                        voiceState = voiceState,
                        stateEpoch = state.activePtyEpoch,
                        predictedEcho = state.ptyPredictedEcho,
                        predictionStatus = state.ptyPredictionStatus,
                        onRequestSnapshot = { vm.requestPtySnapshot() },
                        onOpenNewPty = { vm.openNewPty() },
                        onSelectPty = { vm.selectPty(it) },
                        onClosePty = { vm.closePty(it) },
                        onSendInput = { vm.sendPtyInput(it) },
                        onRespondApproval = { id, act -> vm.respondApproval(id, act) },
                        onPasteClipboard = { vm.pullDesktopClipboard() },
                        onPickImage = onPickImage,
                        onOpenLiveDesktop = { vm.openLiveDesktop(null) },
                        onStartVoice = onStartVoice,
                        onStopVoice = onStopVoice
                    )
                }

                MainTab.WINDOWS_ACCOUNTS -> {
                    PullToRefreshBox(
                        isRefreshing = state.isRefreshing,
                        onRefresh = { vm.refreshState(force = true); vm.refreshStreamWindows() },
                        modifier = Modifier.fillMaxSize()
                    ) {
                        WindowsAndAccountsScreen(
                            state = state.remoteState,
                            windows = state.streamableWindows,
                            isUploadingImage = state.isUploadingImage,
                            lastDesktopClipboard = state.lastDesktopClipboard,
                            onRefreshWindows = { vm.refreshStreamWindows() },
                            onOpenFullDesktop = { vm.openLiveDesktop(null) },
                            onOpenPrivacyWindow = { win -> vm.openLiveDesktop(win) },
                            onPullClipboard = { vm.pullDesktopClipboard() },
                            onPushClipboard = { vm.pushAndroidClipboardToDesktop() },
                            onTakePhotoToPc = onTakePhoto,
                            onPickImageToPc = onPickImage,
                            onSwitchAg = { vm.switchAntigravity(it) },
                            onSwitchAgNext = { vm.switchAntigravityNext() },
                            onSwitchCodex = { m, p, a -> vm.switchCodex(m, p, a) },
                            onCloudSync = { vm.triggerCloudSync() },
                            onMultiAction = { a, i -> vm.multiInstanceAction(a, i) }
                        )
                    }
                }

                MainTab.SETTINGS -> {
                    SettingsScreen(
                        config = state.config,
                        state = state.remoteState,
                        wsConnected = state.wsConnected,
                        activeRoute = state.activeRoute,
                        activeBaseUrl = state.activeBaseUrl,
                        latencyMs = state.latencyMs,
                        streamTransportStatus = state.streamTransportStatus,
                        authScopes = state.authScopes,
                        issuedTokensByScope = state.issuedTokensByScope,
                        virtualDisplayStatus = state.virtualDisplayStatus,
                        lastEmergencyRestore = state.lastEmergencyRestore,
                        onRefreshSrStatus = { vm.refreshSr2Sr3Status() },
                        onIssueScopeToken = { scope -> vm.issueAuthScopeToken(scope) },
                        onRevokeScopeToken = { scope, tokenId, revokeAll -> vm.revokeAuthScope(scope, tokenId, revokeAll) },
                        onEmergencyRestoreDisplay = { vm.triggerVirtualDisplayEmergencyRestore() },
                        onRescanQr = onScanQr,
                        onSaveRoutes = { lan, vpn, sig, tUrl, tU, tP, pub, mode ->
                            vm.updateRouteSettings(lan, vpn, sig, tUrl, tU, tP, pub, mode)
                        },
                        onSetKeepAlive = { vm.setKeepAliveEnabled(it) },
                        onTestApprovalNotify = { vm.sendTestApprovalNotification() },
                        onTestWebhook = { vm.sendTestWebhookNotify() },
                        onLogout = { vm.logoutDevice() }
                    )
                }
            }
        }
    }
}
