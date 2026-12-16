package com.ftcswitcher.remote.service

import android.app.NotificationManager
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import androidx.core.content.ContextCompat
import com.ftcswitcher.remote.FtcRemoteApp
import com.ftcswitcher.remote.data.SseEvent
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

class RemoteKeepAliveService : Service() {
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var collectorJob: Job? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == ACTION_STOP) {
            stopForeground(STOP_FOREGROUND_REMOVE)
            stopSelf()
            return START_NOT_STICKY
        }

        val app = application as FtcRemoteApp
        if (!app.store.load().isPaired) {
            stopSelf()
            return START_NOT_STICKY
        }

        val initialStatus = if (app.sseClient.isConnected.value) {
            "实时在线 · ${app.apiClient.activeRouteKind.label}"
        } else {
            "正在连接桌面端 FTC Switcher…"
        }
        val notif = NotificationHelper.buildKeepAliveNotification(this, initialStatus)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(
                NotificationHelper.KEEP_ALIVE_NOTIFICATION_ID,
                notif,
                ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC
            )
        } else {
            startForeground(NotificationHelper.KEEP_ALIVE_NOTIFICATION_ID, notif)
        }

        app.sseClient.start()
        observeSse(app)
        return START_STICKY
    }

    private fun observeSse(app: FtcRemoteApp) {
        collectorJob?.cancel()
        collectorJob = serviceScope.launch {
            app.sseClient.events.collect { ev ->
                val mgr = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
                when (ev) {
                    is SseEvent.Connected -> {
                        val text = "实时在线 · ${app.apiClient.activeRouteKind.label}"
                        mgr.notify(
                            NotificationHelper.KEEP_ALIVE_NOTIFICATION_ID,
                            NotificationHelper.buildKeepAliveNotification(this@RemoteKeepAliveService, text)
                        )
                    }
                    is SseEvent.Disconnected -> {
                        mgr.notify(
                            NotificationHelper.KEEP_ALIVE_NOTIFICATION_ID,
                            NotificationHelper.buildKeepAliveNotification(
                                this@RemoteKeepAliveService,
                                "连接已断开，自动重连中…"
                            )
                        )
                    }
                    is SseEvent.AgentFinished -> {
                        val s = ev.session
                        val ok = s?.status == "completed"
                        val title = if (ok) "✅ ${s?.title ?: "Agent 任务"} 已完成" else "⚠️ ${s?.title ?: "Agent 任务"} 已结束"
                        val summary = s?.lastSummary?.ifBlank { null } ?: "点击查看实时输出与 Git Diff"
                        NotificationHelper.notifyAgentEvent(this@RemoteKeepAliveService, ev.sessionId, title, summary)
                    }
                    is SseEvent.Unauthorized -> {
                        stopForeground(STOP_FOREGROUND_REMOVE)
                        stopSelf()
                    }
                    else -> Unit
                }
            }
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
            runCatching {
                ContextCompat.startForegroundService(context, intent)
            }
        }

        fun stop(context: Context) {
            val intent = Intent(context, RemoteKeepAliveService::class.java).apply { action = ACTION_STOP }
            runCatching { context.startService(intent) }
        }
    }
}
