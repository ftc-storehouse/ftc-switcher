package com.ftcswitcher.remote.transport

import com.ftcswitcher.remote.crypto.Ed25519Crypto
import com.ftcswitcher.remote.data.FtcJson
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.security.SecureRandom

data class DiscoveredHostEndpoint(
    val hostId: String,
    val hostName: String,
    val hostPubKey: String,
    val lanUrl: String,
    val vpnUrls: List<String>,
    val signalingUrl: String?,
    val namedTunnelUrl: String?,
    val latencyMs: Long,
    val signatureVerified: Boolean
)

/**
 * Tier 1 LAN auto-discovery via UDP broadcast (255.255.255.255) & multicast (239.255.87.90:38790).
 * Finds PC on the same LAN in 1~3ms even if PC's DHCP IP changed, and verifies Ed25519 host signature.
 */
object LanDiscoveryClient {
    const val DEFAULT_PORT = 38790
    const val MULTICAST_GROUP = "239.255.87.90"
    private val rng = SecureRandom()

    suspend fun discoverHost(
        targetHostId: String = "*",
        expectedHostPubKeyB64: String = "",
        udpPort: Int = DEFAULT_PORT,
        timeoutMs: Int = 550
    ): DiscoveredHostEndpoint? = withContext(Dispatchers.IO) {
        val nonce = ByteArray(8).also { rng.nextBytes(it) }.joinToString("") { "%02x".format(it) }
        val probe = "FTC_DISCOVER_V2|${targetHostId.ifBlank { "*" }}|$nonce".toByteArray(Charsets.UTF_8)
        val startNs = System.nanoTime()

        var sock: DatagramSocket? = null
        try {
            sock = DatagramSocket().apply {
                broadcast = true
                soTimeout = timeoutMs
            }

            // Send to both LAN broadcast and multicast group
            for (addr in listOf("255.255.255.255", MULTICAST_GROUP)) {
                try {
                    val pkt = DatagramPacket(probe, probe.size, InetAddress.getByName(addr), udpPort)
                    sock.send(pkt)
                } catch (_: Exception) {
                }
            }

            val buf = ByteArray(4096)
            val deadline = System.currentTimeMillis() + timeoutMs
            while (System.currentTimeMillis() < deadline) {
                val recv = DatagramPacket(buf, buf.size)
                try {
                    sock.receive(recv)
                } catch (_: Exception) {
                    break
                }
                val text = String(recv.data, 0, recv.length, Charsets.UTF_8)
                val obj = try { FtcJson.parseToJsonElement(text).jsonObject } catch (_: Exception) { continue }
                if (obj.str("type") != "ftc_discover_reply_v2") continue
                if (obj.str("nonce") != nonce) continue

                val hostId = obj.str("hostId").orEmpty()
                val port = obj["port"]?.jsonPrimitive?.intOrNull ?: 8790
                val lanIp = obj.str("lanIp").orEmpty().ifBlank { recv.address.hostAddress ?: "" }
                val lanUrl = obj.str("lanUrl").orEmpty().ifBlank { if (lanIp.isNotBlank()) "http://$lanIp:$port" else "" }
                val hostPub = obj.str("hostPubKey").orEmpty()
                val ts = obj["ts"]?.jsonPrimitive?.longOrNull ?: 0L
                val sig = obj.str("sig").orEmpty()

                val verifyKeyB64 = expectedHostPubKeyB64.ifBlank { hostPub }
                val sigVerified = verifyDiscoverySignature(verifyKeyB64, hostId, port, obj.str("lanIp").orEmpty(), nonce, ts, sig)
                if (expectedHostPubKeyB64.isNotBlank() && !sigVerified) continue

                val vpnUrls = obj["vpnUrls"]?.jsonArray?.mapNotNull { el ->
                    el.jsonObject.str("url")?.takeIf { it.isNotBlank() }
                } ?: emptyList()

                val latencyMs = ((System.nanoTime() - startNs) / 1_000_000L).coerceAtLeast(1L)
                return@withContext DiscoveredHostEndpoint(
                    hostId = hostId,
                    hostName = obj.str("hostName").orEmpty(),
                    hostPubKey = hostPub,
                    lanUrl = lanUrl,
                    vpnUrls = vpnUrls,
                    signalingUrl = obj.str("signalingUrl"),
                    namedTunnelUrl = obj.str("namedTunnelUrl"),
                    latencyMs = latencyMs,
                    signatureVerified = sigVerified
                )
            }
            null
        } catch (_: Exception) {
            null
        } finally {
            try { sock?.close() } catch (_: Exception) {}
        }
    }

    fun verifyDiscoverySignature(
        pubKeyB64: String,
        hostId: String,
        port: Int,
        lanIp: String,
        nonce: String,
        ts: Long,
        sigB64: String
    ): Boolean {
        val pub = Ed25519Crypto.decodeBase64Key(pubKeyB64, 32) ?: return false
        val sig = Ed25519Crypto.decodeBase64Key(sigB64, 64) ?: return false
        val payload = "ftc-discover-v2|$hostId|$port|$lanIp|$nonce|$ts"
        return Ed25519Crypto.verify(pub, payload.toByteArray(Charsets.UTF_8), sig)
    }

    private fun JsonObject.str(key: String): String? = this[key]?.jsonPrimitive?.contentOrNull
}
