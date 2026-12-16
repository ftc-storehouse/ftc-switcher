package com.ftcswitcher.remote.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.RemoteState
import com.ftcswitcher.remote.ui.components.BadgeTone
import com.ftcswitcher.remote.ui.components.FtcBadge
import com.ftcswitcher.remote.ui.components.FtcCard
import com.ftcswitcher.remote.ui.components.FtcRowItem
import com.ftcswitcher.remote.ui.components.QuotaProgressBar
import com.ftcswitcher.remote.ui.components.SmallActionButton
import com.ftcswitcher.remote.ui.theme.FtcColors
import kotlin.math.roundToInt

@Composable
fun SwitchScreen(
    state: RemoteState?,
    onSwitchAg: (String) -> Unit,
    onSwitchAgNext: () -> Unit,
    onSwitchCodex: (mode: String, providerId: String?, accountKey: String?) -> Unit
) {
    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(14.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        if (state == null) {
            item {
                FtcCard {
                    Text("正在同步桌面端账号与额度状态…", color = FtcColors.Muted, fontSize = 13.sp)
                }
            }
            return@LazyColumn
        }

        // Antigravity Card
        item {
            val ag = state.antigravity
            val pct5h = ag.activeQuota?.fiveHourRemainingPercent
            val pctWk = ag.activeQuota?.weeklyRemainingPercent
            FtcCard {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("🪐 Antigravity 反重力", fontWeight = FontWeight.Bold, fontSize = 15.sp, color = FtcColors.Text)
                    FtcBadge(
                        text = if (ag.isDesktopRunning) "运行中" else "未启动",
                        tone = if (ag.isHealthy) BadgeTone.AG else BadgeTone.WARN
                    )
                }
                Spacer(Modifier.height(10.dp))
                if (ag.activeAccount != null) {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text(ag.activeAccount.email, fontWeight = FontWeight.SemiBold, color = FtcColors.Text, modifier = Modifier.weight(1f, fill = false))
                        FtcBadge(ag.activeAccount.tier?.ifBlank { "FREE" } ?: "FREE", BadgeTone.AG)
                    }
                    Spacer(Modifier.height(8.dp))
                    QuotaProgressBar(pct5h, FtcColors.Ag)
                    Spacer(Modifier.height(6.dp))
                    val qLine = buildString {
                        append("5h 剩余：${pct5h?.let { "${it.roundToInt()}%" } ?: "未知"}")
                        if (pctWk != null) append("  ·  周剩余：${pctWk.roundToInt()}%")
                    }
                    Text(qLine, fontSize = 12.sp, color = FtcColors.Muted)
                } else {
                    Text("当前未登录反重力账号", fontSize = 12.5.sp, color = FtcColors.Muted)
                }

                Spacer(Modifier.height(10.dp))
                SmallActionButton(
                    text = "⚡ 切到最高额度备用号",
                    color = FtcColors.Ag,
                    onClick = onSwitchAgNext
                )

                if (ag.savedAccounts.isNotEmpty()) {
                    Spacer(Modifier.height(10.dp))
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        ag.savedAccounts.forEach { acc ->
                            val q = acc.fiveHourRemainingPercent?.let { "5h ${it.roundToInt()}%" } ?: "额度未知"
                            val sub = "${acc.tier?.ifBlank { "FREE" } ?: "FREE"} · $q" + if (acc.isForbidden) " · 受限" else ""
                            FtcRowItem(
                                title = acc.email,
                                subtitle = sub,
                                active = acc.isSelected,
                                trailing = {
                                    SmallActionButton(
                                        text = if (acc.isSelected) "当前" else "切换",
                                        color = if (acc.isSelected) FtcColors.CardAlt else FtcColors.Ag,
                                        enabled = !acc.isSelected,
                                        onClick = { onSwitchAg(acc.accountKey) }
                                    )
                                }
                            )
                        }
                    }
                }
            }
        }

        // Codex Card
        item {
            val cx = state.codex
            val pct5h = cx.activeQuota?.fiveHourRemainingPercent
            val pctWk = cx.activeQuota?.weeklyRemainingPercent
            FtcCard {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("⚡ OpenAI Codex", fontWeight = FontWeight.Bold, fontSize = 15.sp, color = FtcColors.Text)
                    val modeBadge = if (cx.activeMode == "gateway") "网关: ${cx.activeProviderId.orEmpty()}"
                    else if (cx.isDesktopRunning) "账号运行中" else "账号模式"
                    FtcBadge(modeBadge, if (cx.isHealthy) BadgeTone.OK else BadgeTone.WARN)
                }
                Spacer(Modifier.height(10.dp))
                if (cx.activeMode == "chatgpt") {
                    Text(
                        cx.account.email?.ifBlank { null } ?: cx.account.statusText?.ifBlank { null } ?: "ChatGPT 账号",
                        fontWeight = FontWeight.SemiBold,
                        color = FtcColors.Text
                    )
                    Spacer(Modifier.height(8.dp))
                    QuotaProgressBar(pct5h, FtcColors.Cx)
                    Spacer(Modifier.height(6.dp))
                    val qLine = buildString {
                        append("5h 剩余：${pct5h?.let { "${it.roundToInt()}%" } ?: "未知"}")
                        if (pctWk != null) append("  ·  周剩余：${pctWk.roundToInt()}%")
                        append("  ·  模型：${cx.activeModel?.ifBlank { "默认" } ?: "默认"}")
                    }
                    Text(qLine, fontSize = 12.sp, color = FtcColors.Muted)
                } else {
                    Text("自定义 API 网关：${cx.activeProviderId.orEmpty()}", fontWeight = FontWeight.SemiBold, color = FtcColors.Text)
                    Spacer(Modifier.height(3.dp))
                    Text("模型：${cx.activeModel?.ifBlank { "默认" } ?: "默认"}", fontSize = 12.sp, color = FtcColors.Muted)
                }

                if (cx.savedAccounts.isNotEmpty() || cx.gateways.isNotEmpty()) {
                    Spacer(Modifier.height(10.dp))
                    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        cx.savedAccounts.forEach { acc ->
                            val active = cx.activeMode == "chatgpt" && acc.isSelected
                            val sub = acc.fiveHourRemainingPercent?.let { "5h ${it.roundToInt()}%" } ?: "ChatGPT 账号"
                            FtcRowItem(
                                title = acc.displayLabel.ifBlank { acc.email.orEmpty() },
                                subtitle = sub,
                                active = active,
                                trailing = {
                                    SmallActionButton(
                                        text = if (active) "当前" else "切换",
                                        color = if (active) FtcColors.CardAlt else FtcColors.Cx,
                                        contentColor = if (active) FtcColors.Muted else Color(0xFF052E16),
                                        enabled = !active,
                                        onClick = { onSwitchCodex("chatgpt", null, acc.accountKey) }
                                    )
                                }
                            )
                        }
                        cx.gateways.forEach { gw ->
                            val active = cx.activeMode == "gateway" && cx.activeProviderId == gw.providerId
                            FtcRowItem(
                                title = "网关 · ${gw.displayName?.ifBlank { gw.providerId } ?: gw.providerId}",
                                subtitle = gw.statusText?.ifBlank { gw.baseUrl } ?: gw.baseUrl.orEmpty(),
                                active = active,
                                trailing = {
                                    SmallActionButton(
                                        text = if (active) "当前" else "切网关",
                                        color = if (active) FtcColors.CardAlt else FtcColors.Accent,
                                        enabled = !active,
                                        onClick = { onSwitchCodex("gateway", gw.providerId, null) }
                                    )
                                }
                            )
                        }
                    }
                }
            }
        }

        // Token Usage 30d Card
        item {
            val u = state.tokenUsage
            FtcCard {
                Text("📊 Token 用量（近 30 天）", fontWeight = FontWeight.Bold, fontSize = 15.sp, color = FtcColors.Text)
                Spacer(Modifier.height(10.dp))
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                    UsageStatBox(
                        title = "Antigravity",
                        value = u.antigravity?.totalFormatted ?: "0",
                        sub = "${u.antigravity?.turns ?: 0} 轮 · 命中 ${u.antigravity?.cacheHitRatePercent?.let { "${it.roundToInt()}%" } ?: "-"}",
                        valueColor = FtcColors.AgSoft,
                        modifier = Modifier.weight(1f)
                    )
                    UsageStatBox(
                        title = "Codex",
                        value = u.codex?.totalFormatted ?: "0",
                        sub = "${u.codex?.turns ?: 0} 轮 · 命中 ${u.codex?.cacheHitRatePercent?.let { "${it.roundToInt()}%" } ?: "-"}",
                        valueColor = FtcColors.CxSoft,
                        modifier = Modifier.weight(1f)
                    )
                }
            }
        }
    }
}

@Composable
private fun UsageStatBox(
    title: String,
    value: String,
    sub: String,
    valueColor: Color,
    modifier: Modifier = Modifier
) {
    Surface(
        modifier = modifier,
        shape = RoundedCornerShape(11.dp),
        color = FtcColors.Surface
    ) {
        Column(modifier = Modifier.padding(12.dp)) {
            Text(title, fontSize = 12.sp, color = FtcColors.Muted)
            Spacer(Modifier.height(4.dp))
            Text(value, fontSize = 18.sp, fontWeight = FontWeight.Bold, color = valueColor)
            Spacer(Modifier.height(3.dp))
            Text(sub, fontSize = 11.5.sp, color = FtcColors.Muted)
        }
    }
}
