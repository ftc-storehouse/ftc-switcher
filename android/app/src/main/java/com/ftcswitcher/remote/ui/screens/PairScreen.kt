package com.ftcswitcher.remote.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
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
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.QrPayloadParser
import com.ftcswitcher.remote.data.SavedConnectionConfig
import com.ftcswitcher.remote.ui.components.FtcCard
import com.ftcswitcher.remote.ui.components.StatusDot
import com.ftcswitcher.remote.ui.theme.FtcColors

@Composable
fun PairScreen(
    config: SavedConnectionConfig,
    defaultDeviceName: String,
    isPairing: Boolean,
    pairError: String?,
    onScanQr: () -> Unit,
    onSubmitPair: (url: String, code: String, label: String) -> Unit
) {
    var serverUrl by remember(config.publicUrl, config.lanUrl) {
        mutableStateOf(config.publicUrl.ifBlank { config.lanUrl })
    }
    var pairCode by remember { mutableStateOf("") }
    var deviceLabel by remember(config.deviceLabel) {
        mutableStateOf(config.deviceLabel.ifBlank { defaultDeviceName })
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

    Box(
        modifier = Modifier
            .fillMaxSize()
            .background(FtcColors.Bg)
            .statusBarsPadding()
            .navigationBarsPadding()
            .imePadding()
    ) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 20.dp, vertical = 28.dp),
            verticalArrangement = Arrangement.Center
        ) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                StatusDot(online = true)
                Text("FTC Remote", fontSize = 24.sp, fontWeight = FontWeight.ExtraBold, color = FtcColors.Text)
            }
            Spacer(Modifier.height(6.dp))
            Text(
                "原生安卓远程控制端 · 切号额度 / 极速直连 / 5 大 Agent 监工 / 自动局域网+隧道双线容灾",
                fontSize = 12.5.sp,
                color = FtcColors.Muted
            )

            Spacer(Modifier.height(20.dp))

            // Primary QR Scan CTA
            Button(
                onClick = onScanQr,
                enabled = !isPairing,
                shape = RoundedCornerShape(14.dp),
                colors = ButtonDefaults.buttonColors(containerColor = FtcColors.Accent),
                modifier = Modifier.fillMaxWidth().height(52.dp)
            ) {
                Text("📷  扫描桌面端二维码一键配对", fontSize = 15.sp, fontWeight = FontWeight.Bold, color = Color.White)
            }

            Spacer(Modifier.height(16.dp))

            FtcCard {
                Text("或手动输入 / 粘贴桌面端链接", fontWeight = FontWeight.Bold, fontSize = 14.sp, color = FtcColors.Text)
                Spacer(Modifier.height(4.dp))
                Text(
                    "直接粘贴桌面端「复制链接」会自动拆分地址与配对码；也支持手动填局域网 IP 或 Cloudflare 隧道域名 + 6 位 PIN。",
                    fontSize = 12.sp,
                    color = FtcColors.Muted
                )

                Spacer(Modifier.height(12.dp))
                Text("桌面端地址 / 完整配对链接", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                Spacer(Modifier.height(4.dp))
                OutlinedTextField(
                    value = serverUrl,
                    onValueChange = { raw ->
                        val parsed = QrPayloadParser.parse(raw)
                        if (parsed != null && parsed.pairCode.isNotBlank()) {
                            serverUrl = parsed.baseUrl
                            pairCode = parsed.pairCode
                        } else {
                            serverUrl = raw
                        }
                    },
                    placeholder = { Text("https://xxx.trycloudflare.com 或 192.168.1.x:8790", color = FtcColors.Muted, fontSize = 12.5.sp) },
                    singleLine = true,
                    shape = RoundedCornerShape(11.dp),
                    colors = tfColors,
                    modifier = Modifier.fillMaxWidth()
                )

                Spacer(Modifier.height(10.dp))
                Text("6 位配对 PIN / 配对码", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                Spacer(Modifier.height(4.dp))
                OutlinedTextField(
                    value = pairCode,
                    onValueChange = { pairCode = it },
                    placeholder = { Text("例如：835923", color = FtcColors.Muted, fontSize = 13.sp) },
                    singleLine = true,
                    shape = RoundedCornerShape(11.dp),
                    colors = tfColors,
                    modifier = Modifier.fillMaxWidth()
                )

                Spacer(Modifier.height(10.dp))
                Text("设备名称（显示在桌面端已配对列表）", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                Spacer(Modifier.height(4.dp))
                OutlinedTextField(
                    value = deviceLabel,
                    onValueChange = { deviceLabel = it },
                    singleLine = true,
                    shape = RoundedCornerShape(11.dp),
                    colors = tfColors,
                    modifier = Modifier.fillMaxWidth()
                )

                if (!pairError.isNullOrBlank()) {
                    Spacer(Modifier.height(10.dp))
                    Surface(
                        shape = RoundedCornerShape(10.dp),
                        color = FtcColors.Err.copy(alpha = 0.14f),
                        border = BorderStroke(1.dp, FtcColors.Err.copy(alpha = 0.4f)),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text(
                            text = pairError,
                            color = FtcColors.ErrSoft,
                            fontSize = 12.5.sp,
                            modifier = Modifier.padding(10.dp)
                        )
                    }
                }

                Spacer(Modifier.height(14.dp))
                OutlinedButton(
                    onClick = { onSubmitPair(serverUrl, pairCode, deviceLabel) },
                    enabled = !isPairing,
                    shape = RoundedCornerShape(12.dp),
                    border = BorderStroke(1.dp, FtcColors.Accent),
                    modifier = Modifier.fillMaxWidth().height(46.dp)
                ) {
                    if (isPairing) {
                        CircularProgressIndicator(modifier = Modifier.size(18.dp), strokeWidth = 2.dp, color = FtcColors.Accent)
                        Spacer(Modifier.size(8.dp))
                        Text("正在配对…", color = FtcColors.Text, fontWeight = FontWeight.SemiBold)
                    } else {
                        Text("立即配对并连接", color = FtcColors.Text, fontWeight = FontWeight.Bold)
                    }
                }
            }
        }
    }
}
