package com.ftcswitcher.remote.service

import android.Manifest
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.ftcswitcher.remote.MainActivity
import com.ftcswitcher.remote.R
import com.ftcswitcher.remote.data.PendingApprovalItem

object NotificationHelper {
    const val CHANNEL_ALERTS = "ftc_agent_alerts"
    const val CHANNEL_APPROVALS = "ftc_ai_approvals"
    const val CHANNEL_SERVICE = "ftc_keepalive_service"
    const val EXTRA_OPEN_SESSION_ID = "open_session_id"
    const val EXTRA_APPROVAL_ID = "approval_id"
    const val EXTRA_NOTIFICATION_ID = "notification_id"
    const val KEEP_ALIVE_NOTIFICATION_ID = 1001

    const val ACTION_APPROVE = "com.ftcswitcher.remote.ACTION_APPROVE"
    const val ACTION_DENY = "com.ftcswitcher.remote.ACTION_DENY"
    const val ACTION_SWITCH_ACCOUNT = "com.ftcswitcher.remote.ACTION_SWITCH_ACCOUNT"

    fun ensureChannels(context: Context) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
        val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager

        val approvalChannel = NotificationChannel(
            CHANNEL_APPROVALS,
            "AI 锁屏一键审批提醒",
            NotificationManager.IMPORTANCE_HIGH
        ).apply {
            description = "电脑 AI 等待确认时弹出高优先级通知，支持在锁屏/通知栏直接点允许、拒绝或切备用号"
            enableVibration(true)
            lockscreenVisibility = Notification.VISIBILITY_PUBLIC
        }

        val alertChannel = NotificationChannel(
            CHANNEL_ALERTS,
            "AI 任务完成与额度提醒",
            NotificationManager.IMPORTANCE_HIGH
        ).apply {
            description = "Agent 任务完成、报错或账号额度耗尽时推送原生提醒"
            enableVibration(true)
            lockscreenVisibility = Notification.VISIBILITY_PUBLIC
        }

        val serviceChannel = NotificationChannel(
            CHANNEL_SERVICE,
            "FTC 后台连接保活",
            NotificationManager.IMPORTANCE_LOW
        ).apply {
            description = "维持轻量 WebSocket/四级路由长连接以便息屏秒收 AI 审批通知"
            setShowBadge(false)
        }

        nm.createNotificationChannel(approvalChannel)
        nm.createNotificationChannel(alertChannel)
        nm.createNotificationChannel(serviceChannel)
    }

    fun buildKeepAliveNotification(context: Context, statusText: String): Notification {
        ensureChannels(context)
        val openIntent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }
        val pi = PendingIntent.getActivity(
            context, 0, openIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        return NotificationCompat.Builder(context, CHANNEL_SERVICE)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle("FTC Remote 指挥台已就绪")
            .setContentText(statusText)
            .setContentIntent(pi)
            .setOngoing(true)
            .setSilent(true)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .build()
    }

    fun approvalNotificationId(approvalId: String): Int = (approvalId.hashCode() and 0x3FFF) + 4000

    /**
     * Lockscreen / notification-shade one-tap approval alert with 3 inline actions:
     * [✓ 允许] [✕ 拒绝] [⚡ 切备用号]
     */
    fun notifyApprovalRequest(context: Context, approval: PendingApprovalItem): Boolean {
        ensureChannels(context)
        if (!hasPostNotificationPermission(context)) return false

        val notifId = approvalNotificationId(approval.approvalId)
        val openIntent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
            if (!approval.sessionId.isNullOrBlank()) putExtra(EXTRA_OPEN_SESSION_ID, approval.sessionId)
        }
        val openPi = PendingIntent.getActivity(
            context, notifId, openIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        fun actionPendingIntent(action: String, salt: Int): PendingIntent {
            val intent = Intent(context, ApprovalActionReceiver::class.java).apply {
                this.action = action
                putExtra(EXTRA_APPROVAL_ID, approval.approvalId)
                putExtra(EXTRA_NOTIFICATION_ID, notifId)
            }
            return PendingIntent.getBroadcast(
                context, notifId * 10 + salt, intent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
        }

        val notif = NotificationCompat.Builder(context, CHANNEL_APPROVALS)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(approval.title.ifBlank { "⚡ 电脑 AI 等待确认" })
            .setContentText(approval.summary.ifBlank { "点击下方按钮直接在通知栏审批" })
            .setStyle(NotificationCompat.BigTextStyle().bigText(approval.summary))
            .setContentIntent(openPi)
            .setPriority(NotificationCompat.PRIORITY_MAX)
            .setCategory(NotificationCompat.CATEGORY_MESSAGE)
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .setAutoCancel(true)
            .addAction(0, "✓ 允许", actionPendingIntent(ACTION_APPROVE, 1))
            .addAction(0, "✕ 拒绝", actionPendingIntent(ACTION_DENY, 2))
            .addAction(0, "⚡ 切备用号", actionPendingIntent(ACTION_SWITCH_ACCOUNT, 3))
            .build()

        NotificationManagerCompat.from(context).notify(notifId, notif)
        return true
    }

    fun cancelApprovalNotification(context: Context, approvalId: String) {
        try {
            NotificationManagerCompat.from(context).cancel(approvalNotificationId(approvalId))
        } catch (_: Exception) {
        }
    }

    fun notifyAgentEvent(context: Context, sessionId: String, title: String, body: String): Boolean {
        ensureChannels(context)
        if (!hasPostNotificationPermission(context)) return false

        val openIntent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
            putExtra(EXTRA_OPEN_SESSION_ID, sessionId)
        }
        val reqCode = sessionId.hashCode()
        val pi = PendingIntent.getActivity(
            context, reqCode, openIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val switchIntent = Intent(context, ApprovalActionReceiver::class.java).apply {
            action = ACTION_SWITCH_ACCOUNT
            putExtra(EXTRA_APPROVAL_ID, "event-$sessionId")
            putExtra(EXTRA_NOTIFICATION_ID, (reqCode and 0x7FFF) + 2000)
        }
        val switchPi = PendingIntent.getBroadcast(
            context, (reqCode and 0x7FFF) + 2100, switchIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val notif = NotificationCompat.Builder(context, CHANNEL_ALERTS)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(body)
            .setStyle(NotificationCompat.BigTextStyle().bigText(body))
            .setContentIntent(pi)
            .setAutoCancel(true)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .addAction(0, "⚡ 切备用号", switchPi)
            .build()

        NotificationManagerCompat.from(context).notify((reqCode and 0x7FFF) + 2000, notif)
        return true
    }

    private fun hasPostNotificationPermission(context: Context): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) return true
        return ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED
    }
}
