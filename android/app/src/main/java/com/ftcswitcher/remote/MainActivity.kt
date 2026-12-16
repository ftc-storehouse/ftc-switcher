package com.ftcswitcher.remote

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.ftcswitcher.remote.data.ActiveRouteKind
import com.ftcswitcher.remote.service.NotificationHelper
import com.ftcswitcher.remote.ui.MainTab
import com.ftcswitcher.remote.ui.MainUiState
import com.ftcswitcher.remote.ui.MainViewModel
import com.ftcswitcher.remote.ui.QrCaptureActivity
import com.ftcswitcher.remote.ui.components.BadgeTone
import com.ftcswitcher.remote.ui.components.FtcBadge
import com.ftcswitcher.remote.ui.components.SmallOutlineButton
import com.ftcswitcher.remote.ui.components.StatusDot
import com.ftcswitcher.remote.ui.screens.AgentsScreen
import com.ftcswitcher.remote.ui.screens.MultiRelayScreen
import com.ftcswitcher.remote.ui.screens.NewSessionSheet
import com.ftcswitcher.remote.ui.screens.PairScreen
import com.ftcswitcher.remote.ui.screens.SessionDetailScreen
import com.ftcswitcher.remote.ui.screens.SettingsScreen
import com.ftcswitcher.remote.ui.screens.SwitchScreen
import com.ftcswitcher.remote.ui.theme.FtcColors
import com.ftcswitcher.remote.ui.theme.FtcRemoteTheme
import com.journeyapps.barcodescanner.ScanContract
import com.journeyapps.barcodescanner.ScanOptions

class MainActivity : ComponentActivity() {
    private val vm: MainViewModel by viewModels()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        handleIncomingIntent(intent)

        setContent {
            FtcRemoteTheme {
                val ui by vm.ui.collectAsStateWithLifecycle()

                // Request Android 13+ notification permission politely on first launch
                val notifPermLauncher = rememberLauncherForActivityResult(
                    ActivityResultContracts.RequestPermission()
                ) { }

                LaunchedEffect(Unit) {
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                        val ok = ContextCompat.checkSelfPermission(
                            this@MainActivity,
                            Manifest.permission.POST_NOTIFICATIONS
                        ) == PackageManager.PERMISSION_GRANTED
                        if (!ok) {
                            notifPermLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                        }
                    }
                }

                // Built-in offline ZXing QR scanner launcher
                val qrLauncher = rememberLauncherForActivityResult(ScanContract()) { result ->
                    val contents = result.contents
                    if (!contents.isNullOrBlank()) {
                        vm.handleQrScanned(contents)
                    }
                }

                val launchQrScanner = {
                    val opts = ScanOptions().apply {
                        setDesiredBarcodeFormats(ScanOptions.QR_CODE)
                        setPrompt("请对准桌面端 FTC Switcher 二维码")
                        setBeepEnabled(false)
                        setOrientationLocked(true)
                        setCaptureActivity(QrCaptureActivity::class.java)
                    }
                    qrLauncher.launch(opts)
                }

                Box(modifier = Modifier.fillMaxSize().background(FtcColors.Bg)) {
                    if (!ui.isPaired) {
                        PairScreen(
                            config = ui.config,
                            defaultDeviceName = vm.defaultDeviceName(),
                            isPairing = ui.isPairing,
                            pairError = ui.pairError,
                            onScanQr = launchQrScanner,
                            onSubmitPair = { url, code, label -> vm.pairWithServer(url, code, label) }
                        )
                    } else {
                        MainDashboard(
                            ui = ui,
                            vm = vm,
                            onScanQr = launchQrScanner
                        )
                    }

                    // Full-screen Session Detail overlay
                    if (ui.isPaired && ui.activeSessionId != null) {
                        SessionDetailScreen(
                            detail = ui.sessionDetail,
                            logs = ui.sessionLogs,
                            optimisticPrompt = ui.optimisticPrompt,
                            waitStartElapsedMs = ui.waitStartElapsedMs,
                            gitDiff = ui.gitDiff,
                            isDiffLoading = ui.isDiffLoading,
                            onBack = { vm.closeSessionDetail() },
                            onSendTurn = { vm.sendTurn(it) },
                            onStop = { vm.stopCurrentSession() },
                            onDelete = { vm.deleteCurrentSession() },
                            onLoadDiff = { vm.loadCurrentGitDiff() },
                            onCopiedToast = { vm.showToast(it) }
                        )
                    }

                    // New Agent Session bottom sheet
                    if (ui.isPaired && ui.showNewSessionSheet) {
                        NewSessionSheet(
                            clis = ui.remoteState?.agentClis.orEmpty(),
                            recentWorkspaces = ui.remoteState?.recentWorkspaces.orEmpty(),
                            initialProvider = ui.preferredNewProvider,
                            isCreating = ui.isCreatingSession,
                            browseResult = ui.browseResult,
                            isBrowsing = ui.isBrowsing,
                            onBrowse = { vm.browseDirectory(it) },
                            onDismiss = { vm.closeNewSessionSheet() },
                            onCreate = { prov, ws, perm, turbo, wt, model, prompt ->
                                vm.createSession(prov, ws, perm, turbo, wt, model, prompt)
                            }
                        )
                    }

                    // Floating Toast Banner
                    AnimatedVisibility(
                        visible = !ui.toastMessage.isNullOrBlank(),
                        enter = fadeIn(),
                        exit = fadeOut(),
                        modifier = Modifier
                            .align(Alignment.TopCenter)
                            .statusBarsPadding()
                            .padding(top = 58.dp, start = 16.dp, end = 16.dp)
                    ) {
                        Surface(
                            shape = RoundedCornerShape(999.dp),
                            color = Color(0xFF1E293B),
                            border = BorderStroke(1.dp, FtcColors.Border),
                            shadowElevation = 10.dp
                        ) {
                            Text(
                                text = ui.toastMessage.orEmpty(),
                                color = FtcColors.Text,
                                fontSize = 12.5.sp,
                                modifier = Modifier.padding(horizontal = 16.dp, vertical = 9.dp)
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

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleIncomingIntent(intent)
    }

    private fun handleIncomingIntent(intent: Intent?) {
        if (intent == null) return
        val sessionFromNotif = intent.getStringExtra(NotificationHelper.EXTRA_OPEN_SESSION_ID)
        if (!sessionFromNotif.isNullOrBlank() && vm.ui.value.isPaired) {
            vm.openSession(sessionFromNotif)
            return
        }
        val uri = intent.dataString
        if (!uri.isNullOrBlank() && uri.startsWith("ftcremote://", ignoreCase = true)) {
            vm.handleQrScanned(uri)
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun MainDashboard(
    ui: MainUiState,
    vm: MainViewModel,
    onScanQr: () -> Unit
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(FtcColors.Bg)
            .statusBarsPadding()
    ) {
        // Top App Bar
        Surface(
            color = FtcColors.Bg,
            border = BorderStroke(0.5.dp, FtcColors.Border)
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 14.dp, vertical = 10.dp),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    StatusDot(online = ui.sseConnected)
                    Text("FTC Remote", fontWeight = FontWeight.Bold, fontSize = 16.sp, color = FtcColors.Text)
                    val routeTxt = when {
                        !ui.sseConnected -> "重连中"
                        ui.activeRoute == ActiveRouteKind.LAN ->
                            if (ui.latencyMs > 0) "局域网 ${ui.latencyMs}ms" else "局域网直连"
                        ui.activeRoute == ActiveRouteKind.TUNNEL ->
                            if (ui.latencyMs > 0) "隧道 ${ui.latencyMs}ms" else "实时在线"
                        else -> "实时在线"
                    }
                    FtcBadge(routeTxt, if (ui.sseConnected) BadgeTone.OK else BadgeTone.WARN)
                }

                SmallOutlineButton("↻ 刷新") { vm.refreshState(force = true) }
            }
        }

        // Pull-to-refresh body
        PullToRefreshBox(
            isRefreshing = ui.isRefreshing,
            onRefresh = { vm.refreshState(force = true) },
            modifier = Modifier.weight(1f).fillMaxWidth()
        ) {
            when (ui.activeTab) {
                MainTab.SWITCH -> SwitchScreen(
                    state = ui.remoteState,
                    onSwitchAg = { vm.switchAntigravity(it) },
                    onSwitchAgNext = { vm.switchAntigravityNext() },
                    onSwitchCodex = { mode, prov, acc -> vm.switchCodex(mode, prov, acc) }
                )
                MainTab.AGENTS -> AgentsScreen(
                    state = ui.remoteState,
                    onOpenNewSession = { vm.openNewSessionSheet(it) },
                    onOpenSession = { vm.openSession(it) }
                )
                MainTab.MULTI -> MultiRelayScreen(
                    state = ui.remoteState,
                    onMultiAction = { act, id -> vm.multiInstanceAction(act, id) },
                    onPackRelay = { ws, pr -> vm.packRelay(ws, pr) }
                )
                MainTab.SETTINGS -> SettingsScreen(
                    config = ui.config,
                    state = ui.remoteState,
                    activeRoute = ui.activeRoute,
                    activeBaseUrl = ui.activeBaseUrl,
                    latencyMs = ui.latencyMs,
                    onScanQr = onScanQr,
                    onSaveRoute = { lan, pub, mode -> vm.updateRouteSettings(lan, pub, mode) },
                    onToggleKeepAlive = { vm.setKeepAliveEnabled(it) },
                    onTestLocalNotify = { vm.sendTestLocalNotification() },
                    onTestWebhookNotify = { vm.sendTestWebhookNotify() },
                    onLogout = { vm.logoutDevice() }
                )
            }
        }

        // Bottom Navigation Bar
        Surface(
            color = Color(0xFF0F172A),
            border = BorderStroke(0.5.dp, FtcColors.Border)
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .navigationBarsPadding()
                    .padding(horizontal = 8.dp, vertical = 6.dp),
                horizontalArrangement = Arrangement.spacedBy(4.dp)
            ) {
                MainTab.entries.forEach { tab ->
                    val selected = ui.activeTab == tab
                    Surface(
                        modifier = Modifier
                            .weight(1f)
                            .clickable { vm.selectTab(tab) },
                        shape = RoundedCornerShape(10.dp),
                        color = if (selected) FtcColors.Accent.copy(alpha = 0.18f) else Color.Transparent
                    ) {
                        Column(
                            modifier = Modifier.padding(vertical = 6.dp),
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.spacedBy(2.dp)
                        ) {
                            Text(tab.icon, fontSize = 16.sp)
                            Text(
                                text = tab.title,
                                fontSize = 11.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = if (selected) FtcColors.Text else FtcColors.Muted
                            )
                        }
                    }
                }
            }
        }
    }
}
