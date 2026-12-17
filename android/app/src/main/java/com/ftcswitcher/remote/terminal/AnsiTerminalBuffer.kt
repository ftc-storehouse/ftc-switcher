package com.ftcswitcher.remote.terminal

/**
 * Lightweight, zero-allocation-friendly VT100/ANSI terminal text buffer for ConPTY real-time rendering.
 * Parses SGR 16-color/bold codes, carriage returns (\r), backspaces (\b), screen clear (ESC[2J),
 * line erase (ESC[K), and strips OSC window titles cleanly while keeping a bounded ring of lines.
 */
data class AnsiSpan(
    val text: String,
    val fgColorArgb: Long? = null,
    val bold: Boolean = false
)

data class AnsiLine(val spans: List<AnsiSpan>) {
    val plainText: String get() = spans.joinToString("") { it.text }
}

class AnsiTerminalBuffer(private val maxLines: Int = 500) {
    private val lines = ArrayList<MutableList<AnsiSpan>>(128).apply { add(mutableListOf()) }
    private var curFg: Long? = null
    private var curBold: Boolean = false
    private val escPending = StringBuilder()
    private var inEsc = false
    private var inOsc = false

    @Synchronized
    fun clear() {
        lines.clear()
        lines.add(mutableListOf())
        curFg = null
        curBold = false
        escPending.setLength(0)
        inEsc = false
        inOsc = false
    }

    @Synchronized
    fun append(chunk: String) {
        if (chunk.isEmpty()) return
        val textRun = StringBuilder()

        fun flushRun() {
            if (textRun.isEmpty()) return
            val curLine = lines.last()
            val last = curLine.lastOrNull()
            if (last != null && last.fgColorArgb == curFg && last.bold == curBold) {
                curLine[curLine.lastIndex] = last.copy(text = last.text + textRun.toString())
            } else {
                curLine.add(AnsiSpan(textRun.toString(), curFg, curBold))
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
                } else if (escPending.length > 32) {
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
            'm' -> {
                val codes = if (body.isEmpty()) listOf(0) else body.split(';').mapNotNull { it.toIntOrNull() }
                for (code in codes) {
                    when (code) {
                        0 -> { curFg = null; curBold = false }
                        1 -> curBold = true
                        22 -> curBold = false
                        30 -> curFg = 0xFF64748BL
                        31 -> curFg = 0xFFF87171L
                        32 -> curFg = 0xFF34D399L
                        33 -> curFg = 0xFFFBBF24L
                        34 -> curFg = 0xFF60A5FAL
                        35 -> curFg = 0xFFC084FCL
                        36 -> curFg = 0xFF22D3EEL
                        37 -> curFg = 0xFFE2E8F0L
                        39 -> curFg = null
                        90 -> curFg = 0xFF94A3B8L
                        91 -> curFg = 0xFFFCA5A5L
                        92 -> curFg = 0xFF6EE7B7L
                        93 -> curFg = 0xFFFDE68AL
                        94 -> curFg = 0xFF93C5FDL
                        95 -> curFg = 0xFFD8B4FEL
                        96 -> curFg = 0xFF67E8F9L
                        97 -> curFg = 0xFFFFFFFFL
                    }
                }
            }
            'J' -> if (body == "2" || body == "3") {
                lines.clear()
                lines.add(mutableListOf())
            }
            'K' -> if (body.isEmpty() || body == "0" || body == "2") {
                lines[lines.lastIndex] = mutableListOf()
            }
        }
    }

    @Synchronized
    fun snapshot(): List<AnsiLine> = lines.map { AnsiLine(it.toList()) }
}
