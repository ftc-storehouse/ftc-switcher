package com.ftcswitcher.remote.data

import kotlinx.serialization.Serializable
import kotlinx.serialization.encodeToString
import java.security.MessageDigest
import java.util.TreeMap

/**
 * S-05 Mobile Offline CRDT Personal Memory Sync Store (pure Kotlin).
 *
 * Isomorphic with desktop `CrdtMemoryDocument`:
 * - Deterministic LWW-Element-Map ordered by Hybrid Logical Clock `(physicalMs, logical, deviceId)` with
 *   lexicographic `deviceId` tie-breaking.
 * - Irreversible tombstone-wins lattice semantics (revoked keys can NEVER be resurrected locally,
 *   across offline merges, or via tampered snapshots).
 * - Strict key governance policy: forbids local calibration, hardware/device identifiers, and credentials/secrets.
 * - Full JSON snapshot round-trip with canonical SHA-256 `stateHash` integrity verification.
 */
@Serializable
data class CrdtTimestamp(
    val physicalMs: Long,
    val logical: Int = 0,
    val deviceId: String
) : Comparable<CrdtTimestamp> {
    override fun compareTo(other: CrdtTimestamp): Int {
        val p = physicalMs.compareTo(other.physicalMs)
        if (p != 0) return p
        val l = logical.compareTo(other.logical)
        if (l != 0) return l
        return deviceId.compareTo(other.deviceId)
    }

    override fun toString(): String = "$physicalMs:$logical@$deviceId"
}

@Serializable
data class CrdtMemoryRecord(
    val key: String,
    val title: String = "",
    val content: String = "",
    val category: String = "preferences",
    val tier: String = "LongTermPreference",
    val tags: List<String> = emptyList(),
    val timestamp: CrdtTimestamp
)

@Serializable
data class CrdtMemoryTombstone(
    val key: String,
    val timestamp: CrdtTimestamp,
    val reason: String = "user-deleted",
    val isIrreversible: Boolean = true
)

@Serializable
data class CrdtMemorySnapshot(
    val schema: String = CrdtMemorySyncStore.SCHEMA_VERSION,
    val format: String = CrdtMemorySyncStore.FORMAT_NAME,
    val docId: String = "",
    val exportedByDeviceId: String = "",
    val entries: List<CrdtMemoryRecord> = emptyList(),
    val tombstones: List<CrdtMemoryTombstone> = emptyList(),
    val stateHash: String = ""
)

data class CrdtMemoryWriteResult(
    val success: Boolean,
    val message: String,
    val blockedByTombstone: Boolean = false,
    val blockedByKeyPolicy: Boolean = false,
    val record: CrdtMemoryRecord? = null
)

data class CrdtMemoryMergeResult(
    val changed: Boolean,
    val stateHash: String,
    val activeCount: Int,
    val tombstoneCount: Int,
    val addedKeys: List<String>,
    val updatedKeys: List<String>,
    val appliedTombstoneKeys: List<String>,
    val suppressedResurrectionKeys: List<String>,
    val rejectedForbiddenKeys: List<String>
)

class CrdtMemorySyncStore(
    deviceId: String,
    val docId: String = "personal-memory-default",
    private val clockMs: () -> Long = { System.currentTimeMillis() }
) {
    val deviceId: String = deviceId.trim().also {
        require(it.isNotEmpty()) { "deviceId 不能为空。" }
    }

    private val entries = TreeMap<String, CrdtMemoryRecord>()
    private val tombstones = TreeMap<String, CrdtMemoryTombstone>()
    private var lastPhysicalMs: Long = 0L
    private var lastLogical: Int = 0

    @Synchronized
    fun get(key: String): CrdtMemoryRecord? {
        val k = key.trim()
        if (k.isEmpty() || tombstones.containsKey(k)) return null
        return entries[k]
    }

    @Synchronized
    fun isRevoked(key: String): Boolean = tombstones.containsKey(key.trim())

    @Synchronized
    fun listEntries(): List<CrdtMemoryRecord> = entries.values.toList()

    @Synchronized
    fun listTombstones(): List<CrdtMemoryTombstone> = tombstones.values.toList()

    @Synchronized
    fun put(
        key: String,
        content: String,
        title: String = "",
        category: String = "preferences",
        tier: String = "LongTermPreference",
        tags: List<String> = emptyList(),
        timestampMs: Long? = null
    ): CrdtMemoryWriteResult {
        val k = key.trim()
        if (k.isEmpty()) {
            return CrdtMemoryWriteResult(false, "记忆条目 key 不能为空。", blockedByKeyPolicy = true)
        }
        if (tier.equals(TIER_SESSION_EPHEMERAL, ignoreCase = true)) {
            return CrdtMemoryWriteResult(false, "SessionEphemeral 仅限内存，禁止写入 CRDT 同步库。", blockedByKeyPolicy = true)
        }
        if (isForbiddenKey(k)) {
            return CrdtMemoryWriteResult(false, "禁止写入本机校准、硬件标识或凭据类键名：$k", blockedByKeyPolicy = true)
        }
        if (tombstones.containsKey(k)) {
            return CrdtMemoryWriteResult(false, "条目 $k 已被不可逆墓碑撤销，禁止复活。", blockedByTombstone = true)
        }

        val ts = nextTimestampLocked(timestampMs)
        val cleanTags = tags.map { it.trim() }.filter { it.isNotEmpty() }.distinct().sorted()
        val record = CrdtMemoryRecord(
            key = k,
            title = title.trim(),
            content = content.trim(),
            category = category.trim().ifEmpty { "preferences" },
            tier = tier.trim().ifEmpty { "LongTermPreference" },
            tags = cleanTags,
            timestamp = ts
        )
        val existing = entries[k]
        if (existing == null || compareRecord(record, existing) >= 0) {
            entries[k] = record
        }
        return CrdtMemoryWriteResult(true, "ok", record = entries[k])
    }

    @Synchronized
    fun delete(
        key: String,
        reason: String = "user-deleted",
        timestampMs: Long? = null
    ): CrdtMemoryTombstone {
        val k = key.trim()
        require(k.isNotEmpty()) { "记忆条目 key 不能为空。" }
        require(!isForbiddenKey(k)) { "禁止对本机校准或凭据类键名写入 CRDT 墓碑：$k" }
        val ts = nextTimestampLocked(timestampMs)
        val tombstone = CrdtMemoryTombstone(
            key = k,
            timestamp = ts,
            reason = reason.trim().ifEmpty { "user-deleted" },
            isIrreversible = true
        )
        entries.remove(k)
        val prev = tombstones[k]
        if (prev == null || compareTombstone(tombstone, prev) >= 0) {
            tombstones[k] = tombstone
        }
        return tombstones.getValue(k)
    }

    fun merge(remote: CrdtMemorySyncStore): CrdtMemoryMergeResult {
        if (remote === this) {
            synchronized(this) {
                return CrdtMemoryMergeResult(
                    changed = false,
                    stateHash = computeStateHashLocked(),
                    activeCount = entries.size,
                    tombstoneCount = tombstones.size,
                    addedKeys = emptyList(),
                    updatedKeys = emptyList(),
                    appliedTombstoneKeys = emptyList(),
                    suppressedResurrectionKeys = emptyList(),
                    rejectedForbiddenKeys = emptyList()
                )
            }
        }
        return mergeSnapshot(remote.exportSnapshot())
    }

    @Synchronized
    fun mergeSnapshot(remote: CrdtMemorySnapshot): CrdtMemoryMergeResult {
        val added = mutableListOf<String>()
        val updated = mutableListOf<String>()
        val appliedTombstones = mutableListOf<String>()
        val suppressedResurrections = mutableListOf<String>()
        val rejectedForbidden = mutableListOf<String>()
        var changed = false

        // Phase 1: Irreversible tombstones always win (absorbing top of join-semilattice)
        for (rawTombstone in remote.tombstones) {
            val k = rawTombstone.key.trim()
            if (k.isEmpty() || isForbiddenKey(k)) {
                if (k.isNotEmpty()) rejectedForbidden.add(k)
                continue
            }
            observeRemoteTimestampLocked(rawTombstone.timestamp)
            val normalized = rawTombstone.copy(key = k, isIrreversible = true)
            val existing = tombstones[k]
            if (existing == null || compareTombstone(normalized, existing) > 0) {
                tombstones[k] = normalized
                appliedTombstones.add(k)
                changed = true
            }
            if (entries.remove(k) != null) {
                changed = true
            }
        }

        // Phase 2: LWW merge for active entries, strictly suppressing tombstoned keys
        for (rawEntry in remote.entries) {
            val k = rawEntry.key.trim()
            if (k.isEmpty() || isForbiddenKey(k) || rawEntry.tier.equals(TIER_SESSION_EPHEMERAL, ignoreCase = true)) {
                if (k.isNotEmpty()) rejectedForbidden.add(k)
                continue
            }
            observeRemoteTimestampLocked(rawEntry.timestamp)
            if (tombstones.containsKey(k)) {
                suppressedResurrections.add(k)
                continue
            }
            val normalized = rawEntry.copy(
                key = k,
                title = rawEntry.title.trim(),
                content = rawEntry.content.trim(),
                category = rawEntry.category.trim().ifEmpty { "preferences" },
                tier = rawEntry.tier.trim().ifEmpty { "LongTermPreference" },
                tags = rawEntry.tags.map { it.trim() }.filter { it.isNotEmpty() }.distinct().sorted()
            )
            val existing = entries[k]
            if (existing == null) {
                entries[k] = normalized
                added.add(k)
                changed = true
            } else {
                val cmp = compareRecord(normalized, existing)
                if (cmp > 0) {
                    entries[k] = normalized
                    updated.add(k)
                    changed = true
                }
            }
        }

        return CrdtMemoryMergeResult(
            changed = changed,
            stateHash = computeStateHashLocked(),
            activeCount = entries.size,
            tombstoneCount = tombstones.size,
            addedKeys = added.sorted(),
            updatedKeys = updated.sorted(),
            appliedTombstoneKeys = appliedTombstones.sorted(),
            suppressedResurrectionKeys = suppressedResurrections.sorted(),
            rejectedForbiddenKeys = rejectedForbidden.distinct().sorted()
        )
    }

    @Synchronized
    fun exportSnapshot(): CrdtMemorySnapshot = CrdtMemorySnapshot(
        schema = SCHEMA_VERSION,
        format = FORMAT_NAME,
        docId = docId,
        exportedByDeviceId = deviceId,
        entries = entries.values.toList(),
        tombstones = tombstones.values.toList(),
        stateHash = computeStateHashLocked()
    )

    @Synchronized
    fun toJson(): String = FtcJson.encodeToString(exportSnapshot())

    fun mergeFromJson(json: String): CrdtMemoryMergeResult {
        val snapshot = parseAndValidateSnapshot(json)
        return mergeSnapshot(snapshot)
    }

    @Synchronized
    fun computeStateHash(): String = computeStateHashLocked()

    private fun nextTimestampLocked(explicitPhysicalMs: Long?): CrdtTimestamp {
        if (explicitPhysicalMs != null) {
            if (explicitPhysicalMs > lastPhysicalMs) {
                lastPhysicalMs = explicitPhysicalMs
                lastLogical = 0
            }
            return CrdtTimestamp(explicitPhysicalMs, 0, deviceId)
        }
        val pt = clockMs()
        if (pt > lastPhysicalMs) {
            lastPhysicalMs = pt
            lastLogical = 0
        } else {
            lastLogical++
        }
        return CrdtTimestamp(lastPhysicalMs, lastLogical, deviceId)
    }

    private fun observeRemoteTimestampLocked(remote: CrdtTimestamp) {
        if (remote.physicalMs > lastPhysicalMs) {
            lastPhysicalMs = remote.physicalMs
            lastLogical = remote.logical
        } else if (remote.physicalMs == lastPhysicalMs && remote.logical > lastLogical) {
            lastLogical = remote.logical
        }
    }

    private fun computeStateHashLocked(): String {
        val sb = StringBuilder()
        for ((k, e) in entries) {
            sb.append("E|").append(k).append('|')
                .append(e.title).append('|')
                .append(e.content).append('|')
                .append(e.category).append('|')
                .append(e.tier).append('|')
                .append(e.tags.joinToString(",")).append('|')
                .append(e.timestamp.physicalMs).append(':')
                .append(e.timestamp.logical).append('@')
                .append(e.timestamp.deviceId).append('\n')
        }
        for ((k, t) in tombstones) {
            sb.append("T|").append(k).append('|')
                .append(t.reason).append('|')
                .append(t.isIrreversible).append('|')
                .append(t.timestamp.physicalMs).append(':')
                .append(t.timestamp.logical).append('@')
                .append(t.timestamp.deviceId).append('\n')
        }
        return sha256Hex(sb.toString())
    }

    companion object {
        const val SCHEMA_VERSION = "ftc-memory-crdt/v1"
        const val FORMAT_NAME = "loro-compatible-snapshot"
        private const val TIER_SESSION_EPHEMERAL = "SessionEphemeral"

        private val FORBIDDEN_KEY_TOKENS = setOf(
            // Local calibration & hardware / display / device-bound identifiers
            "calibration", "stage_calibration", "local_calibration", "window_bounds",
            "dpi", "adapter_luid", "luid", "hardware_id", "hwid", "hw_id",
            "machine_guid", "machine_name", "computer_name", "device_id", "source_device_id",
            "edid", "monitor_id", "display_id", "gpu_id", "mac_address", "serial_number",
            "sensor_permission", "local_cache_path",
            // Credentials, tokens, keys, auth artifacts
            "password", "passwd", "pwd", "secret", "client_secret", "api_key", "apikey",
            "token", "access_token", "refresh_token", "id_token", "auth_token", "bearer",
            "private_key", "privatekey", "credential", "credentials", "auth", "oauth",
            "cookie", "session_id", "connection_string", "dsn", "keystore",
            "id_rsa", "id_ed25519", "id_ecdsa", "vscdb", "revocation_anchor", "revocation_ledger"
        )

        private val FORBIDDEN_EXACT_FILENAMES = setOf(
            "auth.json", "credentials.json", "embeddedauth.json", "embeddedoauthclients.json",
            "stage-calibration.json", "revocation-ledger.json", "state.vscdb", ".env", ".env.local", "env"
        )

        fun isForbiddenKey(rawKey: String): Boolean {
            val trimmed = rawKey.trim().lowercase()
            if (trimmed.isEmpty()) return true
            if (trimmed in FORBIDDEN_EXACT_FILENAMES) return true
            val normalized = trimmed.replace('-', '_').replace('.', '_').replace('/', '_').replace(':', '_')
            if (normalized in FORBIDDEN_KEY_TOKENS) return true
            val segments = normalized.split('_').filter { it.isNotEmpty() }
            if (segments.any { it in FORBIDDEN_KEY_TOKENS }) return true
            // Check multi-word compound tokens (e.g. "stage_calibration", "refresh_token", "api_key", "private_key")
            for (token in FORBIDDEN_KEY_TOKENS) {
                if ('_' in token && normalized.contains(token)) return true
            }
            return false
        }

        fun fromJson(
            json: String,
            localDeviceId: String? = null,
            clockMs: () -> Long = { System.currentTimeMillis() }
        ): CrdtMemorySyncStore {
            val snapshot = parseAndValidateSnapshot(json)
            val resolvedDevice = localDeviceId?.trim()?.takeIf { it.isNotEmpty() }
                ?: snapshot.exportedByDeviceId.trim().takeIf { it.isNotEmpty() }
                ?: "android-imported"
            val resolvedDocId = snapshot.docId.trim().ifEmpty { "personal-memory-default" }
            val store = CrdtMemorySyncStore(resolvedDevice, resolvedDocId, clockMs)
            store.mergeSnapshot(snapshot)
            return store
        }

        private fun parseAndValidateSnapshot(json: String): CrdtMemorySnapshot {
            require(json.isNotBlank()) { "CRDT 快照 JSON 不能为空。" }
            val snapshot = FtcJson.decodeFromString<CrdtMemorySnapshot>(json)
            require(snapshot.schema == SCHEMA_VERSION) {
                "不支持的 CRDT 快照 schema：${snapshot.schema}（预期 $SCHEMA_VERSION）"
            }
            if (snapshot.stateHash.isNotBlank()) {
                val verifier = CrdtMemorySyncStore("verifier", snapshot.docId.ifBlank { "verify" })
                verifier.mergeSnapshot(snapshot)
                val actualHash = verifier.computeStateHash()
                require(actualHash.equals(snapshot.stateHash.trim(), ignoreCase = true)) {
                    "CRDT 快照 stateHash 校验失败（声明 ${snapshot.stateHash}，实际 $actualHash）。"
                }
            }
            return snapshot
        }

        private fun compareRecord(a: CrdtMemoryRecord, b: CrdtMemoryRecord): Int {
            val tsCmp = a.timestamp.compareTo(b.timestamp)
            if (tsCmp != 0) return tsCmp
            val contentCmp = a.content.compareTo(b.content)
            if (contentCmp != 0) return contentCmp
            val titleCmp = a.title.compareTo(b.title)
            if (titleCmp != 0) return titleCmp
            return a.category.compareTo(b.category)
        }

        private fun compareTombstone(a: CrdtMemoryTombstone, b: CrdtMemoryTombstone): Int {
            val tsCmp = a.timestamp.compareTo(b.timestamp)
            if (tsCmp != 0) return tsCmp
            return a.reason.compareTo(b.reason)
        }

        private fun sha256Hex(input: String): String {
            val digest = MessageDigest.getInstance("SHA-256").digest(input.toByteArray(Charsets.UTF_8))
            return digest.joinToString("") { "%02x".format(it) }
        }
    }
}
