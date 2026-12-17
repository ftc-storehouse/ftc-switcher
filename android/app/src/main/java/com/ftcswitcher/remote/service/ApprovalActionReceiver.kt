package com.ftcswitcher.remote.service

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import androidx.core.app.NotificationManagerCompat
import com.ftcswitcher.remote.FtcRemoteApp
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

/**
 * Executes lockscreen / notification-shade one-tap approval actions in the background
 * without unlocking or bringing the app to foreground:
 * - ✓ 允许 (ACTION_APPROVE)
 * - ✕ 拒绝 (ACTION_DENY)
 * - ⚡ 切备用号 (ACTION_SWITCH_ACCOUNT)
 */
class ApprovalActionReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val action = intent.action ?: return
        val approvalId = intent.getStringExtra(NotificationHelper.EXTRA_APPROVAL_ID).orEmpty()
        val notifId = intent.getIntExtra(NotificationHelper.EXTRA_NOTIFICATION_ID, -1)
        val app = context.applicationContext as? FtcRemoteApp ?: return

        val pending = goAsync()
        CoroutineScope(Dispatchers.IO).launch {
            try {
                val cfg = app.store.load()
                if (!cfg.isPaired) return@launch

                val remoteAction = when (action) {
                    NotificationHelper.ACTION_APPROVE -> "approve"
                    NotificationHelper.ACTION_DENY -> "deny"
                    NotificationHelper.ACTION_SWITCH_ACCOUNT -> "switch_account"
                    else -> return@launch
                }

                // Prefer live WebSocket first for instant <5ms response; fall back to Ed25519-signed HTTP
                val sentOverWs = if (app.wsClient.isConnected.value) {
                    if (remoteAction == "switch_account" && approvalId.startsWith("event-")) {
                        app.wsClient.sendSwitchAntigravityNext()
                    } else {
                        app.wsClient.sendApprovalResponse(approvalId, remoteAction)
                    }
                } else false

                var feedbackMsg = when (remoteAction) {
                    "approve" -> "已发送允许指令"
                    "deny" -> "已发送拒绝指令"
                    else -> "已触发切换备用账号"
                }

                if (!sentOverWs) {
                    val res = if (remoteAction == "switch_account" && approvalId.startsWith("event-")) {
                        app.apiClient.switchAntigravityNext(cfg)
                    } else {
                        app.apiClient.respondApproval(cfg, approvalId, remoteAction)
                    }
                    if (res.message.isNotBlank()) feedbackMsg = res.message
                }

                if (notifId > 0) {
                    NotificationManagerCompat.from(context).cancel(notifId)
                }
                if (remoteAction == "switch_account") {
                    NotificationHelper.notifyAgentEvent(context, "switch-result", "⚡ 切号执行结果", feedbackMsg)
                }
            } catch (e: Exception) {
                NotificationHelper.notifyAgentEvent(context, "approval-err", "⚠️ 远控指令发送失败", e.message ?: "请检查网络连接")
            } finally {
                pending.finish()
            }
        }
    }
}
