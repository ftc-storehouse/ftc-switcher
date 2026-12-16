package com.ftcswitcher.remote.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.RemoteState
import com.ftcswitcher.remote.ui.components.BadgeTone
import com.ftcswitcher.remote.ui.components.FtcBadge
import com.ftcswitcher.remote.ui.components.FtcCard
import com.ftcswitcher.remote.ui.components.FtcRowItem
import com.ftcswitcher.remote.ui.components.SmallActionButton
import com.ftcswitcher.remote.ui.components.formatSessionStatus
import com.ftcswitcher.remote.ui.theme.FtcColors
import java.util.Locale

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun AgentsScreen(
    state: RemoteState?,
    onOpenNewSession: (preferredProvider: String) -> Unit,
    onOpenSession: (sessionId: String) -> Unit
) {
    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(14.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        // Fleet header card
        item {
            FtcCard {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("🤖 远程 Agent 监工", fontWeight = FontWeight.Bold, fontSize = 15.sp, color = FtcColors.Text)
                    Row(horizontalArrangement = Arrangement.spacedBy(7.dp)) {
                        SmallActionButton(
                            text = "⚡ 极速直连",
                            color = FtcColors.Fast.copy(alpha = 0.25f),
                            contentColor = FtcColors.FastSoft,
                            onClick = { onOpenNewSession("fast") }
                        )
                        SmallActionButton(
                            text = "+ 新建",
                            color = FtcColors.Accent,
                            onClick = { onOpenNewSession("codex") }
                        )
                    }
                }
                Spacer(Modifier.height(6.dp))
                Text(
                    "原生 OkHttp Chunked SSE 流式引擎 + 自动增量补齐，支持 ⚡极速直连（~1s 首字）与 Codex / Gemini / Claude Code / DeepSeek Harness。",
                    fontSize = 12.sp,
                    color = FtcColors.Muted
                )

                val clis = state?.agentClis.orEmpty()
                if (clis.isNotEmpty()) {
                    Spacer(Modifier.height(10.dp))
                    FlowRow(
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                        verticalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        clis.forEach { c ->
                            FtcBadge(
                                text = "${if (c.installed) "●" else "○"} ${c.shortLabel.ifBlank { c.label }}",
                                tone = if (c.installed) BadgeTone.OK else BadgeTone.ERR
                            )
                        }
                    }
                }
            }
        }

        val sessions = state?.agentSessions.orEmpty()
        if (sessions.isEmpty()) {
            item {
                FtcCard {
                    Text(
                        "还没有 Agent 托管任务。点击上方「⚡ 极速直连」或「+ 新建」即可在手机上远程驱动电脑执行代码任务。",
                        color = FtcColors.Muted,
                        fontSize = 13.sp
                    )
                }
            }
        } else {
            items(sessions, key = { it.sessionId }) { s ->
                val (stLabel, stTone) = formatSessionStatus(s.status)
                val perf = if (s.lastDurationMs > 0) {
                    val ttft = if (s.lastFirstTokenMs > 0) {
                        "首字 ${String.format(Locale.US, "%.1f", s.lastFirstTokenMs / 1000.0)}s / "
                    } else ""
                    " · $ttft${String.format(Locale.US, "%.1f", s.lastDurationMs / 1000.0)}s"
                } else ""
                val meta = buildString {
                    append(s.providerLabel.ifBlank { s.provider })
                    if (s.turboMode) append(" · ⚡极速")
                    if (s.isWorktree && !s.worktreeBranch.isNullOrBlank()) append(" · 🌿 ${s.worktreeBranch}")
                    append(" · ${s.turnCount} 轮$perf")
                }

                FtcCard(onClick = { onOpenSession(s.sessionId) }) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Text(
                            text = s.title.ifBlank { s.sessionId },
                            fontWeight = FontWeight.Bold,
                            fontSize = 14.5.sp,
                            color = FtcColors.Text,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f)
                        )
                        FtcBadge(stLabel, stTone)
                    }
                    Spacer(Modifier.height(4.dp))
                    Text(meta, fontSize = 11.5.sp, color = FtcColors.Muted, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = s.lastSummary.ifBlank { s.effectiveWorkingDir },
                        fontSize = 12.5.sp,
                        color = FtcColors.Text.copy(alpha = 0.9f),
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis
                    )
                }
            }
        }

        // Desktop Antigravity recent sessions read-only card
        item {
            val desk = state?.antigravityDesktopSessions.orEmpty()
            FtcCard {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("👀 桌面反重力近期对话（只读监控）", fontWeight = FontWeight.Bold, fontSize = 14.5.sp, color = FtcColors.Text)
                    FtcBadge(desk.size.toString(), BadgeTone.NEUTRAL)
                }
                Spacer(Modifier.height(8.dp))
                if (desk.isEmpty()) {
                    Text("暂未发现反重力近期对话日志", fontSize = 12.sp, color = FtcColors.Muted)
                } else {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        desk.take(5).forEach { d ->
                            FtcRowItem(
                                title = d.title.ifBlank { d.conversationId },
                                subtitle = "${d.workspace?.ifBlank { "未知目录" } ?: "未知目录"} · ${d.updatedLocal}"
                            )
                        }
                    }
                }
            }
        }
    }
}
