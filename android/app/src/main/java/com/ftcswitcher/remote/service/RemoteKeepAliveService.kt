package com.ftcswitcher.remote.service

import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.ftcswitcher.remote.FtcRemoteApp
import com.ftcswitcher.remote.transport.WsEvent
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

/**
 * Ultra-lightweight foreground service maintaining the 4-tier full-duplex WebSocket connection
 * for instant lockscreen approval prompts & AI task-completion alerts.
 */
class RemoteKeepAliveService : Service() {
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var collectorJob: Job? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelf()
            return START_NOT_STICKY
        }

        val app = application as FtcRemoteApp
        val cfg = app.store.load()
        if (!cfg.isPaired) {
            stopSelf()
            return START_NOT_STICKY
        }

        val notif = NotificationHelper.buildKeepAliveNotification(this, "正在维护四级路由长连接…")
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(
                NotificationHelper.KEEP_ALIVE_NOTIFICATION_ID,
                notif,
                ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC
            )
        } else {
            startForeground(NotificationHelper.KEEP_ALIVE_NOTIFICATION_ID, notif)
        }

        app.wsClient.start()
        observeWs(app)
        return START_STICKY
    }

    private fun observeWs(app: FtcRemoteApp) {
        if (collectorJob != null) return
        collectorJob = serviceScope.launch {
            app.wsClient.events.collect { ev ->
                when (ev) {
                    is WsEvent.Connected -> {
                        val msText = if (ev.latencyMs > 0) " (${ev.latencyMs}ms)" else ""
                        updateKeepAliveStatus("在线 · ${ev.routeKind.label}$msText · 支持锁屏一键审批")
                    }

                    is WsEvent.Disconnected -> {
                        updateKeepAliveStatus("网络波动，四级路由自动重连中…")
                    }

                    is WsEvent.ApprovalRequest -> {
                        NotificationHelper.notifyApprovalRequest(this@RemoteKeepAliveService, ev.approval)
                    }

                    is WsEvent.ApprovalResolved -> {
                        NotificationHelper.cancelApprovalNotification(this@RemoteKeepAliveService, ev.approvalId)
                    }

                    is WsEvent.AgentCompletedAlert -> {
                        val prefix = if (ev.succeeded) "✅ " else "⚠️ "
                        NotificationHelper.notifyAgentEvent(
                            this@RemoteKeepAliveService,
                            ev.sessionId,
                            "$prefix${ev.title.ifBlank { "AI 任务已结束" }}",
                            ev.summary.ifBlank { "点击查看执行详情" }
                        )
                    }

                    is WsEvent.AgentFinished -> {
                        val sess = ev.session
                        if (sess != null) {
                            val title = if (sess.status == "completed") "✅ ${sess.title} 已完成" else "⚠️ ${sess.title} 已结束 (${sess.status})"
                            val body = sess.lastSummary.ifBlank { "点击查看详细输出与 Git Diff" }
                            NotificationHelper.notifyAgentEvent(this@RemoteKeepAliveService, ev.sessionId, title, body)
                        }
                    }

                    is WsEvent.Unauthorized -> {
                        stopForeground(STOP_FOREGROUND_REMOVE)
                        stopSelf()
                    }

                    else -> Unit
                }
            }
        }
    }

    private fun updateKeepAliveStatus(text: String) {
        try {
            val notif = NotificationHelper.buildKeepAliveNotification(this, text)
            NotificationManagerCompat.from(this).notify(NotificationHelper.KEEP_ALIVE_NOTIFICATION_ID, notif)
        } catch (_: Exception) {
        }
    }

    override fun onDestroy() {
        collectorJob?.cancel()
        serviceScope.cancel()
        super.onDestroy()
    }

    companion object {
        private const val ACTION_STOP = "com.ftcswitcher.remote.STOP_KEEPALIVE"

        fun start(context: Context) {
            val intent = Intent(context, RemoteKeepAliveService::class.java)
            ContextCompat.startForegroundService(context, intent)
        }

        fun stop(context: Context) {
            val intent = Intent(context, RemoteKeepAliveService::class.java).apply { action = ACTION_STOP }
            context.startService(intent)
        }
    }
}
