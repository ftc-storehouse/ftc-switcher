package com.ftcswitcher.remote.media

import android.graphics.BitmapFactory
import android.graphics.Rect
import android.media.MediaCodec
import android.media.MediaFormat
import android.os.Build
import android.view.Surface
import com.ftcswitcher.remote.data.VideoFramePacket
import com.ftcswitcher.remote.data.VideoFrameParser

/**
 * Low-latency hardware MediaCodec (video/avc) H.264 decoder rendering directly onto a SurfaceView Surface (60fps, 0 bitmap copy),
 * with automatic SPS/PPS reconfiguration on resolution/window-size change and seamless JPEG fallback support.
 */
class H264SurfaceDecoder {
    private var codec: MediaCodec? = null
    private var surface: Surface? = null
    private var configuredWidth = 0
    private var configuredHeight = 0
    private var waitingForKeyFrame = true
    private val bufferInfo = MediaCodec.BufferInfo()

    @Synchronized
    fun attachSurface(newSurface: Surface) {
        if (surface === newSurface) return
        releaseCodec()
        surface = newSurface
        waitingForKeyFrame = true
    }

    @Synchronized
    fun detachSurface() {
        releaseCodec()
        surface = null
    }

    @Synchronized
    fun decodeFrame(frame: VideoFramePacket) {
        val targetSurface = surface ?: return
        if (!targetSurface.isValid) return

        if (frame.codec == VideoFrameParser.CODEC_JPEG) {
            releaseCodec()
            renderJpegFallback(targetSurface, frame.payload)
            return
        }

        if (frame.codec != VideoFrameParser.CODEC_H264) return
        if (frame.width <= 0 || frame.height <= 0 || frame.payload.isEmpty()) return

        if (codec == null || configuredWidth != frame.width || configuredHeight != frame.height) {
            if (!frame.isKeyFrame && !containsSps(frame.payload)) return
            configureH264Codec(targetSurface, frame.width, frame.height, frame.targetFps.coerceIn(15, 60))
        }
        val mc = codec ?: return
        if (waitingForKeyFrame) {
            if (!frame.isKeyFrame && !containsSps(frame.payload)) return
            waitingForKeyFrame = false
        }

        try {
            val inIdx = mc.dequeueInputBuffer(8_000L)
            if (inIdx >= 0) {
                val inputBuf = mc.getInputBuffer(inIdx)
                inputBuf?.clear()
                inputBuf?.put(frame.payload)
                val flags = if (frame.isKeyFrame) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0
                mc.queueInputBuffer(inIdx, 0, frame.payload.size, frame.timestampUs.coerceAtLeast(0L), flags)
            }

            // Drain all ready output buffers immediately to display with zero queuing lag
            var outIdx = mc.dequeueOutputBuffer(bufferInfo, 0L)
            while (outIdx >= 0) {
                mc.releaseOutputBuffer(outIdx, true)
                outIdx = mc.dequeueOutputBuffer(bufferInfo, 0L)
            }
        } catch (_: Exception) {
            releaseCodec()
            waitingForKeyFrame = true
        }
    }

    private fun configureH264Codec(targetSurface: Surface, width: Int, height: Int, fps: Int) {
        releaseCodec()
        try {
            val format = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, width, height).apply {
                setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, (width * height).coerceAtLeast(512 * 1024))
                setInteger(MediaFormat.KEY_FRAME_RATE, fps)
                setInteger(MediaFormat.KEY_PRIORITY, 0) // real-time
                setInteger(MediaFormat.KEY_OPERATING_RATE, Short.MAX_VALUE.toInt())
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                    setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
                }
            }
            val mc = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC)
            mc.configure(format, targetSurface, null, 0)
            mc.start()
            codec = mc
            configuredWidth = width
            configuredHeight = height
            waitingForKeyFrame = true
        } catch (_: Exception) {
            releaseCodec()
        }
    }

    private fun renderJpegFallback(targetSurface: Surface, jpegBytes: ByteArray) {
        try {
            val bmp = BitmapFactory.decodeByteArray(jpegBytes, 0, jpegBytes.size) ?: return
            val canvas = targetSurface.lockCanvas(null)
            try {
                canvas.drawBitmap(bmp, null, Rect(0, 0, canvas.width, canvas.height), null)
            } finally {
                targetSurface.unlockCanvasAndPost(canvas)
                bmp.recycle()
            }
        } catch (_: Exception) {
        }
    }

    private fun containsSps(data: ByteArray): Boolean {
        for (i in 0 until data.size - 4) {
            if (data[i].toInt() == 0 && data[i + 1].toInt() == 0) {
                val nalIdx = when {
                    data[i + 2].toInt() == 1 -> i + 3
                    data[i + 2].toInt() == 0 && data[i + 3].toInt() == 1 -> i + 4
                    else -> -1
                }
                if (nalIdx in data.indices && (data[nalIdx].toInt() and 0x1F) == 7) return true
            }
        }
        return false
    }

    @Synchronized
    fun releaseCodec() {
        val mc = codec
        codec = null
        configuredWidth = 0
        configuredHeight = 0
        if (mc != null) {
            try { mc.stop() } catch (_: Exception) {}
            try { mc.release() } catch (_: Exception) {}
        }
    }
}
