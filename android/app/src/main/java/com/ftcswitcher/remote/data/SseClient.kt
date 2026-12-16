package com.ftcswitcher.remote.data

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.sse.EventSource
import okhttp3.sse.EventSourceListener
import okhttp3.sse.EventSources
import java.util.concurrent.TimeUnit

sealed class SseEvent {
    data object Connected : SseEvent()
    data class Disconnected(val reason: String) : SseEvent()
    data object Unauthorized : SseEvent()
    data object StateChanged : SseEvent()
    data class AgentSession(val sessionId: String, val session: AgentSessionSummary?) : SseEvent()
    data class AgentFinished(val sessionId: String, val session: AgentSessionSummary?) : SseEvent()
    data class AgentLog(val sessionId: String, val coalesced: Boolean, val log: AgentLogEntry) : SseEvent()
}

class FtcSseClient(
    private val apiClient: FtcApiClient,
    private val configProvider: () -> SavedConnectionConfig
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val sseHttp: OkHttpClient = apiClient.rawHttpClient().newBuilder()
        .connectTimeout(8, TimeUnit.SECONDS)
        .readTimeout(0, TimeUnit.MILLISECONDS)
        .writeTimeout(15, TimeUnit.SECONDS)
        .retryOnConnectionFailure(true)
        .build()

    private val _events = MutableSharedFlow<SseEvent>(extraBufferCapacity = 128)
    val events: SharedFlow<SseEvent> = _events.asSharedFlow()

    private val _isConnected = MutableStateFlow(false)
    val isConnected: StateFlow<Boolean> = _isConnected.asStateFlow()

    @Volatile
    private var currentSource: EventSource? = null

    @Volatile
    private var started = false

    private var reconnectJob: Job? = null
    private var backoffMs = 1500L

    @Synchronized
    fun start() {
        val cfg = configProvider()
        if (!cfg.isPaired) return
        started = true
        backoffMs = 1500L
        reconnectJob?.cancel()
        openStream(resolveRouteFirst = apiClient.activeBaseUrl.isBlank())
    }

    @Synchronized
    fun restart() {
        stop()
        start()
    }

    @Synchronized
    fun stop() {
        started = false
        reconnectJob?.cancel()
        reconnectJob = null
        currentSource?.cancel()
        currentSource = null
        _isConnected.value = false
    }

    private fun openStream(resolveRouteFirst: Boolean) {
        if (!started) return
        scope.launch {
            val cfg = configProvider()
            if (!cfg.isPaired) return@launch

            val candidates = apiClient.candidateUrls(cfg)
            if (candidates.size > 1 && (resolveRouteFirst || apiClient.activeBaseUrl.isBlank())) {
                apiClient.resolveBestRoute(cfg)
            }
            val base = apiClient.activeBaseUrl.takeIf { it.isNotBlank() && candidates.any { c -> c.first == it } }
                ?: candidates.firstOrNull()?.first.orEmpty()
            if (base.isBlank()) {
                scheduleReconnect()
                return@launch
            }

            currentSource?.cancel()
            val req = Request.Builder()
                .url("$base/api/events")
                .header("Authorization", "Bearer ${cfg.token}")
                .header("Accept", "text/event-stream")
                .header("Cache-Control", "no-cache")
                .build()

            val listener = object : EventSourceListener() {
                override fun onOpen(eventSource: EventSource, response: Response) {
                    backoffMs = 1500L
                    _isConnected.value = true
                    _events.tryEmit(SseEvent.Connected)
                }

                override fun onEvent(eventSource: EventSource, id: String?, type: String?, data: String) {
                    when (type) {
                        "state_changed" -> _events.tryEmit(SseEvent.StateChanged)
                        "agent_session" -> {
                            runCatching { FtcJson.decodeFromString<SseAgentSessionPayload>(data) }.getOrNull()?.let { p ->
                                _events.tryEmit(SseEvent.AgentSession(p.sessionId, p.session))
                            }
                        }
                        "agent_finished" -> {
                            runCatching { FtcJson.decodeFromString<SseAgentSessionPayload>(data) }.getOrNull()?.let { p ->
                                _events.tryEmit(SseEvent.AgentFinished(p.sessionId, p.session))
                            }
                        }
                        "agent_log" -> {
                            runCatching { FtcJson.decodeFromString<SseAgentLogPayload>(data) }.getOrNull()?.let { p ->
                                p.log?.let { log ->
                                    _events.tryEmit(SseEvent.AgentLog(p.sessionId, p.coalesced, log))
                                }
                            }
                        }
                    }
                }

                override fun onClosed(eventSource: EventSource) {
                    _isConnected.value = false
                    _events.tryEmit(SseEvent.Disconnected("closed"))
                    scheduleReconnect()
                }

                override fun onFailure(eventSource: EventSource, t: Throwable?, response: Response?) {
                    _isConnected.value = false
                    if (response?.code == 401) {
                        started = false
                        _events.tryEmit(SseEvent.Unauthorized)
                        return
                    }
                    _events.tryEmit(SseEvent.Disconnected(t?.message ?: "HTTP ${response?.code ?: 0}"))
                    scheduleReconnect()
                }
            }

            currentSource = EventSources.createFactory(sseHttp).newEventSource(req, listener)
        }
    }

    @Synchronized
    private fun scheduleReconnect() {
        if (!started) return
        if (reconnectJob?.isActive == true) return
        val delayNow = backoffMs
        backoffMs = (backoffMs * 2).coerceAtMost(10_000L)
        reconnectJob = scope.launch {
            delay(delayNow)
            if (isActive && started) {
                openStream(resolveRouteFirst = true)
            }
        }
    }
}
