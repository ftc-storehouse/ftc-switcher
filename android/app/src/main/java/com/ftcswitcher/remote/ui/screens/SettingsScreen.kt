package com.ftcswitcher.remote.ui.screens

import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.ActiveRouteKind
import com.ftcswitcher.remote.data.RemoteState
import com.ftcswitcher.remote.data.RouteMode
import com.ftcswitcher.remote.data.SavedConnectionConfig
import com.ftcswitcher.remote.ui.components.*
import com.ftcswitcher.remote.ui.theme.FtcColors

@Composable
fun SettingsScreen(
    config: SavedConnectionConfig,
    state: RemoteState?,
    wsConnected: Boolean,
    activeRoute: ActiveRouteKind,
    activeBaseUrl: String,
    latencyMs: Long,
    onRescanQr: () -> Unit,
    onSaveRoutes: (lanUrl: String, vpnUrlsRaw: String, signalingUrl: String, turnUrl: String, turnUser: String, turnPass: String, publicUrl: String, mode: RouteMode) -> Unit,
    onSetKeepAlive: (Boolean) -> Unit,
    onTestApprovalNotify: () -> Unit,
    onTestWebhook: () -> Unit,
    onLogout: () -> Unit
) {
    var lanInput by remember(config.lanUrl) { mutableStateOf(config.lanUrl) }
    var vpnInput by remember(config.vpnUrls) { mutableStateOf(config.vpnUrls.joinToString(", ")) }
    var signalInput by remember(config.signalingUrl) { mutableStateOf(config.signalingUrl) }
    var turnUrlInput by remember(config.turnUrl) { mutableStateOf(config.turnUrl) }
    var turnUserInput by remember(config.turnUsername) { mutableStateOf(config.turnUsername) }
    var turnPassInput by remember(config.turnPassword) { mutableStateOf(config.turnPassword) }
    var publicInput by remember(config.publicUrl) { mutableStateOf(config.publicUrl) }
    var selectedMode by remember(config.routeMode) { mutableStateOf(config.routeMode) }
    var showLogoutConfirm by remember { mutableStateOf(false) }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 14.dp, vertical = 10.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        // 1. Ed25519 Identity & Live Connection Summary
        FtcCard(
            title = "🔐 Ed25519 双向加密连接状态",
            trailing = {
                FtcBadge(
                    text = if (wsConnected) "${activeRoute.label} ${if (latencyMs > 0) "${latencyMs}ms" else ""}" else "重连中",
                    tone = if (wsConnected) BadgeTone.OK else BadgeTone.WARN
                )
            }
        ) {
            Text("主机：${config.hostName.ifBlank { state?.remoteInfo?.hostName ?: "--" }} (${config.hostFingerprint.ifBlank { "--" }})", color = Color.White, fontSize = 12.sp, fontWeight = FontWeight.SemiBold)
            Text("本机设备：${config.deviceLabel} · Ed25519 指纹 ${config.deviceFingerprint.ifBlank { "--" }}", color = FtcColors.TextSub, fontSize = 11.sp)
            Text("当前通道：${activeBaseUrl.ifBlank { "等待路由择优…" }} · 协议 v${state?.remoteInfo?.version ?: "3.4.0"}", color = FtcColors.Fast, fontSize = 11.sp)
            Spacer(Modifier.height(8.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                SmallActionButton("📷 重新扫码同步路由", FtcColors.Accent, onClick = onRescanQr)
            }
        }

        // 2. 4-Tier Auto-Failover Routing Config
        FtcCard(title = "🌐 四级穿透路由配置（切网自动择优续连）") {
            Row(
                modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                RouteMode.entries.forEach { mode ->
                    PillChip(text = mode.label, selected = selectedMode == mode) { selectedMode = mode }
                }
            }
            Spacer(Modifier.height(8.dp))
            OutlinedTextField(
                value = lanInput,
                onValueChange = { lanInput = it },
                label = { Text("T1 局域网直连 (UDP 38790 自动发现)", fontSize = 11.sp) },
                singleLine = true,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(6.dp))
            OutlinedTextField(
                value = vpnInput,
                onValueChange = { vpnInput = it },
                label = { Text("T2 Tailscale / ZeroTier 虚拟内网 (逗号分隔)", fontSize = 11.sp) },
                placeholder = { Text("http://100.x.x.x:8790", fontSize = 11.sp) },
                singleLine = true,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(6.dp))
            OutlinedTextField(
                value = signalInput,
                onValueChange = { signalInput = it },
                label = { Text("T3 P2P 信令地址 (WebRTC ICE/STUN 打洞)", fontSize = 11.sp) },
                placeholder = { Text("wss://你的VPS:8799/?token=...", fontSize = 11.sp) },
                singleLine = true,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(6.dp))
            OutlinedTextField(
                value = turnUrlInput,
                onValueChange = { turnUrlInput = it },
                label = { Text("T3 国内 TURN 中继 (UDP 打洞失败自动切换)", fontSize = 11.sp) },
                placeholder = { Text("turn:IP:3478", fontSize = 11.sp) },
                singleLine = true,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(6.dp))
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                OutlinedTextField(
                    value = turnUserInput,
                    onValueChange = { turnUserInput = it },
                    label = { Text("TURN 账号", fontSize = 11.sp) },
                    singleLine = true,
                    modifier = Modifier.weight(1f)
                )
                OutlinedTextField(
                    value = turnPassInput,
                    onValueChange = { turnPassInput = it },
                    label = { Text("TURN 密码", fontSize = 11.sp) },
                    singleLine = true,
                    modifier = Modifier.weight(1f)
                )
            }
            Spacer(Modifier.height(6.dp))
            OutlinedTextField(
                value = publicInput,
                onValueChange = { publicInput = it },
                label = { Text("T4 Cloudflare 固定域名 (443 WSS 终极保底)", fontSize = 11.sp) },
                placeholder = { Text("https://remote.your-domain.com", fontSize = 11.sp) },
                singleLine = true,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(10.dp))
            Button(
                onClick = { onSaveRoutes(lanInput, vpnInput, signalInput, turnUrlInput, turnUserInput, turnPassInput, publicInput, selectedMode) },
                modifier = Modifier.fillMaxWidth(),
                colors = ButtonDefaults.buttonColors(containerColor = FtcColors.Accent)
            ) {
                Text("✓ 保存四级路由并立即择优重连", fontWeight = FontWeight.Bold)
            }
        }

        // 3. Foreground Keep-Alive & Lockscreen Approval Notifications
        FtcCard(title = "🔔 锁屏一键审批与后台保活") {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text("轻量化前台保活服务", color = Color.White, fontSize = 13.sp, fontWeight = FontWeight.SemiBold)
                    Text("保持长连接，电脑 AI 等待确认时在锁屏/通知栏直接点允许、拒绝或切号", color = FtcColors.TextSub, fontSize = 11.sp)
                }
                Switch(checked = config.keepAliveEnabled, onCheckedChange = onSetKeepAlive)
            }
            Spacer(Modifier.height(8.dp))
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                SmallActionButton("⚡ 测试锁屏审批通知", FtcColors.Warn, onClick = onTestApprovalNotify)
                SmallOutlineButton("测试 Webhook", onClick = onTestWebhook)
            }
        }

        // 4. Security & Unpair
        FtcCard(title = "🛡️ 设备信任安全") {
            Text("注销后会撤销电脑端保存的本机 Ed25519 公钥信任。", color = FtcColors.TextSub, fontSize = 11.sp)
            Spacer(Modifier.height(8.dp))
            SmallActionButton("注销并解绑本机", FtcColors.Err) { showLogoutConfirm = true }
        }
    }

    if (showLogoutConfirm) {
        AlertDialog(
            onDismissRequest = { showLogoutConfirm = false },
            containerColor = FtcColors.Surface,
            title = { Text("确认解绑此设备？", color = Color.White) },
            text = { Text("解绑后需要重新扫描桌面端二维码才能控制电脑。", color = FtcColors.TextSub) },
            confirmButton = {
                Button(
                    onClick = { showLogoutConfirm = false; onLogout() },
                    colors = ButtonDefaults.buttonColors(containerColor = FtcColors.Err)
                ) { Text("确认解绑") }
            },
            dismissButton = {
                TextButton(onClick = { showLogoutConfirm = false }) { Text("取消") }
            }
        )
    }
}
