package com.accountabilibuddy.companion.sync

import android.content.Context
import android.media.AudioDeviceCallback
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.os.Build
import android.os.Handler
import android.os.Looper
import com.accountabilibuddy.companion.noise.NoisePlayer
import com.accountabilibuddy.companion.pause.CarReceiver
import com.accountabilibuddy.shared.sync.HeadphoneHandover
import com.accountabilibuddy.shared.sync.SyncHeadphone
import com.accountabilibuddy.shared.sync.SyncHeadphoneId
import com.accountabilibuddy.shared.sync.SyncKey
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import java.time.Duration
import java.time.Instant
import java.util.UUID

/**
 * Multipoint headphones (ADR 96, amends ADR 92): headphones connected to this phone and a PC at once play on one device only, the one that
 * took them last. This phone's [claim] (which Bluetooth headphones, as a keyed hash of their address, and when it took them: they connected,
 * or it was asked to play) goes in its file's `noise.headphone`. Whenever this phone plays, or another device's file arrives:
 * - another device playing on the same headphones with a newer claim ([HeadphoneHandover.beaten]) makes this phone pause;
 * - one playing on them with an older claim is sent a takeover pause through [PcNoiseRemote.takeOver].
 * Auto-play on connect asks [othersHaveThem] first. Only a real connect or a play that starts takes the headphones: outputs already there
 * when it starts (or when "Nearby devices" is granted later, [refresh]) count as taken long ago, and headphones back within a minute (a
 * Bluetooth blip, Android switching the active device) keep the time they were taken, so neither can steal them from the device in use.
 * Needs Android 9 or later and "Nearby devices" for the address; without them there is no claim and the player works as before. Main thread.
 */
class HeadphoneTakeover(
    context: Context,
    private val key: StateFlow<SyncKey?>,
    private val selfId: () -> UUID,
    private val received: StateFlow<List<ReceivedDevice>>,
    private val player: NoisePlayer,
    private val remote: PcNoiseRemote,
    private val scope: CoroutineScope,
    private val now: () -> Instant,
) {
    private val context = context.applicationContext
    private val audio = context.getSystemService(AudioManager::class.java)
    private val handler = Handler(Looper.getMainLooper())

    // The Bluetooth outputs connected now, by Android's device id: their address and when this phone took them.
    private val connected = mutableMapOf<Int, Taken>()

    // Headphones gone in the last minute, by address: when they were taken and when they went, so a quick return keeps the old time.
    private val recentlyGone = mutableMapOf<String, Gone>()
    private val _claim = MutableStateFlow<SyncHeadphone?>(null)

    /** This phone's claim on the Bluetooth headphones it is on, for its file; null without them, without the address, or out of a group. */
    val claim: StateFlow<SyncHeadphone?> = _claim.asStateFlow()

    private val callback = object : AudioDeviceCallback() {
        override fun onAudioDevicesAdded(addedDevices: Array<out AudioDeviceInfo>) {
            // Android reports the outputs already connected right after registering: those are old, not a connect.
            val at = if (registered) now() else LONG_AGO
            addedDevices.forEach { device -> add(device, at) }
            recompute()
        }

        override fun onAudioDevicesRemoved(removedDevices: Array<out AudioDeviceInfo>) {
            removedDevices.forEach { remove(it.id) }
            recompute()
        }
    }

    // False until the callback's first report of the outputs already there has run.
    private var registered = false

    /** Starts watching. */
    fun start() {
        audio.registerAudioDeviceCallback(callback, handler)
        // Posted after the callback's first report (same looper), so that report counts as already connected.
        handler.post {
            registered = true
            refresh()
        }
        player.onPlayStarted = ::played
        scope.launch(Dispatchers.Main) { key.collect { recompute() } }
        scope.launch(Dispatchers.Main) {
            combine(received, player.state.map { it.playing }.distinctUntilChanged(), _claim) { _, _, _ -> }
                .collect { runCatching { check() } }
        }
    }

    /**
     * Reads the outputs again (the app came to the front; "Nearby devices" may have been granted since): ones this phone didn't know count as
     * taken long ago, ones gone are forgotten. Never moves a known output's time.
     */
    fun refresh() {
        val outputs = runCatching { audio.getDevices(AudioManager.GET_DEVICES_OUTPUTS).toList() }.getOrDefault(emptyList())
        val ids = outputs.map { it.id }.toSet()
        connected.keys.filter { it !in ids }.forEach(::remove)
        outputs.filter { it.id !in connected }.forEach { add(it, LONG_AGO) }
        recompute()
    }

    /** True when another device plays on the headphones of this phone's claim and keeps them by the rule: auto-play skips. */
    fun othersHaveThem(): Boolean {
        val own = _claim.value ?: return false
        return HeadphoneHandover.beaten(selfId(), own, received.value.map { it.file }, now())
    }

    // A play (the user's, a connect's or another device's command) takes the newest headphones from now on.
    private fun played() {
        val newest = connected.entries.maxByOrNull { it.value.at } ?: return
        val at = now()
        connected.replaceAll { _, taken -> if (taken.address == newest.value.address) taken.copy(at = at) else taken }
        recompute()
    }

    // Only while playing: a newer claim elsewhere pauses this phone; an older one playing elsewhere is asked to pause.
    private fun check() {
        val own = _claim.value ?: return
        if (!player.state.value.playing) {
            return
        }

        val files = received.value.map { it.file }
        val self = selfId()
        val time = now()
        if (HeadphoneHandover.beaten(self, own, files, time)) {
            player.pause()
            return
        }

        HeadphoneHandover.losers(self, own, files, time).forEach { remote.takeOver(it, own) }
    }

    // [at] for a new connect; headphones back within a minute, or still there under another id, keep the time they were taken.
    private fun add(device: AudioDeviceInfo, at: Instant) {
        val address = addressOf(device) ?: return
        val time = now()
        recentlyGone.entries.removeAll { Duration.between(it.value.goneAt, time) > RETURN_WINDOW }
        val taken = connected.values.firstOrNull { it.address == address }?.at
            ?: recentlyGone.remove(address)?.at
            ?: at
        connected[device.id] = Taken(address, taken)
    }

    private fun remove(id: Int) {
        val taken = connected.remove(id) ?: return
        if (connected.values.none { it.address == taken.address }) {
            recentlyGone[taken.address] = Gone(taken.at, now())
        }
    }

    private fun recompute() {
        val newest = connected.values.maxByOrNull { it.at }
        val groupKey = key.value
        val next = if (newest == null || groupKey == null) {
            null
        } else {
            SyncHeadphoneId.of(groupKey.key, newest.address)?.let { SyncHeadphone(it, newest.at) }
        }
        if (next != _claim.value) {
            _claim.value = next
        }
    }

    // A Bluetooth headphone output's address, as "AA:BB:CC:DD:EE:FF"; null for other outputs, before Android 9 or without "Nearby devices".
    private fun addressOf(device: AudioDeviceInfo): String? {
        if (!device.isSink || !isBluetoothHeadphones(device) || Build.VERSION.SDK_INT < Build.VERSION_CODES.P || !CarReceiver.canReadBluetooth(context)) {
            return null
        }

        return runCatching { SyncHeadphoneId.normalize(device.address) }.getOrNull()
    }

    private fun isBluetoothHeadphones(device: AudioDeviceInfo): Boolean =
        device.type == AudioDeviceInfo.TYPE_BLUETOOTH_A2DP ||
            (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && device.type == AudioDeviceInfo.TYPE_BLE_HEADSET)

    private data class Taken(val address: String, val at: Instant)

    private data class Gone(val at: Instant, val goneAt: Instant)

    private companion object {
        /** Headphones already connected when this phone first sees them: never newer than a real connect elsewhere. */
        val LONG_AGO: Instant = Instant.EPOCH

        /** Headphones back this soon keep the time they were taken. */
        val RETURN_WINDOW: Duration = Duration.ofSeconds(60)
    }
}
