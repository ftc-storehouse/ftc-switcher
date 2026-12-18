package com.ftcswitcher.remote.terminal

/**
 * Lightweight, zero-allocation-friendly VT100/ANSI terminal text buffer for ConPTY real-time rendering.
 * Parses SGR 16-color / 256-color (38;5;n, 48;5;n) / TrueColor 24-bit (38;2;r;g;b, 48;2;r;g;b) / bold / inverse / reset,
 * carriage returns (\r), backspaces (\b), screen clear (ESC[2J / ESC[3J), line erase (ESC[K),
 * strips OSC window titles cleanly, and supports atomic 1-frame state snapshot restoration with monotonic stateEpoch.
 */
data class AnsiSpan(
    val text: String,
    val fgColorArgb: Long? = null,
    val bold: Boolean = false,
    val bgColorArgb: Long? = null,
    val inverse: Boolean = false
) {
    fun effectiveFgColorArgb(defaultFg: Long = DEFAULT_FG_ARGB, defaultBg: Long = DEFAULT_BG_ARGB): Long =
        if (inverse) (bgColorArgb ?: defaultBg) else (fgColorArgb ?: defaultFg)

    fun effectiveBgColorArgb(defaultFg: Long = DEFAULT_FG_ARGB, defaultBg: Long = DEFAULT_BG_ARGB): Long? =
        if (inverse) (fgColorArgb ?: defaultFg) else bgColorArgb

    companion object {
        const val DEFAULT_FG_ARGB = 0xFFE2E8F0L
        const val DEFAULT_BG_ARGB = 0xFF070B12L
    }
}

data class AnsiLine(val spans: List<AnsiSpan>) {
    val plainText: String get() = spans.joinToString("") { it.text }
}

class AnsiTerminalBuffer(private val maxLines: Int = 500) {
    private val lines = ArrayList<MutableList<AnsiSpan>>(128).apply { add(mutableListOf()) }
    private var curFg: Long? = null
    private var curBg: Long? = null
    private var curBold: Boolean = false
    private var curInverse: Boolean = false
    private val escPending = StringBuilder()
    private var inEsc = false
    private var inOsc = false
    private var lastStateEpoch: Long = -1L

    val currentStateEpoch: Long
        @Synchronized get() = lastStateEpoch.coerceAtLeast(0L)

    @Synchronized
    fun clear(resetEpoch: Boolean = false) {
        lines.clear()
        lines.add(mutableListOf())
        curFg = null
        curBg = null
        curBold = false
        curInverse = false
        escPending.setLength(0)
        inEsc = false
        inOsc = false
        if (resetEpoch) {
            lastStateEpoch = -1L
        }
    }

    /**
     * Atomically replaces the terminal buffer from a 1-frame VT snapshot ANSI frame if and only if
     * [stateEpoch] strictly advances past the last applied epoch (prevents out-of-order stale snapshots
     * from overwriting newer terminal state).
     */
    @Synchronized
    fun applySnapshot(ansiFrame: String, stateEpoch: Long): Boolean {
        if (stateEpoch < 0L || stateEpoch <= lastStateEpoch) return false
        val staging = AnsiTerminalBuffer(maxLines)
        staging.append(ansiFrame)
        lines.clear()
        for (line in staging.lines) {
            lines.add(ArrayList(line))
        }
        if (lines.isEmpty()) {
            lines.add(mutableListOf())
        }
        curFg = staging.curFg
        curBg = staging.curBg
        curBold = staging.curBold
        curInverse = staging.curInverse
        escPending.setLength(0)
        inEsc = false
        inOsc = false
        lastStateEpoch = stateEpoch
        return true
    }

    @Synchronized
    fun append(chunk: String) {
        if (chunk.isEmpty()) return
        val textRun = StringBuilder()

        fun flushRun() {
            if (textRun.isEmpty()) return
            val curLine = lines.last()
            val last = curLine.lastOrNull()
            if (last != null &&
                last.fgColorArgb == curFg &&
                last.bgColorArgb == curBg &&
                last.bold == curBold &&
                last.inverse == curInverse
            ) {
                curLine[curLine.lastIndex] = last.copy(text = last.text + textRun.toString())
            } else {
                curLine.add(AnsiSpan(textRun.toString(), curFg, curBold, curBg, curInverse))
            }
            textRun.setLength(0)
        }

        var i = 0
        while (i < chunk.length) {
            val ch = chunk[i]
            if (inOsc) {
                if (ch == '\u0007') {
                    inOsc = false
                } else if (ch == '\u001B' && i + 1 < chunk.length && chunk[i + 1] == '\\') {
                    inOsc = false
                    i++
                }
                i++
                continue
            }

            if (inEsc) {
                escPending.append(ch)
                if (escPending.length == 1) {
                    if (ch == ']') {
                        inEsc = false
                        inOsc = true
                        escPending.setLength(0)
                    } else if (ch != '[') {
                        inEsc = false
                        escPending.setLength(0)
                    }
                } else if (ch in '@'..'~') {
                    applyCsi(escPending.toString())
                    inEsc = false
                    escPending.setLength(0)
                } else if (escPending.length > 128) {
                    inEsc = false
                    escPending.setLength(0)
                }
                i++
                continue
            }

            when (ch) {
                '\u001B' -> {
                    flushRun()
                    inEsc = true
                    escPending.setLength(0)
                }
                '\r' -> {
                    flushRun()
                    if (i + 1 < chunk.length && chunk[i + 1] == '\n') {
                        // Normal CRLF -> handled by next '\n'
                    } else {
                        // Bare CR overwrites current line (progress bars, prompts)
                        lines[lines.lastIndex] = mutableListOf()
                    }
                }
                '\n' -> {
                    flushRun()
                    lines.add(mutableListOf())
                    if (lines.size > maxLines) {
                        lines.removeAt(0)
                    }
                }
                '\b' -> {
                    flushRun()
                    val curLine = lines.last()
                    if (curLine.isNotEmpty()) {
                        val last = curLine.last()
                        if (last.text.length <= 1) curLine.removeAt(curLine.lastIndex)
                        else curLine[curLine.lastIndex] = last.copy(text = last.text.dropLast(1))
                    }
                }
                '\t' -> textRun.append("    ")
                else -> if (ch.code >= 0x20) textRun.append(ch)
            }
            i++
        }
        flushRun()
    }

    private fun applyCsi(seq: String) {
        if (!seq.startsWith("[") || seq.length < 2) return
        val cmd = seq.last()
        val body = seq.substring(1, seq.length - 1)
        when (cmd) {
            'm' -> applySgr(body)
            'J' -> if (body == "2" || body == "3") {
                lines.clear()
                lines.add(mutableListOf())
            }
            'K' -> if (body.isEmpty() || body == "0" || body == "2") {
                lines[lines.lastIndex] = mutableListOf()
            }
        }
    }

    private fun applySgr(body: String) {
        if (body.isEmpty()) {
            resetStyle()
            return
        }
        val tokens = body.split(';')
        var idx = 0
        while (idx < tokens.size) {
            val raw = tokens[idx]
            if (raw.contains(':')) {
                applyColonSgrToken(raw)
                idx++
                continue
            }
            val code = if (raw.isEmpty()) 0 else raw.toIntOrNull()
            if (code == null) {
                idx++
                continue
            }
            when (code) {
                0 -> resetStyle()
                1 -> curBold = true
                22 -> curBold = false
                7 -> curInverse = true
                27 -> curInverse = false
                in 30..37 -> curFg = ANSI_STANDARD_COLORS[code - 30]
                38 -> idx = parseExtendedColor(tokens, idx, isBackground = false)
                39 -> curFg = null
                in 40..47 -> curBg = ANSI_STANDARD_COLORS[code - 40]
                48 -> idx = parseExtendedColor(tokens, idx, isBackground = true)
                49 -> curBg = null
                in 90..97 -> curFg = ANSI_BRIGHT_COLORS[code - 90]
                in 100..107 -> curBg = ANSI_BRIGHT_COLORS[code - 100]
            }
            idx++
        }
    }

    private fun resetStyle() {
        curFg = null
        curBg = null
        curBold = false
        curInverse = false
    }

    private fun parseExtendedColor(tokens: List<String>, idx: Int, isBackground: Boolean): Int {
        if (idx + 1 >= tokens.size) return idx
        val mode = tokens[idx + 1].toIntOrNull() ?: return idx
        if (mode == 5 && idx + 2 < tokens.size) {
            val colorIndex = (tokens[idx + 2].toIntOrNull() ?: 0).coerceIn(0, 255)
            val argb = xterm256ToArgb(colorIndex)
            if (isBackground) curBg = argb else curFg = argb
            return idx + 2
        }
        if (mode == 2 && idx + 4 < tokens.size) {
            val r = (tokens[idx + 2].toIntOrNull() ?: 0).coerceIn(0, 255)
            val g = (tokens[idx + 3].toIntOrNull() ?: 0).coerceIn(0, 255)
            val b = (tokens[idx + 4].toIntOrNull() ?: 0).coerceIn(0, 255)
            val argb = rgbToArgb(r, g, b)
            if (isBackground) curBg = argb else curFg = argb
            return idx + 4
        }
        return idx
    }

    private fun applyColonSgrToken(token: String) {
        val sub = token.split(':')
        if (sub.size < 3) return
        val head = sub[0].toIntOrNull() ?: return
        if (head != 38 && head != 48) return
        val mode = sub[1].toIntOrNull() ?: return
        val argb = when (mode) {
            5 -> {
                val colorIndex = (sub[2].toIntOrNull() ?: 0).coerceIn(0, 255)
                xterm256ToArgb(colorIndex)
            }
            2 -> {
                // Supports both 38:2:r:g:b (5 parts) and ISO 8613-6 38:2:cs:r:g:b (6 parts)
                val offset = if (sub.size >= 6) 3 else 2
                if (sub.size < offset + 3) return
                val r = (sub[offset].toIntOrNull() ?: 0).coerceIn(0, 255)
                val g = (sub[offset + 1].toIntOrNull() ?: 0).coerceIn(0, 255)
                val b = (sub[offset + 2].toIntOrNull() ?: 0).coerceIn(0, 255)
                rgbToArgb(r, g, b)
            }
            else -> return
        }
        if (head == 38) curFg = argb else curBg = argb
    }

    @Synchronized
    fun lastLinePlainText(): String = lines.lastOrNull()?.joinToString("") { it.text }.orEmpty()

    @Synchronized
    fun snapshot(): List<AnsiLine> = lines.map { AnsiLine(it.toList()) }

    companion object {
        private val ANSI_STANDARD_COLORS = longArrayOf(
            0xFF64748BL, // 30 / 40 Black
            0xFFF87171L, // 31 / 41 Red
            0xFF34D399L, // 32 / 42 Green
            0xFFFBBF24L, // 33 / 43 Yellow
            0xFF60A5FAL, // 34 / 44 Blue
            0xFFC084FCL, // 35 / 45 Magenta
            0xFF22D3EEL, // 36 / 46 Cyan
            0xFFE2E8F0L  // 37 / 47 White
        )

        private val ANSI_BRIGHT_COLORS = longArrayOf(
            0xFF94A3B8L, // 90 / 100 Bright Black
            0xFFFCA5A5L, // 91 / 101 Bright Red
            0xFF6EE7B7L, // 92 / 102 Bright Green
            0xFFFDE68AL, // 93 / 103 Bright Yellow
            0xFF93C5FDL, // 94 / 104 Bright Blue
            0xFFD8B4FEL, // 95 / 105 Bright Magenta
            0xFF67E8F9L, // 96 / 106 Bright Cyan
            0xFFFFFFFFL  // 97 / 107 Bright White
        )

        private val CUBE_LEVELS = intArrayOf(0, 95, 135, 175, 215, 255)

        fun rgbToArgb(r: Int, g: Int, b: Int): Long =
            0xFF000000L or
                ((r.coerceIn(0, 255).toLong()) shl 16) or
                ((g.coerceIn(0, 255).toLong()) shl 8) or
                (b.coerceIn(0, 255).toLong())

        fun xterm256ToArgb(index: Int): Long {
            val clamped = index.coerceIn(0, 255)
            return when {
                clamped < 8 -> ANSI_STANDARD_COLORS[clamped]
                clamped < 16 -> ANSI_BRIGHT_COLORS[clamped - 8]
                clamped < 232 -> {
                    val idx = clamped - 16
                    val r = CUBE_LEVELS[idx / 36]
                    val g = CUBE_LEVELS[(idx % 36) / 6]
                    val b = CUBE_LEVELS[idx % 6]
                    rgbToArgb(r, g, b)
                }
                else -> {
                    val gray = 8 + (clamped - 232) * 10
                    rgbToArgb(gray, gray, gray)
                }
            }
        }
    }
}
