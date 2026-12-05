package com.accountabilibuddy.companion.noise

import android.content.Context
import android.media.AudioAttributes
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import android.speech.tts.Voice
import java.util.Locale

/**
 * "Say the headphones' name first" (item 40): says "Noise on <name>" on the headphones that just connected, then hands over to
 * the noise player. Offline voices only: a voice that needs the network, or isn't installed, is never used; with none, nothing
 * is said. Speaks only once Android's media sound goes to those headphones. The text-to-speech engine is made for each
 * announcement and shut down right after, so nothing stays bound. [then] always runs (done, failed, or timed out), unless
 * [cancel] stops it first (the headphones went). Main thread.
 */
class HeadphoneAnnouncer(context: Context) {
    private val context = context.applicationContext
    private val audio = context.getSystemService(AudioManager::class.java)
    private val handler = Handler(Looper.getMainLooper())
    private var current: Announcement? = null

    /** Says "Noise on [name]" once [device] carries the media sound, then runs [then]. Replaces one still going (its [then] is dropped). */
    fun announce(device: AudioDeviceInfo, name: String, then: () -> Unit) {
        current?.drop()
        current = Announcement(device, name.trim().take(MAX_NAME_LENGTH), then).also { it.waitForRoute(0L) }
    }

    /** The headphones with this Android device id went: stops their announcement without running its [then]. */
    fun cancel(deviceId: Int) {
        current?.takeIf { it.device.id == deviceId }?.drop()
    }

    private inner class Announcement(val device: AudioDeviceInfo, val name: String, private val then: () -> Unit) {
        private var tts: TextToSpeech? = null
        private var over = false
        private val timeout = Runnable { finish() }

        // Android moves media sound to new headphones a moment after they appear: looks again a few times, then gives up on speaking.
        fun waitForRoute(waited: Long) {
            if (over) return
            when {
                routedToDevice() -> speak()
                waited >= ROUTE_WAIT_MILLIS || !stillConnected() -> finish()
                else -> handler.postDelayed({ waitForRoute(waited + ROUTE_STEP_MILLIS) }, ROUTE_STEP_MILLIS)
            }
        }

        private fun speak() {
            handler.postDelayed(timeout, INIT_TIMEOUT_MILLIS)
            tts = try {
                TextToSpeech(context) { status -> handler.post { onReady(status) } }
            } catch (e: RuntimeException) {
                null
            }
            if (tts == null) finish()
        }

        private fun onReady(status: Int) {
            val engine = tts
            if (over || engine == null) return
            if (status != TextToSpeech.SUCCESS) return finish()

            val voice = offlineVoice(engine) ?: return finish()
            if (engine.setVoice(voice) != TextToSpeech.SUCCESS || engine.voice?.let(::isOffline) != true) return finish()

            engine.setAudioAttributes(
                AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build(),
            )
            engine.setOnUtteranceProgressListener(object : UtteranceProgressListener() {
                override fun onStart(utteranceId: String?) = Unit

                override fun onDone(utteranceId: String?) {
                    handler.post { finish() }
                }

                @Deprecated("Deprecated in Java")
                override fun onError(utteranceId: String?) {
                    handler.post { finish() }
                }

                override fun onError(utteranceId: String?, errorCode: Int) {
                    handler.post { finish() }
                }

                override fun onStop(utteranceId: String?, interrupted: Boolean) {
                    handler.post { finish() }
                }
            })
            // Also asks engines that read the older parameters for their offline synthesis.
            val params = Bundle().apply { putString(TextToSpeech.Engine.KEY_FEATURE_EMBEDDED_SYNTHESIS, "true") }
            handler.removeCallbacks(timeout)
            handler.postDelayed(timeout, SPEAK_TIMEOUT_MILLIS)
            if (engine.speak("Noise on $name", TextToSpeech.QUEUE_FLUSH, params, UTTERANCE_ID) != TextToSpeech.SUCCESS) {
                finish()
            }
        }

        // Done, failed or timed out: the engine goes, then the noise starts.
        fun finish() {
            if (over) return
            close()
            then()
        }

        // The headphones went (or another announcement replaced this one): the engine goes, nothing plays.
        fun drop() {
            if (over) return
            close()
        }

        private fun close() {
            over = true
            handler.removeCallbacks(timeout)
            tts?.let { engine ->
                runCatching { engine.stop() }
                runCatching { engine.shutdown() }
            }
            tts = null
            if (current === this) current = null
        }

        private fun stillConnected(): Boolean =
            runCatching { audio.getDevices(AudioManager.GET_DEVICES_OUTPUTS).any { it.id == device.id } }.getOrDefault(false)

        // Android 13 and later tell where media sound goes; before that, headphones still connected after the settle get it.
        private fun routedToDevice(): Boolean {
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) return stillConnected()
            val media = AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).build()
            return runCatching { audio.getAudioDevicesForAttributes(media).any(::isThisDevice) }.getOrDefault(false)
        }

        private fun isThisDevice(route: AudioDeviceInfo): Boolean =
            route.id == device.id || (route.type == device.type && device.address.isNotBlank() && route.address.equals(device.address, ignoreCase = true))
    }

    companion object {
        private const val UTTERANCE_ID = "headphoneName"
        private const val MAX_NAME_LENGTH = 60
        private const val ROUTE_STEP_MILLIS = 300L
        private const val ROUTE_WAIT_MILLIS = 3_000L
        private const val INIT_TIMEOUT_MILLIS = 3_000L
        private const val SPEAK_TIMEOUT_MILLIS = 4_000L
        private const val CHECK_TIMEOUT_MILLIS = 8_000L

        /**
         * Tells [onResult] (main thread) whether this phone has an offline voice to say the name with, for Settings; null when the
         * engine didn't answer within [timeoutMillis] (a cold start can be slow): unknown, not "none".
         */
        fun checkOfflineVoice(context: Context, timeoutMillis: Long = CHECK_TIMEOUT_MILLIS, onResult: (Boolean?) -> Unit) {
            val handler = Handler(Looper.getMainLooper())
            var engine: TextToSpeech? = null
            var answered = false
            fun answer(found: Boolean?) {
                if (answered) return
                answered = true
                handler.removeCallbacksAndMessages(CHECK_TOKEN)
                engine?.let { runCatching { it.shutdown() } }
                engine = null
                onResult(found)
            }
            handler.postAtTime({ answer(null) }, CHECK_TOKEN, android.os.SystemClock.uptimeMillis() + timeoutMillis)
            engine = try {
                TextToSpeech(context.applicationContext) { status ->
                    handler.post { answer(status == TextToSpeech.SUCCESS && engine?.let(::offlineVoice) != null) }
                }
            } catch (e: RuntimeException) {
                null
            }
            if (engine == null) answer(false)
        }

        private val CHECK_TOKEN = Any()

        /** An installed voice that never needs the network: English first (the phrase is English), the phone's own country first, best quality first. */
        private fun offlineVoice(engine: TextToSpeech): Voice? {
            val voices = runCatching { engine.voices }.getOrNull().orEmpty().filter(::isOffline)
            val country = Locale.getDefault().country
            return voices.sortedWith(
                compareByDescending<Voice> { it.locale.language == Locale.ENGLISH.language }
                    .thenByDescending { it.locale.country == country }
                    .thenByDescending { it.quality }
                    .thenBy { it.latency },
            ).firstOrNull()
        }

        private fun isOffline(voice: Voice): Boolean {
            val features = voice.features.orEmpty()
            return !voice.isNetworkConnectionRequired &&
                TextToSpeech.Engine.KEY_FEATURE_NOT_INSTALLED !in features &&
                TextToSpeech.Engine.KEY_FEATURE_NETWORK_SYNTHESIS !in features
        }
    }
}
