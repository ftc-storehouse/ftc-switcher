package com.ftcswitcher.remote.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ftcswitcher.remote.data.AgentCliInfo
import com.ftcswitcher.remote.data.DirectoryBrowseResult
import com.ftcswitcher.remote.ui.components.BadgeTone
import com.ftcswitcher.remote.ui.components.FtcBadge
import com.ftcswitcher.remote.ui.components.PillChip
import com.ftcswitcher.remote.ui.components.SmallActionButton
import com.ftcswitcher.remote.ui.components.SmallOutlineButton
import com.ftcswitcher.remote.ui.components.shortFolderName
import com.ftcswitcher.remote.ui.theme.FtcColors

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun NewSessionSheet(
    clis: List<AgentCliInfo>,
    recentWorkspaces: List<String>,
    initialProvider: String,
    isCreating: Boolean,
    browseResult: DirectoryBrowseResult?,
    isBrowsing: Boolean,
    onBrowse: (String) -> Unit,
    onDismiss: () -> Unit,
    onCreate: (
        provider: String,
        workspace: String,
        permissionMode: String,
        turboMode: Boolean,
        useWorktree: Boolean,
        model: String,
        initialPrompt: String
    ) -> Unit
) {
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)
    var selectedProvider by remember(initialProvider) { mutableStateOf(initialProvider) }
    var workspace by remember(recentWorkspaces) { mutableStateOf(recentWorkspaces.firstOrNull().orEmpty()) }
    var permissionMode by remember { mutableStateOf("autoedit") }
    var turboMode by remember { mutableStateOf(true) }
    var useWorktree by remember { mutableStateOf(false) }
    var model by remember { mutableStateOf("") }
    var initialPrompt by remember { mutableStateOf("") }
    var showBrowser by remember { mutableStateOf(false) }

    val tfColors = OutlinedTextFieldDefaults.colors(
        focusedBorderColor = FtcColors.Accent,
        unfocusedBorderColor = FtcColors.Border,
        focusedTextColor = FtcColors.Text,
        unfocusedTextColor = FtcColors.Text,
        focusedContainerColor = FtcColors.Surface,
        unfocusedContainerColor = FtcColors.Surface,
        cursorColor = FtcColors.Accent
    )

    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = sheetState,
        containerColor = FtcColors.Card,
        contentColor = FtcColors.Text
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 16.dp)
                .navigationBarsPadding()
                .padding(bottom = 20.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            Text("新建 Agent 托管任务", fontWeight = FontWeight.Bold, fontSize = 17.sp, color = FtcColors.Text)

            // Engine picker
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text("选择执行引擎", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    clis.forEach { cli ->
                        val selected = cli.id == selectedProvider
                        Surface(
                            modifier = Modifier.clickable { selectedProvider = cli.id },
                            shape = RoundedCornerShape(11.dp),
                            color = if (selected) FtcColors.Accent.copy(alpha = 0.2f) else FtcColors.Surface,
                            border = BorderStroke(1.dp, if (selected) FtcColors.Accent else FtcColors.Border)
                        ) {
                            Row(
                                modifier = Modifier.padding(horizontal = 10.dp, vertical = 8.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(6.dp)
                            ) {
                                Text(
                                    cli.shortLabel.ifBlank { cli.label },
                                    fontSize = 12.5.sp,
                                    fontWeight = FontWeight.SemiBold,
                                    color = if (cli.installed) FtcColors.Text else FtcColors.Muted
                                )
                                FtcBadge(if (cli.installed) "就绪" else "未装", if (cli.installed) BadgeTone.OK else BadgeTone.ERR)
                            }
                        }
                    }
                }
            }

            // Workspace picker + remote directory browser
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text("电脑工作目录", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    OutlinedTextField(
                        value = workspace,
                        onValueChange = { workspace = it },
                        placeholder = { Text("C:\\Users\\...\\repo", color = FtcColors.Muted, fontSize = 12.5.sp) },
                        singleLine = true,
                        shape = RoundedCornerShape(10.dp),
                        colors = tfColors,
                        modifier = Modifier.weight(1f)
                    )
                    SmallOutlineButton(
                        text = if (showBrowser) "收起" else "浏览",
                        onClick = {
                            showBrowser = !showBrowser
                            if (showBrowser) onBrowse(workspace)
                        }
                    )
                }

                if (recentWorkspaces.isNotEmpty()) {
                    FlowRow(
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                        verticalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        recentWorkspaces.take(6).forEach { w ->
                            PillChip(
                                text = shortFolderName(w),
                                selected = w.equals(workspace, ignoreCase = true),
                                onClick = { workspace = w }
                            )
                        }
                    }
                }

                if (showBrowser) {
                    Surface(
                        shape = RoundedCornerShape(10.dp),
                        color = FtcColors.Surface,
                        border = BorderStroke(1.dp, FtcColors.Border),
                        modifier = Modifier.fillMaxWidth().heightIn(max = 180.dp)
                    ) {
                        Column(
                            modifier = Modifier.verticalScroll(rememberScrollState()).padding(8.dp),
                            verticalArrangement = Arrangement.spacedBy(4.dp)
                        ) {
                            if (isBrowsing) {
                                Text("正在读取电脑目录…", fontSize = 12.sp, color = FtcColors.Muted)
                            } else if (browseResult != null) {
                                Row(
                                    modifier = Modifier.fillMaxWidth(),
                                    horizontalArrangement = Arrangement.SpaceBetween,
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    Text(
                                        browseResult.currentPath.ifBlank { "磁盘根目录" },
                                        fontSize = 11.5.sp,
                                        color = FtcColors.Muted,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                        modifier = Modifier.weight(1f)
                                    )
                                    if (!browseResult.parentPath.isNullOrBlank()) {
                                        SmallOutlineButton("↑ 上一级") { onBrowse(browseResult.parentPath) }
                                    }
                                }
                                browseResult.directories.forEach { d ->
                                    Row(
                                        modifier = Modifier.fillMaxWidth().padding(vertical = 3.dp),
                                        horizontalArrangement = Arrangement.SpaceBetween,
                                        verticalAlignment = Alignment.CenterVertically
                                    ) {
                                        Text(
                                            "📁 ${d.name}",
                                            fontSize = 12.5.sp,
                                            color = FtcColors.Text,
                                            modifier = Modifier.weight(1f).clickable { onBrowse(d.path) }
                                        )
                                        SmallActionButton("选中") {
                                            workspace = d.path
                                            showBrowser = false
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            // Permission mode
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text("权限策略", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    listOf(
                        "autoedit" to "推荐：自动编辑工作区",
                        "plan" to "只读规划",
                        "yolo" to "全自动 YOLO"
                    ).forEach { (id, label) ->
                        PillChip(text = label, selected = permissionMode == id, onClick = { permissionMode = id })
                    }
                }
            }

            // Switches
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text("⚡ 极速模式（Turbo）", fontSize = 13.5.sp, fontWeight = FontWeight.SemiBold, color = FtcColors.Text)
                    Text("屏蔽全局冗余 Skills，提速 5–30 倍", fontSize = 11.5.sp, color = FtcColors.Muted)
                }
                Switch(
                    checked = turboMode,
                    onCheckedChange = { turboMode = it },
                    colors = SwitchDefaults.colors(checkedTrackColor = FtcColors.Accent)
                )
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text("🌿 Git Worktree 隔离分支", fontSize = 13.5.sp, fontWeight = FontWeight.SemiBold, color = FtcColors.Text)
                    Text("改代码防污染主分支时开启", fontSize = 11.5.sp, color = FtcColors.Muted)
                }
                Switch(
                    checked = useWorktree,
                    onCheckedChange = { useWorktree = it },
                    colors = SwitchDefaults.colors(checkedTrackColor = FtcColors.Accent)
                )
            }

            // Model quick select
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text("模型（留空使用默认；极速直连推荐 sensitive-domestic）", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                OutlinedTextField(
                    value = model,
                    onValueChange = { model = it },
                    placeholder = { Text("留空用默认模型", color = FtcColors.Muted, fontSize = 12.5.sp) },
                    singleLine = true,
                    shape = RoundedCornerShape(10.dp),
                    colors = tfColors,
                    modifier = Modifier.fillMaxWidth()
                )
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    listOf(
                        "sensitive-domestic" to "⚡ sensitive-domestic (1.1s)",
                        "gpt-6.2-sol" to "gpt-6.2-sol",
                        "qwen3.8-max" to "qwen3.8-max",
                        "claude-sonnet-5.5-anthropic" to "claude-sonnet-5.5"
                    ).forEach { (id, label) ->
                        PillChip(text = label, selected = model == id, accent = FtcColors.Fast, onClick = { model = id })
                    }
                }
            }

            // Initial prompt
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text("初始任务指令（填写则创建后立即开跑）", fontSize = 12.sp, color = FtcColors.Muted, fontWeight = FontWeight.SemiBold)
                OutlinedTextField(
                    value = initialPrompt,
                    onValueChange = { initialPrompt = it },
                    placeholder = { Text("例如：检查测试失败原因并修复，最后跑一遍全部测试", color = FtcColors.Muted, fontSize = 12.5.sp) },
                    minLines = 2,
                    maxLines = 4,
                    shape = RoundedCornerShape(10.dp),
                    colors = tfColors,
                    modifier = Modifier.fillMaxWidth()
                )
            }

            Button(
                onClick = {
                    onCreate(selectedProvider, workspace, permissionMode, turboMode, useWorktree, model, initialPrompt)
                },
                enabled = !isCreating,
                shape = RoundedCornerShape(12.dp),
                colors = ButtonDefaults.buttonColors(containerColor = FtcColors.Accent),
                modifier = Modifier.fillMaxWidth().height(48.dp)
            ) {
                Text(if (isCreating) "创建中…" else "创建并启动", color = Color.White, fontWeight = FontWeight.Bold, fontSize = 15.sp)
            }
            Spacer(Modifier.height(4.dp))
        }
    }
}
