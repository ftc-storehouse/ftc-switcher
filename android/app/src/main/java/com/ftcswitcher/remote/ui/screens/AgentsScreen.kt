package com.ftcswitcher.remote.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.PendingApprovalItem
import com.ftcswitcher.remote.data.RemoteState
import com.ftcswitcher.remote.ui.components.*
import com.ftcswitcher.remote.ui.theme.FtcColors
import com.ftcswitcher.remote.voice.VoiceUiState

@Composable
fun AgentsScreen(
    state: RemoteState?,
    pendingApprovals: List<PendingApprovalItem>,
    voiceState: VoiceUiState,
    onNewSession: (preferredProvider: String) -> Unit,
    onOpenSession: (String) -> Unit,
    onRespondApproval: (String, String) -> Unit,
    onOpenTerminal: () -> Unit,
    onOpenLiveDesktop: () -> Unit,
    onStartVoiceQuickPrompt: ((String) -> Unit) -> Unit,
    onStopVoice: () -> Unit,
    onPickImage: () -> Unit
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 14.dp, vertical = 10.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        // Pending AI Approval Cards (Mirror of Lockscreen Actions)
        pendingApprovals.forEach { apr ->
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(14.dp))
                    .background(FtcColors.Warn.copy(alpha = 0.14f))
                    .border(1.dp, FtcColors.Warn.copy(alpha = 0.55f), RoundedCornerShape(14.dp))
                    .padding(12.dp),
                verticalArrangement = Arrangement.spacedBy(8.dp)
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text(apr.title.ifBlank { "⚡ AI 等待确认" }, color = FtcColors.Warn, fontWeight = FontWeight.Bold, fontSize = 13.sp)
                    FtcBadge("待审批", BadgeTone.WARN)
                }
                if (apr.summary.isNotBlank()) {
                    Text(apr.summary, color = Color.White, fontSize = 12.sp, maxLines = 4, overflow = TextOverflow.Ellipsis)
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    SmallActionButton("✓ 允许", FtcColors.Cx) { onRespondApproval(apr.approvalId, "approve") }
                    SmallActionButton("✕ 拒绝", FtcColors.Err) { onRespondApproval(apr.approvalId, "deny") }
                    SmallActionButton("⚡ 切备用号", FtcColors.Ag) { onRespondApproval(apr.approvalId, "switch_account") }
                }
            }
        }

        // Flagship AI Command Deck Card
        FtcCard(
            title = "🤖 原生 AI 指挥台",
            trailing = {
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    SmallActionButton("⚡ 极速直连", FtcColors.Fast) { onNewSession("fast") }
                    SmallActionButton("+ 新会话", FtcColors.Accent) { onNewSession("codex") }
                }
            }
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                SmallActionButton(
                    text = if (voiceState.isListening) "⏹ 停止说话" else "🎙 按住说话下达指令",
                    containerColor = if (voiceState.isListening) FtcColors.Err else FtcColors.Ag
                ) {
                    if (voiceState.isListening) onStopVoice()
                    else onStartVoiceQuickPrompt { _ -> }
                }
                SmallActionButton("⌨️ ConPTY 终端", Color(0xFF1E293B), onClick = onOpenTerminal)
                SmallActionButton("👁 实景直控", FtcColors.Accent, onClick = onOpenLiveDesktop)
                SmallActionButton("📷 传图", FtcColors.Fast, onClick = onPickImage)
            }

            if (voiceState.isListening || voiceState.partialText.isNotBlank()) {
                Spacer(Modifier.height(6.dp))
                Text(
                    "🎙 ${voiceState.partialText.ifBlank { "正在聆听你的中文/英文指令…" }}",
                    color = FtcColors.Fast,
                    fontSize = 12.sp
                )
            }

            val clis = state?.agentClis.orEmpty()
            if (clis.isNotEmpty()) {
                Spacer(Modifier.height(8.dp))
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .horizontalScroll(rememberScrollState()),
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    clis.forEach { cli ->
                        FtcBadge(
                            text = "${if (cli.installed) "●" else "○"} ${cli.shortLabel}",
                            tone = if (cli.installed) BadgeTone.OK else BadgeTone.NEUTRAL
                        )
                    }
                }
            }
        }

        // Parallel AI Sessions
        val sessions = state?.agentSessions.orEmpty()
        if (sessions.isEmpty()) {
            FtcCard(title = "当前并行 AI 会话") {
                Text(
                    "暂无托管会话。点击「⚡ 极速直连」或「+ 新会话」即可在手机端指挥 Codex / Gemini / Claude / DeepSeek Harness 写代码、审 Diff 与提交。",
                    color = FtcColors.TextSub,
                    fontSize = 12.sp
                )
            }
        } else {
            sessions.forEach { sess ->
                val (statusLabel, statusTone) = formatSessionStatus(sess.status)
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .clip(RoundedCornerShape(14.dp))
                        .background(FtcColors.Card)
                        .border(
                            1.dp,
                            if (sess.status == "running") FtcColors.Accent.copy(alpha = 0.7f) else FtcColors.Border,
                            RoundedCornerShape(14.dp)
                        )
                        .clickable { onOpenSession(sess.sessionId) }
                        .padding(13.dp),
                    verticalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(
                            sess.title.ifBlank { sess.providerLabel },
                            color = Color.White,
                            fontSize = 14.sp,
                            fontWeight = FontWeight.Bold,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f)
                        )
                        Spacer(Modifier.width(8.dp))
                        FtcBadge(statusLabel, statusTone)
                    }
                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                        FtcBadge(sess.providerLabel.ifBlank { sess.provider }, BadgeTone.FAST)
                        if (sess.isWorktree) FtcBadge("🌿 ${sess.worktreeBranch ?: "worktree"}", BadgeTone.AG)
                        Text(shortFolderName(sess.effectiveWorkingDir), color = FtcColors.TextDim, fontSize = 11.sp, maxLines = 1)
                        if (sess.lastFirstTokenMs > 0) {
                            Text("首字 ${sess.lastFirstTokenMs}ms", color = FtcColors.Cx, fontSize = 10.sp)
                        }
                    }
                    if (sess.lastSummary.isNotBlank()) {
                        Text(sess.lastSummary, color = FtcColors.TextSub, fontSize = 12.sp, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
        }

        // Desktop Antigravity recent sessions monitor
        val desk = state?.antigravityDesktopSessions.orEmpty()
        if (desk.isNotEmpty()) {
            FtcCard(title = "💻 电脑反重力近期对话（点击「👁 实景」可直接接管）") {
                desk.take(5).forEach { s ->
                    FtcRowItem(
                        title = s.title.ifBlank { s.conversationId },
                        subtitle = "${shortFolderName(s.workspace.orEmpty())} · ${s.updatedLocal}"
                    ) {
                        SmallOutlineButton("👁 实景", onClick = onOpenLiveDesktop)
                    }
                }
            }
        }
    }
}
