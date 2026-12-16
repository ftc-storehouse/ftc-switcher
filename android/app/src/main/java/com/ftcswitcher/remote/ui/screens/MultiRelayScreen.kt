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
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.RemoteState
import com.ftcswitcher.remote.ui.components.BadgeTone
import com.ftcswitcher.remote.ui.components.FtcBadge
import com.ftcswitcher.remote.ui.components.FtcCard
import com.ftcswitcher.remote.ui.components.FtcRowItem
import com.ftcswitcher.remote.ui.components.PillChip
import com.ftcswitcher.remote.ui.components.SmallActionButton
import com.ftcswitcher.remote.ui.components.shortFolderName
import com.ftcswitcher.remote.ui.theme.FtcColors

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun MultiRelayScreen(
    state: RemoteState?,
    onMultiAction: (action: String, instanceId: String) -> Unit,
    onPackRelay: (workspace: String, prompt: String) -> Unit
) {
    val workspaces = state?.recentWorkspaces.orEmpty()
    var relayWorkspace by remember { mutableStateOf("") }
    var relayPrompt by remember { mutableStateOf("") }

    LaunchedEffect(workspaces) {
        if (relayWorkspace.isBlank() && workspaces.isNotEmpty()) {
            relayWorkspace = workspaces.first()
        }
    }

    val tfColors = OutlinedTextFieldDefaults.colors(
        focusedBorderColor = FtcColors.Accent,
        unfocusedBorderColor = FtcColors.Border,
        focusedTextColor = FtcColors.Text,
        unfocusedTextColor = FtcColors.Text,
        focusedContainerColor = FtcColors.Surface,
        unfocusedContainerColor = FtcColors.Surface,
        cursorColor = FtcColors.Accent
    )

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(14.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        // Multi-instances card
        item {
            val list = state?.multiInstances.orEmpty()
            val runningCount = list.count { it.isRunning }
            FtcCard {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("🪟 应用多开实例", fontWeight = FontWeight.Bold, fontSize = 15.sp, color = FtcColors.Text)
                    FtcBadge("$runningCount/${list.size} 运行中", if (runningCount > 0) BadgeTone.OK else BadgeTone.NEUTRAL)
                }
                Spacer(Modifier.height(8.dp))
                if (list.isEmpty()) {
                    Text("暂未创建多开实例，可在桌面端应用多开页签添加。", fontSize = 12.5.sp, color = FtcColors.Muted)
                } else {
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        list.forEach { inst ->
                            val sub = buildString {
                                append(inst.appKind)
                                if (!inst.bindingSummary.isNullOrBlank()) append(" · ${inst.bindingSummary}")
                                if (inst.isRunning && inst.runningPid != null) append(" · PID ${inst.runningPid}")
                            }
                            FtcRowItem(
                                title = inst.name,
                                subtitle = sub,
                                active = inst.isRunning,
                                trailing = {
                                    if (inst.isRunning) {
                                        SmallActionButton(
                                            text = "停止",
                                            color = FtcColors.Err.copy(alpha = 0.25f),
                                            contentColor = FtcColors.ErrSoft,
                                            onClick = { onMultiAction("stop", inst.instanceId) }
                                        )
                                    } else {
                                        SmallActionButton(
                                            text = "启动",
                                            color = FtcColors.Accent,
                                            onClick = { onMultiAction("launch", inst.instanceId) }
                                        )
                                    }
                                }
                            )
                        }
                    }
                }
            }
        }

        // Antigravity -> Gemini Relay card
        item {
            FtcCard {
                Text("⚡ 反重力 → Gemini 接力打包", fontWeight = FontWeight.Bold, fontSize = 15.sp, color = FtcColors.Text)
                Spacer(Modifier.height(4.dp))
                Text(
                    "提取反重力最近对话与 Git 变更，自动脱敏并写入项目的 HANDOFF.md。",
                    fontSize = 12.sp,
                    color = FtcColors.Muted
                )

                Spacer(Modifier.height(10.dp))
                Text("项目目录", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                Spacer(Modifier.height(4.dp))
                OutlinedTextField(
                    value = relayWorkspace,
                    onValueChange = { relayWorkspace = it },
                    placeholder = { Text("输入或点选最近目录", color = FtcColors.Muted, fontSize = 12.5.sp) },
                    singleLine = true,
                    shape = RoundedCornerShape(10.dp),
                    colors = tfColors,
                    modifier = Modifier.fillMaxWidth()
                )

                if (workspaces.isNotEmpty()) {
                    Spacer(Modifier.height(8.dp))
                    FlowRow(
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                        verticalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        workspaces.take(6).forEach { w ->
                            PillChip(
                                text = shortFolderName(w),
                                selected = w.equals(relayWorkspace, ignoreCase = true),
                                onClick = { relayWorkspace = w }
                            )
                        }
                    }
                }

                Spacer(Modifier.height(10.dp))
                Text("附加指令（可选）", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                Spacer(Modifier.height(4.dp))
                OutlinedTextField(
                    value = relayPrompt,
                    onValueChange = { relayPrompt = it },
                    placeholder = { Text("留空则按反重力原进度继续", color = FtcColors.Muted, fontSize = 12.5.sp) },
                    singleLine = true,
                    shape = RoundedCornerShape(10.dp),
                    colors = tfColors,
                    modifier = Modifier.fillMaxWidth()
                )

                Spacer(Modifier.height(12.dp))
                SmallActionButton(
                    text = "生成脱敏 HANDOFF.md",
                    color = FtcColors.Ag,
                    onClick = { onPackRelay(relayWorkspace, relayPrompt) }
                )
            }
        }
    }
}
