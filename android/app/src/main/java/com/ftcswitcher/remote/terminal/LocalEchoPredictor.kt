package com.ftcswitcher.remote.terminal

/**
 * Lightweight Mosh-style local predictive echo state machine (R-05).
 *
 * - Purely speculative visual overlay: NEVER modifies or delays the actual input sent over WebSocket.
 * - Automatically disables prediction on password/secret prompts or server no-echo control sequences.
 * - Eliminates predicted characters as matching server echoes arrive; rolls back immediately on mismatch or timeout.
 */
enum class PredictionStatus {
    ACTIVE,
    PASSWORD_SUPPRESSED,
    DISABLED
}

data class PredictionSnapshot(
    val pendingText: String,
    val status: PredictionStatus,
    val confirmedCount: Long,
    val rollbackCount: Long,
    val lastRollbackReason: String? = null
)

class LocalEchoPredictor(
    private val timeoutMs: Long = 2_500L,
    private val maxPendingChars: Int = 128,
    private val clockMs: () -> Long = { System.currentTimeMillis() }
) {
    private data class PendingChar(val ch: Char, val createdAtMs: Long)

    private val pending = ArrayDeque<PendingChar>()
    private var enabled: Boolean = true
    private var promptSuppressed: Boolean = false
    private var controlSeqSuppressed: Boolean = false
    private var confirmedCount: Long = 0L
    private var rollbackCount: Long = 0L
    private var lastRollbackReason: String? = null

    @Synchronized
    fun setEnabled(value: Boolean) {
        enabled = value
        if (!enabled) pending.clear()
    }

    @Synchronized
    fun observePromptLine(currentTerminalLine: String) {
        promptSuppressed = isPasswordPromptLine(currentTerminalLine)
        if (promptSuppressed && pending.isNotEmpty()) {
            pending.clear()
            rollbackCount++
            lastRollbackReason = "password_prompt"
        }
    }

    /**
     * Records a local input string for speculative visual echo without ever mutating [rawInput].
     * Returns true if one or more characters were added/updated in the speculative overlay.
     */
    @Synchronized
    fun onLocalInput(rawInput: String, currentTerminalLine: String): Boolean {
        pruneExpiredLocked()
        promptSuppressed = isPasswordPromptLine(currentTerminalLine)
        if (!enabled || promptSuppressed || controlSeqSuppressed || rawInput.isEmpty()) {
            if (promptSuppressed || controlSeqSuppressed) pending.clear()
            return false
        }

        // Control/escape sequences (Esc, Ctrl+C, Tab, Arrows) alter terminal state unpredictably
        if (rawInput.any { it == '\u001B' || (it.code < 0x20 && it != '\r' && it != '\n' && it != '\b') }) {
            pending.clear()
            return false
        }

        // Strip single trailing line submission (\r, \n, or \r\n); reject multi-line pastes for prediction
        val printablePart = stripTrailingNewline(rawInput)
        if (printablePart.contains('\r') || printablePart.contains('\n')) {
            pending.clear()
            return false
        }
        if (printablePart.isEmpty()) return false

        val now = clockMs()
        var predictedAny = false
        for (ch in printablePart) {
            when {
                ch == '\b' || ch == '\u007F' -> {
                    if (pending.isNotEmpty()) {
                        pending.removeLast()
                        predictedAny = true
                    }
                }
                ch.code >= 0x20 -> {
                    if (pending.size >= maxPendingChars) {
                        pending.removeFirst()
                    }
                    pending.addLast(PendingChar(ch, now))
                    predictedAny = true
                }
            }
        }
        return predictedAny
    }

    /**
     * Reconciles incoming authoritative server PTY output against pending local predictions.
     * Matching characters are confirmed & eliminated; mismatches immediately roll back all remaining
     * unconfirmed predictions.
     */
    @Synchronized
    fun onServerOutput(rawServerChunk: String, currentTerminalLineAfterChunk: String = ""): PredictionSnapshot {
        pruneExpiredLocked()
        inspectEchoControlSequencesLocked(rawServerChunk)

        if (controlSeqSuppressed) {
            if (pending.isNotEmpty()) {
                pending.clear()
                rollbackCount++
                lastRollbackReason = "echo_suppressed"
            }
        } else if (pending.isNotEmpty() && rawServerChunk.isNotEmpty()) {
            val plain = stripAnsi(rawServerChunk)
            for (ch in plain) {
                if (pending.isEmpty()) break
                if (ch == '\r' || ch == '\n') {
                    // Server moved to a new line before echoing remaining predicted chars -> roll back
                    pending.clear()
                    rollbackCount++
                    lastRollbackReason = "mismatch"
                    break
                }
                if (ch.code < 0x20) continue
                if (ch == pending.first().ch) {
                    pending.removeFirst()
                    confirmedCount++
                } else {
                    pending.clear()
                    rollbackCount++
                    lastRollbackReason = "mismatch"
                    break
                }
            }
        }

        if (currentTerminalLineAfterChunk.isNotEmpty()) {
            promptSuppressed = isPasswordPromptLine(currentTerminalLineAfterChunk)
            if (promptSuppressed && pending.isNotEmpty()) {
                pending.clear()
                rollbackCount++
                lastRollbackReason = "password_prompt"
            }
        }

        return snapshotLocked()
    }

    /**
     * Clears any speculative overlay when a full 1-frame authoritative VT snapshot arrives.
     */
    @Synchronized
    fun onAuthoritativeSnapshot(currentTerminalLine: String): PredictionSnapshot {
        pending.clear()
        controlSeqSuppressed = false
        promptSuppressed = isPasswordPromptLine(currentTerminalLine)
        return snapshotLocked()
    }

    @Synchronized
    fun pruneExpired(): Boolean = pruneExpiredLocked()

    @Synchronized
    fun pendingText(): String {
        pruneExpiredLocked()
        if (!enabled || promptSuppressed || controlSeqSuppressed || pending.isEmpty()) return ""
        return buildString(pending.size) {
            for (item in pending) append(item.ch)
        }
    }

    @Synchronized
    fun snapshot(): PredictionSnapshot {
        pruneExpiredLocked()
        return snapshotLocked()
    }

    @Synchronized
    fun reset() {
        pending.clear()
        promptSuppressed = false
        controlSeqSuppressed = false
        lastRollbackReason = null
    }

    private fun pruneExpiredLocked(): Boolean {
        if (pending.isEmpty()) return false
        val now = clockMs()
        if (now - pending.first().createdAtMs > timeoutMs) {
            pending.clear()
            rollbackCount++
            lastRollbackReason = "timeout"
            return true
        }
        return false
    }

    private fun inspectEchoControlSequencesLocked(rawChunk: String) {
        if (rawChunk.isEmpty()) return
        if (rawChunk.contains("\u001B[8m") ||
            rawChunk.contains("\u001B[12h") ||
            rawChunk.contains("Echo=0", ignoreCase = true)
        ) {
            controlSeqSuppressed = true
        } else if (rawChunk.contains("\u001B[0m") ||
            rawChunk.contains("\u001B[28m") ||
            rawChunk.contains("\u001B[12l") ||
            rawChunk.contains("Echo=1", ignoreCase = true)
        ) {
            controlSeqSuppressed = false
        }
    }

    private fun snapshotLocked(): PredictionSnapshot {
        val status = when {
            !enabled -> PredictionStatus.DISABLED
            promptSuppressed || controlSeqSuppressed -> PredictionStatus.PASSWORD_SUPPRESSED
            else -> PredictionStatus.ACTIVE
        }
        val text = if (status == PredictionStatus.ACTIVE) {
            buildString(pending.size) { for (item in pending) append(item.ch) }
        } else {
            ""
        }
        return PredictionSnapshot(
            pendingText = text,
            status = status,
            confirmedCount = confirmedCount,
            rollbackCount = rollbackCount,
            lastRollbackReason = lastRollbackReason
        )
    }

    companion object {
        private val ANSI_STRIP_REGEX = Regex("""\u001B\[[0-9;?]*[ -/]*[@-~]|\u001B\][^\u0007\u001B]*(?:\u0007|\u001B\\)""")
        private val PASSWORD_PROMPT_REGEX = Regex(
            """(?i)(?:password|passphrase|passcode|pin|secret\s*key|token|sudo|密码|口令)[^:\r\n]{0,24}[:：]\s*$"""
        )

        fun stripAnsi(raw: String): String = ANSI_STRIP_REGEX.replace(raw, "")

        fun isPasswordPromptLine(line: String): Boolean {
            if (line.isBlank()) return false
            val plain = stripAnsi(line).trimEnd()
            return PASSWORD_PROMPT_REGEX.containsMatchIn(plain)
        }

        private fun stripTrailingNewline(s: String): String = when {
            s.endsWith("\r\n") -> s.dropLast(2)
            s.endsWith('\r') || s.endsWith('\n') -> s.dropLast(1)
            else -> s
        }
    }
}
