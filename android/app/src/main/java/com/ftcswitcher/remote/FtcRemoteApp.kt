package com.ftcswitcher.remote

import android.app.Application
import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.net.NetworkRequest
import com.ftcswitcher.remote.data.ConnectionStore
import com.ftcswitcher.remote.data.FtcApiClient
import com.ftcswitcher.remote.data.FtcSseClient
import com.ftcswitcher.remote.service.NotificationHelper
import com.ftcswitcher.remote.transport.FtcWebSocketClient

class FtcRemoteApp : Application() {
    lateinit var store: ConnectionStore
        private set
    lateinit var apiClient: FtcApiClient
        private set
    lateinit var wsClient: FtcWebSocketClient
        private set
    lateinit var sseClient: FtcSseClient
        private set

    private var networkCallback: ConnectivityManager.NetworkCallback? = null

    override fun onCreate() {
        super.onCreate()
        NotificationHelper.ensureChannels(this)
        store = ConnectionStore(this)
        apiClient = FtcApiClient()
        wsClient = FtcWebSocketClient(
            apiClient = apiClient,
            configProvider = { store.load() },
            onTopologyLearned = { topo -> store.mergeTopology(topo) }
        )
        sseClient = FtcSseClient(apiClient) { store.load() }
        registerNetworkSwitchMonitor()
    }

    private fun registerNetworkSwitchMonitor() {
        try {
            val cm = getSystemService(Context.CONNECTIVITY_SERVICE) as? ConnectivityManager ?: return
            val cb = object : ConnectivityManager.NetworkCallback() {
                override fun onAvailable(network: Network) {
                    if (store.load().isPaired) wsClient.onNetworkChanged()
                }

                override fun onLost(network: Network) {
                    if (store.load().isPaired) wsClient.onNetworkChanged()
                }
            }
            val req = NetworkRequest.Builder()
                .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                .build()
            cm.registerNetworkCallback(req, cb)
            networkCallback = cb
        } catch (_: Exception) {
        }
    }
}
