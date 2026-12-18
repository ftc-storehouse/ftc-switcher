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
 * Low-latency hardware MediaCodec multi-codec (AV1 / HEVC / H.264) decoder rendering directly onto a
 * SurfaceView Surface (60fps, 0 bitmap copy), with automatic safe rebuild on codec or resolution change,
 * keyframe synchronization, graceful skip/backoff when a codec decoder is unavailable, and JPEG fallback.
 *
 * Class name and public signatures are preserved for full call-site compatibility.
 */
class H264SurfaceDecoder {
    private var codec: MediaCodec? = null
    private var surface: Surface? = null
    private var configuredCodec = 0
    private var configuredMime: String? = null
    private var configuredWidth = 0
    private var configuredHeight = 0
    private var waitingForKeyFrame = true
    private var failedCodec = 0
    private var nextRetryAtMs = 0L
    private val bufferInfo = MediaCodec.BufferInfo()

    val activeCodec: Int
        @Synchronized get() = configuredCodec

    val activeMimeType: String?
        @Synchronized get() = configuredMime

    @Synchronized
    fun attachSurface(newSurface: Surface) {
        if (surface === newSurface) return
        releaseCodec()
        surface = newSurface
        waitingForKeyFrame = true
        failedCodec = 0
        nextRetryAtMs = 0L
    }

    @Synchronized
    fun detachSurface() {
        releaseCodec()
        surface = null
        failedCodec = 0
        nextRetryAtMs = 0L
    }

    @Synchronized
    fun decodeFrame(frame: VideoFramePacket) {
        val targetSurface = surface ?: return
        if (!targetSurface.isValid) return

        if (frame.codec == VideoFrameParser.CODEC_JPEG) {
            releaseCodec()
            failedCodec = 0
            nextRetryAtMs = 0L
            configuredCodec = VideoFrameParser.CODEC_JPEG
            configuredMime = null
            renderJpegFallback(targetSurface, frame.payload)
            return
        }

        val mimeType = resolveMimeType(frame.codec) ?: return
        if (frame.width <= 0 || frame.height <= 0 || frame.payload.isEmpty()) return

        val isSyncFrame = frame.isKeyFrame || VideoFrameParser.containsKeyFrameHeader(frame.codec, frame.payload)
        val needsReconfigure = codec == null ||
            configuredCodec != frame.codec ||
            configuredMime != mimeType ||
            configuredWidth != frame.width ||
            configuredHeight != frame.height

        if (needsReconfigure) {
            if (!isSyncFrame) return
            val nowMs = System.currentTimeMillis()
            if (failedCodec == frame.codec && nowMs < nextRetryAtMs) {
                return
            }
            val configured = configureVideoCodec(
                targetSurface = targetSurface,
                codecId = frame.codec,
                mimeType = mimeType,
                width = frame.width,
                height = frame.height,
                fps = frame.targetFps.coerceIn(15, 60),
                minInputSize = frame.payload.size
            )
            if (!configured) {
                failedCodec = frame.codec
                nextRetryAtMs = nowMs + CODEC_RETRY_BACKOFF_MS
                return
            }
            failedCodec = 0
            nextRetryAtMs = 0L
        }

        val mc = codec ?: return
        if (waitingForKeyFrame) {
            if (!isSyncFrame) return
            waitingForKeyFrame = false
        }

        try {
            val inIdx = mc.dequeueInputBuffer(8_000L)
            if (inIdx >= 0) {
                val inputBuf = mc.getInputBuffer(inIdx)
                if (inputBuf == null || inputBuf.capacity() < frame.payload.size) {
                    mc.queueInputBuffer(inIdx, 0, 0, frame.timestampUs.coerceAtLeast(0L), 0)
                    releaseCodec()
                    waitingForKeyFrame = true
                    return
                }
                inputBuf.clear()
                inputBuf.put(frame.payload)
                val flags = if (isSyncFrame) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0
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

    private fun configureVideoCodec(
        targetSurface: Surface,
        codecId: Int,
        mimeType: String,
        width: Int,
        height: Int,
        fps: Int,
        minInputSize: Int
    ): Boolean {
        releaseCodec()
        val maxInput = maxOf(width * height, minInputSize * 2, 512 * 1024)
        val lowLatencyFormat = MediaFormat.createVideoFormat(mimeType, width, height).apply {
            setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, maxInput)
            setInteger(MediaFormat.KEY_FRAME_RATE, fps)
            setInteger(MediaFormat.KEY_PRIORITY, 0) // real-time
            setInteger(MediaFormat.KEY_OPERATING_RATE, Short.MAX_VALUE.toInt())
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                setInteger(MediaFormat.KEY_LOW_LATENCY, 1)
            }
        }
        if (tryStartDecoder(mimeType, lowLatencyFormat, targetSurface, codecId, width, height)) {
            return true
        }
        // Fallback to minimal MediaFormat for OEM HEVC/AV1 decoders that reject optional low-latency keys
        val basicFormat = MediaFormat.createVideoFormat(mimeType, width, height).apply {
            setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, maxInput)
        }
        return tryStartDecoder(mimeType, basicFormat, targetSurface, codecId, width, height)
    }

    private fun tryStartDecoder(
        mimeType: String,
        format: MediaFormat,
        targetSurface: Surface,
        codecId: Int,
        width: Int,
        height: Int
    ): Boolean {
        var mc: MediaCodec? = null
        return try {
            mc = MediaCodec.createDecoderByType(mimeType)
            mc.configure(format, targetSurface, null, 0)
            mc.start()
            codec = mc
            configuredCodec = codecId
            configuredMime = mimeType
            configuredWidth = width
            configuredHeight = height
            waitingForKeyFrame = true
            true
        } catch (_: Throwable) {
            if (mc != null) {
                try { mc.stop() } catch (_: Throwable) {}
                try { mc.release() } catch (_: Throwable) {}
            }
            releaseCodec()
            false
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

    @Synchronized
    fun releaseCodec() {
        val mc = codec
        codec = null
        configuredCodec = 0
        configuredMime = null
        configuredWidth = 0
        configuredHeight = 0
        if (mc != null) {
            try { mc.stop() } catch (_: Exception) {}
            try { mc.release() } catch (_: Exception) {}
        }
    }

    companion object {
        private const val CODEC_RETRY_BACKOFF_MS = 2_000L

        fun resolveMimeType(codecId: Int): String? = when (codecId) {
            VideoFrameParser.CODEC_H264 -> MediaFormat.MIMETYPE_VIDEO_AVC
            VideoFrameParser.CODEC_HEVC -> MediaFormat.MIMETYPE_VIDEO_HEVC
            VideoFrameParser.CODEC_AV1 -> VideoFrameParser.MIME_AV1
            else -> null
        }
    }
}
