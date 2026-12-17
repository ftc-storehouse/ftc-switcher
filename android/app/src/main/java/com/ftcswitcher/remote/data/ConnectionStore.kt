package com.ftcswitcher.remote.data

import android.content.Context
import android.content.SharedPreferences
import com.ftcswitcher.remote.crypto.Ed25519Crypto

data class SavedConnectionConfig(
    val token: String = "",
    val deviceId: String = "",
    val deviceLabel: String = "",
    val devicePrivateSeedB64: String = "",
    val devicePublicKeyB64: String = "",
    val hostId: String = "",
    val hostName: String = "",
    val hostPublicKeyB64: String = "",
    val hostFingerprint: String = "",
    val lanUrl: String = "",
    val discoveryUdpPort: Int = 38790,
    val vpnUrls: List<String> = emptyList(),
    val signalingUrl: String = "",
    val stunServers: String = "",
    val turnUrl: String = "",
    val turnUsername: String = "",
    val turnPassword: String = "",
    val publicUrl: String = "",
    val routeMode: RouteMode = RouteMode.AUTO_LAN_FIRST,
    val keepAliveEnabled: Boolean = true
) {
    val hasEd25519Identity: Boolean
        get() = deviceId.isNotBlank() && devicePrivateSeedB64.isNotBlank() && devicePublicKeyB64.isNotBlank()

    val hasAnyEndpoint: Boolean
        get() = lanUrl.isNotBlank() || vpnUrls.isNotEmpty() || signalingUrl.isNotBlank() || publicUrl.isNotBlank()

    val isPaired: Boolean
        get() = (hasEd25519Identity || token.isNotBlank()) && hasAnyEndpoint

    val deviceFingerprint: String
        get() = Ed25519Crypto.decodeBase64Key(devicePublicKeyB64, 32)?.let { Ed25519Crypto.computeFingerprint(it) } ?: ""
}

class ConnectionStore(context: Context) {
    private val prefs: SharedPreferences =
        context.applicationContext.getSharedPreferences("ftc_remote_conn_v2", Context.MODE_PRIVATE)
    private val legacyPrefs: SharedPreferences =
        context.applicationContext.getSharedPreferences("ftc_remote_conn_v1", Context.MODE_PRIVATE)

    @Synchronized
    fun ensureDeviceKeyPair(): Ed25519Crypto.KeyPairBytes {
        val seedB64 = prefs.getString("dev_priv_seed", "") ?: ""
        val pubB64 = prefs.getString("dev_pub_key", "") ?: ""
        val seed = Ed25519Crypto.decodeBase64Key(seedB64, 32)
        val pub = Ed25519Crypto.decodeBase64Key(pubB64, 32)
        if (seed != null && pub != null) {
            return Ed25519Crypto.KeyPairBytes(seed, pub)
        }
        val kp = Ed25519Crypto.generateKeyPair()
        prefs.edit()
            .putString("dev_priv_seed", kp.privateSeedB64)
            .putString("dev_pub_key", kp.publicKeyB64)
            .apply()
        return kp
    }

    fun load(): SavedConnectionConfig {
        val kp = ensureDeviceKeyPair()
        val hasV2 = prefs.contains("device_id") || prefs.contains("token") || prefs.contains("lan_url") || prefs.contains("public_url")
        val src = if (hasV2) prefs else legacyPrefs
        val vpnRaw = prefs.getString("vpn_urls", "") ?: ""
        return SavedConnectionConfig(
            token = src.getString("token", "") ?: "",
            deviceId = src.getString("device_id", "") ?: "",
            deviceLabel = src.getString("device_label", "") ?: "",
            devicePrivateSeedB64 = kp.privateSeedB64,
            devicePublicKeyB64 = kp.publicKeyB64,
            hostId = prefs.getString("host_id", "") ?: "",
            hostName = prefs.getString("host_name", "") ?: "",
            hostPublicKeyB64 = prefs.getString("host_pub_key", "") ?: "",
            hostFingerprint = prefs.getString("host_fp", "") ?: "",
            lanUrl = src.getString("lan_url", "") ?: "",
            discoveryUdpPort = prefs.getInt("discovery_udp_port", 38790),
            vpnUrls = vpnRaw.split(',').map { QrPayloadParser.normalizeBaseUrl(it) }.filter { it.isNotBlank() }.distinct(),
            signalingUrl = prefs.getString("signaling_url", "") ?: "",
            stunServers = prefs.getString("stun_servers", "") ?: "",
            turnUrl = prefs.getString("turn_url", "") ?: "",
            turnUsername = prefs.getString("turn_user", "") ?: "",
            turnPassword = prefs.getString("turn_pass", "") ?: "",
            publicUrl = src.getString("public_url", "") ?: "",
            routeMode = RouteMode.fromCode(src.getString("route_mode", "auto")),
            keepAliveEnabled = prefs.getBoolean("keep_alive", true)
        )
    }

    fun save(config: SavedConnectionConfig) {
        val normVpn = config.vpnUrls.map { QrPayloadParser.normalizeBaseUrl(it) }.filter { it.isNotBlank() }.distinct()
        prefs.edit()
            .putString("token", config.token.trim())
            .putString("device_id", config.deviceId.trim())
            .putString("device_label", config.deviceLabel.trim())
            .putString("host_id", config.hostId.trim())
            .putString("host_name", config.hostName.trim())
            .putString("host_pub_key", config.hostPublicKeyB64.trim())
            .putString("host_fp", config.hostFingerprint.trim())
            .putString("lan_url", QrPayloadParser.normalizeBaseUrl(config.lanUrl))
            .putInt("discovery_udp_port", if (config.discoveryUdpPort > 0) config.discoveryUdpPort else 38790)
            .putString("vpn_urls", normVpn.joinToString(","))
            .putString("signaling_url", config.signalingUrl.trim())
            .putString("stun_servers", config.stunServers.trim())
            .putString("turn_url", config.turnUrl.trim())
            .putString("turn_user", config.turnUsername.trim())
            .putString("turn_pass", config.turnPassword.trim())
            .putString("public_url", QrPayloadParser.normalizeBaseUrl(config.publicUrl))
            .putString("route_mode", config.routeMode.code)
            .putBoolean("keep_alive", config.keepAliveEnabled)
            .apply()
    }

    fun mergeTopology(topo: RouteTopology): SavedConnectionConfig {
        val cur = load()
        val updated = cur.copy(
            hostId = topo.hostId.ifBlank { cur.hostId },
            hostName = topo.hostName.ifBlank { cur.hostName },
            hostPublicKeyB64 = topo.hostPublicKey.ifBlank { cur.hostPublicKeyB64 },
            hostFingerprint = topo.hostFingerprint.ifBlank { cur.hostFingerprint },
            lanUrl = topo.lanUrl?.takeIf { it.isNotBlank() } ?: cur.lanUrl,
            discoveryUdpPort = if (topo.discoveryUdpPort > 0) topo.discoveryUdpPort else cur.discoveryUdpPort,
            vpnUrls = if (topo.vpnEndpoints.isNotEmpty()) topo.vpnEndpoints.map { it.baseUrl }.distinct() else cur.vpnUrls,
            signalingUrl = topo.signalingUrl?.takeIf { it.isNotBlank() } ?: cur.signalingUrl,
            turnUrl = topo.turnUrl?.takeIf { it.isNotBlank() } ?: cur.turnUrl,
            turnUsername = topo.turnUsername?.takeIf { it.isNotBlank() } ?: cur.turnUsername,
            publicUrl = topo.namedTunnelUrl?.takeIf { it.isNotBlank() } ?: cur.publicUrl
        )
        save(updated)
        return updated
    }

    fun updateDiscoveredUrls(publicUrl: String?, lanUrl: String?) {
        val cur = load()
        val nextPub = publicUrl?.trim().orEmpty().ifBlank { cur.publicUrl }
        val nextLan = lanUrl?.trim().orEmpty().ifBlank { cur.lanUrl }
        if (nextPub != cur.publicUrl || nextLan != cur.lanUrl) {
            save(cur.copy(publicUrl = nextPub, lanUrl = nextLan))
        }
    }

    fun clearAuth() {
        val cur = load()
        save(cur.copy(token = "", deviceId = ""))
    }
}
