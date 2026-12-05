package com.accountabilibuddy.companion

import android.app.Application
import kotlinx.coroutines.flow.update
import android.os.Build
import android.provider.Settings
import com.accountabilibuddy.companion.data.CompanionStore
import com.accountabilibuddy.companion.data.ImportException
import com.accountabilibuddy.companion.data.Importer
import com.accountabilibuddy.companion.notify.Refresher
import com.accountabilibuddy.companion.sync.DriveFolderSource
import com.accountabilibuddy.companion.sync.AlarmHistoryStore
import com.accountabilibuddy.companion.sync.NextAlarm
import com.accountabilibuddy.companion.sync.WakeAlarm
import com.accountabilibuddy.companion.sync.WakeEstimate
import com.accountabilibuddy.companion.sync.AlarmSighting
import com.accountabilibuddy.companion.sync.PhoneSyncSettingsStore
import com.accountabilibuddy.companion.sync.ReceivedDevicesStore
import com.accountabilibuddy.companion.sync.BackupOpener
import com.accountabilibuddy.companion.sync.PastKeysStore
import com.accountabilibuddy.companion.sync.RemovedDevicesStore
import com.accountabilibuddy.companion.sync.SyncCoordinator
import com.accountabilibuddy.companion.sync.SyncIdentityStore
import com.accountabilibuddy.companion.watch.WatchBridge
import com.accountabilibuddy.companion.watch.WatchLinkStore
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import androidx.glance.appwidget.updateAll
import com.accountabilibuddy.companion.sync.DayPlanFileSync
import com.accountabilibuddy.companion.sync.PcFileRemote
import com.accountabilibuddy.companion.sync.PcNoiseRemote
import com.accountabilibuddy.shared.sync.SyncAction
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.drop
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.debounce
import kotlinx.coroutines.flow.stateIn
import kotlinx.serialization.json.JsonObject
import java.io.File

// How often a waiting PC command is checked against its 10 minutes (PcFileRemote.GIVE_UP_AFTER) when no file arrives.
private const val EXPIRE_TICK_MS = 60_000L

// The lunch folder loop's step: one folder read a minute while lunch runs.
private const val LUNCH_FOLDER_TICK_MS = 60_000L

// Unlocking the phone syncs at most this often ([CompanionApp.syncOnUnlock]).
private val UNLOCK_SYNC_GAP: java.time.Duration = java.time.Duration.ofMinutes(1)

// A burst of files from the relay (a busy PC writes every few seconds) is carried on to Drive once.
private const val DRIVE_CARRY_DELAY_MS = 5_000L

/**
 * The app's single store, the sync with the other devices (ADR 22, 26, 42), the link to the watch (ADR 21), and the
 * refresh loop for the notification, widget and bedtime reminder.
 */
class CompanionApp : Application() {
    lateinit var store: CompanionStore
        private set

    /** This phone's name as the PC shows it (e.g. "Pixel 7"). */
    lateinit var deviceName: String
        private set

    /** Starts and ends the PC's sessions through the sync files (ADR 42). */
    lateinit var pcRemote: PcFileRemote
        private set

    /** Sends day plan edits through the sync files (ADR 42). */
    lateinit var planFileSync: DayPlanFileSync
        private set

    /** Sends the linked Pixel Watch its snapshot (ADR 21). */
    lateinit var watchBridge: WatchBridge
        private set

    /** Device sync (ADR 22): the group, the other devices' parts, and the files the phone carries. */
    lateinit var sync: SyncCoordinator
        private set

    /** Opens a removed device's backup with the group's key or a past key (ADR 55, 56). */
    lateinit var backupOpener: BackupOpener
        private set

    /** The sync folder another app keeps in step with Google Drive (ADR 22, way B). */
    lateinit var folderSource: DriveFolderSource
        private set

    /** Google Drive (ADR 26): the app's own Drive folder, the one the PCs use. */
    lateinit var driveSource: com.accountabilibuddy.companion.sync.DriveSyncSource
        private set
    val driveSignIn by lazy { com.accountabilibuddy.companion.sync.DriveSignIn(this) }

    /** The user's own sealed relay (ADR 46): the same files as Drive, pushed in about a second while the phone is busy. */
    lateinit var relaySource: com.accountabilibuddy.companion.sync.RelaySyncSource
        private set

    /** The phone's master switch and car pause. */
    val pause by lazy { com.accountabilibuddy.companion.pause.PauseStore(this) }

    /** ADR 68: AccountabiliBuddy (guarding) or ProductaBuddy (companion only), one synced choice for every device. */
    val guidance by lazy { com.accountabilibuddy.companion.guidance.GuidanceStore(this) }

    /** ADR 69: the settings the phone keeps per mode; they follow the mode as it switches. */
    val modeSettings by lazy { com.accountabilibuddy.companion.guidance.PhoneModeSettings(this) }

    /** Phone-run focus sessions (ADR 85, PS2a): the sealed store, the session's own trusted clock, the alarms, the controller that is their only writer. */
    val phoneSession by lazy { com.accountabilibuddy.companion.session.PhoneSessionRuntime(this) }

    /** The phone session profiles (PS2c reads them: lock scope, essentials hook, Curbox; PS3b edits them). Phone-local, never synced. */
    val phoneSessionProfiles by lazy { com.accountabilibuddy.companion.session.PhoneSessionProfiles(this) }

    /** Today's flexible lunch, the same on every device (schema v8). */
    val lunch by lazy { com.accountabilibuddy.companion.lunch.LunchStore(this) }

    /** Daily steps from Health Connect: off by default; the counts go to the user's own devices in this phone's sync file. */
    val steps by lazy { com.accountabilibuddy.companion.steps.StepsStore(this) }
    /** "Tell Autosync to sync" (off until set up): nudges the app that moves the sync folder, only for lunch ([AutosyncNudgePolicy]). */
    val autosyncNudger by lazy { com.accountabilibuddy.companion.sync.AutosyncNudger(this) }

    /** ADR 58: the phone's own calendar rules; they stay on this phone (never synced, backed up or sent to the watch). */
    val calendarRules by lazy { com.accountabilibuddy.companion.calendar.CalendarRulesStore(this) }

    /** The categories chosen by hand on this phone's own calendar events (ADR 64). */
    val eventClassifications by lazy { com.accountabilibuddy.companion.calendar.EventClassificationStore(this) }

    /** ADR 58: lays classified calendar events over the stored day plan for the guards and displays; the stored plan itself when the feature is off. */
    val calendarOverlay by lazy {
        val pcFiles = com.accountabilibuddy.companion.calendar.PcFileEventsCache()
        com.accountabilibuddy.companion.calendar.CalendarOverlay(
            rulesStore = calendarRules,
            classifications = eventClassifications,
            firstKnown = com.accountabilibuddy.companion.calendar.FirstKnownStore(File(filesDir, "companion/calendar-first-known.json")),
            reader = com.accountabilibuddy.companion.calendar.PhoneCalendarReader(this),
            sessionRunning = { now -> com.accountabilibuddy.companion.placement.PlacementSession.locking(this, now, com.accountabilibuddy.shared.session.PhoneLockArea.OTHER_SETTINGS) != null },
            pcFiles = { pcFiles.filesOf(sync.received.value) },
            countedFocus = { now, zone -> countedFocusWindows(now, zone) },
            onOwnEventsChanged = { appScope.launch { Refresher.refresh(this@CompanionApp) } },
            watch = { watchCalendar() },
        )
    }

    /**
     * The day plan the guards and displays read (ADR 58): the stored plan with classified calendar events over it, and the work a PC
     * ended early today (ADR 65). Plan editors, sync and backup keep using `document.dayPlan`. The same instance comes back while
     * neither applies.
     */
    fun effectivePlan(state: com.accountabilibuddy.companion.data.CompanionState = store.state.value): com.accountabilibuddy.companion.model.DayPlan {
        val plan = calendarOverlay.effective(state.document.dayPlan, state.sleep::fallbackNightBefore)
        val ended = workEndedToday()
        return if (ended.isEmpty()) plan else plan.copy(endedWork = ended)
    }

    /**
     * Today's work ended early by Start shutdown on a PC (ADR 65), as local windows: the newest edit for today among the received
     * files wins (an undo leaves none). Empty before sync starts, or when no PC sent any. "Today" is the PC's plan date, which runs
     * until 4:00 AM (ShutdownService.PlanDateOf).
     */
    fun workEndedToday(now: java.time.Instant = java.time.Instant.now()): List<com.accountabilibuddy.companion.model.LocalWindow> {
        if (!::sync.isInitialized) return emptyList()
        val zone = java.time.ZoneId.systemDefault()
        val today = now.atZone(zone).minusHours(4).toLocalDate()
        val received = com.accountabilibuddy.shared.sync.SyncWorkEnded.newestFor(sync.received.value.map { it.file }, today, now)
        // ADR 67: work finished on this phone counts here at once; the newest edit for today wins, as with a PC's.
        val own = phoneWorkEnded.forDate(today)
        val newest = listOfNotNull(received, own).maxByOrNull { it.editedAt } ?: return emptyList()
        return newest.windows.map { window ->
            com.accountabilibuddy.companion.model.LocalWindow(
                java.time.LocalDateTime.ofInstant(window.start, zone), java.time.LocalDateTime.ofInstant(window.end, zone),
            )
        }
    }

    private var calendarObserver: android.database.ContentObserver? = null

    /**
     * Watches Android's calendar for changes so a moved or cancelled event reaches the guards soon. Does nothing (and asks nothing) unless
     * the switch is on and the permission is already granted; safe to call again.
     */
    @Synchronized
    fun watchCalendar() {
        if (calendarObserver != null || !calendarOverlay.wantsOwnCalendar() ||
            checkSelfPermission(android.Manifest.permission.READ_CALENDAR) != android.content.pm.PackageManager.PERMISSION_GRANTED
        ) {
            return
        }

        val observer = object : android.database.ContentObserver(android.os.Handler(android.os.Looper.getMainLooper())) {
            override fun onChange(selfChange: Boolean) {
                appScope.launch { calendarOverlay.refreshOwn() }
            }
        }
        // A phone without a calendar provider throws SecurityException here; the switch persists, so this must never take the process down.
        val registered = runCatching { contentResolver.registerContentObserver(android.provider.CalendarContract.CONTENT_URI, true, observer) }.isSuccess
        if (registered) calendarObserver = observer
    }

    // The stretches the devices' sessions counted as focus, for leaving them out of a Work event's Budget credit (an open session runs to now).
    private fun countedFocusWindows(now: java.time.Instant, zone: java.time.ZoneId): List<com.accountabilibuddy.companion.model.LocalWindow> =
        focusDevices().flatMap { com.accountabilibuddy.shared.sync.GroupSessions.closeOpenPieces(it.file, it.receivedAt, now).sessions }
            .filter { !it.added }
            .map { com.accountabilibuddy.companion.model.LocalWindow(java.time.LocalDateTime.ofInstant(it.start, zone), java.time.LocalDateTime.ofInstant(it.end ?: now, zone)) }
            .filter { it.end.isAfter(it.start) }

    /** The phone's own timers and alarms (V1, never leave the phone). */
    val timers by lazy { com.accountabilibuddy.companion.timers.TimersStore(this) }

    /** A test session to try the phone's settings (Today → More options); never counted, synced or sent to the watch. */
    val testSession by lazy { com.accountabilibuddy.companion.session.TestSession(this).also { it.onChanged = ::refreshSoon } }

    /** Bedtime reminders between devices (ADR 38). */
    lateinit var reminderRelay: com.accountabilibuddy.companion.notify.ReminderRelay

    /** Syncs with Google Drive and the relay in the background, so the PCs get this phone's file and what it carries soon (a reminder dismissed here). */
    fun sendSyncFilesSoon() {
        appScope.launch { runCatching { driveSource.syncNow() } }
        relaySoon()
    }

    /**
     * PS2b (B13): this phone's file is written now by every way that is on: the sync folder, Drive and the relay (each does nothing while its switch is off;
     * the write gate still skips a file that did not change inside its heartbeat, which is 2 minutes while a phone session runs).
     */
    fun sendOwnFileNow() {
        synchronized(ownFileLock) {
            ownFilePending = true
            if (ownFileJob != null) return
            ownFileJob = appScope.launch {
                // Debounced (Q1183): a burst of state changes is one round of passes, and a change that comes during the passes gets one more round.
                while (true) {
                    kotlinx.coroutines.delay(OWN_FILE_DEBOUNCE_MS)
                    synchronized(ownFileLock) {
                        if (!ownFilePending) {
                            ownFileJob = null
                            return@launch
                        }
                        ownFilePending = false
                    }
                    runOwnFilePasses()
                }
            }
        }
    }

    /**
     * The heartbeat alarm's receiver (S3): the passes run NOW, all three at once, and this returns when they are done or after [timeoutMs], so the receiver
     * can keep the phone awake (`goAsync`) until the file is out. Anything asked for meanwhile is covered by these passes.
     */
    suspend fun sendOwnFileAndWait(timeoutMs: Long) {
        synchronized(ownFileLock) { ownFilePending = false }
        // The passes block on sockets and files that cancellation can't interrupt: the wait is a timed join on their own thread, so the receiver is held for
        // [timeoutMs] at most (V-S1); the passes go on after it.
        kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.IO) {
            com.accountabilibuddy.companion.session.PhoneSessionBoundedWait.run(timeoutMs) { kotlinx.coroutines.runBlocking { runOwnFilePasses() } }
        }
    }

    private suspend fun runOwnFilePasses() = kotlinx.coroutines.coroutineScope {
        launch { runCatching { folderSource.syncNow() } }
        launch { runCatching { driveSource.syncNow() } }
        launch { runCatching { relaySource.syncNow() } }
    }

    private val ownFileLock = Any()
    private val OWN_FILE_DEBOUNCE_MS = 1_500L
    private var ownFilePending = false
    private var ownFileJob: kotlinx.coroutines.Job? = null

    /**
     * PS2b: every device's counted sessions and this phone's own phone sessions, for everything that counts focus (Today, Stats, goals, the focus day, the
     * watch's total, the Work-event credit). Device lists, receipts and removal keep to [SyncCoordinator.allReceived]; `allReceived` is read only through
     * here or in a list, and a check scans for any other use.
     */
    fun focusDevices(all: List<com.accountabilibuddy.companion.sync.ReceivedDevice> = sync.allReceived.value): List<com.accountabilibuddy.companion.sync.ReceivedDevice> =
        com.accountabilibuddy.companion.session.PhoneSessionFiles.focusFiles(
            all, com.accountabilibuddy.companion.session.PhoneSessionFiles.ownDevice(phoneSession.controller.syncInput(), sync.deviceId, deviceName, appVersion()),
        )

    private var driveCarry: kotlinx.coroutines.Job? = null

    /** Syncs Drive once, a few seconds from now, for a burst of files that came by the relay. */
    @Synchronized
    private fun driveCarrySoon() {
        if (driveCarry?.isActive == true) {
            return
        }

        driveCarry = appScope.launch {
            kotlinx.coroutines.delay(DRIVE_CARRY_DELAY_MS)
            runCatching { driveSource.syncNow() }
        }
    }

    /** Sends the relay this phone's file now (a phone action, ADR 46); nothing happens while the relay is off. */
    private fun relaySoon() {
        appScope.launch { runCatching { relaySource.syncNow() } }
    }

    /** The noise player on the linked watch (ADR 36). */
    lateinit var noiseWatch: com.accountabilibuddy.companion.watch.NoiseWatchSync

    /** The noise player (sounds from a folder the user picks), as on the PC. */
    lateinit var noise: com.accountabilibuddy.companion.noise.NoisePlayer
        private set

    /** The other devices' noise players and the commands for them (ADR 42, 36, 92). */
    lateinit var pcNoise: PcNoiseRemote

    /** The noise commands the other devices send this phone (ADR 92). */
    lateinit var noiseInbox: com.accountabilibuddy.companion.sync.NoiseActionInbox

    /** Multipoint headphones (ADR 96): this phone's claim on them, and who plays when they are on a PC too. */
    lateinit var headphoneTakeover: com.accountabilibuddy.companion.sync.HeadphoneTakeover

    /** The app came to the front (ADR 96): headphones readable only now ("Nearby devices" just granted) get a claim. Main thread. */
    fun refreshHeadphones() {
        if (::headphoneTakeover.isInitialized) headphoneTakeover.refresh()
    }

    // When this phone's player last changed what the other devices see (ADR 92): the "at" of its file's noise, so a file written
    // again with nothing new stays the same.
    @Volatile
    private var ownNoiseShown: Pair<com.accountabilibuddy.shared.sync.SyncNoise, java.time.Instant>? = null

    /** This phone's noise player for its file (ADR 92); null until it is set up or while no sound folder is chosen. */
    private fun ownNoise(): com.accountabilibuddy.shared.sync.SyncNoise? {
        if (!::noise.isInitialized) return null
        val state = noise.state.value
        if (!state.hasFolder || state.fileCount == 0) return null
        val headphone = if (::headphoneTakeover.isInitialized) headphoneTakeover.claim.value else null
        val now = com.accountabilibuddy.shared.sync.SyncNoise(state.playing, state.title, noise.settings.value.volume / 100.0, noise.lockedOut(), java.time.Instant.EPOCH, headphone)
        val shown = ownNoiseShown
        val at = if (shown != null && shown.first == now) shown.second else java.time.Instant.now().also { ownNoiseShown = now to it }
        return now.copy(at = at)
    }

    /** "How your phone locks" (ADR 73): LockMyPhone-Extended or the built-in essentials screen. */
    val lockScreen by lazy { com.accountabilibuddy.companion.essentials.LockScreenChoice(this) }

    /** The essential apps (allowed, the essentials screen), folders, and the LockMyPhone-Extended hardcore profile. */
    val essentials by lazy { com.accountabilibuddy.companion.essentials.EssentialsStore(this) }
    /** The night's essentials (Settings → Sleep): from bedtime until the wake time. */
    val bedtimeEssentials by lazy { com.accountabilibuddy.companion.essentials.EssentialsStore(this, com.accountabilibuddy.companion.essentials.EssentialsKind.Bedtime) }

    /** The essentials list of [kind]. */
    fun essentialsOf(kind: com.accountabilibuddy.companion.essentials.EssentialsKind) =
        if (kind == com.accountabilibuddy.companion.essentials.EssentialsKind.Bedtime) bedtimeEssentials else essentials

    /** The sleep settings both ways with the PCs (ADR 35). */
    val sleepSync by lazy { com.accountabilibuddy.companion.sync.SleepSettingsSync(this, store) }

    /** The smart bedtime (ADR 34): learns tonight's bedtime from measured sleep. */
    val smartBedtime by lazy { com.accountabilibuddy.companion.engine.SmartBedtimeService(this) }

    /** Auto-backup of this phone's settings to a chosen folder. */
    val autoBackup by lazy { com.accountabilibuddy.companion.backup.AutoBackup(this) }

    /** This app's version, e.g. "0.1.99". */
    fun versionName(): String = appVersion()

    /** "I need my phone for a bit". */
    val emergency by lazy { com.accountabilibuddy.companion.nudge.EmergencyStore(this) }

    /** The on/off switch for the placement guard (Settings; off waits 10 minutes, never in a session). */
    val placementGuard by lazy { com.accountabilibuddy.companion.placement.PlacementGuard(this) }

    /** The "Phone down" screen's pocket penalty switches and its log (phase 11b; never synced). */
    val phoneDown by lazy { com.accountabilibuddy.companion.placement.PhoneDownStore(this) }

    /** Where the phone is during a PC session (phase 11b): the state and counts the sync file carries. */
    val placementStore by lazy { com.accountabilibuddy.companion.placement.PlacementStore(this) }

    /** "Need it for work" uses during a session (phase 11b); the reasons stay on the phone. */
    val workUse by lazy { com.accountabilibuddy.companion.placement.WorkUseStore(this) }

    /** What the user did here for a PC (ADR 26), until that PC acknowledges it. */
    val actions by lazy { com.accountabilibuddy.companion.sync.ActionStore(this) }

    /** Developer switch: a notification when sync reaches each device (off by default). */
    val syncReceipts by lazy { com.accountabilibuddy.companion.sync.SyncReceipts(this) }

    /**
     * SYNC1c (ADR 86): the receiver-local record behind this phone's receipts, its send log, the files the methods hold that it does not take in,
     * the rolling sync log and the troubleshooting actions. Device-local private files (allowBackup is off and no backup kind holds them), never
     * sent as they are; the log holds counts and times only.
     */
    val syncReceiptsStore by lazy { com.accountabilibuddy.companion.sync.SyncReceiptsStore(File(filesDir, "companion/sync-receipts.json")) }
    val syncSendLogStore by lazy { com.accountabilibuddy.companion.sync.SyncSendLogStore(File(filesDir, "companion/sync-sendlog.json")) }
    val syncUnreadable by lazy {
        com.accountabilibuddy.shared.sync.SyncUnreadableFiles { java.time.OffsetDateTime.ofInstant(com.accountabilibuddy.companion.guidance.TrustedTime.now(), java.time.ZoneOffset.UTC) }
    }
    val syncLog by lazy {
        com.accountabilibuddy.shared.sync.SyncLog(File(filesDir, "companion/sync.log")) { java.time.OffsetDateTime.ofInstant(com.accountabilibuddy.companion.guidance.TrustedTime.now(), java.time.ZoneOffset.UTC) }
    }
    val syncTroubleshoot by lazy {
        com.accountabilibuddy.companion.sync.SyncTroubleshoot(
            sync, { listOf(folderSource, driveSource, relaySource) }, goalHistory,
            { com.accountabilibuddy.companion.guidance.TrustedTime.now() }, { java.time.ZoneId.systemDefault() }, appVersion(),
            notes = { phoneSession.troubleshootLines() },
        )
    }

    /** Moves whenever something the troubleshooting board shows changed (a receipt, a send, an unreadable file, a file received). */
    val troubleshootVersion = kotlinx.coroutines.flow.MutableStateFlow(0)

    /** Work finished on this phone (ADR 67), written into its sync file for the PCs. */
    val phoneWorkEnded by lazy { com.accountabilibuddy.companion.sync.PhoneWorkEndedStore(this) }

    /** The shared next-session tasks and come-backs (ADR 48): items with edit times, merged with the other devices' lists. */
    val sharedLists by lazy { com.accountabilibuddy.companion.sync.SharedListsStore(this) }
    /** AR1c (ADR 87): every device's session notes, for the Archive; sealed, never logged. */
    val sessionNotes by lazy {
        com.accountabilibuddy.companion.sync.SessionNotesStore(this).also { store ->
            // A count only, never text: the stored notes could not be opened, so they are kept untouched and the store is read-only for this run.
            if (store.unreadableCount > 0) android.util.Log.w("SessionNotes", "${store.unreadableCount} stored characters could not be opened; kept unchanged, read-only for this run")
        }
    }

    /** R7.2 (ADR 76): the one task list, the source once its one-time migration ran ([com.accountabilibuddy.companion.tasks.PhoneTaskModelMigration]). */
    val taskModel by lazy { com.accountabilibuddy.companion.tasks.PhoneTaskStore(this) }

    /** Round 2 R6: this phone's goals (device-local until ADR 79; Keystore-sealed lists). Set up at start ([onCreate]). */
    val goals by lazy { com.accountabilibuddy.companion.goals.PhoneGoalStore(this) }

    /** ADR 79 (GS4): the shared goal history (month and year files on Drive and the relay), its state sealed on this phone. */
    val goalHistory by lazy {
        com.accountabilibuddy.shared.goals.GoalHistorySync(
            held = { goals.composed() },
            applySynced = { merge -> goals.applyHistory(goalPcDailyMinutes(), merge) },
            states = com.accountabilibuddy.companion.goals.PhoneGoalHistoryState(this),
            now = { java.time.OffsetDateTime.ofInstant(com.accountabilibuddy.companion.guidance.TrustedTime.now(), java.time.ZoneOffset.UTC) },
            self = { if (sync.isJoined) sync.deviceId else null },
            key = { sync.key.value?.let { com.accountabilibuddy.shared.goals.GoalHistorySync.GoalHistoryKey(it.groupId, keyFingerprint(it)) } },
            codec = com.accountabilibuddy.companion.goals.PhoneGoalHistoryCodec { sync.key.value },
            devices = {
                val removed = sync.removedDevices.value.map { it.deviceId }.toSet()
                (sync.allReceived.value.filter { it.file.device.kind != com.accountabilibuddy.shared.sync.SyncDeviceCard.KIND_WATCH }.map {
                    com.accountabilibuddy.shared.goals.GoalHistoryDeviceInfo(
                        it.file.device.deviceId, it.file.device.kind == com.accountabilibuddy.shared.sync.SyncDeviceCard.KIND_PC,
                        it.file.device.deviceId in removed, java.time.OffsetDateTime.ofInstant(it.receivedAt, java.time.ZoneOffset.UTC),
                        it.file.device.kind, it.file.device.appVersion,
                    )
                })
            },
            enabled = { sync.sharesTaskLists() && sync.isJoined },
            ready = { goals.status.value == com.accountabilibuddy.companion.goals.PhoneGoalStatus.Ready },
            // Counts only: never a name, a value or a goal.
            log = { line -> android.util.Log.i("GoalHistory", line) },
        )
    }

    // The PC's daily target (what Track time only would take away); null before any PC file arrived.
    private fun goalPcDailyMinutes(): Double? =
        com.accountabilibuddy.companion.goals.PhoneDeepWork.dailyMinutes(sync.received.value.map { it.file })?.toDouble()

    // Not the key: a short hash that tells one group's key from another's, kept in the history's state.
    private fun keyFingerprint(key: com.accountabilibuddy.shared.sync.SyncKey): String =
        java.security.MessageDigest.getInstance("SHA-256").digest("goalhist-state".toByteArray() + key.key).take(8).joinToString("") { "%02x".format(it) }

    /** Round 2 R6b3: goal reminders' and the weekly review's ringing marks (ids and times only; state, never synced or backed up). */
    val goalReminderMarks by lazy { com.accountabilibuddy.companion.goals.GoalReminderMarksStore(this) }

    /** This phone's own task categories (ADR 62). */
    val taskCategories by lazy { com.accountabilibuddy.companion.sync.TaskCategoriesStore(this) }

    /** The Tasks tab's saved filters; never synced. */
    val taskFilterPresets by lazy { com.accountabilibuddy.companion.sync.TaskFilterPresetsStore(this) }

    /** Why the user added a 4th task to the next session's list (ADR 48); stays on this phone. */
    val overLimit by lazy { com.accountabilibuddy.companion.sync.OverLimitStore(this) }

    /** Sends add/edit/reorder of a running PC session's tasks as sync actions the PC applies under its own rules (ADR 48). */
    val runningTaskEdits: com.accountabilibuddy.companion.sync.RunningTaskEdits by lazy {
        com.accountabilibuddy.companion.sync.PcFileRunningTaskEdits(pcRemote)
    }

    /** Later items and come-backs sent to a running PC session, which leave their list once the PC takes them (Tasks, ADR 48). */
    val todayHandoff by lazy {
        com.accountabilibuddy.companion.sync.TodayHandoff(
            this, sharedLists, { id -> taskModel.lists.value.tasks.firstOrNull { it.id.equals(id, ignoreCase = true) }?.task },
        ) { message -> pcRemote.tell(message) }
    }

    /** "Play when headphones connect" (Settings → Noise player). */
    val headphones by lazy { com.accountabilibuddy.companion.noise.HeadphoneStore(this) }

    /** True while a screen of the app is showing (set by the screens' view model). */
    @Volatile
    var appOnScreen: Boolean = false

    /** True while the full-screen work card is showing. */
    @Volatile
    var nudgeOnScreen: Boolean = false

    /** True while a ringing timer's or bedtime alarm's screen is up (no work card over it). */
    @Volatile
    var ringOnScreen: Boolean = false

    /** True while the essentials screen is showing (no work card over it). */
    @Volatile
    var essentialsOnScreen: Boolean = false

    /**
     * How many "Need it for work" / "Need my phone" choosers are started (each adds one in onStart and takes it off in onStop,
     * so one closing after the next came up never clears the other). Main thread only.
     */
    var chooserScreensStarted: Int = 0

    /** True while a "Need it for work" or "Need my phone" chooser is showing (the Essentials return watch never covers it). */
    val chooserOnScreen: Boolean get() = chooserScreensStarted > 0

    /** True while the "Phone down" screen is in front (it is not an app in use, and no other full-screen card opens over it). */
    @Volatile
    var phoneDownOnScreen: Boolean = false

    // Lives as long as the app; the sync work runs here.
    private val appScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)

    override fun attachBaseContext(base: android.content.Context) {
        // :shared is pure Kotlin; its relay token and certificate pin need this encoder, so it is installed before anything else runs.
        // (attachBaseContext runs before every ContentProvider and before onCreate.)
        com.accountabilibuddy.shared.sync.Base64CodecHolder.install(com.accountabilibuddy.companion.sync.AndroidBase64Codec)
        super.attachBaseContext(base)
        // "Start from scratch" (ADR 54) clears the app here, before any content provider, store or loop has opened a file.
        com.accountabilibuddy.companion.setup.StartOver.runPending(this)
    }

    override fun onCreate() {
        super.onCreate()
        store = CompanionStore(File(filesDir, "companion"))
        // The migration assistant: the version that ran before this one.
        com.accountabilibuddy.companion.setup.SetupFeatures.recordLaunch(
            this, appVersion(), getSharedPreferences("ui", MODE_PRIVATE).getBoolean("setupShown", false))
        // A setting saved here or in a backed-up preference file: auto-backup a minute later.
        store.onSettingsSaved = { autoBackup.soon() }
        autoBackup.start()
        // ADR 58: opens the calendar rules off the main thread and, only when the feature is on and allowed, starts watching the phone calendar.
        appScope.launch { watchCalendar() }
        deviceName = readDeviceName()
        // ADR 45: the Wi-Fi link's stored pairing and focus day are deleted once.
        com.accountabilibuddy.companion.sync.LinkLeftovers.deleteOnce(this)
        val removedDevices = RemovedDevicesStore(File(filesDir, "companion/sync-removed.json"))
        val pastKeys = PastKeysStore(File(filesDir, "companion/sync-past-keys.json"))
        sync = SyncCoordinator(
            SyncIdentityStore(File(filesDir, "companion/sync.json")),
            ReceivedDevicesStore(File(filesDir, "companion/sync-received.json")) { id -> removedDevices.devices.value.any { it.deviceId == id } },
            removedDevices,
            pastKeys,
            deviceName,
            appVersion(),
            PhoneSyncSettingsStore(File(filesDir, "companion/sync-settings.json")),
            // The arrival time of a file (ReceivedDevice.receivedAt) and the stamp of this phone's own file come from trusted time (PS1b review S6).
            { com.accountabilibuddy.companion.guidance.TrustedTime.now() },
        )
        // ADR 55, 56: a removed device's backup opens with the group's key or a past key.
        backupOpener = BackupOpener({ sync.key.value }, pastKeys, { sync.deviceId })
        // SYNC1c (ADR 86): what arrived by which method and what each part came to (recording never writes this phone's file), the send log, the
        // unreadable files and the log. The board redraws when any of them moves.
        sync.receipts = syncReceiptsStore
        sync.sendLog = syncSendLogStore
        sync.unreadable = syncUnreadable
        sync.syncLogger = syncLog
        val troubleshootChanged = { troubleshootVersion.update { it + 1 } }
        syncReceiptsStore.onChanged = troubleshootChanged
        syncSendLogStore.onChanged = troubleshootChanged
        syncUnreadable.onChanged = troubleshootChanged
        appScope.launch { sync.received.collect { troubleshootChanged() } }
        // A new file that came by QR code, a folder or a share goes on to the PCs through Drive and the relay soon; one
        // that came by Drive also goes to the relay, and one that came by the relay to Drive (after a pause, since a
        // busy PC's file arrives every few seconds), never back where it came from.
        sync.onCarryChanged = { method ->
            when (method) {
                com.accountabilibuddy.shared.sync.SyncDeviceCard.METHOD_DRIVE -> relaySource.syncSoon()
                com.accountabilibuddy.shared.sync.SyncDeviceCard.METHOD_RELAY -> driveCarrySoon()
                else -> {
                    appScope.launch { runCatching { driveSource.syncNow() } }
                    relaySource.syncSoon()
                }
            }
        }
        // ADR 42: starting and ending the PC's sessions and sending plan edits go through the sync files.
        pcRemote = PcFileRemote(this, actions, sync.received)
        // ADR 66: the phone's own armed end of a PC session is sent by itself when the PC's wait allows it (an alarm wakes the app),
        // and the pinned notification counts every running wait down with Cancel.
        pcRemote.onArmedChanged = {
            com.accountabilibuddy.companion.notify.RunningWaits.scheduleSend(this, pcRemote.armed.value?.sendAt)
            appScope.launch { runCatching { Refresher.refresh(this@CompanionApp) } }
        }
        pcRemote.sendArmedIfDue()
        com.accountabilibuddy.companion.notify.RunningWaits.scheduleSend(this, pcRemote.armed.value?.sendAt)
        appScope.launch {
            pcRemote.armed.collectLatest { armed ->
                if (armed != null) {
                    delay(java.time.Duration.between(java.time.Instant.now(), armed.sendAt).toMillis().coerceAtLeast(0))
                    pcRemote.sendArmedIfDue()
                }
            }
        }
        // Sync receipts (developer switch): each received file says which of this phone's files that device holds.
        appScope.launch {
            sync.received.collect { devices -> runCatching { syncReceipts.check(sync.deviceId, devices) } }
        }
        // A PC's waits (armedEnds in its file) changed: the notification's countdown follows at once.
        appScope.launch {
            sync.received
                .map { devices -> devices.flatMap { it.file.armedEnds.orEmpty() }.map { it.id to it.readyAt }.toSet() }
                .distinctUntilChanged()
                .collect { runCatching { Refresher.refresh(this@CompanionApp) } }
        }
        planFileSync = DayPlanFileSync(store, actions, pcRemote, sync.received, appScope).also { it.start() }
        // ADR 42, 36: the watch's Noise page controls a PC's noise player through the same files; ADR 92: the volume popover's
        // "Other devices" rows play or pause any other device's player.
        pcNoise = PcNoiseRemote(actions, sync.received, appScope, selfId = { sync.deviceId })
        // ADR 92: the noise commands the other devices send this phone, and this phone's player in its file.
        noiseInbox = com.accountabilibuddy.companion.sync.NoiseActionInbox(
            this, sync.received, selfId = { sync.deviceId }, selfName = { deviceName },
            player = { if (::noise.isInitialized) noise else null }, onApplied = { sendSyncFilesSoon() }, scope = appScope,
            ownClaim = { if (::headphoneTakeover.isInitialized) headphoneTakeover.claim.value else null },
        ).also { it.start() }
        sync.acks = { noiseInbox.acks() }
        sync.actionResults = { noiseInbox.results() }
        sync.noise = { ownNoise() }
        actions.onAnswered = { action, result, pc ->
            pcRemote.answered(action, result, pc)
            planFileSync.answered(action, result, pc)
            pcNoise.answered(action, result, pc)
            todayHandoff.answered(action, result, pc.file.device.name)
        }
        // ADR 40: the PC's settings (profiles, day plan, sleep, day bar, events) from its sync file.
        appScope.launch { sync.received.collect { devices -> applyPcFileSettings(devices.map { it.file }) } }
        watchBridge = WatchBridge(
            this, store, WatchLinkStore(File(filesDir, "companion/watch.json")), appScope, sync.received, sync.allReceived, focusOf = { focusDevices(it) },
            pickedPc = { pcRemote.chosenPcId.value },
            // The watch's Lunch page: today's lunch and the length setting.
            lunch = { lunch.forWatch(store.state.value.document.dayPlan, com.accountabilibuddy.companion.guidance.TrustedTime.now(), lunchDiscardAllowed()) },
            effectivePlan = { effectivePlan(it) },
            // Lunch, its length, the discard setting and the mode (the snapshot carries the current mode's setting): any change sends a snapshot.
            lunchChanges = kotlinx.coroutines.flow.combine(lunch.lunch, lunch.lengthMinutes, lunch.discardChanges, guidance.state) { taken, length, discard, mode -> listOf(taken, length, discard, mode) },
            // ADR 42: the watch's "/hello" reads the PCs' files from Drive before it answers.
            syncNow = {
                driveSource.syncNow()
                relaySource.syncNow()
            },
            // ADR 54: the watch is told, as a flag, while this phone is unlinked from its synced devices.
            phoneUnlinked = sync.unlinked.map { it != null }.stateIn(appScope, SharingStarted.Eagerly, sync.unlinked.value != null),
        )
            .also { it.start() }
        // The phone's card names its linked watch (Task 18); linking or unlinking it tells the PC at once.
        sync.companions = { watchBridge.companions() }
        sync.nextAlarm = { wakeAlarm }
        sync.smartBedtime = { smartBedtime.forSyncFile() }
        sync.wakeEstimate = { wakeEstimateForSync() }
        sync.sleepDocument = { sleepSync.document() }
        // A held sleep-mode off (10 minutes) applies when due, also after a restart.
        sleepSync.onPendingOff = ::watchSleepOff
        watchSleepOff()
        // The smart bedtime's switches used to be kept apart (ADR 34): handed to the shared sleep settings once.
        smartBedtime.store.takeOldSettings()?.let { old ->
            if (old.workdays || old.offDays) {
                sleepSync.saveEdit(store.state.value.sleep.copy(smartWorkdays = old.workdays, smartOffDays = old.offDays, minHours = old.minHours, maxHours = old.maxHours))
            }
        }
        // A newer PC's sleep settings arriving in any sync file are taken here (ADR 35).
        appScope.launch {
            sync.received.collect { devices -> if (sleepSync.applyFrom(devices)) refreshSoon() }
        }
        // Lunch is the user's: this phone's goes out in its file; one from another device is taken here.
        sync.lunch = { lunch.today(com.accountabilibuddy.companion.guidance.TrustedTime.now()) }
        // Daily steps (only while the switch is on): this phone's read goes out in its file, and a new count reaches the PCs at once.
        sync.steps = { steps.forSync() }
        steps.onChanged = {
            runCatching { com.accountabilibuddy.companion.goals.PhoneGoalDerived.refresh(this) }
            relaySoon()
            appScope.launch {
                runCatching { folderSource.syncNow() }
                driveSource.syncNow()
            }
        }
        sync.actions = { actions.pending.value }
        // A tick or a parked thought goes to the PC at once (Drive), and shows ticked here meanwhile.
        actions.onChanged = {
            relaySoon()
            appScope.launch {
                driveSource.syncNow()
                Refresher.refresh(this@CompanionApp)
            }
        }
        // R7.2 (ADR 76): the one task list takes over from the old lists once (backup first, counts must balance, marker last);
        // the old lists' screens then show its views. Its parts go out beside the old fields, other devices' parts merge in.
        taskModel.selfId = { sync.deviceId.toString() }
        taskModel.isJoined = { sync.isJoined }
        // ADR 89 / ADR 54: a removed device's device-only labels and tags count as shared, so every writer is told who was removed.
        taskModel.removedIds = { sync.removedDevices.value.map { it.deviceId.toString().lowercase() }.toSet() }
        // R7.2 review item 5 (Q599): final numbers here only when the group is known to have no PC (a file received, none a PC's).
        taskModel.numberingDevice = {
            com.accountabilibuddy.shared.tasks.TaskNumbering.groupNumberingDevice(
                sync.isJoined,
                sync.received.value.map { it.file.device.deviceId.toString() to it.file.device.kind },
                sync.deviceId.toString(),
            )
        }
        com.accountabilibuddy.companion.tasks.PhoneTaskModelMigration.runOnce(this)
        sharedLists.attach(taskModel)
        taskCategories.attach(taskModel)
        sync.taskParts = { taskModel.fileParts()?.second }
        sync.onTaskParts = { parts ->
            if (taskModel.mergeFile(parts)) appScope.launch { runCatching { Refresher.refresh(this@CompanionApp) } }
        }
        // ADR 48: the next session's tasks and the come-backs are shared lists; this phone's go out in its file, other devices' merge in.
        // A closed task list (R7.2 review item 2) sends no task lists at all, old fields included: never empty ones.
        sync.nextTasks = { if (taskModel.isClosed) null else sharedLists.nextTasksForSync() }
        sync.parked = { if (taskModel.isClosed) null else sharedLists.parkedForSync() }
        sync.later = { if (taskModel.isClosed) null else sharedLists.laterForSync() }
        // ADR 72: every task list syncs: settle records, Auto-saved, handover receipts out; the PCs' history and the rest in.
        sync.pastSettled = { sharedLists.pastSettledForSync() }
        sync.autoSaved = { if (taskModel.isClosed) null else sharedLists.autoSavedForSync() }
        sync.handoverAcks = { sharedLists.receiptsForSync() }
        sharedLists.selfId = { if (sync.isJoined) sync.deviceId.toString() else null }
        // ADR 87 (AR1c): this phone's notes go out in its file; other devices' merge in (only while "Sync task lists" is on, which the receive gate checks).
        sync.sessionNotes = { sessionNotes.forSync() }
        sessionNotes.onChanged = {
            relaySoon()
            appScope.launch {
                runCatching { folderSource.syncNow() }
                driveSource.syncNow()
            }
        }
        sync.onTaskExtras = { file ->
            val card = file.device
            val extrasChanged = sharedLists.receiveExtras(card.deviceId.toString(), card.name, card.kind == com.accountabilibuddy.shared.sync.SyncDeviceCard.KIND_PC, file.taskHistory, file.pastSettled, file.autoSaved, file.handovers)
            // After the histories and settle records, and on their own: a Keystore failure in the notes never refuses those. A file without the part leaves
            // the notes alone (an older app, a QR file); an empty list is a real "none".
            runCatching { file.sessionNotes?.let { sessionNotes.receive(it) } }
            if (extrasChanged) {
                sharedLists.onChanged()
            }
        }
        sync.categories = { if (taskModel.isClosed) null else taskCategories.forSync() }
        // Something moved between lists takes its category's current colour with it, so an old colour isn't stamped anew (ADR 62).
        sharedLists.colorOf = { name, stored ->
            com.accountabilibuddy.companion.sync.TaskCategoryColors(taskCategories.categories.value, if (sync.sharesTaskLists()) sync.received.value else emptyList(), java.time.Instant.now()).of(name, stored)
        }
        taskCategories.onChanged = {
            autoBackup.soon()
            relaySoon()
            appScope.launch { driveSource.syncNow() }
        }
        sync.onSharedLists = { nextTasks, parked, later, knowsDetails -> sharedLists.receive(nextTasks, parked, later, knowsDetails) }
        sharedLists.onChanged = {
            autoBackup.soon()
            relaySoon()
            appScope.launch {
                driveSource.syncNow()
                Refresher.refresh(this@CompanionApp)
            }
        }
        // ADR 67: "I've finished work for the day" goes out in this phone's file at once (the PCs apply it after their own delay).
        sync.workEnded = { phoneWorkEnded.latest() }
        phoneWorkEnded.onChanged = {
            relaySoon()
            appScope.launch {
                runCatching { Refresher.refresh(this@CompanionApp) }
                runCatching { folderSource.syncNow() }
                driveSource.syncNow()
            }
        }
        lunch.onChanged = {
            relaySoon()
            appScope.launch {
                // Drawn once at once ("I'm back", +5 / -5 move the pinned countdown now), and again after the syncs below.
                runCatching { Refresher.refresh(this@CompanionApp) }
                // The sync folder too: a lunch started here reaches the PCs without waiting for the next folder sync.
                runCatching { folderSource.syncNow() }
                // Our file is written: tell Autosync to move it, then read the folder again a little later for what came back.
                nudgeAfterOwnLunchChange()
                driveSource.syncNow()
                Refresher.refresh(this@CompanionApp)
            }
        }
        // While lunch runs, or while a lunch started on another device is expected: the folder is read every minute (lunch running)
        // by this loop when the pinned timeline's own loop isn't doing it; it asks nothing of a lunch-less day beyond a clock check.
        // Best effort: without the timeline's foreground service Android may freeze this process, and the tick with it.
        appScope.launch {
            while (true) {
                delay(LUNCH_FOLDER_TICK_MS)
                runCatching { lunchFolderTick() }
            }
        }
        appScope.launch {
            sync.received.collect { devices ->
                // A lunch taken from another device's file: the notification and widget now, not at the 2-second redraw below.
                val lunchTaken = devices.mapNotNull { device -> device.file.lunch?.let { lunch.receive(device.file.device.deviceId, it, com.accountabilibuddy.companion.guidance.TrustedTime.now()) } }.any { it }
                if (lunchTaken) {
                    launch { runCatching { Refresher.refresh(this@CompanionApp) } }
                }
                runCatching { com.accountabilibuddy.companion.essentials.LunchLockLift.check(this@CompanionApp, com.accountabilibuddy.companion.guidance.TrustedTime.now()) }
                // A PC session's end or break may have moved: the hold follows (ADR 73).
                runCatching { com.accountabilibuddy.companion.essentials.SessionLock.reconcile(this@CompanionApp) }
                actions.prune(devices)
                pcRemote.expire()
                pcNoise.expire()
                // The newest PC file's calendar events, when newer than what the phone has (ADR 26).
                devices.filter { it.file.device.kind == com.accountabilibuddy.shared.sync.SyncDeviceCard.KIND_PC && it.file.events != null }
                    .maxByOrNull { it.file.device.writtenAt }
                    ?.let { store.eventsFromFile(it.file.events!!, it.file.device.writtenAt) }
            }
        }
        // A PC that's off sends no file, so a waiting start, end early or noise command is also given up on a minute tick.
        appScope.launch {
            actions.pending
                .map { pending -> pending.any { it.kind in SyncAction.CONTROL_KINDS || it.kind in SyncAction.TASK_KINDS || it.kind == SyncAction.NOISE } }
                .distinctUntilChanged()
                .collectLatest { waiting ->
                    while (waiting) {
                        delay(EXPIRE_TICK_MS)
                        pcRemote.expire()
                        pcNoise.expire()
                    }
                }
        }
        // Pickups during the other devices' sessions (ADR 26): unlock times from Usage access, when allowed.
        // Unlocks while the phone was paused or in the car aren't pickups.
        sync.unlocksSince = { from ->
            val state = pause.advance()
            val reader = com.accountabilibuddy.companion.usage.PhoneUsageReader(this)
            val uses = emergency.all()
            val allowed = essentials.essentials.value
            reader.unlocks(from, java.time.Instant.now())
                ?.filterNot { com.accountabilibuddy.companion.pause.PauseRules.inQuiet(state, it) }
                // Emergency time and unlocks into an always-allowed app (a call, a text) are shown apart, not as pickups.
                ?.filterNot { unlock -> uses.any { !unlock.isBefore(it.start) && unlock.isBefore(it.end) } }
                // An unlock that showed the "Phone down" screen is a pickup whatever came next (Essentials / quick reply).
                ?.filterNot { unlock -> !phoneDown.shownFor(unlock) && reader.appAfter(unlock)?.let { (app, screen) -> allowed.isAllowed(app, screen) } == true }
        }
        // Phase 11b: where the phone is during a PC session (label, times and counts only).
        // PS2b: a session on this phone keeps the file rewritten every 2 minutes too (B13), and its sessions, `running` and stamp come from the session's own clock (B4).
        sync.inFocusSession = { placementStore.load()?.active == true || phoneSession.realSessionRunning() }
        sync.ownSessions = { phoneSession.syncPart(com.accountabilibuddy.companion.guidance.TrustedTime.now()) }
        sync.placement = {
            // Guard off: no placement in the file, so the PC sees unknown and never nags.
            val now = java.time.Instant.now()
            if (placementGuard.isOn(now)) placementStore.forSyncFile(now, workUse) else null
        }
        sync.emergencyWindows = { emergency.all().map { it.start to minOf(it.end, java.time.Instant.now()) } }
        // Linking or unlinking the watch tells the PCs through Drive at once (Task 18).
        watchBridge.onLinkChanged = { sendSyncFilesSoon() }
        folderSource = DriveFolderSource(this, sync)
        com.accountabilibuddy.companion.ui.UiPrefs.load(this)
        // Round 2 R6: the Goals screen's choices, and the goals' first run (Work and Deep work, once; nothing else).
        com.accountabilibuddy.companion.goals.GoalDisplayPrefs.load(this)
        com.accountabilibuddy.companion.goals.GoalSettingsPrefs.load(this)
        // Deep work's weekly target waits like any looser change: the mode, a running session (the check the removal lock uses) and the
        // looser-change delay are read when a change is asked or settled (round 2 R6b2). GS4 review (BLOCKER 1): set FIRST, before anything
        // can read the goals through the history (its start reads the goals, which settles a waiting change): until it is set the weekly state
        // is "unknown" and nothing waiting is applied or re-timed.
        goals.deepWork.environment = {
            // One reading of the trusted clock (ADR 70) decides the session check and the wait; the phone's own clock is never read.
            val trusted = com.accountabilibuddy.companion.guidance.TrustedTime.now()
            com.accountabilibuddy.companion.goals.PhoneWeeklyEnvironment(
                productaBuddy = guidance.state.value.mode == com.accountabilibuddy.companion.guidance.GuidanceMode.Companion,
                sessionRunning = com.accountabilibuddy.companion.placement.GuardsLock.at(this, trusted) != null,
                now = java.time.OffsetDateTime.ofInstant(trusted, java.time.ZoneId.systemDefault()),
                looserDelay = com.accountabilibuddy.companion.guidance.GuidanceStore.DELAY,
            )
        }
        // A goal, reminder or review change sets the goal reminders' alarm again at once (round 2 R6b3).
        goals.onChanged = {
            val actions = com.accountabilibuddy.companion.goals.PhoneGoalSyncWiring.afterListChange()
            for (action in actions) when (action) {
                com.accountabilibuddy.companion.goals.PhoneGoalSyncWiring.Action.AutoBackup -> autoBackup.soon()
                // ADR 79: the pruned-goal ids are kept. This hook runs inside the goal store's lock and the history takes its own lock for this
                // (a history pass holds that one while it waits for the store's), so it is posted, never run here (GS4 review, SHOULD 4).
                com.accountabilibuddy.companion.goals.PhoneGoalSyncWiring.Action.TrackPrunedGoals ->
                    appScope.launch(kotlinx.coroutines.Dispatchers.Default) { runCatching { goalHistory.trackPrunedGoals() } }
                // The change goes out in this phone's file (written only when its content changed).
                com.accountabilibuddy.companion.goals.PhoneGoalSyncWiring.Action.SendSyncFiles -> sendSyncFilesSoon()
                com.accountabilibuddy.companion.goals.PhoneGoalSyncWiring.Action.RefreshReminders ->
                    appScope.launch { runCatching { com.accountabilibuddy.companion.notify.GoalReminders.refresh(this@CompanionApp, pause.isQuiet) } }
            }
        }
        // The weekly target or its waiting change was written (an edit, Cancel's re-stamp, a change taken in): backed up and sent soon.
        goals.deepWork.onChanged = {
            for (action in com.accountabilibuddy.companion.goals.PhoneGoalSyncWiring.afterWeeklyChange()) when (action) {
                com.accountabilibuddy.companion.goals.PhoneGoalSyncWiring.Action.AutoBackup -> autoBackup.soon()
                com.accountabilibuddy.companion.goals.PhoneGoalSyncWiring.Action.SendSyncFiles -> sendSyncFilesSoon()
                else -> Unit
            }
        }
        // ADR 79 (GS4): goals sync. Every stamp is by this device (lower-case id, the empty id before the phone is in a group); a goal change
        // here goes out in this phone's file soon; the five goal parts and the year-file marker go in the file, other devices' parts merge in.
        goals.selfId = { if (sync.isJoined) sync.deviceId.toString().lowercase() else com.accountabilibuddy.shared.sync.FieldStamp.NOBODY }
        goals.deepWork.pcDailyMinutes = ::goalPcDailyMinutes
        // NG1: with no PC in the group the phone owns Deep work's daily target; a change goes the way a weekly one does (backup soon).
        com.accountabilibuddy.companion.goals.PhoneDeepWork.ownDaily = { goals.deepWorkDaily.current().minutes }
        goals.deepWorkDaily.onChanged = { autoBackup.soon() }
        goals.restoreRefusedReason = {
            val env = goals.deepWork.environment()
            if (!env.productaBuddy && env.sessionRunning) "not during a focus session." else null
        }
        sync.goalParts = { goals.partsForSync(java.time.OffsetDateTime.ofInstant(com.accountabilibuddy.companion.guidance.TrustedTime.now(), java.time.ZoneOffset.UTC)) }
        sync.goalYearsMerged = { goalHistory.marker }
        sync.onGoalParts = { file ->
            if (file.device.deviceId != sync.deviceId) {
                val changed = goals.applySynced(file.goalParts, goalPcDailyMinutes())
                if (goals.status.value == com.accountabilibuddy.companion.goals.PhoneGoalStatus.Ready) {
                    goalHistory.noteRegularFile(file.device.deviceId, file.goalYearsMerged)
                }

                if (changed) appScope.launch { runCatching { Refresher.refresh(this@CompanionApp) } }
            }
        }
        goalHistory.onMarkerChanged = { sendSyncFilesSoon() }
        // ADR 86: a goal history month file of another device that was merged goes into the receipts (an id, a month and a time only).
        goalHistory.onMonthMerged = { id, month, version -> syncReceiptsStore.recordHistory(id, month, version) }
        // What a receipt says about the parts: a closed task list or goal store refuses them, a plan question waiting is "held".
        sync.tasksReady = { taskModel.isActive && !taskModel.isClosed }
        sync.oldListsReady = { !taskModel.isClosed }
        sync.goalsReady = { goals.status.value == com.accountabilibuddy.companion.goals.PhoneGoalStatus.Ready }
        sync.dayPlanHeld = { planFileSync.conflict.value != null }
        com.accountabilibuddy.companion.goals.PhoneGoalsMigration.run(goals)
        driveSource = com.accountabilibuddy.companion.sync.DriveSyncSource(sync, driveSignIn, beforeSync = { watchBridge.refreshKnownWatches() })
        driveSource.goalHistory = goalHistory
        folderSource.goalHistory = goalHistory
        // The relay source comes first: a file the Drive loop accepts at start-up calls relaySource.syncSoon().
        relaySource = com.accountabilibuddy.companion.sync.RelaySyncSource(sync, appScope, beforeSync = { watchBridge.refreshKnownWatches() })
        relaySource.goalHistory = goalHistory
        // ADR 60: when a sync method last read successfully, for telling a PC that went quiet from a phone that can't read. The shared folder
        // is left out: it is local, so a pass "succeeds" with Wi-Fi off or Autosync paused and would make a quiet PC look off. A folder-only
        // phone therefore never calls a PC quiet: a signalled shutdown still frees the guards after 10 minutes, an unsignalled one holds.
        com.accountabilibuddy.companion.sync.PcFileControl.lastReadAt = {
            listOfNotNull(driveSource.status.value.lastSyncAt, relaySource.status.value.lastSyncAt).maxOrNull()
        }
        // ADR 54: removing a device writes the rekey file by these, and a new key clears the old group's files from them.
        sync.rekeyMethods = listOf(folderSource, driveSource, relaySource)
        sync.backgroundScope = appScope
        // Turning off the last way of syncing waits 10 minutes (prefs "syncOff", so a restart does not skip it); applied here when due.
        sync.offWait = com.accountabilibuddy.companion.sync.SyncOffWait(this).also { it.onStart = ::watchSyncOff }
        // A way that has changed since the last run (an imported settings file) starts its 10 minutes from now.
        sync.offWait?.observe(sync.settings.value, java.time.Instant.now())
        // A way counts as a way of syncing only once it has brought another device's file: Drive and the relay already on count if the phone holds a
        // file that came by them; the shared folder earns it from the start-up pass (see SyncOffWait.migrateDelivery).
        sync.offWait?.migrateDelivery(sync.settings.value, sync.received.value)
        // The ways of syncing that report a problem right now: only those may be pointed somewhere else while they are the last one that counts.
        sync.hasProblem = {
            when (it) {
                com.accountabilibuddy.companion.sync.SyncMethod.Drive -> driveSource.status.value.problem != null
                com.accountabilibuddy.companion.sync.SyncMethod.Folder -> folderSource.status.value.problem != null
                com.accountabilibuddy.companion.sync.SyncMethod.Relay -> relaySource.status.value.problem != null
            }
        }
        watchSyncOff()
        // No escape hatches (ADR 54): removing devices, leaving and erasing a removed device's data wait for a PC focus session to end.
        sync.removalLockedReason = {
            // The locks hold while a PC is off for 10 minutes mid-session (ADR 60 frees the guards, not these locks: the session resumes). Device removal and
            // leaving or changing the group are two areas of the lock seam (PS2c): a phone session in AccountabiliBuddy locks both, in ProductaBuddy neither.
            val trusted = com.accountabilibuddy.companion.guidance.TrustedTime.now()
            val lockSeam = com.accountabilibuddy.companion.placement.PlacementSession
            if (lockSeam.locking(this, trusted, com.accountabilibuddy.shared.session.PhoneLockArea.REMOVAL) != null ||
                lockSeam.locking(this, trusted, com.accountabilibuddy.shared.session.PhoneLockArea.SYNC) != null
            ) {
                "This is locked while a focus session is running."
            } else {
                null
            }
        }
        // The guard settings rest during a focus session: a "turn off" whose wait runs out then waits for the session to end. The phone's own session
        // counts in either mode (PS2c, plan check S4/S8): a pause that dropped its hold, or a mode switch that dropped its locks, would be an escape.
        pause.sessionRunning = { now -> com.accountabilibuddy.companion.placement.PlacementSession.anyRunning(this, now) }
        // ADR 68: the same for a switch to ProductaBuddy. The chosen mode goes out in this phone's file at once; another device's newer one
        // is taken (ProductaBuddy after this phone's own wait).
        guidance.sessionRunning = pause.sessionRunning
        sync.guidance = { guidance.forSync() }
        // ADR 69: the per-mode settings follow the mode in effect (UiPrefs is loaded above).
        modeSettings.resumeInterrupted()
        modeSettings.follow(guidance.state.value.mode)
        guidance.onChanged = {
            autoBackup.soon()
            val mode = guidance.state.value.mode
            val switched = runCatching { modeSettings.follow(mode) }.getOrDefault(false)
            // ADR 68: bedtime reminders ringing or shown stop here and on the watch when ProductaBuddy takes effect.
            if (switched && mode == com.accountabilibuddy.companion.guidance.GuidanceMode.Companion) {
                runCatching { com.accountabilibuddy.companion.notify.BedtimeReminders.stopAllForCompanion(this) }
            }
            runCatching { relaySoon() }
            appScope.launch {
                runCatching { Refresher.refresh(this@CompanionApp) }
                runCatching { folderSource.syncNow() }
                runCatching { driveSource.syncNow() }
            }
        }
        appScope.launch { sync.received.collect { devices -> guidance.receive(devices.map { it.file }) } }
        // An erase that could not be finished last run (a PC session was running) is retried now, and every minute while one still runs.
        // Posted, so it runs after onCreate: the session check reads services that are made further down.
        android.os.Handler(mainLooper).post { sync.applyPendingErases() }
        // Drive (ADR 26): every 30 s while a session runs or the timeline is pinned, else 15 min.
        appScope.launch { driveSource.loop { driveBusy() } }
        // The relay (ADR 46): the same pace, plus a push stream open while a session runs or the timeline is pinned.
        appScope.launch { relaySource.loop { driveBusy() } }
        noise = com.accountabilibuddy.companion.noise.NoisePlayer(this, com.accountabilibuddy.companion.noise.NoiseSettingsStore(this), appScope)
        // ADR 96: multipoint headphones play on the device that took them last; started first, so a connect has its claim before auto-play.
        headphoneTakeover = com.accountabilibuddy.companion.sync.HeadphoneTakeover(
            this, sync.key, { sync.deviceId }, sync.received, noise, pcNoise, appScope, { com.accountabilibuddy.companion.guidance.TrustedTime.now() },
        ).also { it.start() }
        com.accountabilibuddy.companion.noise.HeadphoneWatcher(
            this, headphones, noise, schedulePermits = ::headphoneScheduleAllowsNow, othersHaveThem = { headphoneTakeover.othersHaveThem() },
        ).start()
        com.accountabilibuddy.companion.noise.CallPauseWatcher(this, noise, appScope).start()
        noiseWatch = com.accountabilibuddy.companion.watch.NoiseWatchSync(this, noise, watchBridge.linkSettings, appScope, pcNoise).also { it.start() }
        // ADR 92: a change the other devices would see (play, pause, another sound, volume, the lock; ADR 96: the headphones) goes out soon.
        appScope.launch {
            kotlinx.coroutines.flow.combine(noise.state, noise.settings, headphoneTakeover.claim) { _, _, _ -> ownNoise()?.copy(at = java.time.Instant.EPOCH) }
                .distinctUntilChanged()
                .drop(1)
                .collectLatest {
                    delay(1_000)
                    sendSyncFilesSoon()
                }
        }
        reminderRelay = com.accountabilibuddy.companion.notify.ReminderRelay(this, watchBridge.linkSettings, appScope)
        sync.reminderActions = { reminderRelay.actions.value }
        sync.blockers = { com.accountabilibuddy.companion.blocks.BlockGuard.lastBlockers(this) }
        // A PC's dismiss or snooze stops the reminder here (ADR 38).
        appScope.launch {
            sync.received.collect { devices -> devices.flatMap { it.file.reminderActions.orEmpty() }.forEach(reminderRelay::received) }
        }
        // The widget's play/pause follows the player.
        noise.onChanged = {
            appScope.launch { runCatching { com.accountabilibuddy.companion.widget.TimelineWidget().updateAll(this@CompanionApp) } }
            // The timeline card's play/pause follows too.
            appScope.launch { Refresher.refresh(this@CompanionApp) }
        }
        refreshWakeAlarm()
        // The background sync follows the folder switch; a change of folder or interval syncs at once.
        appScope.launch {
            sync.settings.collect {
                refreshWakeAlarm()
                folderSource.schedule()
                folderSource.syncNow()
                if (it.driveOn) driveSource.syncNow() else driveSource.forget()
                if (it.relayOn) relaySource.syncNow() else relaySource.forget()
            }
        }
        // The header follows the devices' sessions and focus: redraw (at most every 2 s) when they change.
        appScope.launch {
            sync.received
                .debounce(2_000)
                .collect { Refresher.refresh(this@CompanionApp) }
        }
        Refresher.start(this)
        refreshOnScreenOn()
        // Timers and alarms set again at every start: a force stop or a battery manager drops the app's alarms.
        runCatching { com.accountabilibuddy.companion.timers.TimerScheduler.restore(this) }
        phoneSession.onSyncWrite = ::sendOwnFileNow
        // ADR 85: a phone session that was running when the process died (or the phone went off) is looked at now: the gap, the alarms, the lunch.
        runCatching { phoneSession.start() }
    }

    /** Android's next alarm changed (ADR 23): the wake time, the header, and this phone's file for the PCs follow. */
    fun onNextAlarmChanged() {
        refreshWakeAlarm()
        relaySoon()
        appScope.launch {
            folderSource.syncNow()
            driveSource.syncNow()
            Refresher.refresh(this@CompanionApp)
        }
    }

    // After a lunch change here: Autosync is told once (when set up), and the folder is read again about 20 s and 60 s later.
    private fun nudgeAfterOwnLunchChange() {
        if (!autosyncNudger.isReady() || !folderSource.active) {
            return
        }

        // Null: a nudge is already waiting out the 10 s gap and covers this change; else wait (maybe zero) and tell Autosync.
        val wait = autosyncNudger.policy.afterOwnChange(java.time.Instant.now()) ?: return
        appScope.launch {
            if (!wait.isZero) {
                delay(wait.toMillis())
            }

            autosyncNudger.send()
            var waited = java.time.Duration.ZERO
            for (at in com.accountabilibuddy.companion.sync.AutosyncNudgePolicy.FOLLOW_UPS) {
                delay((at - waited).toMillis())
                waited = at
                runCatching { folderSource.syncNow() }
            }
        }
    }

    /** Before a folder read: tells Autosync to sync when [AutosyncNudgePolicy] says it is due (also used by the pinned timeline's loop). */
    fun nudgeBeforeFolderRead() {
        if (!autosyncNudger.isReady() || !folderSource.active) {
            return
        }

        val now = java.time.Instant.now()
        val running = lunch.isOnLunch(now)
        if (autosyncNudger.policy.beforeFolderRead(now, running, !running && lunchListening(now))) {
            autosyncNudger.send()
        }
    }

    // Once a minute, while the shared rule says to listen (a lunch running here or in a received file, or due: LunchListening): one folder read,
    // after telling Autosync to sync when its policy says so (the pinned timeline's loop does the same read when that runs). It asks nothing
    // of a day with no lunch beyond a clock check. Best effort: without the foreground service Android may freeze this process, and the tick with it.
    private suspend fun lunchFolderTick() {
        if (!lunchListening(java.time.Instant.now()) || !folderSource.active) {
            return
        }

        if (com.accountabilibuddy.companion.notify.PinnedTimelineService.isRunning) {
            return
        }

        nudgeBeforeFolderRead()
        folderSource.syncNow()
    }

    /** A focus session the user started runs (the check the guards lock uses), on trusted time: a looser lunch setting is refused then. */
    fun lunchSessionRunning(): Boolean = com.accountabilibuddy.companion.placement.GuardsLock.at(this, com.accountabilibuddy.companion.guidance.TrustedTime.now()) != null

    /**
     * Whether Discard it is offered in the mode this phone is in (ADR 88): a waiting "on" that has waited long enough and meets no session
     * takes effect first. Read by the ✕ question, the watch's snapshot and the settings switch.
     */
    fun lunchDiscardAllowed(): Boolean {
        lunch.settleDiscard(com.accountabilibuddy.companion.guidance.TrustedTime.now(), lunchSessionRunning())
        return lunch.discardAllowed(guidance.isCompanion)
    }

    /** True while this phone listens fast for a lunch: running here or in a received file, or due on a workday ([com.accountabilibuddy.shared.sync.LunchListening]). */
    fun lunchListening(now: java.time.Instant): Boolean {
        val plan = store.state.value.document.dayPlan
        val local = java.time.LocalDateTime.ofInstant(now, java.time.ZoneId.systemDefault())
        val date = local.toLocalDate()
        val planned = listOfNotNull(
            plan.flexibleBreakOn(date)?.let { com.accountabilibuddy.shared.sync.LunchWindow(it.window.start, it.window.end) },
            plan.fixedLunchOn(date)?.let { com.accountabilibuddy.shared.sync.LunchWindow(it.window.start, it.window.end) },
        )
        return com.accountabilibuddy.shared.sync.LunchListening.isListening(
            now, local, lunch.today(now), sync.received.value.map { it.file.lunch }, planned, plan.isWorkday(date),
        )
    }

    // A session runs somewhere (a device's file from the last 12 hours), the timeline is pinned, or a PC's answer to a
    // start, end early or plan edit is awaited (ADR 42).
    private fun driveBusy(): Boolean {
        if (com.accountabilibuddy.companion.notify.PinnedTimelineService.isRunning) {
            return true
        }

        // PS2b: a session on this phone keeps Drive and the relay at their busy pace, so its file is written at least every 5 minutes (B13).
        if (phoneSession.realSessionRunning()) {
            return true
        }

        // ADR 92: while this phone's noise plays (another device may ask it to pause) and for 10 minutes after a noise command arrived.
        if ((::noise.isInitialized && noise.state.value.playing) || (::noiseInbox.isInitialized && noiseInbox.recentlyCommanded())) {
            return true
        }

        // A request to a PC counts for the 10 minutes it is worth answering (PcFileRemote.expire), a noise command too; a plan edit may wait for days.
        val now = java.time.Instant.now()
        // A takeover pause (ADR 96) is worth only 2 minutes, so the pace relaxes once only an expired one was waiting ([PcNoiseRemote.worthWaitingFor]).
        if (actions.pending.value.any { action ->
                when {
                    action.kind == SyncAction.NOISE -> ::pcNoise.isInitialized && pcNoise.worthWaitingFor(action, now)
                    else -> (action.kind in SyncAction.CONTROL_KINDS || action.kind in SyncAction.TASK_KINDS || action.kind == SyncAction.DAY_PLAN_EDIT) &&
                        java.time.Duration.between(action.at, now) <= PcFileRemote.GIVE_UP_AFTER
                }
            }) {
            return true
        }

        if (inWorkPartOrLunchExpected(now)) {
            return true
        }

        return sync.received.value.any { device ->
            java.time.Duration.between(device.file.device.writtenAt, now) <= java.time.Duration.ofHours(12) &&
                (device.file.running != null || device.file.sessions.any { it.end == null })
        }
    }

    /** Screen on and an unlock this close together refresh once. */
    private val SCREEN_REFRESH_GAP_MS = 2_000L

    // "Play when headphones connect" → "Only at certain times": true when the schedule allows auto-play right now.
    private fun headphoneScheduleAllowsNow(): Boolean {
        val state = store.state.value
        val now = java.time.LocalDateTime.now()
        val focus = com.accountabilibuddy.companion.notify.HeaderSource.focus(this, now)
        return com.accountabilibuddy.companion.noise.HeadphoneSchedule.allowsNow(
            headphones.settings.value, effectivePlan(state), now,
            com.accountabilibuddy.companion.engine.DayWorkWindows.focusedToday(focus, now, java.time.ZoneId.systemDefault()),
            state.sleep::fallbackNightBefore,
        )
    }

    // Today's work parts, and lunch: running here or in any received file, or about to come (1 hour before the plan's flexible break or
    // fixed lunch until its end). Lunch is started on any device, so the phone must hear of it (and be heard) within about 30 seconds,
    // not 15 minutes, but only then: never all night. The rule is shared code (LunchListening, the PC's twin is the same).
    private fun inWorkPartOrLunchExpected(now: java.time.Instant): Boolean {
        val state = store.state.value
        val local = java.time.LocalDateTime.ofInstant(now, java.time.ZoneId.systemDefault())
        if (lunchListening(now)) {
            return true
        }

        // The guards' own view of the day (a Budget day's windows included), not the plan's raw parts.
        return com.accountabilibuddy.companion.engine.DayWorkWindows
            .partAt(effectivePlan(state), local, nightFallback = state.sleep::fallbackNightBefore)?.category?.behavior?.isWork == true
    }

    /**
     * The screen coming on or an unlock redraws the notices (Pre-Work, Work time) and cards at once, so one left from a
     * part that ended while the phone slept is gone before it's seen. The pinned timeline service already does this
     * while it runs, so this one stands aside then (the refresher's lock keeps them one at a time anyway). Screen on and an unlock
     * usually come together: one within [SCREEN_REFRESH_GAP_MS] of the last is skipped.
     */
    private fun refreshOnScreenOn() {
        val receiver = object : android.content.BroadcastReceiver() {
            private var lastAt = 0L

            override fun onReceive(context: android.content.Context, intent: android.content.Intent) {
                if (com.accountabilibuddy.companion.notify.PinnedTimelineService.isRunning) return
                if (intent.action == android.content.Intent.ACTION_USER_PRESENT) {
                    // As the pinned service does while it runs: without it (its card off, or Android refused its start) an unlock
                    // during a session still lands on the essentials screen or Phone down and re-sends the LockMyPhone-Extended hold.
                    com.accountabilibuddy.companion.essentials.EssentialsLaunch.onUnlock(applicationContext)
                    syncOnUnlock()
                }
                val at = android.os.SystemClock.elapsedRealtime()
                if (lastAt != 0L && at - lastAt < SCREEN_REFRESH_GAP_MS) return
                lastAt = at
                refreshSoon()
            }
        }
        val filter = android.content.IntentFilter(android.content.Intent.ACTION_SCREEN_ON).apply {
            addAction(android.content.Intent.ACTION_USER_PRESENT)
        }
        // Exported: SystemUI sends USER_PRESENT and isn't the system user (as in the pinned service). Both are protected broadcasts.
        androidx.core.content.ContextCompat.registerReceiver(this, receiver, filter, androidx.core.content.ContextCompat.RECEIVER_EXPORTED)
    }

    private var lastUnlockSyncAt = java.time.Instant.EPOCH

    /**
     * The phone was unlocked (USER_PRESENT): one sync of every network method, so what changed on the other devices while
     * it was in a pocket shows at once. At most once a minute.
     */
    @Synchronized
    fun syncOnUnlock() {
        val now = java.time.Instant.now()
        if (java.time.Duration.between(lastUnlockSyncAt, now) < UNLOCK_SYNC_GAP) {
            return
        }

        lastUnlockSyncAt = now
        appScope.launch { runCatching { folderSource.syncNow() } }
        appScope.launch { runCatching { driveSource.syncNow() } }
        relaySoon()
    }

    /** The alarms seen as next (for learning the wake-up alarm app). */
    val alarmHistory by lazy { AlarmHistoryStore(java.io.File(filesDir, "companion/alarms.json")) }

    /** The wake-up alarm now ([WakeAlarm]): the pinned or learned app's next alarm; null when there's none. */
    @Volatile
    var wakeAlarm: java.time.Instant? = null
        private set

    /** The app learned as the wake-up alarm, for the Devices tab; null until two mornings show it. */
    @Volatile
    var learnedAlarmApp: String? = null
        private set

    /**
     * The phone's wake time follows its wake-up alarm while "Next alarm as wake time" is on (ADR 23): Android's next
     * alarm is remembered with the app that set it, the wake-up app is pinned or learned from mornings in the sleep
     * plan, and calendar apps never count.
     */
    fun refreshWakeAlarm() {
        val zone = java.time.ZoneId.systemDefault()
        val now = java.time.Instant.now()
        val next = NextAlarm.read(this)
        val history = next?.let { WakeAlarm.remember(alarmHistory.history, it) } ?: alarmHistory.history
        if (history != alarmHistory.history) {
            alarmHistory.save(history)
        }

        val state = store.state.value
        // The plan's nights without the alarm or the estimate, so neither moves the window it's learned from.
        val plan = state.sleep.copy(alarm = null, wakeEstimates = emptyMap()).toSchedule(state.document.dayPlan)
        learnedAlarmApp = WakeAlarm.learned(history) { at ->
            WakeAlarm.inMorningWindow(java.time.LocalDateTime.ofInstant(at, zone), plan::night)
        }
        val settings = sync.settings.value
        wakeAlarm = WakeAlarm.choose(next, history, settings.alarmApp, learnedAlarmApp, now)
        store.setPhoneAlarm(wakeAlarm?.takeIf { settings.alarmOn }?.let { java.time.LocalDateTime.ofInstant(it, zone) })
        // The estimate (ADR 40) only while the next alarm is the wake time, like the alarm itself.
        if (settings.alarmOn) {
            refreshWakeEstimate(history, settings.alarmApp ?: learnedAlarmApp, plan, now, zone)
        } else {
            store.setWakeEstimates(emptyMap())
        }
    }

    // ADR 40: the wake-up app's past alarms in the morning window, else Health Connect's measured wake times.
    private fun refreshWakeEstimate(
        history: List<AlarmSighting>,
        app: String?,
        plan: com.accountabilibuddy.companion.engine.SleepSchedule,
        now: java.time.Instant,
        zone: java.time.ZoneId,
    ) {
        val state = store.state.value
        val alarms = if (app == null) emptyList() else history
            .filter { it.app == app && !it.at.isAfter(now) }
            .map { java.time.LocalDateTime.ofInstant(it.at, zone) }
            .filter { WakeAlarm.inMorningWindow(it, plan::night) }
        val measuredWakes = state.slept.map { it.end }.filter { it.isBefore(java.time.LocalDateTime.ofInstant(now, zone)) }
        val dayPlan = state.document.dayPlan
        store.setWakeEstimates(WakeEstimate.of(alarms, measuredWakes) { morning ->
            com.accountabilibuddy.companion.engine.SmartBedtime.kindOf(morning, dayPlan::isWorkdayByWeek)
        })
    }

    /** The estimated wake times in use (ADR 40) in the sync file's shape; null when there's none. */
    private fun wakeEstimateForSync(): com.accountabilibuddy.shared.sync.SyncWakeEstimate? {
        val estimates = store.state.value.sleep.wakeEstimates
        if (estimates.isEmpty() || !sync.settings.value.alarmOn) return null
        return com.accountabilibuddy.shared.sync.SyncWakeEstimate(
            estimates[com.accountabilibuddy.companion.engine.NightKind.Workday]?.let(WakeEstimate::format),
            estimates[com.accountabilibuddy.companion.engine.NightKind.OffDay]?.let(WakeEstimate::format),
        )
    }

    /** Hands the PC the phone's file now, through Drive, from the app's own scope (the placement detector, on its way out). */
    fun syncPlacementNow() {
        sendSyncFilesSoon()
    }

    /** A work use started or ended (phase 11b): the PC hears at once (Drive), and the notice and detector follow. */
    fun workUseChanged() {
        relaySoon()
        appScope.launch {
            runCatching { driveSource.syncNow() }
            Refresher.refresh(this@CompanionApp)
        }
    }

    private var syncOffWatch: kotlinx.coroutines.Job? = null

    /**
     * Applies a held turn-off of the last way of syncing when its wait is over and no focus session runs (retried every 30 s then; a wait that
     * ends in a session applies after it). When the wait comes due it syncs once first: the methods poll every 15 minutes, so a session that
     * started during the wait may not be known yet, and letting go of the way that would show it must not hide it. One watcher at a time; it
     * ends when nothing is pending. A restart starts it again from the saved time.
     */
    fun watchSyncOff() {
        syncOffWatch?.cancel()
        syncOffWatch = appScope.launch {
            while (true) {
                val pending = sync.offWait?.pending?.value ?: break
                val wait = java.time.Duration.between(java.time.Instant.now(), pending.at).toMillis().coerceIn(1_000L, 30_000L)
                delay(wait)
                if (!java.time.Instant.now().isBefore(pending.at) && sync.removalLockedReason() == null) {
                    // A failed sync is no reason to wait longer (the same as having no network).
                    runCatching { folderSource.syncNow() }
                    runCatching { driveSource.syncNow() }
                    runCatching { relaySource.syncNow() }
                }
                sync.applyPendingSyncOff()
            }
        }
    }

    private var sleepOffWatch: kotlinx.coroutines.Job? = null

    /**
     * Applies a pending sleep-mode off when its wait is over (and no session runs: it is retried every 30 s then).
     * One watcher at a time; it ends when nothing is pending. A restart starts it again from the saved time.
     */
    fun watchSleepOff() {
        sleepOffWatch?.cancel()
        sleepOffWatch = appScope.launch {
            while (true) {
                val due = sleepSync.pendingOffAt() ?: break
                val wait = java.time.Duration.between(com.accountabilibuddy.companion.guidance.TrustedTime.now(), due).toMillis().coerceIn(1_000L, 30_000L)
                delay(wait)
                if (sleepSync.applyPendingOffIfDue()) {
                    Refresher.refresh(this@CompanionApp)
                }
            }
        }
    }

    /** Redraws the notification, widget and nudges soon (after the full-screen card closes, a setting changes). */
    fun refreshSoon() {
        appScope.launch { Refresher.refresh(this@CompanionApp) }
    }

    /**
     * The header's refresh: reads the sync folder, Drive and the relay (which also hand over this phone's file), then redraws.
     * [onDone] gets what to say: who was reached, or that nobody was and why ([com.accountabilibuddy.companion.sync.SyncReachText]),
     * as a short line for a toast and the full line for Devices & sync.
     */
    fun refreshNow(onDone: (com.accountabilibuddy.companion.sync.SyncReachText.Report) -> Unit) {
        appScope.launch {
            val started = java.time.Instant.now()
            val problems = listOfNotNull(
                runCatching { folderSource.syncNow() }.exceptionOrNull()?.let { "sync folder: ${it.message}" },
                runCatching { driveSource.syncNow() }.exceptionOrNull()?.let { "Drive: ${it.message}" },
                runCatching { relaySource.syncNow() }.exceptionOrNull()?.let { "relay: ${it.message}" },
            )
            Refresher.refresh(this@CompanionApp)
            val zone = java.time.ZoneId.systemDefault()
            val now = java.time.Instant.now()
            val at = com.accountabilibuddy.companion.sync.SyncReachText.clock(now, zone)
            val reach = com.accountabilibuddy.companion.sync.SyncReachText
            val report = when {
                problems.isNotEmpty() -> "Couldn't finish: ${problems.joinToString("; ")}".let { com.accountabilibuddy.companion.sync.SyncReachText.Report(it, it) }
                !sync.isJoined -> "Up to date · refreshed $at".let { com.accountabilibuddy.companion.sync.SyncReachText.Report(it, it) }
                else -> {
                    // A way that is on and did not finish a pass that began now didn't send. A damaged file read still finishes a pass.
                    val settings = sync.settings.value
                    val failed = reach.failedSends(
                        settings,
                        mapOf(
                            com.accountabilibuddy.companion.sync.SyncMethod.Folder to folderSource.status.value.lastSyncAt,
                            com.accountabilibuddy.companion.sync.SyncMethod.Drive to driveSource.status.value.lastSyncAt,
                            com.accountabilibuddy.companion.sync.SyncMethod.Relay to relaySource.status.value.lastSyncAt,
                        ),
                        started,
                    )
                    val others = sync.received.value
                    com.accountabilibuddy.companion.sync.SyncReachText.Report(
                        reach.syncNowShort(settings, others, failed, started),
                        reach.syncNowLine(settings, others, failed, started, now, zone),
                        settings,
                    )
                }
            }
            kotlinx.coroutines.withContext(kotlinx.coroutines.Dispatchers.Main) { onDone(report) }
        }
    }

    /** The PC's profiles, sleep, day bar and events (L2): kept like an import, then the card and widget redraw. */
    private fun applyPcFileSettings(files: List<com.accountabilibuddy.shared.sync.SyncFile>) {
        val prefs = getSharedPreferences("pcFiles", MODE_PRIVATE)
        val name = prefs.getString("pcName", null)
        val file = com.accountabilibuddy.companion.sync.PcFileSettings.choose(files, name) ?: return
        val content = com.accountabilibuddy.companion.sync.PcFileSettings.content(file) ?: return
        val fingerprint = com.accountabilibuddy.companion.sync.PcFileSettings.fingerprint(content)
        if (prefs.getString("applied", null) == fingerprint) return
        if (applyPcSettings(content, file.device.name)) {
            prefs.edit().putString("applied", fingerprint).putString("pcName", file.device.name).apply()
        }
    }

    private fun applyPcSettings(content: JsonObject, pcName: String): Boolean {
        val data = try {
            Importer.fromPcFile(content, pcName)
        } catch (e: ImportException) {
            return false
        }

        store.import(data)
        appScope.launch { Refresher.refresh(this@CompanionApp) }
        return true
    }

    /** E.g. "Fabian's Pixel 7" (the name set in Android's settings), else the model; the debug build adds " (debug)" (CP1a). */
    private fun readDeviceName(): String =
        com.accountabilibuddy.companion.sync.DefaultDeviceName.of(
            Settings.Global.getString(contentResolver, Settings.Global.DEVICE_NAME), Build.MODEL, packageName,
        )

    internal fun appVersion(): String =
        runCatching { packageManager.getPackageInfo(packageName, 0).versionName }.getOrNull() ?: "?"

}
