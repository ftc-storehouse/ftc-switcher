package com.ftcswitcher.remote.voice

import android.content.Context
import android.content.Intent
import android.os.Bundle
import android.speech.RecognitionListener
import android.speech.RecognizerIntent
import android.speech.SpeechRecognizer
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import java.util.Locale

data class VoiceUiState(
    val isListening: Boolean = false,
    val partialText: String = "",
    val rmsDb: Float = 0f,
    val error: String? = null
)

/**
 * Native Android SpeechRecognizer hold-to-talk controller (Chinese + English mixed dictation).
 * Zero cloud API key required; binds to the device's system speech recognition service.
 */
class VoiceInputController(private val context: Context) {
    private val _state = MutableStateFlow(VoiceUiState())
    val state: StateFlow<VoiceUiState> = _state.asStateFlow()

    private var recognizer: SpeechRecognizer? = null
    private var onFinalResult: ((String) -> Unit)? = null

    fun isAvailable(): Boolean = SpeechRecognizer.isRecognitionAvailable(context)

    fun startListening(onResult: (String) -> Unit) {
        onFinalResult = onResult
        if (!isAvailable()) {
            _state.value = VoiceUiState(error = "当前设备未启用系统语音识别服务")
            return
        }
        try {
            recognizer?.destroy()
            val sr = SpeechRecognizer.createSpeechRecognizer(context)
            sr.setRecognitionListener(object : RecognitionListener {
                override fun onReadyForSpeech(params: Bundle?) {
                    _state.value = VoiceUiState(isListening = true)
                }

                override fun onBeginningOfSpeech() {}
                override fun onRmsChanged(rmsdB: Float) {
                    _state.value = _state.value.copy(rmsDb = rmsdB)
                }

                override fun onBufferReceived(buffer: ByteArray?) {}
                override fun onEndOfSpeech() {
                    _state.value = _state.value.copy(isListening = false)
                }

                override fun onError(error: Int) {
                    val partial = _state.value.partialText.trim()
                    if (partial.isNotEmpty()) {
                        onFinalResult?.invoke(partial)
                        _state.value = VoiceUiState()
                    } else {
                        val msg = when (error) {
                            SpeechRecognizer.ERROR_AUDIO -> "录音设备忙"
                            SpeechRecognizer.ERROR_INSUFFICIENT_PERMISSIONS -> "请授予麦克风权限"
                            SpeechRecognizer.ERROR_NO_MATCH -> "未听清语音内容"
                            SpeechRecognizer.ERROR_NETWORK, SpeechRecognizer.ERROR_NETWORK_TIMEOUT -> "语音服务网络超时"
                            else -> "语音识别结束 ($error)"
                        }
                        _state.value = VoiceUiState(error = msg)
                    }
                }

                override fun onResults(results: Bundle?) {
                    val text = results?.getStringArrayList(SpeechRecognizer.RESULTS_RECOGNITION)?.firstOrNull()?.trim().orEmpty()
                    val final = text.ifEmpty { _state.value.partialText.trim() }
                    _state.value = VoiceUiState()
                    if (final.isNotEmpty()) onFinalResult?.invoke(final)
                }

                override fun onPartialResults(partialResults: Bundle?) {
                    val p = partialResults?.getStringArrayList(SpeechRecognizer.RESULTS_RECOGNITION)?.firstOrNull()?.trim().orEmpty()
                    if (p.isNotEmpty()) _state.value = _state.value.copy(partialText = p)
                }

                override fun onEvent(eventType: Int, params: Bundle?) {}
            })
            val intent = Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH).apply {
                putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM)
                putExtra(RecognizerIntent.EXTRA_LANGUAGE, Locale.CHINA.toLanguageTag())
                putExtra(RecognizerIntent.EXTRA_PARTIAL_RESULTS, true)
                putExtra(RecognizerIntent.EXTRA_MAX_RESULTS, 1)
            }
            recognizer = sr
            _state.value = VoiceUiState(isListening = true)
            sr.startListening(intent)
        } catch (e: Exception) {
            _state.value = VoiceUiState(error = e.message ?: "启动语音识别失败")
        }
    }

    fun stopAndCommit() {
        try { recognizer?.stopListening() } catch (_: Exception) {}
        _state.value = _state.value.copy(isListening = false)
    }

    fun cancel() {
        try { recognizer?.cancel() } catch (_: Exception) {}
        _state.value = VoiceUiState()
    }

    fun destroy() {
        try { recognizer?.destroy() } catch (_: Exception) {}
        recognizer = null
    }
}
