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
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.ActiveRouteKind
import com.ftcswitcher.remote.data.RemoteState
import com.ftcswitcher.remote.data.RouteMode
import com.ftcswitcher.remote.data.SavedConnectionConfig
import com.ftcswitcher.remote.ui.components.BadgeTone
import com.ftcswitcher.remote.ui.components.FtcBadge
import com.ftcswitcher.remote.ui.components.FtcCard
import com.ftcswitcher.remote.ui.components.PillChip
import com.ftcswitcher.remote.ui.components.SmallActionButton
import com.ftcswitcher.remote.ui.components.SmallOutlineButton
import com.ftcswitcher.remote.ui.theme.FtcColors

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SettingsScreen(
    config: SavedConnectionConfig,
    state: RemoteState?,
    activeRoute: ActiveRouteKind,
    activeBaseUrl: String,
    latencyMs: Long,
    onScanQr: () -> Unit,
    onSaveRoute: (lanUrl: String, publicUrl: String, mode: RouteMode) -> Unit,
    onToggleKeepAlive: (Boolean) -> Unit,
    onTestLocalNotify: () -> Unit,
    onTestWebhookNotify: () -> Unit,
    onLogout: () -> Unit
) {
    var lanUrlInput by remember(config.lanUrl) { mutableStateOf(config.lanUrl) }
    var publicUrlInput by remember(config.publicUrl) { mutableStateOf(config.publicUrl) }
    var routeMode by remember(config.routeMode) { mutableStateOf(config.routeMode) }
    var showLogoutDialog by remember { mutableStateOf(false) }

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
        // Active Connection Status
        item {
            val info = state?.remoteInfo
            FtcCard {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Text("🌐 远程网关连接", fontWeight = FontWeight.Bold, fontSize = 15.sp, color = FtcColors.Text)
                    FtcBadge("v${info?.version ?: "2.2.0"}", BadgeTone.OK)
                }
                Spacer(Modifier.height(8.dp))
                val latTxt = if (latencyMs > 0) " · ${latencyMs}ms" else ""
                Text("当前线路：${activeRoute.label}$latTxt", fontSize = 13.sp, color = FtcColors.Text, fontWeight = FontWeight.Medium)
                Spacer(Modifier.height(3.dp))
                Text("当前命中：${activeBaseUrl.ifBlank { "等待连接" }}", fontSize = 12.sp, color = FtcColors.Muted)
                Spacer(Modifier.height(3.dp))
                Text("已配对设备：${info?.pairedDeviceCount ?: 1} 台 · 本机：${config.deviceLabel.ifBlank { config.deviceId }}", fontSize = 12.sp, color = FtcColors.Muted)

                Spacer(Modifier.height(10.dp))
                SmallActionButton(
                    text = "📷 扫码重新配对 / 更新隧道地址",
                    color = FtcColors.Accent,
                    onClick = onScanQr
                )
            }
        }

        // Dual-Route Failover Configuration
        item {
            FtcCard {
                Text("🔀 双线路自动容灾（局域网 + 隧道）", fontWeight = FontWeight.Bold, fontSize = 15.sp, color = FtcColors.Text)
                Spacer(Modifier.height(4.dp))
                Text(
                    "在家/公司 Wi-Fi 下自动走局域网毫秒级直连，切 5G 出门自动无缝切 Cloudflare 隧道；电脑重启后同 Wi-Fi 下免扫码直连。",
                    fontSize = 12.sp,
                    color = FtcColors.Muted
                )

                Spacer(Modifier.height(10.dp))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    RouteMode.entries.forEach { m ->
                        PillChip(text = m.label, selected = routeMode == m, onClick = { routeMode = m })
                    }
                }

                Spacer(Modifier.height(10.dp))
                Text("局域网 / Tailscale 地址", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                Spacer(Modifier.height(4.dp))
                OutlinedTextField(
                    value = lanUrlInput,
                    onValueChange = { lanUrlInput = it },
                    placeholder = { Text("http://192.168.1.x:8790", color = FtcColors.Muted, fontSize = 12.5.sp) },
                    singleLine = true,
                    shape = RoundedCornerShape(10.dp),
                    colors = tfColors,
                    modifier = Modifier.fillMaxWidth()
                )

                Spacer(Modifier.height(8.dp))
                Text("Cloudflare 公网隧道地址", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                Spacer(Modifier.height(4.dp))
                OutlinedTextField(
                    value = publicUrlInput,
                    onValueChange = { publicUrlInput = it },
                    placeholder = { Text("https://xxx.trycloudflare.com 或固定域名", color = FtcColors.Muted, fontSize = 12.5.sp) },
                    singleLine = true,
                    shape = RoundedCornerShape(10.dp),
                    colors = tfColors,
                    modifier = Modifier.fillMaxWidth()
                )

                Spacer(Modifier.height(10.dp))
                SmallActionButton(
                    text = "保存并测试线路",
                    color = FtcColors.Accent,
                    onClick = { onSaveRoute(lanUrlInput, publicUrlInput, routeMode) }
                )
            }
        }

        // Native Android + Feishu Notifications
        item {
            val info = state?.remoteInfo
            FtcCard {
                Text("🔔 通知提醒（安卓原生 + 飞书双通道）", fontWeight = FontWeight.Bold, fontSize = 15.sp, color = FtcColors.Text)
                Spacer(Modifier.height(10.dp))
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text("后台实时保活与原生弹窗", fontSize = 13.5.sp, fontWeight = FontWeight.SemiBold, color = FtcColors.Text)
                        Text("锁屏或切到其他 App 时，Agent 完成立刻弹安卓系统通知", fontSize = 11.5.sp, color = FtcColors.Muted)
                    }
                    Switch(
                        checked = config.keepAliveEnabled,
                        onCheckedChange = onToggleKeepAlive,
                        colors = SwitchDefaults.colors(checkedTrackColor = FtcColors.Cx)
                    )
                }

                Spacer(Modifier.height(8.dp))
                val notifyDesc = if (info?.notifyConfigured == true) {
                    "桌面端已配置推送渠道：${info.notifyChannel}（任务完成与额度归零自动推送）"
                } else {
                    "桌面端尚未配置飞书 / Bark Webhook，可仅用本机安卓原生通知。"
                }
                Text(notifyDesc, fontSize = 12.sp, color = FtcColors.Muted)

                Spacer(Modifier.height(10.dp))
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    SmallActionButton("测试安卓原生通知", color = FtcColors.Cx, contentColor = androidx.compose.ui.graphics.Color(0xFF052E16), onClick = onTestLocalNotify)
                    SmallOutlineButton("测试飞书 / Webhook", onClick = onTestWebhookNotify)
                }
            }
        }

        // Security / Logout
        item {
            FtcCard {
                Text("🔐 设备安全", fontWeight = FontWeight.Bold, fontSize = 15.sp, color = FtcColors.Text)
                Spacer(Modifier.height(4.dp))
                Text("退出登录将立即注销当前手机授权令牌，下次需重新扫码。", fontSize = 12.sp, color = FtcColors.Muted)
                Spacer(Modifier.height(10.dp))
                SmallActionButton(
                    text = "注销本机授权",
                    color = FtcColors.Err.copy(alpha = 0.25f),
                    contentColor = FtcColors.ErrSoft,
                    onClick = { showLogoutDialog = true }
                )
            }
        }
    }

    if (showLogoutDialog) {
        AlertDialog(
            onDismissRequest = { showLogoutDialog = false },
            containerColor = FtcColors.Card,
            titleContentColor = FtcColors.Text,
            textContentColor = FtcColors.Muted,
            title = { Text("注销本机授权？") },
            text = { Text("注销后当前手机将断开连接，需要重新扫描桌面端二维码配对。") },
            confirmButton = {
                TextButton(onClick = {
                    showLogoutDialog = false
                    onLogout()
                }) { Text("注销", color = FtcColors.ErrSoft, fontWeight = FontWeight.Bold) }
            },
            dismissButton = {
                TextButton(onClick = { showLogoutDialog = false }) { Text("取消", color = FtcColors.Muted) }
            }
        )
    }
}
