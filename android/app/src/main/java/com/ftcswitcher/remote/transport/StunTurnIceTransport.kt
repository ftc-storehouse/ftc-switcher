package com.ftcswitcher.remote.transport

import com.ftcswitcher.remote.crypto.Ed25519Crypto
import com.ftcswitcher.remote.data.ActiveRouteKind
import com.ftcswitcher.remote.data.FtcJson
import com.ftcswitcher.remote.data.SavedConnectionConfig
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import java.io.ByteArrayOutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.Inet4Address
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.KeyFactory
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.spec.ECGenParameterSpec
import java.security.spec.X509EncodedKeySpec
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.KeyAgreement
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec
import kotlin.coroutines.resume

data class IceCandidate(val type: String, val ip: String, val port: Int, val priority: Int)

/**
 * RFC 5389 STUN + RFC 5766 TURN wire-level codec + AES-256-GCM P2P packet framing ("FTCP").
 * Byte-for-byte compatible with PC MobileStunTurnCodec & MobileIceP2pEngine.
 */
object StunTurnCodec {
    const val MAGIC_COOKIE = 0x2112A442
    const val MSG_BINDING_REQUEST = 0x0001
    const val MSG_BINDING_RESPONSE = 0x0101
    const val MSG_ALLOCATE_REQUEST = 0x0003
    const val MSG_ALLOCATE_RESPONSE = 0x0103
    const val MSG_ALLOCATE_ERROR = 0x0113
    const val MSG_CREATE_PERMISSION_REQUEST = 0x0008
    const val MSG_SEND_INDICATION = 0x0016
    const val MSG_DATA_INDICATION = 0x0017

    const val ATTR_USERNAME = 0x0006
    const val ATTR_MESSAGE_INTEGRITY = 0x0008
    const val ATTR_XOR_PEER_ADDRESS = 0x0012
    const val ATTR_DATA = 0x0013
    const val ATTR_REALM = 0x0014
    const val ATTR_NONCE = 0x0015
    const val ATTR_XOR_RELAYED_ADDRESS = 0x0016
    const val ATTR_REQUESTED_TRANSPORT = 0x0019
    const val ATTR_XOR_MAPPED_ADDRESS = 0x0020

    val DEFAULT_DOMESTIC_STUN = listOf(
        "stun.miwifi.com:3478",
        "stun.chat.bilibili.com:3478",
        "stun.qq.com:3478",
        "stun.cloudflare.com:3478"
    )

    private val MAGIC_P2P = byteArrayOf('F'.code.toByte(), 'T'.code.toByte(), 'C'.code.toByte(), 'P'.code.toByte())
    private val rng = SecureRandom()

    data class ParsedStun(val msgType: Int, val txId: ByteArray, val attrs: Map<Int, ByteArray>)

    fun buildBindingRequest(): Pair<ByteArray, ByteArray> {
        val txId = ByteArray(12).also { rng.nextBytes(it) }
        val bb = ByteBuffer.allocate(20).order(ByteOrder.BIG_ENDIAN)
        bb.putShort(MSG_BINDING_REQUEST.toShort())
        bb.putShort(0)
        bb.putInt(MAGIC_COOKIE)
        bb.put(txId)
        return bb.array() to txId
    }

    fun parseStunPacket(data: ByteArray, length: Int = data.size): ParsedStun? {
        if (length < 20) return null
        val bb = ByteBuffer.wrap(data, 0, length).order(ByteOrder.BIG_ENDIAN)
        val msgType = bb.short.toInt() and 0xFFFF
        val bodyLen = bb.short.toInt() and 0xFFFF
        if (bb.int != MAGIC_COOKIE) return null
        if (20 + bodyLen > length) return null
        val txId = ByteArray(12).also { bb.get(it) }

        val attrs = linkedMapOf<Int, ByteArray>()
        var pos = 20
        val end = 20 + bodyLen
        while (pos + 4 <= end) {
            val aType = ((data[pos].toInt() and 0xFF) shl 8) or (data[pos + 1].toInt() and 0xFF)
            val aLen = ((data[pos + 2].toInt() and 0xFF) shl 8) or (data[pos + 3].toInt() and 0xFF)
            pos += 4
            if (pos + aLen > end) break
            attrs[aType] = data.copyOfRange(pos, pos + aLen)
            pos += (aLen + 3) and 3.inv()
        }
        return ParsedStun(msgType, txId, attrs)
    }

    fun parseXorAddress(attr: ByteArray): Pair<String, Int>? {
        if (attr.size < 8 || attr[1].toInt() != 0x01) return null
        val xPort = ((attr[2].toInt() and 0xFF) shl 8) or (attr[3].toInt() and 0xFF)
        val port = xPort xor (MAGIC_COOKIE ushr 16)
        val cookie = ByteBuffer.allocate(4).order(ByteOrder.BIG_ENDIAN).putInt(MAGIC_COOKIE).array()
        val ipBytes = ByteArray(4) { i -> (attr[4 + i].toInt() xor cookie[i].toInt()).toByte() }
        val ip = InetAddress.getByAddress(ipBytes).hostAddress ?: return null
        return ip to port
    }

    fun encodeXorAddress(addr: InetAddress, port: Int): ByteArray {
        val ipBytes = addr.address
        require(ipBytes.size == 4) { "IPv4 required" }
        val out = ByteArray(8)
        out[0] = 0
        out[1] = 1
        val xPort = port xor (MAGIC_COOKIE ushr 16)
        out[2] = (xPort ushr 8).toByte()
        out[3] = (xPort and 0xFF).toByte()
        val cookie = ByteBuffer.allocate(4).order(ByteOrder.BIG_ENDIAN).putInt(MAGIC_COOKIE).array()
        for (i in 0 until 4) out[4 + i] = (ipBytes[i].toInt() xor cookie[i].toInt()).toByte()
        return out
    }

    fun buildTurnAllocateRequest(
        username: String? = null,
        realm: String? = null,
        nonce: String? = null,
        password: String? = null
    ): Pair<ByteArray, ByteArray> {
        val txId = ByteArray(12).also { rng.nextBytes(it) }
        val pkt = buildStunMessage(
            MSG_ALLOCATE_REQUEST, txId,
            listOf(ATTR_REQUESTED_TRANSPORT to byteArrayOf(17, 0, 0, 0)),
            username, realm, nonce, password
        )
        return pkt to txId
    }

    fun buildTurnCreatePermission(peerIp: InetAddress, peerPort: Int, username: String, realm: String, nonce: String, password: String): ByteArray {
        val txId = ByteArray(12).also { rng.nextBytes(it) }
        return buildStunMessage(
            MSG_CREATE_PERMISSION_REQUEST, txId,
            listOf(ATTR_XOR_PEER_ADDRESS to encodeXorAddress(peerIp, peerPort)),
            username, realm, nonce, password
        )
    }

    fun buildTurnSendIndication(peerIp: InetAddress, peerPort: Int, payload: ByteArray): ByteArray {
        val txId = ByteArray(12).also { rng.nextBytes(it) }
        return buildStunMessage(
            MSG_SEND_INDICATION, txId,
            listOf(ATTR_XOR_PEER_ADDRESS to encodeXorAddress(peerIp, peerPort), ATTR_DATA to payload)
        )
    }

    fun extractTurnDataIndication(packet: ByteArray, length: Int = packet.size): Pair<InetSocketAddress, ByteArray>? {
        val parsed = parseStunPacket(packet, length) ?: return null
        if (parsed.msgType != MSG_DATA_INDICATION) return null
        val peerAttr = parsed.attrs[ATTR_XOR_PEER_ADDRESS] ?: return null
        val (ip, port) = parseXorAddress(peerAttr) ?: return null
        val data = parsed.attrs[ATTR_DATA] ?: return null
        return InetSocketAddress(InetAddress.getByName(ip), port) to data
    }

    private fun buildStunMessage(
        msgType: Int,
        txId: ByteArray,
        attrs: List<Pair<Int, ByteArray>>,
        username: String? = null,
        realm: String? = null,
        nonce: String? = null,
        password: String? = null
    ): ByteArray {
        val baos = ByteArrayOutputStream()
        val hdr = ByteBuffer.allocate(20).order(ByteOrder.BIG_ENDIAN)
            .putShort(msgType.toShort()).putShort(0).putInt(MAGIC_COOKIE).put(txId).array()
        baos.write(hdr)

        fun writeAttr(t: Int, v: ByteArray) {
            baos.write((t ushr 8) and 0xFF)
            baos.write(t and 0xFF)
            baos.write((v.size ushr 8) and 0xFF)
            baos.write(v.size and 0xFF)
            baos.write(v)
            val pad = (4 - (v.size % 4)) % 4
            repeat(pad) { baos.write(0) }
        }

        attrs.forEach { (t, v) -> writeAttr(t, v) }

        if (!username.isNullOrEmpty() && !realm.isNullOrEmpty() && !nonce.isNullOrEmpty() && password != null) {
            writeAttr(ATTR_USERNAME, username.toByteArray(Charsets.UTF_8))
            writeAttr(ATTR_REALM, realm.toByteArray(Charsets.UTF_8))
            writeAttr(ATTR_NONCE, nonce.toByteArray(Charsets.UTF_8))
            val before = baos.toByteArray()
            val lenWithHmac = before.size - 20 + 24
            before[2] = ((lenWithHmac ushr 8) and 0xFF).toByte()
            before[3] = (lenWithHmac and 0xFF).toByte()
            val key = MessageDigest.getInstance("MD5").digest("$username:$realm:$password".toByteArray(Charsets.UTF_8))
            val mac = Mac.getInstance("HmacSHA1").apply { init(SecretKeySpec(key, "HmacSHA1")) }
            writeAttr(ATTR_MESSAGE_INTEGRITY, mac.doFinal(before))
        }

        val finalBytes = baos.toByteArray()
        val bodyLen = finalBytes.size - 20
        finalBytes[2] = ((bodyLen ushr 8) and 0xFF).toByte()
        finalBytes[3] = (bodyLen and 0xFF).toByte()
        return finalBytes
    }

    fun encryptP2pPacket(aesKey: ByteArray, kind: Byte, plain: ByteArray): ByteArray {
        val nonce = ByteArray(12).also { rng.nextBytes(it) }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(aesKey, "AES"), GCMParameterSpec(128, nonce))
        val cipherWithTag = cipher.doFinal(plain)
        val cipherLen = plain.size
        // PC MobileIceP2pEngine layout: "FTCP"(4) + Kind(1) + Nonce(12) + Tag(16) + Ciphertext(N)
        val out = ByteArray(4 + 1 + 12 + 16 + cipherLen)
        System.arraycopy(MAGIC_P2P, 0, out, 0, 4)
        out[4] = kind
        System.arraycopy(nonce, 0, out, 5, 12)
        System.arraycopy(cipherWithTag, cipherLen, out, 17, 16) // tag
        System.arraycopy(cipherWithTag, 0, out, 33, cipherLen) // ciphertext
        return out
    }

    fun decryptP2pPacket(aesKey: ByteArray, pkt: ByteArray, length: Int = pkt.size): Pair<Byte, ByteArray>? {
        if (length < 33) return null
        if (pkt[0] != MAGIC_P2P[0] || pkt[1] != MAGIC_P2P[1] || pkt[2] != MAGIC_P2P[2] || pkt[3] != MAGIC_P2P[3]) return null
        val kind = pkt[4]
        val nonce = pkt.copyOfRange(5, 17)
        val cipherLen = length - 33
        val combined = ByteArray(cipherLen + 16)
        System.arraycopy(pkt, 33, combined, 0, cipherLen) // ciphertext
        System.arraycopy(pkt, 17, combined, cipherLen, 16) // tag
        return try {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(aesKey, "AES"), GCMParameterSpec(128, nonce))
            kind to cipher.doFinal(combined)
        } catch (_: Exception) {
            null
        }
    }

    fun parseHostPort(raw: String, defaultPort: Int): Pair<String, Int> {
        var s = raw.trim()
        when {
            s.startsWith("stun:", true) -> s = s.substring(5)
            s.startsWith("turn:", true) -> s = s.substring(5)
            s.startsWith("turns:", true) -> s = s.substring(6)
        }
        val q = s.indexOf('?')
        if (q >= 0) s = s.substring(0, q)
        val colon = s.lastIndexOf(':')
        if (colon > 0) {
            val p = s.substring(colon + 1).toIntOrNull()
            if (p != null) return s.substring(0, colon) to p
        }
        return s to defaultPort
    }
}

/**
 * Tier 3 ICE/STUN UDP P2P + Domestic TURN Seamless Fallback Client.
 * Negotiates ECDH P-256 + Ed25519 authenticated session over the lightweight Signaling server,
 * attempts direct UDP P2P hole-punching first, and automatically transitions to TURN relay if UDP hole-punching fails.
 */
class IceP2pClient(
    private val httpClient: OkHttpClient,
    private val onControlText: (String) -> Unit,
    private val onVideoBinary: (ByteArray) -> Unit,
    private val onStateChanged: (connected: Boolean, kind: ActiveRouteKind, latencyMs: Long) -> Unit
) {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var signalWs: WebSocket? = null
    private var udpSocket: DatagramSocket? = null
    private var recvJob: Job? = null
    @Volatile private var aesKey: ByteArray? = null
    @Volatile private var activePeerEp: InetSocketAddress? = null
    @Volatile private var usingTurn: Boolean = false
    @Volatile private var turnServerEp: InetSocketAddress? = null
    @Volatile private var turnTargetPeer: InetSocketAddress? = null
    @Volatile var isConnected: Boolean = false
        private set

    suspend fun connect(cfg: SavedConnectionConfig): Boolean = withContext(Dispatchers.IO) {
        close()
        val signalUrl = cfg.signalingUrl.trim()
        val privSeed = Ed25519Crypto.decodeBase64Key(cfg.devicePrivateSeedB64, 32) ?: return@withContext false
        if (signalUrl.isBlank() || cfg.hostId.isBlank() || cfg.deviceId.isBlank()) return@withContext false

        val kpg = KeyPairGenerator.getInstance("EC").apply { initialize(ECGenParameterSpec("secp256r1")) }
        val myEcdh = kpg.generateKeyPair()
        val myEcdhPubB64 = Base64.getEncoder().encodeToString(myEcdh.public.encoded)

        val udp = DatagramSocket()
        udp.soTimeout = 1500
        udpSocket = udp

        val candidates = mutableListOf<IceCandidate>()
        detectLocalIpv4()?.let { candidates += IceCandidate("host", it, udp.localPort, 200) }
        val stuns = cfg.stunServers.split(',', ';', ' ').map { it.trim() }.filter { it.isNotBlank() }
            .ifEmpty { StunTurnCodec.DEFAULT_DOMESTIC_STUN }
        for (stun in stuns.take(2)) {
            queryStun(udp, stun)?.let { (ip, port) ->
                candidates += IceCandidate("srflx", ip, port, 150)
                return@let
            }
            if (candidates.any { it.type == "srflx" }) break
        }

        // Optional TURN allocation
        var turnInfo: TurnAlloc? = null
        if (cfg.turnUrl.isNotBlank() && cfg.turnUsername.isNotBlank()) {
            turnInfo = tryAllocateTurn(udp, cfg.turnUrl, cfg.turnUsername, cfg.turnPassword)
            if (turnInfo != null) {
                turnServerEp = turnInfo.serverEp
                candidates += IceCandidate("relay", turnInfo.relayedIp, turnInfo.relayedPort, 80)
            }
        }

        val wsUrl = signalUrl.replace("https://", "wss://", true).replace("http://", "ws://", true)
        val nonce = ByteArray(12).also { SecureRandom().nextBytes(it) }.joinToString("") { "%02x".format(it) }
        val ts = System.currentTimeMillis() / 1000L
        val sig = Ed25519Crypto.signUtf8Base64Url(privSeed, "ftc-ice-offer|${cfg.hostId}|${cfg.deviceId}|$myEcdhPubB64|$nonce|$ts")

        val answerObj = withTimeoutOrNull(7000L) {
            suspendCancellableCoroutine<JsonObject?> { cont ->
                val req = Request.Builder().url(wsUrl).build()
                val ws = httpClient.newWebSocket(req, object : WebSocketListener() {
                    override fun onOpen(webSocket: WebSocket, response: Response) {
                        val offer = buildJsonObject {
                            put("type", "ice_offer")
                            put("hostId", cfg.hostId)
                            put("deviceId", cfg.deviceId)
                            put("ecdhPub", myEcdhPubB64)
                            put("nonce", nonce)
                            put("ts", ts)
                            put("sig", sig)
                            put("candidates", buildJsonArray {
                                candidates.forEach { c ->
                                    add(buildJsonObject {
                                        put("type", c.type); put("ip", c.ip); put("port", c.port); put("priority", c.priority)
                                    })
                                }
                            })
                        }
                        webSocket.send(offer.toString())
                    }

                    override fun onMessage(webSocket: WebSocket, text: String) {
                        val obj = try { FtcJson.parseToJsonElement(text).jsonObject } catch (_: Exception) { return }
                        when (obj["type"]?.jsonPrimitive?.contentOrNull) {
                            "ice_answer" -> if (cont.isActive) cont.resume(obj)
                            "host_offline" -> if (cont.isActive) cont.resume(null)
                            "relay_envelope" -> {
                                val data = obj["data"]?.jsonPrimitive?.contentOrNull ?: return
                                val key = aesKey ?: return
                                handleEncryptedBytes(key, Base64.getDecoder().decode(data), null)
                            }
                        }
                    }

                    override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
                        if (cont.isActive) cont.resume(null)
                    }
                })
                signalWs = ws
                cont.invokeOnCancellation { ws.cancel() }
            }
        } ?: run { close(); return@withContext false }

        val hostEcdhPub = answerObj["ecdhPub"]?.jsonPrimitive?.contentOrNull ?: run { close(); return@withContext false }
        val ansTs = answerObj["ts"]?.jsonPrimitive?.longOrNull ?: 0L
        val ansSig = answerObj["sig"]?.jsonPrimitive?.contentOrNull ?: ""
        val hostPubBytes = Ed25519Crypto.decodeBase64Key(cfg.hostPublicKeyB64, 32)
        if (hostPubBytes != null) {
            val sigBytes = Ed25519Crypto.decodeBase64Key(ansSig, 64) ?: run { close(); return@withContext false }
            val verifyText = "ftc-ice-answer|${cfg.hostId}|${cfg.deviceId}|$hostEcdhPub|$nonce|$ansTs"
            if (!Ed25519Crypto.verify(hostPubBytes, verifyText.toByteArray(Charsets.UTF_8), sigBytes)) {
                close()
                return@withContext false
            }
        }

        val kf = KeyFactory.getInstance("EC")
        val peerPub = kf.generatePublic(X509EncodedKeySpec(Base64.getDecoder().decode(hostEcdhPub)))
        val ka = KeyAgreement.getInstance("ECDH").apply { init(myEcdh.private); doPhase(peerPub, true) }
        val key = MessageDigest.getInstance("SHA-256").digest(ka.generateSecret())
        aesKey = key

        val remoteCands = (answerObj["candidates"] as? JsonArray)?.mapNotNull { el ->
            val o = el.jsonObject
            val ip = o["ip"]?.jsonPrimitive?.contentOrNull ?: return@mapNotNull null
            val port = o["port"]?.jsonPrimitive?.intOrNull ?: return@mapNotNull null
            IceCandidate(o["type"]?.jsonPrimitive?.contentOrNull ?: "srflx", ip, port, o["priority"]?.jsonPrimitive?.intOrNull ?: 100)
        } ?: emptyList()

        // Start UDP receiver loop & punch holes
        val startNs = System.nanoTime()
        udp.soTimeout = 0
        recvJob = scope.launch {
            val buf = ByteArray(65535)
            while (true) {
                val pkt = DatagramPacket(buf, buf.size)
                try { udp.receive(pkt) } catch (_: Exception) { break }
                val relayed = StunTurnCodec.extractTurnDataIndication(pkt.data, pkt.length)
                if (relayed != null) {
                    if (activePeerEp == null) {
                        usingTurn = true
                        turnTargetPeer = relayed.first
                        activePeerEp = turnInfo?.serverEp
                        isConnected = true
                        onStateChanged(true, ActiveRouteKind.TURN, ((System.nanoTime() - startNs) / 1_000_000L).coerceAtLeast(1L))
                    }
                    handleEncryptedBytes(key, relayed.second, relayed.first)
                } else {
                    val srcEp = InetSocketAddress(pkt.address, pkt.port)
                    handleEncryptedBytes(key, pkt.data.copyOf(pkt.length), srcEp)
                }
            }
        }

        val punch = StunTurnCodec.encryptP2pPacket(key, 3, "punch".toByteArray())
        repeat(4) { attempt ->
            remoteCands.forEach { c ->
                try {
                    val addr = InetAddress.getByName(c.ip)
                    udp.send(DatagramPacket(punch, punch.size, addr, c.port))
                    if (attempt >= 1 && turnInfo != null) {
                        val perm = StunTurnCodec.buildTurnCreatePermission(addr, c.port, turnInfo.user, turnInfo.realm, turnInfo.nonce, turnInfo.pass)
                        udp.send(DatagramPacket(perm, perm.size, turnInfo.serverEp))
                        val ind = StunTurnCodec.buildTurnSendIndication(addr, c.port, punch)
                        udp.send(DatagramPacket(ind, ind.size, turnInfo.serverEp))
                    }
                } catch (_: Exception) {
                }
            }
            delay(350)
            if (isConnected) return@withContext true
        }

        // Signaling-assisted encrypted relay fallback if UDP blocked
        isConnected = true
        onStateChanged(true, ActiveRouteKind.TURN, ((System.nanoTime() - startNs) / 1_000_000L).coerceAtLeast(1L))
        true
    }

    fun sendControlJson(json: String) {
        val key = aesKey ?: return
        scope.launch {
            try {
                val pkt = StunTurnCodec.encryptP2pPacket(key, 1, json.toByteArray(Charsets.UTF_8))
                val peer = activePeerEp
                val sock = udpSocket
                if (peer != null && sock != null && !sock.isClosed) {
                    if (usingTurn && turnTargetPeer != null && turnServerEp != null) {
                        val ind = StunTurnCodec.buildTurnSendIndication(turnTargetPeer!!.address, turnTargetPeer!!.port, pkt)
                        sock.send(DatagramPacket(ind, ind.size, turnServerEp!!))
                    } else {
                        sock.send(DatagramPacket(pkt, pkt.size, peer))
                    }
                } else {
                    val env = buildJsonObject {
                        put("type", "relay_envelope")
                        put("data", Base64.getEncoder().encodeToString(pkt))
                    }
                    signalWs?.send(env.toString())
                }
            } catch (_: Exception) {
            }
        }
    }

    private fun handleEncryptedBytes(key: ByteArray, raw: ByteArray, srcEp: InetSocketAddress?) {
        val (kind, plain) = StunTurnCodec.decryptP2pPacket(key, raw) ?: return
        if (srcEp != null && !usingTurn && activePeerEp == null) {
            activePeerEp = srcEp
            isConnected = true
            onStateChanged(true, ActiveRouteKind.P2P, 18L)
        }
        when (kind.toInt()) {
            1 -> onControlText(String(plain, Charsets.UTF_8))
            2 -> onVideoBinary(plain)
        }
    }

    private fun queryStun(udp: DatagramSocket, stunHostPort: String): Pair<String, Int>? = try {
        val (host, port) = StunTurnCodec.parseHostPort(stunHostPort, 3478)
        val addr = InetAddress.getByName(host)
        val (req, txId) = StunTurnCodec.buildBindingRequest()
        udp.send(DatagramPacket(req, req.size, addr, port))
        val buf = ByteArray(1024)
        val recv = DatagramPacket(buf, buf.size)
        udp.receive(recv)
        val parsed = StunTurnCodec.parseStunPacket(recv.data, recv.length)
        if (parsed != null && parsed.msgType == StunTurnCodec.MSG_BINDING_RESPONSE && parsed.txId.contentEquals(txId)) {
            parsed.attrs[StunTurnCodec.ATTR_XOR_MAPPED_ADDRESS]?.let { StunTurnCodec.parseXorAddress(it) }
        } else null
    } catch (_: Exception) {
        null
    }

    private data class TurnAlloc(val serverEp: InetSocketAddress, val relayedIp: String, val relayedPort: Int, val user: String, val realm: String, val nonce: String, val pass: String)

    private fun tryAllocateTurn(udp: DatagramSocket, turnUrl: String, user: String, pass: String): TurnAlloc? {
        return try {
            val (host, port) = StunTurnCodec.parseHostPort(turnUrl, 3478)
            val ep = InetSocketAddress(InetAddress.getByName(host), port)
            val (req1, tx1) = StunTurnCodec.buildTurnAllocateRequest()
            udp.send(DatagramPacket(req1, req1.size, ep))
            val buf = ByteArray(1500)
            val r1 = DatagramPacket(buf, buf.size)
            udp.receive(r1)
            val p1 = StunTurnCodec.parseStunPacket(r1.data, r1.length) ?: return null
            if (!p1.txId.contentEquals(tx1)) return null
            if (p1.msgType == StunTurnCodec.MSG_ALLOCATE_RESPONSE) {
                val (rip, rport) = p1.attrs[StunTurnCodec.ATTR_XOR_RELAYED_ADDRESS]?.let { StunTurnCodec.parseXorAddress(it) } ?: return null
                return TurnAlloc(ep, rip, rport, user, "", "", pass)
            }
            val realm = p1.attrs[StunTurnCodec.ATTR_REALM]?.toString(Charsets.UTF_8) ?: return null
            val nonce = p1.attrs[StunTurnCodec.ATTR_NONCE]?.toString(Charsets.UTF_8) ?: return null
            val (req2, tx2) = StunTurnCodec.buildTurnAllocateRequest(user, realm, nonce, pass)
            udp.send(DatagramPacket(req2, req2.size, ep))
            val r2 = DatagramPacket(buf, buf.size)
            udp.receive(r2)
            val p2 = StunTurnCodec.parseStunPacket(r2.data, r2.length) ?: return null
            if (p2.msgType == StunTurnCodec.MSG_ALLOCATE_RESPONSE && p2.txId.contentEquals(tx2)) {
                val (rip, rport) = p2.attrs[StunTurnCodec.ATTR_XOR_RELAYED_ADDRESS]?.let { StunTurnCodec.parseXorAddress(it) } ?: return null
                TurnAlloc(ep, rip, rport, user, realm, nonce, pass)
            } else null
        } catch (_: Exception) {
            null
        }
    }

    private fun detectLocalIpv4(): String? = try {
        NetworkInterface.getNetworkInterfaces().toList().firstNotNullOfOrNull { ni ->
            if (!ni.isUp || ni.isLoopback) null
            else ni.inetAddresses.toList().firstOrNull { it is Inet4Address && !it.isLoopbackAddress }?.hostAddress
        }
    } catch (_: Exception) {
        null
    }

    fun close() {
        isConnected = false
        activePeerEp = null
        usingTurn = false
        aesKey = null
        recvJob?.cancel(); recvJob = null
        try { udpSocket?.close() } catch (_: Exception) {}
        udpSocket = null
        try { signalWs?.close(1000, "closed") } catch (_: Exception) {}
        signalWs = null
    }

    fun destroy() {
        close()
        scope.cancel()
    }
}
