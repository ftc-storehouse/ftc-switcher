package com.ftcswitcher.remote.data

import android.content.Context
import android.content.SharedPreferences

data class SavedConnectionConfig(
    val token: String = "",
    val deviceId: String = "",
    val deviceLabel: String = "",
    val publicUrl: String = "",
    val lanUrl: String = "",
    val routeMode: RouteMode = RouteMode.AUTO_LAN_FIRST,
    val keepAliveEnabled: Boolean = false
) {
    val isPaired: Boolean
        get() = token.isNotBlank() && (publicUrl.isNotBlank() || lanUrl.isNotBlank())
}

class ConnectionStore(context: Context) {
    private val prefs: SharedPreferences =
        context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    fun load(): SavedConnectionConfig = SavedConnectionConfig(
        token = prefs.getString(KEY_TOKEN, "").orEmpty(),
        deviceId = prefs.getString(KEY_DEVICE_ID, "").orEmpty(),
        deviceLabel = prefs.getString(KEY_DEVICE_LABEL, "").orEmpty(),
        publicUrl = prefs.getString(KEY_PUBLIC_URL, "").orEmpty(),
        lanUrl = prefs.getString(KEY_LAN_URL, "").orEmpty(),
        routeMode = RouteMode.fromCode(prefs.getString(KEY_ROUTE_MODE, null)),
        keepAliveEnabled = prefs.getBoolean(KEY_KEEP_ALIVE, false)
    )

    fun save(config: SavedConnectionConfig) {
        prefs.edit()
            .putString(KEY_TOKEN, config.token.trim())
            .putString(KEY_DEVICE_ID, config.deviceId.trim())
            .putString(KEY_DEVICE_LABEL, config.deviceLabel.trim())
            .putString(KEY_PUBLIC_URL, QrPayloadParser.normalizeBaseUrl(config.publicUrl))
            .putString(KEY_LAN_URL, QrPayloadParser.normalizeBaseUrl(config.lanUrl))
            .putString(KEY_ROUTE_MODE, config.routeMode.code)
            .putBoolean(KEY_KEEP_ALIVE, config.keepAliveEnabled)
            .apply()
    }

    fun updateDiscoveredUrls(publicUrl: String?, lanUrl: String?) {
        val current = load()
        val nextPub = if (!publicUrl.isNullOrBlank()) QrPayloadParser.normalizeBaseUrl(publicUrl) else current.publicUrl
        val nextLan = if (!lanUrl.isNullOrBlank()) QrPayloadParser.normalizeBaseUrl(lanUrl) else current.lanUrl
        if (nextPub != current.publicUrl || nextLan != current.lanUrl) {
            save(current.copy(publicUrl = nextPub, lanUrl = nextLan))
        }
    }

    fun clearAuth() {
        val current = load()
        save(current.copy(token = "", deviceId = ""))
    }

    companion object {
        private const val PREFS_NAME = "ftc_remote_conn_v1"
        private const val KEY_TOKEN = "token"
        private const val KEY_DEVICE_ID = "device_id"
        private const val KEY_DEVICE_LABEL = "device_label"
        private const val KEY_PUBLIC_URL = "public_url"
        private const val KEY_LAN_URL = "lan_url"
        private const val KEY_ROUTE_MODE = "route_mode"
        private const val KEY_KEEP_ALIVE = "keep_alive"
    }
}
