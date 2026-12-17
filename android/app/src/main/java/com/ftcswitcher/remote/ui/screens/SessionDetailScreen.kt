package com.ftcswitcher.remote.ui.screens

import android.os.SystemClock
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.AgentGitDiff
import com.ftcswitcher.remote.data.AgentLogEntry
import com.ftcswitcher.remote.data.AgentSessionDetail
import com.ftcswitcher.remote.ui.components.FtcBadge
import com.ftcswitcher.remote.ui.components.SmallActionButton
import com.ftcswitcher.remote.ui.components.SmallOutlineButton
import com.ftcswitcher.remote.ui.components.formatSessionStatus
import com.ftcswitcher.remote.ui.theme.FtcColors
import com.ftcswitcher.remote.voice.VoiceUiState
import kotlinx.coroutines.delay
import java.util.Locale

@Composable
fun SessionDetailScreen(
    detail: AgentSessionDetail?,
    logs: List<AgentLogEntry>,
    optimisticPrompt: String?,
    waitStartElapsedMs: Long,
    gitDiff: AgentGitDiff?,
    isDiffLoading: Boolean,
    onBack: () -> Unit,
    onSendTurn: (String) -> Unit,
    onStop: () -> Unit,
    onDelete: () -> Unit,
    onLoadDiff: () -> Unit,
    onCopiedToast: (String) -> Unit,
    voiceState: VoiceUiState = VoiceUiState(),
    onStartVoice: ((String) -> Unit) -> Unit = {},
    onStopVoice: () -> Unit = {},
    onPickImage: () -> Unit = {}
) {
    BackHandler(onBack = onBack)

    var subTab by remember { mutableStateOf("chat") } // "chat" | "diff"
    var inputText by remember { mutableStateOf("") }
    var showDeleteConfirm by remember { mutableStateOf(false) }

    val listState = rememberLazyListState()
    val running = detail?.status == "running"
    val (stLabel, stTone) = formatSessionStatus(detail?.status ?: "idle")

    // Auto-scroll chat to bottom whenever new tokens arrive
    val scrollTrigger = "${logs.size}:${logs.lastOrNull()?.text?.length ?: 0}:${optimisticPrompt != null}:${waitStartElapsedMs > 0}"
    LaunchedEffect(scrollTrigger, subTab) {
        if (subTab == "chat") {
            val total = logs.size + (if (optimisticPrompt != null) 1 else 0) + (if (waitStartElapsedMs > 0L) 1 else 0)
            if (total > 0) {
                listState.animateScrollToItem(total - 1)
            }
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(FtcColors.Bg)
            .statusBarsPadding()
            .navigationBarsPadding()
            .imePadding()
    ) {
        // Header bar
        Surface(color = FtcColors.Surface, tonalElevation = 2.dp) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 10.dp, vertical = 10.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                SmallOutlineButton("← 返回", onClick = onBack)
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = detail?.title?.ifBlank { detail.sessionId } ?: "加载会话中…",
                        fontWeight = FontWeight.Bold,
                        fontSize = 14.sp,
                        color = FtcColors.Text,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                    if (detail != null) {
                        val sub = buildString {
                            append(detail.providerLabel.ifBlank { detail.provider })
                            if (detail.isWorktree && !detail.worktreeBranch.isNullOrBlank()) {
                                append(" · 🌿 ${detail.worktreeBranch}")
                            }
                            append(" · ${detail.effectiveWorkingDir}")
                        }
                        Text(sub, fontSize = 11.sp, color = FtcColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                }
                FtcBadge(stLabel, stTone)
                SmallOutlineButton(
                    text = "删",
                    borderColor = FtcColors.Err.copy(alpha = 0.5f),
                    textColor = FtcColors.ErrSoft,
                    onClick = { showDeleteConfirm = true }
                )
            }
        }

        // Segmented sub-tabs
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .background(FtcColors.Surface)
                .padding(horizontal = 12.dp, vertical = 8.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            SubTabButton(
                text = "💬 实时输出流",
                selected = subTab == "chat",
                modifier = Modifier.weight(1f),
                onClick = { subTab = "chat" }
            )
            SubTabButton(
                text = "📝 Git Diff",
                selected = subTab == "diff",
                modifier = Modifier.weight(1f),
                onClick = {
                    subTab = "diff"
                    onLoadDiff()
                }
            )
        }

        // Main content
        if (subTab == "chat") {
            LazyColumn(
                state = listState,
                modifier = Modifier.weight(1f).fillMaxWidth(),
                contentPadding = PaddingValues(12.dp),
                verticalArrangement = Arrangement.spacedBy(9.dp)
            ) {
                items(logs, key = { it.seq }) { log ->
                    LogBubble(log = log, onCopied = onCopiedToast)
                }

                if (!optimisticPrompt.isNullOrBlank()) {
                    item(key = "optimistic_user") {
                        UserBubble(text = optimisticPrompt)
                    }
                }

                if (waitStartElapsedMs > 0L) {
                    item(key = "live_wait") {
                        LiveStopwatchPill(startElapsedMs = waitStartElapsedMs)
                    }
                }
            }
        } else {
            GitDiffView(
                diff = gitDiff,
                isLoading = isDiffLoading,
                onRefresh = onLoadDiff,
                modifier = Modifier.weight(1f).fillMaxWidth()
            )
        }

        // Bottom Composer (with Hold-to-Talk Voice + Photo Transfer)
        Surface(color = FtcColors.Surface, border = BorderStroke(1.dp, FtcColors.Border)) {
            Column(modifier = Modifier.fillMaxWidth().padding(horizontal = 10.dp, vertical = 8.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                if (voiceState.isListening || voiceState.partialText.isNotBlank()) {
                    Text(
                        "🎙 ${voiceState.partialText.ifBlank { "正在聆听中英文语音指令…" }}",
                        color = FtcColors.FastSoft,
                        fontSize = 11.5.sp
                    )
                }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.Bottom,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    SmallActionButton(
                        text = if (voiceState.isListening) "⏹" else "🎙",
                        color = if (voiceState.isListening) FtcColors.Err else FtcColors.Ag,
                        onClick = {
                            if (voiceState.isListening) onStopVoice()
                            else onStartVoice { spoken -> inputText = (inputText + " " + spoken).trim() }
                        }
                    )
                    SmallOutlineButton("📷", onClick = onPickImage)
                    OutlinedTextField(
                        value = inputText,
                        onValueChange = { inputText = it },
                        placeholder = { Text("语音或输入指令（自动续接上下文）…", color = FtcColors.Muted, fontSize = 12.5.sp) },
                        maxLines = 4,
                        shape = RoundedCornerShape(11.dp),
                        colors = OutlinedTextFieldDefaults.colors(
                            focusedBorderColor = FtcColors.Accent,
                            unfocusedBorderColor = FtcColors.Border,
                            focusedTextColor = FtcColors.Text,
                            unfocusedTextColor = FtcColors.Text,
                            focusedContainerColor = FtcColors.Card,
                            unfocusedContainerColor = FtcColors.Card,
                            cursorColor = FtcColors.Accent
                        ),
                        modifier = Modifier.weight(1f)
                    )
                    if (running) {
                        SmallActionButton(
                            text = "⏹",
                            color = FtcColors.Err.copy(alpha = 0.25f),
                            contentColor = FtcColors.ErrSoft,
                            onClick = onStop
                        )
                    }
                    SmallActionButton(
                        text = "发送",
                        color = FtcColors.Accent,
                        enabled = !running && inputText.isNotBlank(),
                        onClick = {
                            val toSend = inputText.trim()
                            if (toSend.isNotEmpty()) {
                                inputText = ""
                                onSendTurn(toSend)
                            }
                        }
                    )
                }
            }
        }
    }

    if (showDeleteConfirm) {
        AlertDialog(
            onDismissRequest = { showDeleteConfirm = false },
            containerColor = FtcColors.Card,
            titleContentColor = FtcColors.Text,
            textContentColor = FtcColors.Muted,
            title = { Text("删除该 Agent 会话？") },
            text = { Text("将同时清理该会话的隔离 Git Worktree（不会影响主分支代码）。") },
            confirmButton = {
                TextButton(onClick = {
                    showDeleteConfirm = false
                    onDelete()
                }) { Text("确定删除", color = FtcColors.ErrSoft, fontWeight = FontWeight.Bold) }
            },
            dismissButton = {
                TextButton(onClick = { showDeleteConfirm = false }) { Text("取消", color = FtcColors.Muted) }
            }
        )
    }
}

@Composable
private fun SubTabButton(
    text: String,
    selected: Boolean,
    modifier: Modifier = Modifier,
    onClick: () -> Unit
) {
    Surface(
        modifier = modifier.clickable(onClick = onClick),
        shape = RoundedCornerShape(9.dp),
        color = if (selected) FtcColors.Accent else FtcColors.Card,
        border = BorderStroke(1.dp, if (selected) Color.Transparent else FtcColors.Border)
    ) {
        Text(
            text = text,
            color = if (selected) Color.White else FtcColors.Muted,
            fontSize = 12.5.sp,
            fontWeight = FontWeight.SemiBold,
            textAlign = TextAlign.Center,
            modifier = Modifier.fillMaxWidth().padding(vertical = 8.dp)
        )
    }
}

@Composable
private fun UserBubble(text: String) {
    Box(modifier = Modifier.fillMaxWidth(), contentAlignment = Alignment.CenterEnd) {
        Surface(
            modifier = Modifier.widthIn(max = 310.dp),
            shape = RoundedCornerShape(13.dp),
            color = FtcColors.Accent.copy(alpha = 0.24f),
            border = BorderStroke(1.dp, FtcColors.Accent.copy(alpha = 0.45f))
        ) {
            SelectionContainer {
                Text(
                    text = text,
                    color = FtcColors.Text,
                    fontSize = 13.5.sp,
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 9.dp)
                )
            }
        }
    }
}

@Composable
private fun LogBubble(log: AgentLogEntry, onCopied: (String) -> Unit) {
    val clipboard = LocalClipboardManager.current
    when (log.kind) {
        "user" -> UserBubble(log.text)
        "system" -> {
            Text(
                text = log.text,
                color = FtcColors.Muted,
                fontSize = 11.5.sp,
                textAlign = TextAlign.Center,
                modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp, horizontal = 8.dp)
            )
        }
        "stderr" -> {
            Surface(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(11.dp),
                color = FtcColors.Err.copy(alpha = 0.12f),
                border = BorderStroke(1.dp, FtcColors.Err.copy(alpha = 0.4f))
            ) {
                SelectionContainer {
                    Text(
                        text = log.text,
                        color = FtcColors.ErrSoft,
                        fontSize = 11.5.sp,
                        fontFamily = FontFamily.Monospace,
                        modifier = Modifier.padding(10.dp)
                    )
                }
            }
        }
        "tool", "thinking" -> {
            var expanded by remember(log.seq) { mutableStateOf(false) }
            val isThinking = log.kind == "thinking"
            val firstLine = log.text.trim().lineSequence().firstOrNull().orEmpty()
            val headerTitle = if (isThinking) {
                val preview = firstLine.take(44)
                "💭 思考过程 (${log.text.length} 字)" + if (preview.isNotBlank()) " · $preview" else ""
            } else {
                firstLine.take(64).ifBlank { "🔧 工具调用" }
            }

            Surface(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(11.dp),
                color = if (isThinking) FtcColors.Ag.copy(alpha = 0.1f) else FtcColors.CodeBg,
                border = BorderStroke(
                    1.dp,
                    if (isThinking) FtcColors.Ag.copy(alpha = 0.35f) else Color(0xFF24324C)
                )
            ) {
                Column {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable { expanded = !expanded }
                            .padding(horizontal = 11.dp, vertical = 8.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(
                            text = "${if (expanded) "▾" else "▸"} $headerTitle",
                            color = if (isThinking) Color(0xFFCBD5E1) else Color(0xFF93C5FD),
                            fontSize = 12.sp,
                            fontFamily = if (isThinking) FontFamily.Default else FontFamily.Monospace,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f)
                        )
                        Text(
                            text = if (expanded) "收起" else "展开",
                            color = FtcColors.Muted,
                            fontSize = 10.5.sp,
                            modifier = Modifier.padding(start = 8.dp)
                        )
                    }
                    if (expanded) {
                        Surface(color = Color.Transparent, border = BorderStroke(0.5.dp, FtcColors.Border.copy(alpha = 0.6f))) {}
                        SelectionContainer {
                            Text(
                                text = log.text,
                                color = if (isThinking) Color(0xFFCBD5E1) else Color(0xFF93C5FD),
                                fontSize = 11.5.sp,
                                fontFamily = if (isThinking) FontFamily.Default else FontFamily.Monospace,
                                modifier = Modifier.padding(horizontal = 11.dp, vertical = 8.dp)
                            )
                        }
                    }
                }
            }
        }
        else -> {
            // Assistant reply card with selectable text + copy action
            Surface(
                modifier = Modifier.fillMaxWidth(),
                shape = RoundedCornerShape(13.dp),
                color = FtcColors.Card,
                border = BorderStroke(1.dp, FtcColors.Border)
            ) {
                Column(modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp)) {
                    SelectionContainer {
                        Text(
                            text = log.text,
                            color = FtcColors.Text,
                            fontSize = 13.5.sp,
                            lineHeight = 20.sp
                        )
                    }
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(top = 6.dp),
                        horizontalArrangement = Arrangement.End
                    ) {
                        Text(
                            text = "复制",
                            color = FtcColors.Muted,
                            fontSize = 11.sp,
                            modifier = Modifier
                                .clip(RoundedCornerShape(6.dp))
                                .clickable {
                                    clipboard.setText(AnnotatedString(log.text))
                                    onCopied("已复制回复内容")
                                }
                                .padding(horizontal = 6.dp, vertical = 2.dp)
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun LiveStopwatchPill(startElapsedMs: Long) {
    var elapsedMs by remember(startElapsedMs) { mutableLongStateOf(0L) }
    LaunchedEffect(startElapsedMs) {
        while (true) {
            elapsedMs = (SystemClock.elapsedRealtime() - startElapsedMs).coerceAtLeast(0L)
            delay(100L)
        }
    }
    Surface(
        shape = RoundedCornerShape(12.dp),
        color = FtcColors.Fast.copy(alpha = 0.14f),
        border = BorderStroke(1.dp, FtcColors.Fast.copy(alpha = 0.4f))
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 12.dp, vertical = 9.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            Box(modifier = Modifier.size(8.dp).clip(CircleShape).background(FtcColors.FastSoft))
            Text(
                text = "⚡ 等待首字流式返回… ${String.format(Locale.US, "%.1f", elapsedMs / 1000.0)}s",
                color = FtcColors.FastSoft,
                fontSize = 12.5.sp,
                fontWeight = FontWeight.Medium
            )
        }
    }
}

@Composable
private fun GitDiffView(
    diff: AgentGitDiff?,
    isLoading: Boolean,
    onRefresh: () -> Unit,
    modifier: Modifier = Modifier
) {
    Column(modifier = modifier) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .background(FtcColors.Surface)
                .padding(horizontal = 12.dp, vertical = 8.dp),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically
        ) {
            val meta = when {
                isLoading -> "正在读取 Git 变更…"
                diff == null -> "点击刷新读取 Git 变更"
                !diff.isGitRepo -> diff.error ?: "非 Git 仓库"
                else -> {
                    val count = diff.statusShort.lines().count { it.isNotBlank() }
                    "分支：${diff.branch.ifBlank { "HEAD" }} · " + if (count > 0) "$count 处变更" else "工作区干净"
                }
            }
            Text(meta, fontSize = 12.sp, color = FtcColors.Muted, modifier = Modifier.weight(1f))
            SmallOutlineButton("刷新 Diff", onClick = onRefresh)
        }

        val raw = remember(diff) {
            if (diff == null || !diff.isGitRepo) "" else buildString {
                if (diff.statusShort.isNotBlank()) {
                    append("# git status\n")
                    append(diff.statusShort.trimEnd())
                    append("\n\n")
                }
                append(diff.unifiedDiff.ifBlank { "(暂无代码 diff)" })
            }
        }

        Column(
            modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .horizontalScroll(rememberScrollState())
                .padding(10.dp)
        ) {
            if (raw.isEmpty() && !isLoading) {
                Text("暂无可展示的 Git Diff", color = FtcColors.Muted, fontSize = 12.5.sp)
            } else {
                SelectionContainer {
                    Column {
                        raw.lines().forEach { line ->
                            val (fg, bg) = when {
                                line.startsWith("+++") || line.startsWith("---") || line.startsWith("diff --git") || line.startsWith("# ") ->
                                    Color(0xFFE2E8F0) to Color.Transparent
                                line.startsWith("@@") ->
                                    Color(0xFF60A5FA) to FtcColors.Accent.copy(alpha = 0.12f)
                                line.startsWith("+") ->
                                    Color(0xFF4ADE80) to Color(0xFF22C55E).copy(alpha = 0.12f)
                                line.startsWith("-") ->
                                    Color(0xFFF87171) to FtcColors.Err.copy(alpha = 0.12f)
                                else ->
                                    FtcColors.Muted to Color.Transparent
                            }
                            Text(
                                text = line.ifEmpty { " " },
                                color = fg,
                                fontSize = 11.5.sp,
                                fontFamily = FontFamily.Monospace,
                                fontWeight = if (line.startsWith("@@") || line.startsWith("diff --git")) FontWeight.Bold else FontWeight.Normal,
                                modifier = Modifier.background(bg).padding(horizontal = 4.dp, vertical = 1.dp)
                            )
                        }
                    }
                }
            }
        }
    }
}
