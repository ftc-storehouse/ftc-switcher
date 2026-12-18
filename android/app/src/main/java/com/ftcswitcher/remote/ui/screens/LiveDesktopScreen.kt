package com.ftcswitcher.remote.ui.screens

import android.view.SurfaceHolder
import android.view.SurfaceView
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.calculateCentroid
import androidx.compose.foundation.gestures.calculatePan
import androidx.compose.foundation.gestures.calculateZoom
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.positionChanged
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import com.ftcswitcher.remote.data.ActiveRouteKind
import com.ftcswitcher.remote.data.ScreenStreamStats
import com.ftcswitcher.remote.data.StreamTransportStatusPayload
import com.ftcswitcher.remote.data.StreamableWindowInfo
import com.ftcswitcher.remote.data.VideoFramePacket
import com.ftcswitcher.remote.data.VideoFrameParser
import com.ftcswitcher.remote.data.VirtualDisplayStatusPayload
import com.ftcswitcher.remote.media.H264SurfaceDecoder
import com.ftcswitcher.remote.ui.theme.FtcColors
import com.ftcswitcher.remote.voice.VoiceUiState
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.launch
import kotlin.math.abs

/**
 * One-Tap 60fps Hardware MediaCodec SurfaceView Live Desktop Controller:
 * - Trackpad mode (anti-misclick virtual cursor, 1-finger move, tap left-click, 2-finger tap right-click, 2-finger scroll)
 *   vs Direct-Touch mode toggle
 * - Pinch-to-zoom (1x..4x) + pan
 * - Privacy single-window selector vs full desktop
 * - Translucent bottom floating remote bar (Voice command / 1-tap switch / Enter / Back to Terminal)
 */
@Composable
fun LiveDesktopScreen(
    videoFrames: SharedFlow<VideoFramePacket>,
    streamMode: String,
    targetWindow: StreamableWindowInfo?,
    windows: List<StreamableWindowInfo>,
    stats: ScreenStreamStats?,
    routeKind: ActiveRouteKind,
    latencyMs: Long,
    trackpadMode: Boolean,
    voiceState: VoiceUiState,
    transportStatus: StreamTransportStatusPayload? = null,
    virtualDisplayStatus: VirtualDisplayStatusPayload? = null,
    onEmergencyRestorePhysicalDisplay: () -> Unit = {},
    onToggleTrackpadMode: (Boolean) -> Unit,
    onSwitchStreamTarget: (StreamableWindowInfo?) -> Unit,
    onRequestKeyFrame: () -> Unit,
    onMouseEvent: (action: String, nx: Double, ny: Double, button: String, wheelDelta: Int) -> Unit,
    onKeyEvent: (vk: Int, ctrl: Boolean, alt: Boolean, shift: Boolean, win: Boolean) -> Unit,
    onSendText: (String) -> Unit,
    onQuickSwitchAccount: () -> Unit,
    onPickImage: () -> Unit,
    onStartVoice: ((String) -> Unit) -> Unit,
    onStopVoice: () -> Unit,
    onBackToTerminal: () -> Unit,
    onClose: () -> Unit
) {
    BackHandler { onClose() }

    val decoder = remember { H264SurfaceDecoder() }
    var activeCodecId by remember { mutableIntStateOf(stats?.codec ?: VideoFrameParser.CODEC_H264) }
    var scale by remember { mutableFloatStateOf(1f) }
    var panOffset by remember { mutableStateOf(Offset.Zero) }
    var cursorNorm by remember { mutableStateOf(Offset(0.5f, 0.5f)) }
    var viewportSize by remember { mutableStateOf(IntSize(1080, 1920)) }
    var showWindowPicker by remember { mutableStateOf(false) }
    var showTextDialog by remember { mutableStateOf(false) }
    var textInput by remember { mutableStateOf("") }
    var barCollapsed by remember { mutableStateOf(false) }

    val latestTrackpad by rememberUpdatedState(trackpadMode)
    val latestMouseCb by rememberUpdatedState(onMouseEvent)

    LaunchedEffect(stats?.codec) {
        stats?.codec?.let { if (it > 0) activeCodecId = it }
    }

    DisposableEffect(Unit) {
        onDispose { decoder.detachSurface() }
    }

    LaunchedEffect(videoFrames) {
        launch(Dispatchers.IO) {
            videoFrames.collect { frame ->
                if (frame.codec != activeCodecId) {
                    activeCodecId = frame.codec
                }
                decoder.decodeFrame(frame)
            }
        }
    }

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(Color.Black)
            .onSizeChanged { viewportSize = it }
    ) {
        // Hardware-decoded 60fps SurfaceView with pinch-to-zoom & pan transform
        Box(
            modifier = Modifier
                .fillMaxSize()
                .graphicsLayer(
                    scaleX = scale,
                    scaleY = scale,
                    translationX = panOffset.x,
                    translationY = panOffset.y
                )
        ) {
            AndroidView(
                factory = { ctx ->
                    SurfaceView(ctx).apply {
                        holder.addCallback(object : SurfaceHolder.Callback {
                            override fun surfaceCreated(holder: SurfaceHolder) {
                                decoder.attachSurface(holder.surface)
                                onRequestKeyFrame()
                            }

                            override fun surfaceChanged(holder: SurfaceHolder, format: Int, width: Int, height: Int) {
                                decoder.attachSurface(holder.surface)
                            }

                            override fun surfaceDestroyed(holder: SurfaceHolder) {
                                decoder.detachSurface()
                            }
                        })
                    }
                },
                modifier = Modifier.fillMaxSize()
            )
        }

        // Unified Touch / Trackpad / Pinch-to-Zoom Overlay
        Box(
            modifier = Modifier
                .fillMaxSize()
                .pointerInput(Unit) {
                    awaitEachGesture {
                        val firstDown = awaitFirstDown(requireUnconsumed = false)
                        val downPos = firstDown.position
                        val downTime = System.currentTimeMillis()
                        var maxPointers = 1
                        var movedDist = 0f
                        var prevSingle = downPos

                        while (true) {
                            val event = awaitPointerEvent()
                            val active = event.changes.filter { it.pressed }
                            if (active.size > maxPointers) maxPointers = active.size

                            if (active.isEmpty()) {
                                val elapsed = System.currentTimeMillis() - downTime
                                if (movedDist < 16f && elapsed < 320L) {
                                    if (maxPointers >= 2) {
                                        // Two-finger tap -> right click at cursor
                                        val cx = cursorNorm.x.toDouble()
                                        val cy = cursorNorm.y.toDouble()
                                        latestMouseCb("click", cx, cy, "right", 0)
                                    } else if (latestTrackpad) {
                                        // Trackpad single tap -> precise left click at virtual cursor
                                        latestMouseCb("click", cursorNorm.x.toDouble(), cursorNorm.y.toDouble(), "left", 0)
                                    } else {
                                        // Direct touch mode -> map tapped screen coordinate accounting for zoom/pan
                                        val w = viewportSize.width.coerceAtLeast(1).toFloat()
                                        val h = viewportSize.height.coerceAtLeast(1).toFloat()
                                        val cx = w / 2f
                                        val cy = h / 2f
                                        val unscaledX = ((downPos.x - cx - panOffset.x) / scale + cx) / w
                                        val unscaledY = ((downPos.y - cy - panOffset.y) / scale + cy) / h
                                        val nx = unscaledX.coerceIn(0f, 1f)
                                        val ny = unscaledY.coerceIn(0f, 1f)
                                        cursorNorm = Offset(nx, ny)
                                        latestMouseCb("click", nx.toDouble(), ny.toDouble(), "left", 0)
                                    }
                                }
                                break
                            }

                            if (active.size >= 2) {
                                val zoomChange = event.calculateZoom()
                                val panChange = event.calculatePan()
                                movedDist += abs(panChange.x) + abs(panChange.y) + abs(zoomChange - 1f) * 100f
                                if (abs(zoomChange - 1f) > 0.015f) {
                                    scale = (scale * zoomChange).coerceIn(1f, 4f)
                                    if (scale <= 1.02f) {
                                        scale = 1f
                                        panOffset = Offset.Zero
                                    }
                                } else if (scale > 1.05f) {
                                    val maxX = viewportSize.width * (scale - 1f) / 2f
                                    val maxY = viewportSize.height * (scale - 1f) / 2f
                                    panOffset = Offset(
                                        (panOffset.x + panChange.x).coerceIn(-maxX, maxX),
                                        (panOffset.y + panChange.y).coerceIn(-maxY, maxY)
                                    )
                                } else if (abs(panChange.y) > 4f) {
                                    // Two-finger vertical drag at 1x -> mouse wheel scroll
                                    val delta = (panChange.y * 3f).toInt()
                                    latestMouseCb("wheel", cursorNorm.x.toDouble(), cursorNorm.y.toDouble(), "left", delta)
                                }
                                active.forEach { if (it.positionChanged()) it.consume() }
                            } else {
                                val pt = active.first()
                                val delta = pt.position - prevSingle
                                prevSingle = pt.position
                                movedDist += abs(delta.x) + abs(delta.y)
                                if (latestTrackpad && (abs(delta.x) > 0.5f || abs(delta.y) > 0.5f)) {
                                    val sens = 1.35f / scale
                                    val nx = (cursorNorm.x + (delta.x * sens) / viewportSize.width.coerceAtLeast(1)).coerceIn(0f, 1f)
                                    val ny = (cursorNorm.y + (delta.y * sens) / viewportSize.height.coerceAtLeast(1)).coerceIn(0f, 1f)
                                    cursorNorm = Offset(nx, ny)
                                    latestMouseCb("move", nx.toDouble(), ny.toDouble(), "left", 0)
                                    pt.consume()
                                } else if (!latestTrackpad && scale > 1.05f) {
                                    val maxX = viewportSize.width * (scale - 1f) / 2f
                                    val maxY = viewportSize.height * (scale - 1f) / 2f
                                    panOffset = Offset(
                                        (panOffset.x + delta.x).coerceIn(-maxX, maxX),
                                        (panOffset.y + delta.y).coerceIn(-maxY, maxY)
                                    )
                                    pt.consume()
                                }
                            }
                        }
                    }
                }
        )

        // Precision Virtual Cursor Overlay (Trackpad Mode)
        if (trackpadMode) {
            Canvas(modifier = Modifier.fillMaxSize()) {
                val cx = size.width / 2f
                val cy = size.height / 2f
                val px = (cursorNorm.x * size.width - cx) * scale + cx + panOffset.x
                val py = (cursorNorm.y * size.height - cy) * scale + cy + panOffset.y
                drawCircle(Color(0x99000000), radius = 15f, center = Offset(px, py))
                drawCircle(Color(0xFF22D3EE), radius = 11f, center = Offset(px, py))
                drawCircle(Color.White, radius = 4.5f, center = Offset(px, py))
            }
        }

        // Top Translucent HUD + Non-Dismissible Privacy Display Warning Banner (08 §6#2)
        Column(
            modifier = Modifier
                .align(Alignment.TopCenter)
                .statusBarsPadding()
                .fillMaxWidth()
                .padding(horizontal = 10.dp, vertical = 6.dp),
            verticalArrangement = Arrangement.spacedBy(6.dp)
        ) {
            val codecLabel = VideoFrameParser.codecDisplayName(activeCodecId)
            val codecColor = when (activeCodecId) {
                VideoFrameParser.CODEC_AV1 -> FtcColors.Fast
                VideoFrameParser.CODEC_HEVC -> FtcColors.Ag
                VideoFrameParser.CODEC_JPEG -> FtcColors.Warn
                else -> FtcColors.Accent
            }
            val transportLabel = transportStatus?.transportDisplayLabel ?: "WS 兜底"
            val transportColor = when (transportStatus?.transportMode?.lowercase()) {
                "irohquicdirect" -> FtcColors.Cx
                "irohderprelay" -> FtcColors.Warn
                else -> Color(0xFF475569)
            }

            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(12.dp))
                    .background(Color(0xB80B101B))
                    .border(1.dp, Color(0x553B82F6), RoundedCornerShape(12.dp))
                    .horizontalScroll(rememberScrollState())
                    .padding(horizontal = 10.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                HudChip(
                    text = if (streamMode == "window") "🔒 ${targetWindow?.processName ?: "隐私窗口"}" else "🖥️ 全桌面",
                    bg = if (streamMode == "window") FtcColors.Ag else FtcColors.Accent
                ) { showWindowPicker = true }

                HudStaticBadge(text = codecLabel, bg = codecColor)
                HudStaticBadge(text = transportLabel, bg = transportColor)

                val fpsStr = stats?.let { "${it.actualFps.toInt()}fps · ${it.width}×${it.height}" } ?: "连接画面中…"
                val rttStr = if (latencyMs > 0) " · ${latencyMs}ms" else ""
                Text("${routeKind.label} · $fpsStr$rttStr", color = Color(0xFFE2E8F0), fontSize = 11.sp)

                HudChip(
                    text = if (trackpadMode) "🖱 触控板" else "👆 直触",
                    bg = if (trackpadMode) FtcColors.Fast else FtcColors.Cx
                ) { onToggleTrackpadMode(!trackpadMode) }

                if (scale > 1.05f) {
                    HudChip("1:1 复位", FtcColors.Card) { scale = 1f; panOffset = Offset.Zero }
                }

                HudChip("✕ 退出", FtcColors.Err, onClick = onClose)
            }

            // Mandatory non-dismissible warning banner whenever Privacy Virtual Display is active (08 §6#2)
            if (virtualDisplayStatus?.isPrivacyActive == true) {
                val banner = virtualDisplayStatus.banner
                val session = virtualDisplayStatus.session
                val blanked = session.physicalDisplaysBlanked || banner.physicalDisplaysBlanked
                val driverLabel = banner.driverName.ifBlank { virtualDisplayStatus.driver.driverName.ifBlank { "虚拟副屏" } }
                val hotkeyHint = banner.emergencyRestoreHotkeyHint.ifBlank { "Ctrl+Alt+Shift+R" }
                val migratedCount = maxOf(session.migratedWindowCount, banner.migratedWindowCount)

                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(12.dp))
                        .background(Color(0xEE7F1D1D))
                        .border(2.dp, FtcColors.Err, RoundedCornerShape(12.dp))
                        .padding(horizontal = 12.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                        Text(
                            text = if (blanked) "⚠️ 隐私虚拟屏已激活 · 电脑实体屏已黑屏（不可隐蔽）" else "⚠️ 隐私虚拟屏运行中（禁止隐蔽运行）",
                            color = Color.White,
                            fontSize = 12.sp,
                            fontWeight = FontWeight.Bold
                        )
                        Text(
                            text = "驱动：$driverLabel · 已迁移窗口 $migratedCount 个 · 电脑端紧急快捷键 $hotkeyHint",
                            color = Color(0xFFFECACA),
                            fontSize = 10.5.sp
                        )
                    }
                    Button(
                        onClick = onEmergencyRestorePhysicalDisplay,
                        colors = ButtonDefaults.buttonColors(containerColor = Color.White, contentColor = Color(0xFF991B1B)),
                        shape = RoundedCornerShape(8.dp),
                        contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp)
                    ) {
                        Text("🚨 紧急恢复实体屏", fontSize = 11.5.sp, fontWeight = FontWeight.ExtraBold)
                    }
                }
            }
        }

        // Listening banner
        if (voiceState.isListening) {
            Box(
                modifier = Modifier
                    .align(Alignment.Center)
                    .clip(RoundedCornerShape(14.dp))
                    .background(Color(0xDD111827))
                    .border(1.dp, FtcColors.Ag, RoundedCornerShape(14.dp))
                    .padding(horizontal = 18.dp, vertical = 12.dp)
            ) {
                Text(
                    "🎙 语音输入电脑：${voiceState.partialText.ifBlank { "请说话，松手/点击发送…" }}",
                    color = Color.White,
                    fontSize = 13.sp,
                    fontWeight = FontWeight.Medium
                )
            }
        }

        // Bottom Translucent Floating Remote Control Bar
        Column(
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .navigationBarsPadding()
                .padding(bottom = 10.dp, start = 10.dp, end = 10.dp),
            horizontalAlignment = Alignment.CenterHorizontally
        ) {
            if (barCollapsed) {
                HudChip("▲ 展开遥控条", Color(0xCC1E293B)) { barCollapsed = false }
            } else {
                Row(
                    modifier = Modifier
                        .clip(RoundedCornerShape(18.dp))
                        .background(Color(0xCC0F172A))
                        .border(1.dp, Color(0x663B82F6), RoundedCornerShape(18.dp))
                        .horizontalScroll(rememberScrollState())
                        .padding(horizontal = 10.dp, vertical = 8.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    HudChip(
                        text = if (voiceState.isListening) "⏹ 停止语音" else "🎙 语音指令",
                        bg = if (voiceState.isListening) FtcColors.Err else FtcColors.Ag
                    ) {
                        if (voiceState.isListening) onStopVoice()
                        else onStartVoice { spoken -> onSendText(spoken) }
                    }
                    HudChip("⚡ 一键切号", FtcColors.Warn, onClick = onQuickSwitchAccount)
                    HudChip("↵ 发送回车", FtcColors.Cx) { onKeyEvent(0x0D, false, false, false, false) }
                    HudChip("y↵", FtcColors.Cx) { onSendText("y\n") }
                    HudChip("⌨️ 打字", FtcColors.Accent) { showTextDialog = true }
                    HudChip("右键", FtcColors.Card) { onMouseEvent("click", cursorNorm.x.toDouble(), cursorNorm.y.toDouble(), "right", 0) }
                    HudChip("📷 传图", FtcColors.Fast, onClick = onPickImage)
                    HudChip("⌨ 切回终端", Color(0xFF334155), onClick = onBackToTerminal)
                    HudChip("▼", Color(0xFF1E293B)) { barCollapsed = true }
                }
            }
        }
    }

    if (showWindowPicker) {
        AlertDialog(
            onDismissRequest = { showWindowPicker = false },
            containerColor = FtcColors.Surface,
            title = { Text("选择实景串流模式", color = Color.White, fontSize = 16.sp, fontWeight = FontWeight.Bold) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(10.dp))
                            .background(if (streamMode == "desktop") FtcColors.Accent.copy(alpha = 0.25f) else FtcColors.Card)
                            .clickable {
                                showWindowPicker = false
                                onSwitchStreamTarget(null)
                            }
                            .padding(12.dp),
                        horizontalArrangement = Arrangement.SpaceBetween
                    ) {
                        Text("🖥️ 全桌面 DXGI 硬件串流", color = Color.White, fontWeight = FontWeight.SemiBold, fontSize = 13.sp)
                        Text("60fps", color = FtcColors.Fast, fontSize = 11.sp)
                    }
                    Text("🔒 隐私模式（仅串流指定单窗口，不泄露其他桌面）：", color = FtcColors.TextSub, fontSize = 11.sp)
                    windows.take(8).forEach { w ->
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .clip(RoundedCornerShape(10.dp))
                                .background(if (targetWindow?.hwnd == w.hwnd) FtcColors.Ag.copy(alpha = 0.25f) else FtcColors.Card)
                                .clickable {
                                    showWindowPicker = false
                                    onSwitchStreamTarget(w)
                                }
                                .padding(10.dp),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(w.title.take(36), color = Color.White, fontSize = 12.sp, maxLines = 1)
                                Text("${w.processName} · ${w.width}×${w.height}", color = FtcColors.TextDim, fontSize = 10.sp)
                            }
                            if (w.isAiIde) Text("AI", color = FtcColors.Ag, fontSize = 10.sp, fontWeight = FontWeight.Bold)
                        }
                    }
                }
            },
            confirmButton = {
                TextButton(onClick = { showWindowPicker = false }) { Text("关闭") }
            }
        )
    }

    if (showTextDialog) {
        AlertDialog(
            onDismissRequest = { showTextDialog = false },
            containerColor = FtcColors.Surface,
            title = { Text("输入文字注入电脑光标处", color = Color.White, fontSize = 15.sp) },
            text = {
                OutlinedTextField(
                    value = textInput,
                    onValueChange = { textInput = it },
                    placeholder = { Text("支持中英文与命令…", color = FtcColors.TextDim) },
                    modifier = Modifier.fillMaxWidth()
                )
            },
            confirmButton = {
                Button(onClick = {
                    if (textInput.isNotBlank()) onSendText(textInput)
                    textInput = ""
                    showTextDialog = false
                }) { Text("发送并注入") }
            },
            dismissButton = {
                TextButton(onClick = { showTextDialog = false }) { Text("取消") }
            }
        )
    }
}

@Composable
private fun HudChip(text: String, bg: Color, onClick: () -> Unit) {
    Box(
        modifier = Modifier
            .clip(CircleShape)
            .background(bg.copy(alpha = 0.85f))
            .clickable(onClick = onClick)
            .padding(horizontal = 11.dp, vertical = 6.dp)
    ) {
        Text(text, color = Color.White, fontSize = 11.sp, fontWeight = FontWeight.SemiBold, maxLines = 1)
    }
}

@Composable
private fun HudStaticBadge(text: String, bg: Color) {
    Box(
        modifier = Modifier
            .clip(RoundedCornerShape(6.dp))
            .background(bg.copy(alpha = 0.28f))
            .border(1.dp, bg.copy(alpha = 0.85f), RoundedCornerShape(6.dp))
            .padding(horizontal = 7.dp, vertical = 3.dp)
    ) {
        Text(text, color = Color.White, fontSize = 10.5.sp, fontWeight = FontWeight.Bold, maxLines = 1)
    }
}
