package com.ftcswitcher.remote.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.QrPayloadParser
import com.ftcswitcher.remote.ui.components.FtcCard
import com.ftcswitcher.remote.ui.theme.FtcColors

@Composable
fun PairScreen(
    initialUrl: String,
    deviceFingerprint: String,
    isPairing: Boolean,
    errorText: String?,
    onScanQr: () -> Unit,
    onDiscoverLan: ((String) -> Unit) -> Unit,
    onPair: (url: String, code: String) -> Unit
) {
    var urlText by remember(initialUrl) { mutableStateOf(initialUrl) }
    var codeText by remember { mutableStateOf("") }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(FtcColors.Bg)
            .statusBarsPadding()
            .navigationBarsPadding()
            .verticalScroll(rememberScrollState())
            .padding(20.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(16.dp)
    ) {
        Spacer(Modifier.height(14.dp))
        Text("⚡ FTC Remote 旗舰端", color = Color.White, fontSize = 24.sp, fontWeight = FontWeight.ExtraBold)
        Text(
            "Ed25519 公钥一次扫码 · 终身免扫 · 四级穿透切网自动续连\n原生 AI 指挥台 + ConPTY 真终端 + 60fps 硬件实景直控",
            color = FtcColors.TextSub,
            fontSize = 12.sp,
            lineHeight = 18.sp
        )

        if (deviceFingerprint.isNotBlank()) {
            Text(
                "本机 Ed25519 公钥指纹：$deviceFingerprint",
                color = FtcColors.Fast,
                fontSize = 11.sp
            )
        }

        Button(
            onClick = onScanQr,
            enabled = !isPairing,
            modifier = Modifier.fillMaxWidth().height(52.dp),
            shape = RoundedCornerShape(14.dp),
            colors = ButtonDefaults.buttonColors(containerColor = FtcColors.Accent)
        ) {
            Text("📷 扫描桌面端二维码（终身免扫配对）", fontSize = 15.sp, fontWeight = FontWeight.Bold)
        }

        OutlinedButton(
            onClick = { onDiscoverLan { foundUrl -> urlText = foundUrl } },
            enabled = !isPairing,
            modifier = Modifier.fillMaxWidth().height(44.dp),
            shape = RoundedCornerShape(12.dp)
        ) {
            Text("📡 自动发现局域网电脑 (UDP 1~3ms)", color = FtcColors.Fast, fontSize = 13.sp)
        }

        if (!errorText.isNullOrBlank()) {
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .clip(RoundedCornerShape(12.dp))
                    .background(FtcColors.Err.copy(alpha = 0.16f))
                    .border(1.dp, FtcColors.Err.copy(alpha = 0.5f), RoundedCornerShape(12.dp))
                    .padding(12.dp)
            ) {
                Text(errorText, color = Color(0xFFFCA5A5), fontSize = 12.sp)
            }
        }

        FtcCard(title = "手动连接（支持粘贴 ftcremote:// 配对 URI 或局域网/Tailscale 地址）") {
            OutlinedTextField(
                value = urlText,
                onValueChange = { input ->
                    val parsed = QrPayloadParser.parse(input)
                    if (parsed != null && parsed.pairCode.isNotBlank()) {
                        urlText = parsed.baseUrl
                        codeText = parsed.pairCode
                    } else {
                        urlText = input
                    }
                },
                label = { Text("电脑地址 / 配对 URI", fontSize = 12.sp) },
                placeholder = { Text("http://192.168.x.x:8790 或 Tailscale IP", fontSize = 12.sp) },
                singleLine = true,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(8.dp))
            OutlinedTextField(
                value = codeText,
                onValueChange = { codeText = it },
                label = { Text("6 位配对 PIN / 一次性配对码", fontSize = 12.sp) },
                singleLine = true,
                modifier = Modifier.fillMaxWidth()
            )
            Spacer(Modifier.height(10.dp))
            Button(
                onClick = { onPair(urlText, codeText) },
                enabled = !isPairing && urlText.isNotBlank() && codeText.isNotBlank(),
                modifier = Modifier.fillMaxWidth().height(46.dp),
                shape = RoundedCornerShape(12.dp),
                colors = ButtonDefaults.buttonColors(containerColor = FtcColors.Ag)
            ) {
                if (isPairing) {
                    CircularProgressIndicator(modifier = Modifier.size(18.dp), strokeWidth = 2.dp, color = Color.White)
                    Spacer(Modifier.width(8.dp))
                    Text("正在完成 Ed25519 公钥交换…")
                } else {
                    Text("配对并绑定此设备", fontWeight = FontWeight.Bold)
                }
            }
        }
    }
}
