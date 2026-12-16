package com.ftcswitcher.remote

import android.app.Application
import com.ftcswitcher.remote.data.ConnectionStore
import com.ftcswitcher.remote.data.FtcApiClient
import com.ftcswitcher.remote.data.FtcSseClient
import com.ftcswitcher.remote.service.NotificationHelper

class FtcRemoteApp : Application() {
    lateinit var store: ConnectionStore
        private set

    lateinit var apiClient: FtcApiClient
        private set

    lateinit var sseClient: FtcSseClient
        private set

    override fun onCreate() {
        super.onCreate()
        NotificationHelper.ensureChannels(this)
        store = ConnectionStore(this)
        apiClient = FtcApiClient()
        sseClient = FtcSseClient(apiClient) { store.load() }
    }
}
