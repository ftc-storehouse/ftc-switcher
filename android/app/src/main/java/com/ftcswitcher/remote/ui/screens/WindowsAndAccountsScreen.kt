package com.ftcswitcher.remote.ui.screens

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.RemoteState
import com.ftcswitcher.remote.data.StreamableWindowInfo
import com.ftcswitcher.remote.ui.components.*
import com.ftcswitcher.remote.ui.theme.FtcColors

/**
 * Combined "电脑窗口与账号面板" tab:
 * 1. Live PC Windows (1-tap Full Desktop 60fps OR Single-Window Privacy Stream)
 * 2. Cross-Device Clipboard & Phone Photo/Image Upload to PC Workspace/Clipboard
 * 3. Antigravity & Codex Account Switching + Multi-Instance + Google Cloud Sync
 */
@Composable
fun WindowsAndAccountsScreen(
    state: RemoteState?,
    windows: List<StreamableWindowInfo>,
    isUploadingImage: Boolean,
    lastDesktopClipboard: String,
    onRefreshWindows: () -> Unit,
    onOpenFullDesktop: () -> Unit,
    onOpenPrivacyWindow: (StreamableWindowInfo) -> Unit,
    onPullClipboard: () -> Unit,
    onPushClipboard: () -> Unit,
    onTakePhotoToPc: () -> Unit,
    onPickImageToPc: () -> Unit,
    onSwitchAg: (String) -> Unit,
    onSwitchAgNext: () -> Unit,
    onSwitchCodex: (mode: String, providerId: String?, accountKey: String?) -> Unit,
    onCloudSync: () -> Unit,
    onMultiAction: (String, String) -> Unit
) {
    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 14.dp, vertical = 10.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        // 1. Live Desktop & Single-Window Privacy Stream Card
        FtcCard(
            title = "👁 实景直控（60fps 硬件编解码 · 闲置 0 显存）",
            trailing = { SmallOutlineButton("刷新窗口", onClick = onRefreshWindows) }
        ) {
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                SmallActionButton("🖥️ 全桌面实景直控", FtcColors.Accent, onClick = onOpenFullDesktop)
                SmallActionButton("☁️ 谷歌云同步", FtcColors.Fast, onClick = onCloudSync)
            }
            Spacer(Modifier.height(6.dp))
            if (windows.isEmpty()) {
                Text("点击「刷新窗口」读取电脑上可单独隐私串流的 AI IDE 窗口（如 Antigravity / Codex / VS Code）", color = FtcColors.TextSub, fontSize = 11.sp)
            } else {
                Text("🔒 隐私模式：点击任意窗口仅串流该单窗口画面", color = FtcColors.TextSub, fontSize = 11.sp)
                Spacer(Modifier.height(4.dp))
                windows.take(6).forEach { w ->
                    FtcRowItem(
                        title = w.title.take(36),
                        subtitle = "${w.processName} · ${w.width}×${w.height}",
                        highlight = w.isAiIde
                    ) {
                        SmallActionButton("🔒 仅看此窗", if (w.isAiIde) FtcColors.Ag else FtcColors.Card) {
                            onOpenPrivacyWindow(w)
                        }
                    }
                }
            }
        }

        // 2. Cross-Device Clipboard & Image Transfer Card
        FtcCard(title = "📋 跨端剪贴板 & 传图供 AI 识别") {
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                SmallActionButton("📱→💻 推剪贴板", FtcColors.Accent, onClick = onPushClipboard)
                SmallActionButton("💻→📱 拉剪贴板", FtcColors.Cx, onClick = onPullClipboard)
            }
            Spacer(Modifier.height(6.dp))
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                SmallActionButton(if (isUploadingImage) "上传中…" else "📷 拍照传电脑", FtcColors.Ag, enabled = !isUploadingImage, onClick = onTakePhotoToPc)
                SmallActionButton(if (isUploadingImage) "上传中…" else "🖼️ 选图直传", FtcColors.Fast, enabled = !isUploadingImage, onClick = onPickImageToPc)
            }
            if (lastDesktopClipboard.isNotBlank()) {
                Spacer(Modifier.height(6.dp))
                Text("最近拉取：${lastDesktopClipboard.take(90)}", color = FtcColors.TextDim, fontSize = 11.sp, maxLines = 2)
            }
        }

        // 3. Antigravity & Codex Account Switching
        if (state != null) {
            val ag = state.antigravity
            FtcCard(
                title = "⚡ Antigravity（反重力）",
                trailing = {
                    FtcBadge(
                        text = if (ag.isDesktopRunning) "运行中" else "未运行",
                        tone = if (ag.isDesktopRunning) BadgeTone.OK else BadgeTone.NEUTRAL
                    )
                }
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text(
                            ag.activeAccount?.email?.ifBlank { "未登录" } ?: "未登录",
                            color = Color.White,
                            fontSize = 13.sp,
                            fontWeight = FontWeight.Bold
                        )
                        Text(
                            "套餐：${ag.activeAccount?.tier ?: "FREE"} · ${ag.savedAccounts.size} 个账号",
                            color = FtcColors.TextSub,
                            fontSize = 11.sp
                        )
                    }
                    SmallActionButton("⚡ 切最高备用号", FtcColors.Ag, onClick = onSwitchAgNext)
                }
                Spacer(Modifier.height(8.dp))
                QuotaProgressBar("5 小时额度", ag.activeQuota?.fiveHourRemainingPercent, FtcColors.Ag)
                Spacer(Modifier.height(4.dp))
                QuotaProgressBar("Gemini 周额度", ag.activeQuota?.geminiWeeklyRemainingPercent ?: ag.activeQuota?.weeklyRemainingPercent, FtcColors.Fast)
                if (ag.savedAccounts.isNotEmpty()) {
                    Spacer(Modifier.height(8.dp))
                    HorizontalDivider(color = FtcColors.Border)
                    Spacer(Modifier.height(6.dp))
                    ag.savedAccounts.forEach { acc ->
                        val q5 = acc.fiveHourRemainingPercent?.let { "${it.toInt()}%" } ?: "--"
                        val gw = acc.geminiWeeklyRemainingPercent?.let { "${it.toInt()}%" } ?: "--"
                        FtcRowItem(
                            title = acc.email,
                            subtitle = "${acc.tier ?: "FREE"} · 5h:$q5 · 周:$gw",
                            highlight = acc.isSelected
                        ) {
                            if (acc.isSelected) FtcBadge("当前", BadgeTone.AG)
                            else SmallOutlineButton("切换") { onSwitchAg(acc.accountKey) }
                        }
                    }
                }
            }

            val cx = state.codex
            FtcCard(
                title = "🟢 OpenAI Codex",
                trailing = {
                    FtcBadge(
                        text = if (cx.activeMode == "gateway") "网关:${cx.activeProviderId ?: ""}" else "ChatGPT 官方",
                        tone = if (cx.activeMode == "gateway") BadgeTone.WARN else BadgeTone.OK
                    )
                }
            ) {
                Text(
                    if (cx.activeMode == "gateway") "当前网关：${cx.activeProviderId} · 模型 ${cx.activeModel ?: "--"}"
                    else "当前账号：${cx.account.email ?: cx.account.statusText}",
                    color = Color.White,
                    fontSize = 12.sp
                )
                Spacer(Modifier.height(6.dp))
                QuotaProgressBar("Codex 5h 额度", cx.activeQuota?.fiveHourRemainingPercent, FtcColors.Cx)
                Spacer(Modifier.height(8.dp))
                cx.savedAccounts.forEach { acc ->
                    val q = acc.fiveHourRemainingPercent?.let { "5h:${it.toInt()}%" } ?: ""
                    FtcRowItem(
                        title = acc.displayLabel.ifBlank { acc.email ?: acc.accountKey },
                        subtitle = q.ifBlank { "ChatGPT 账号" },
                        highlight = cx.activeMode == "chatgpt" && acc.isSelected
                    ) {
                        if (cx.activeMode == "chatgpt" && acc.isSelected) FtcBadge("当前", BadgeTone.OK)
                        else SmallOutlineButton("切此号") { onSwitchCodex("chatgpt", null, acc.accountKey) }
                    }
                }
                cx.gateways.forEach { gw ->
                    val active = cx.activeMode == "gateway" && cx.activeProviderId == gw.providerId
                    FtcRowItem(
                        title = gw.displayName.ifBlank { gw.providerId },
                        subtitle = gw.baseUrl,
                        highlight = active
                    ) {
                        if (active) FtcBadge("当前", BadgeTone.WARN)
                        else SmallOutlineButton("切网关") { onSwitchCodex("gateway", gw.providerId, null) }
                    }
                }
            }

            if (state.multiInstances.isNotEmpty()) {
                FtcCard(title = "🪟 隔离多开实例 (${state.multiInstances.count { it.isRunning }}/${state.multiInstances.size})") {
                    state.multiInstances.forEach { inst ->
                        FtcRowItem(
                            title = "${inst.name} (${inst.appKind})",
                            subtitle = inst.bindingSummary,
                            highlight = inst.isRunning
                        ) {
                            if (inst.isRunning) SmallActionButton("停止", FtcColors.Err) { onMultiAction("stop", inst.instanceId) }
                            else SmallActionButton("启动", FtcColors.Cx) { onMultiAction("launch", inst.instanceId) }
                        }
                    }
                }
            }
        }
    }
}
