package com.ftcswitcher.remote.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.PendingApprovalItem
import com.ftcswitcher.remote.data.PtySessionSummary
import com.ftcswitcher.remote.terminal.AnsiLine
import com.ftcswitcher.remote.terminal.PredictionStatus
import com.ftcswitcher.remote.ui.components.BadgeTone
import com.ftcswitcher.remote.ui.components.FtcBadge
import com.ftcswitcher.remote.ui.components.SmallActionButton
import com.ftcswitcher.remote.ui.theme.FtcColors
import com.ftcswitcher.remote.voice.VoiceUiState

@Composable
fun TerminalScreen(
    ptySessions: List<PtySessionSummary>,
    activePtyId: String?,
    terminalLines: List<AnsiLine>,
    pendingApprovals: List<PendingApprovalItem>,
    wsConnected: Boolean,
    voiceState: VoiceUiState,
    stateEpoch: Long = 0L,
    predictedEcho: String = "",
    predictionStatus: PredictionStatus = PredictionStatus.ACTIVE,
    onRequestSnapshot: () -> Unit = {},
    onOpenNewPty: () -> Unit,
    onSelectPty: (String) -> Unit,
    onClosePty: (String) -> Unit,
    onSendInput: (String) -> Unit,
    onRespondApproval: (String, String) -> Unit,
    onPasteClipboard: () -> Unit,
    onPickImage: () -> Unit,
    onOpenLiveDesktop: () -> Unit,
    onStartVoice: ((String) -> Unit) -> Unit,
    onStopVoice: () -> Unit
) {
    var cmdInput by remember { mutableStateOf("") }
    val listState = rememberLazyListState()

    LaunchedEffect(terminalLines.size) {
        if (terminalLines.isNotEmpty()) {
            runCatching { listState.scrollToItem(terminalLines.lastIndex) }
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(Color(0xFF070B12))
    ) {
        // Session tab bar
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .background(FtcColors.Surface)
                .horizontalScroll(rememberScrollState())
                .padding(horizontal = 10.dp, vertical = 6.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(6.dp)
        ) {
            ptySessions.forEach { sess ->
                val selected = sess.ptyId == activePtyId
                Row(
                    modifier = Modifier
                        .clip(RoundedCornerShape(8.dp))
                        .background(if (selected) FtcColors.Accent.copy(alpha = 0.22f) else FtcColors.Card)
                        .border(1.dp, if (selected) FtcColors.Accent else FtcColors.Border, RoundedCornerShape(8.dp))
                        .clickable { onSelectPty(sess.ptyId) }
                        .padding(horizontal = 10.dp, vertical = 5.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Text(
                        if (sess.isAlive) "●" else "○",
                        color = if (sess.isAlive) FtcColors.Cx else FtcColors.TextDim,
                        fontSize = 9.sp
                    )
                    Text(
                        sess.title.take(18),
                        color = if (selected) Color.White else FtcColors.TextSub,
                        fontSize = 11.sp,
                        fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal
                    )
                    Text(
                        "✕",
                        color = FtcColors.TextDim,
                        fontSize = 11.sp,
                        modifier = Modifier.clickable { onClosePty(sess.ptyId) }
                    )
                }
            }

            SmallActionButton("+ 新 ConPTY", FtcColors.Accent, onClick = onOpenNewPty)
            SmallActionButton("👁 实景直控", FtcColors.Ag, onClick = onOpenLiveDesktop)
        }

        // SR-3 Terminal Snapshot Epoch + Mosh Local Echo Prediction Status Bar
        if (activePtyId != null) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(FtcColors.Card)
                    .horizontalScroll(rememberScrollState())
                    .padding(horizontal = 10.dp, vertical = 5.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                FtcBadge(text = "Epoch #$stateEpoch", tone = BadgeTone.FAST)
                val (echoLabel, echoTone) = when {
                    predictionStatus == PredictionStatus.PASSWORD_SUPPRESSED -> "🔒 密码行 · 预测已暂停" to BadgeTone.WARN
                    predictionStatus == PredictionStatus.DISABLED -> "预测回显已关" to BadgeTone.NEUTRAL
                    predictedEcho.isNotEmpty() -> "⚡ 预测回显 (+${predictedEcho.length})" to BadgeTone.RUN
                    else -> "⚡ 本地预测回显就绪" to BadgeTone.OK
                }
                FtcBadge(text = echoLabel, tone = echoTone)
                SmallActionButton(
                    text = "↻ 刷新快照",
                    color = FtcColors.Fast,
                    enabled = wsConnected,
                    onClick = onRequestSnapshot
                )
            }
        }

        // Inline approval banner when ConPTY detects interactive [y/N] confirmation
        pendingApprovals.firstOrNull()?.let { apr ->
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .background(FtcColors.Warn.copy(alpha = 0.16f))
                    .border(1.dp, FtcColors.Warn.copy(alpha = 0.45f))
                    .padding(horizontal = 10.dp, vertical = 6.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                Text("⚡ ${apr.title}", color = FtcColors.Warn, fontSize = 11.sp, fontWeight = FontWeight.Bold, modifier = Modifier.weight(1f))
                SmallActionButton("✓ 允许", FtcColors.Cx) { onRespondApproval(apr.approvalId, "approve") }
                SmallActionButton("✕ 拒绝", FtcColors.Err) { onRespondApproval(apr.approvalId, "deny") }
            }
        }

        // Real ANSI Terminal Viewport
        Box(
            modifier = Modifier
                .weight(1f)
                .fillMaxWidth()
                .padding(horizontal = 8.dp, vertical = 4.dp)
        ) {
            if (activePtyId == null) {
                Column(
                    modifier = Modifier.align(Alignment.Center),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    Text("Windows 原生 ConPTY 真伪终端", color = FtcColors.Text, fontWeight = FontWeight.Bold, fontSize = 15.sp)
                    Text(
                        if (wsConnected) "完整支持交互式 y/N、方向键、Tab 补全、Ctrl+C 与 ANSI 实时输出" else "等待 WebSocket 连接建立…",
                        color = FtcColors.TextSub,
                        fontSize = 12.sp
                    )
                    Button(
                        onClick = onOpenNewPty,
                        enabled = wsConnected,
                        colors = ButtonDefaults.buttonColors(containerColor = FtcColors.Accent)
                    ) {
                        Text("⌨️ 打开 PowerShell / ConPTY 终端")
                    }
                }
            } else {
                SelectionContainer {
                    LazyColumn(
                        state = listState,
                        modifier = Modifier.fillMaxSize(),
                        contentPadding = PaddingValues(vertical = 4.dp)
                    ) {
                        itemsIndexed(terminalLines) { index, line ->
                            val isLastLine = index == terminalLines.lastIndex
                            val overlayEcho = if (isLastLine && predictionStatus == PredictionStatus.ACTIVE) predictedEcho else ""
                            val annotated = remember(line, overlayEcho) {
                                buildAnnotatedString {
                                    if (line.spans.isEmpty() && overlayEcho.isEmpty()) {
                                        append(" ")
                                    } else {
                                        for (span in line.spans) {
                                            val bgArgb = span.effectiveBgColorArgb()
                                            withStyle(
                                                SpanStyle(
                                                    color = Color(span.effectiveFgColorArgb()),
                                                    background = bgArgb?.let { Color(it) } ?: Color.Unspecified,
                                                    fontWeight = if (span.bold) FontWeight.Bold else FontWeight.Normal
                                                )
                                            ) {
                                                append(span.text)
                                            }
                                        }
                                        if (overlayEcho.isNotEmpty()) {
                                            withStyle(
                                                SpanStyle(
                                                    color = Color(0xFF94A3B8),
                                                    textDecoration = TextDecoration.Underline
                                                )
                                            ) {
                                                append(overlayEcho)
                                            }
                                        }
                                    }
                                }
                            }
                            Text(
                                text = annotated,
                                fontFamily = FontFamily.Monospace,
                                fontSize = 12.sp,
                                lineHeight = 16.sp,
                                modifier = Modifier.fillMaxWidth()
                            )
                        }
                    }
                }
            }

            if (voiceState.isListening) {
                FtcBadge(
                    text = "🎙 正在聆听：${voiceState.partialText.ifBlank { "请说话…" }}",
                    tone = BadgeTone.RUN,
                    modifier = Modifier.align(Alignment.BottomCenter).padding(bottom = 6.dp)
                )
            }
        }

        // Shortcut Key Strip (Esc / Tab / Ctrl+C / Arrows / y / n / Enter / Clipboard / Image)
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .background(FtcColors.Surface)
                .horizontalScroll(rememberScrollState())
                .padding(horizontal = 8.dp, vertical = 5.dp),
            horizontalArrangement = Arrangement.spacedBy(5.dp),
            verticalAlignment = Alignment.CenterVertically
        ) {
            TermKeyChip("Esc") { onSendInput("\u001B") }
            TermKeyChip("Tab") { onSendInput("\t") }
            TermKeyChip("Ctrl+C", accent = FtcColors.Err) { onSendInput("\u0003") }
            TermKeyChip("↑") { onSendInput("\u001B[A") }
            TermKeyChip("↓") { onSendInput("\u001B[B") }
            TermKeyChip("←") { onSendInput("\u001B[D") }
            TermKeyChip("→") { onSendInput("\u001B[C") }
            TermKeyChip("y↵", accent = FtcColors.Cx) { onSendInput("y\r") }
            TermKeyChip("n↵", accent = FtcColors.Warn) { onSendInput("n\r") }
            TermKeyChip("↵") { onSendInput("\r") }
            TermKeyChip("📋 粘贴", accent = FtcColors.Fast, onClick = onPasteClipboard)
            TermKeyChip("📷 传图", accent = FtcColors.Ag, onClick = onPickImage)
        }

        // Interactive Command Input Row
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .background(FtcColors.Surface)
                .padding(start = 8.dp, end = 8.dp, bottom = 8.dp, top = 2.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(6.dp)
        ) {
            OutlinedTextField(
                value = cmdInput,
                onValueChange = { cmdInput = it },
                placeholder = { Text("输入命令或交互文本…", fontSize = 12.sp, color = FtcColors.TextDim) },
                singleLine = true,
                textStyle = LocalTextStyle.current.copy(fontFamily = FontFamily.Monospace, fontSize = 13.sp, color = Color.White),
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send),
                keyboardActions = KeyboardActions(onSend = {
                    onSendInput(cmdInput + "\r")
                    cmdInput = ""
                }),
                modifier = Modifier.weight(1f),
                colors = OutlinedTextFieldDefaults.colors(
                    focusedBorderColor = FtcColors.Accent,
                    unfocusedBorderColor = FtcColors.Border,
                    focusedContainerColor = FtcColors.Bg,
                    unfocusedContainerColor = FtcColors.Bg
                )
            )
            TermKeyChip(if (voiceState.isListening) "⏹" else "🎙", accent = if (voiceState.isListening) FtcColors.Err else FtcColors.Ag) {
                if (voiceState.isListening) onStopVoice()
                else onStartVoice { spoken -> cmdInput = (cmdInput + " " + spoken).trim() }
            }
            SmallActionButton("发送", FtcColors.Accent) {
                onSendInput(cmdInput + "\r")
                cmdInput = ""
            }
        }
    }
}

@Composable
private fun TermKeyChip(label: String, accent: Color? = null, onClick: () -> Unit) {
    Box(
        modifier = Modifier
            .clip(RoundedCornerShape(7.dp))
            .background((accent ?: FtcColors.Card).copy(alpha = if (accent != null) 0.22f else 1f))
            .border(1.dp, accent?.copy(alpha = 0.6f) ?: FtcColors.Border, RoundedCornerShape(7.dp))
            .clickable(onClick = onClick)
            .padding(horizontal = 10.dp, vertical = 6.dp),
        contentAlignment = Alignment.Center
    ) {
        Text(
            label,
            color = accent ?: Color.White,
            fontSize = 11.sp,
            fontWeight = FontWeight.SemiBold,
            fontFamily = FontFamily.Monospace
        )
    }
}
