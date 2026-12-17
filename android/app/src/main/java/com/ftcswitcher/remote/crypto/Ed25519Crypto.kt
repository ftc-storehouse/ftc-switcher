package com.ftcswitcher.remote.crypto

import java.math.BigInteger
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64

/**
 * Pure Kotlin RFC 8032 Ed25519 implementation (works identically on Android API 26-35 and JVM unit tests).
 * Wire-compatible with PC MobileEd25519.cs and verified against official RFC 8032 Section 7.1 test vectors.
 */
object Ed25519Crypto {
    private val ZERO = BigInteger.ZERO
    private val ONE = BigInteger.ONE
    private val TWO = BigInteger.valueOf(2)
    private val P: BigInteger = ONE.shiftLeft(255).subtract(BigInteger.valueOf(19))
    private val L: BigInteger = ONE.shiftLeft(252).add(BigInteger("27742317777372353535851937790883648493"))
    private val D: BigInteger = mod(BigInteger.valueOf(-121665).multiply(modInv(BigInteger.valueOf(121666), P)), P)
    private val TWO_D: BigInteger = mod(TWO.multiply(D), P)
    private val SQRT_M1: BigInteger = TWO.modPow(P.subtract(ONE).divide(BigInteger.valueOf(4)), P)
    private val BY: BigInteger = mod(BigInteger.valueOf(4).multiply(modInv(BigInteger.valueOf(5), P)), P)
    private val BX: BigInteger = recoverX(BY, 0) ?: error("Invalid Ed25519 base point")
    private val BASE_POINT = ExtPoint(BX, BY, ONE, mod(BX.multiply(BY), P))
    private val IDENTITY_POINT = ExtPoint(ZERO, ONE, ONE, ZERO)
    private val RNG = SecureRandom()

    private data class ExtPoint(val x: BigInteger, val y: BigInteger, val z: BigInteger, val t: BigInteger)

    data class KeyPairBytes(val privateSeed: ByteArray, val publicKey: ByteArray) {
        val privateSeedB64: String get() = toBase64Url(privateSeed)
        val publicKeyB64: String get() = toBase64Url(publicKey)
        val fingerprint: String get() = computeFingerprint(publicKey)
    }

    fun generateKeyPair(): KeyPairBytes {
        val seed = ByteArray(32).also { RNG.nextBytes(it) }
        return KeyPairBytes(seed, derivePublicKey(seed))
    }

    fun derivePublicKey(privateSeed: ByteArray): ByteArray {
        require(privateSeed.size == 32) { "Ed25519 seed must be 32 bytes" }
        val h = sha512(privateSeed)
        val a = clampScalar(h.copyOfRange(0, 32))
        return encodePoint(scalarMult(BASE_POINT, a))
    }

    fun sign(privateSeed: ByteArray, message: ByteArray): ByteArray {
        require(privateSeed.size == 32) { "Ed25519 seed must be 32 bytes" }
        val h = sha512(privateSeed)
        val a = clampScalar(h.copyOfRange(0, 32))
        val prefix = h.copyOfRange(32, 64)
        val pub = encodePoint(scalarMult(BASE_POINT, a))

        val r = mod(fromLittleEndianUnsigned(sha512(prefix, message)), L)
        val rEnc = encodePoint(scalarMult(BASE_POINT, r))
        val k = mod(fromLittleEndianUnsigned(sha512(rEnc, pub, message)), L)
        val s = mod(r.add(k.multiply(a)), L)

        val sig = ByteArray(64)
        System.arraycopy(rEnc, 0, sig, 0, 32)
        val sBytes = toLittleEndian32(s)
        System.arraycopy(sBytes, 0, sig, 32, 32)
        return sig
    }

    fun signUtf8Base64Url(privateSeed: ByteArray, text: String): String =
        toBase64Url(sign(privateSeed, text.toByteArray(Charsets.UTF_8)))

    fun verify(publicKey: ByteArray, message: ByteArray, signature: ByteArray): Boolean {
        if (publicKey.size != 32 || signature.size != 64) return false
        val aPt = decodePoint(publicKey) ?: return false
        val rEnc = signature.copyOfRange(0, 32)
        val rPt = decodePoint(rEnc) ?: return false
        val s = fromLittleEndianUnsigned(signature.copyOfRange(32, 64))
        if (s >= L) return false

        val k = mod(fromLittleEndianUnsigned(sha512(rEnc, publicKey, message)), L)
        val lhs = scalarMult(BASE_POINT, s)
        val rhs = pointAdd(rPt, scalarMult(aPt, k))
        val lhs8 = pointDouble(pointDouble(pointDouble(lhs)))
        val rhs8 = pointDouble(pointDouble(pointDouble(rhs)))
        return pointEquals(lhs8, rhs8)
    }

    fun computeFingerprint(publicKey: ByteArray): String {
        val hash = MessageDigest.getInstance("SHA-256").digest(publicKey)
        return hash.take(8).joinToString("") { "%02x".format(it) }
    }

    fun buildAuthPayload(purpose: String, hostId: String, deviceId: String, nonce: String, timestampUnixSec: Long): String =
        "ftc-ed25519-v1|$purpose|$hostId|$deviceId|$nonce|$timestampUnixSec"

    fun buildHttpAuthPayload(method: String, pathAndQuery: String, deviceId: String, nonce: String, timestampUnixSec: Long): String =
        "ftc-http-v1|${method.uppercase()}|$pathAndQuery|$deviceId|$nonce|$timestampUnixSec"

    fun toBase64Url(bytes: ByteArray): String =
        Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)

    fun decodeBase64Key(raw: String?, expectedLen: Int): ByteArray? {
        if (raw.isNullOrBlank()) return null
        return try {
            val std = raw.trim().replace('-', '+').replace('_', '/')
            val padded = when (std.length % 4) {
                2 -> "$std=="
                3 -> "$std="
                else -> std
            }
            val decoded = Base64.getDecoder().decode(padded)
            if (decoded.size == expectedLen) decoded else null
        } catch (_: Exception) {
            null
        }
    }

    private fun clampScalar(h32: ByteArray): BigInteger {
        val c = h32.copyOf()
        c[0] = (c[0].toInt() and 248).toByte()
        c[31] = ((c[31].toInt() and 127) or 64).toByte()
        return fromLittleEndianUnsigned(c)
    }

    private fun sha512(vararg parts: ByteArray): ByteArray {
        val md = MessageDigest.getInstance("SHA-512")
        parts.forEach { md.update(it) }
        return md.digest()
    }

    private fun mod(v: BigInteger, m: BigInteger): BigInteger {
        val r = v.mod(m)
        return if (r.signum() < 0) r.add(m) else r
    }

    private fun modInv(a: BigInteger, p: BigInteger): BigInteger = mod(a, p).modPow(p.subtract(TWO), p)

    private fun fromLittleEndianUnsigned(bytes: ByteArray): BigInteger =
        BigInteger(1, bytes.reversedArray())

    private fun toLittleEndian32(v: BigInteger): ByteArray {
        val out = ByteArray(32)
        val be = v.toByteArray()
        var dst = 0
        for (i in be.size - 1 downTo 0) {
            if (dst >= 32) break
            out[dst++] = be[i]
        }
        return out
    }

    private fun recoverX(y: BigInteger, signBit: Int): BigInteger? {
        if (y >= P) return null
        val y2 = mod(y.multiply(y), P)
        val u = mod(y2.subtract(ONE), P)
        val v = mod(D.multiply(y2).add(ONE), P)
        val x2 = mod(u.multiply(modInv(v, P)), P)
        if (x2 == ZERO) return if (signBit != 0) null else ZERO

        var x = x2.modPow(P.add(BigInteger.valueOf(3)).divide(BigInteger.valueOf(8)), P)
        if (mod(x.multiply(x).subtract(x2), P) != ZERO) {
            x = mod(x.multiply(SQRT_M1), P)
        }
        if (mod(x.multiply(x).subtract(x2), P) != ZERO) return null
        if ((if (x.testBit(0)) 1 else 0) != signBit) x = P.subtract(x)
        return x
    }

    private fun encodePoint(pt: ExtPoint): ByteArray {
        val zInv = modInv(pt.z, P)
        val x = mod(pt.x.multiply(zInv), P)
        val y = mod(pt.y.multiply(zInv), P)
        val out = toLittleEndian32(y)
        if (x.testBit(0)) out[31] = (out[31].toInt() or 0x80).toByte()
        return out
    }

    private fun decodePoint(encoded: ByteArray): ExtPoint? {
        if (encoded.size != 32) return null
        val yBytes = encoded.copyOf()
        val sign = if ((yBytes[31].toInt() and 0x80) != 0) 1 else 0
        yBytes[31] = (yBytes[31].toInt() and 0x7F).toByte()
        val y = fromLittleEndianUnsigned(yBytes)
        if (y >= P) return null
        val x = recoverX(y, sign) ?: return null
        return ExtPoint(x, y, ONE, mod(x.multiply(y), P))
    }

    private fun pointAdd(p1: ExtPoint, p2: ExtPoint): ExtPoint {
        val a = mod(p1.y.subtract(p1.x).multiply(p2.y.subtract(p2.x)), P)
        val b = mod(p1.y.add(p1.x).multiply(p2.y.add(p2.x)), P)
        val c = mod(p1.t.multiply(TWO_D).multiply(p2.t), P)
        val d = mod(p1.z.multiply(TWO).multiply(p2.z), P)
        val e = mod(b.subtract(a), P)
        val f = mod(d.subtract(c), P)
        val g = mod(d.add(c), P)
        val h = mod(b.add(a), P)
        return ExtPoint(mod(e.multiply(f), P), mod(g.multiply(h), P), mod(f.multiply(g), P), mod(e.multiply(h), P))
    }

    private fun pointDouble(p1: ExtPoint): ExtPoint {
        val a = mod(p1.x.multiply(p1.x), P)
        val b = mod(p1.y.multiply(p1.y), P)
        val c = mod(TWO.multiply(p1.z.multiply(p1.z)), P)
        val h = mod(a.add(b), P)
        val xpy = mod(p1.x.add(p1.y), P)
        val e = mod(h.subtract(mod(xpy.multiply(xpy), P)), P)
        val g = mod(a.subtract(b), P)
        val f = mod(c.add(g), P)
        return ExtPoint(mod(e.multiply(f), P), mod(g.multiply(h), P), mod(f.multiply(g), P), mod(e.multiply(h), P))
    }

    private fun scalarMult(pt: ExtPoint, scalar: BigInteger): ExtPoint {
        var q = IDENTITY_POINT
        var addend = pt
        var k = scalar
        while (k > ZERO) {
            if (k.testBit(0)) q = pointAdd(q, addend)
            addend = pointDouble(addend)
            k = k.shiftRight(1)
        }
        return q
    }

    private fun pointEquals(a: ExtPoint, b: ExtPoint): Boolean {
        val xEq = mod(a.x.multiply(b.z).subtract(b.x.multiply(a.z)), P) == ZERO
        val yEq = mod(a.y.multiply(b.z).subtract(b.y.multiply(a.z)), P) == ZERO
        return xEq && yEq
    }
}
