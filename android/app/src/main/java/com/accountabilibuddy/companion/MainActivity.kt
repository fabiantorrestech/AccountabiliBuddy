package com.accountabilibuddy.companion

import android.Manifest
import android.annotation.SuppressLint
import android.appwidget.AppWidgetManager
import android.content.ActivityNotFoundException
import android.content.ComponentName
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import android.os.SystemClock
import androidx.health.connect.client.HealthConnectClient
import androidx.health.connect.client.PermissionController
import com.accountabilibuddy.companion.health.StepsReader
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import com.accountabilibuddy.companion.ui.setAbContent
import kotlinx.coroutines.launch
import com.accountabilibuddy.companion.notify.TimelineNotifier
import com.accountabilibuddy.companion.sync.JoinLink
import com.accountabilibuddy.companion.sync.SyncShare
import com.accountabilibuddy.companion.ui.CompanionTheme
import com.accountabilibuddy.companion.ui.CompanionViewModel
import com.accountabilibuddy.companion.ui.MainScreen
import com.accountabilibuddy.companion.ui.shell.AppNav
import com.accountabilibuddy.companion.widget.TimelineWidgetReceiver

// Play services (the watch link, ADR 21) brings an old androidx.fragment, which lint takes as this activity's; but this
// is a ComponentActivity, not a FragmentActivity, so the old Fragment bug with activity results can't happen here.
@SuppressLint("InvalidFragmentVersionForActivityResult")
class MainActivity : ComponentActivity() {
    private val viewModel: CompanionViewModel by viewModels()

    private val pickFile = registerForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        uri?.let { viewModel.import(it) }
    }

    private val healthPermission = registerForActivityResult(PermissionController.createRequestPermissionResultContract()) {
        viewModel.onHealthPermissionResult()
    }

    // Daily steps: the switch in Settings > Your day asks for the steps permission only when it is turned on.
    private val stepsPermission = registerForActivityResult(PermissionController.createRequestPermissionResultContract()) { granted ->
        viewModel.onStepsPermissionResult()
        // After more than two declines Health Connect no longer shows the request: it returns at once, unchanged. Then its own
        // settings are where the user can allow steps.
        val quick = SystemClock.elapsedRealtime() - stepsAskedAt < QUICK_ANSWER_MS
        if (quick && !granted.containsAll(StepsReader(this).permissions)) openHealthConnectSettings()
    }

    private var stepsAskedAt = 0L

    private fun openHealthConnectSettings() {
        try {
            startActivity(Intent(HealthConnectClient.ACTION_HEALTH_CONNECT_SETTINGS))
        } catch (e: ActivityNotFoundException) {
            viewModel.message.value = "Open Health Connect from your phone's settings and allow steps for this app."
        }
    }

    private val curboxPermission = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        viewModel.refreshCurbox()
    }

    private val notificationPermission = registerForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (!granted) {
            viewModel.message.value = "Without notification permission the timeline can't show in the notification shade."
        }
        viewModel.refreshOutside()
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.STARTED) {
                val steps = (application as CompanionApp).steps
                steps.permissionRequests.collect {
                    if (steps.isAvailable()) {
                        stepsAskedAt = SystemClock.elapsedRealtime()
                        stepsPermission.launch(steps.permissionsToRequest())
                    } else {
                        // The switch stays on; the card says Health Connect isn't available.
                        viewModel.refreshSteps(force = true)
                    }
                }
            }
        }
        setAbContent {
            CompanionTheme {
                MainScreen(
                    viewModel = viewModel,
                    onPickFile = { pickFile.launch(arrayOf("*/*")) },
                    onConnectHealth = { healthPermission.launch(viewModel.healthPermissions) },
                    onTimelineNotification = { on ->
                        viewModel.setTimelineNotification(on)
                        if (on) {
                            askForNotifications()
                        }
                    },
                    onAddWidget = ::pinWidget,
                    onAllowUsage = ::openUsageAccess,
                    onConnectCurbox = ::connectCurbox,
                )
            }
        }

        if (viewModel.state.value.timelineNotificationOn) {
            askForNotifications()
        }

        if (savedInstanceState == null) {
            handleLink(intent)
        }
    }

    /** A QR code or a shared file opened the app again while it was open. */
    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        handleLink(intent)
    }

    /**
     * What opened the app: the PC's link code for device sync ("join"), one of its sync QR codes ("sync"), or sync
     * files (*.absync) opened or shared with the app (ADR 22).
     */
    private fun handleLink(intent: Intent?) {
        intent ?: return
        // A route to open (`--es ab.open settings/devices`): the shell navigates to it and does nothing else.
        intent.getStringExtra(AppNav.EXTRA_OPEN)?.let { viewModel.openRequest.value = it }
        // The pinned notification's "End lunch" (ADR 88): shows the question; it only asks, nothing is changed by opening it.
        if (intent.getBooleanExtra(com.accountabilibuddy.companion.lunch.LunchStore.EXTRA_ASK_END, false)) viewModel.lunchAsk.value = true
        // LockMyPhone-Extended's "Edit in Accountabilibuddy" (its ADR 0012): the essentials of the profile it was on.
        if (intent.action == ACTION_EDIT_ESSENTIALS) {
            viewModel.openRequest.value = if (intent.getStringExtra("slot") == "bedtime") "settings/sleep#bedtime-essentials" else "settings/guards#essentials"
        }
        val data = intent.data
        when {
            data?.scheme == SCHEME && data.host == JoinLink.HOST ->
                JoinLink.parse(data.toString())?.let(viewModel::offerJoin) ?: viewModel.showMessage("That link code isn't complete.")
            data?.scheme == SCHEME && data.host == SYNC_HOST -> viewModel.scanSyncCode(data.toString())
            else -> SyncShare.urisIn(intent).takeIf { it.isNotEmpty() }?.let(viewModel::openSyncFiles)
        }
    }

    override fun onStart() {
        super.onStart()
        viewModel.onStart()
    }

    override fun onResume() {
        super.onResume()
        // In front, the app may start the service that pins the card.
        viewModel.refreshOutside()
        // Back from the permission dialog or Settings: "Nearby devices" may now let the headphones be read (ADR 96).
        (application as CompanionApp).refreshHeadphones()
    }

    override fun onStop() {
        viewModel.onStop()
        super.onStop()
    }

    /** Usage access is a special permission: the user turns it on in Settings. */
    private fun openUsageAccess() {
        val intent = Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS).setData(Uri.fromParts("package", packageName, null))
        try {
            startActivity(intent)
        } catch (e: ActivityNotFoundException) {
            startActivity(Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS))
        }
    }

    private fun connectCurbox() {
        val curboxPackage = viewModel.curboxClient.findPackage() ?: return
        curboxPermission.launch(viewModel.curboxClient.permissionIntent(curboxPackage))
    }

    /** Asks the launcher to place the timeline widget (it shows its own confirmation). */
    private fun pinWidget() {
        val widgets = AppWidgetManager.getInstance(this)
        if (!widgets.isRequestPinAppWidgetSupported) {
            viewModel.message.value = "This home screen can't add widgets from an app. Long-press the home screen, then Widgets."
            return
        }

        widgets.requestPinAppWidget(ComponentName(this, TimelineWidgetReceiver::class.java), null, null)
    }

    private fun askForNotifications() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU && !TimelineNotifier.canPost(this)) {
            notificationPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }

    private companion object {
        /** The host of the PC's sync QR codes ([com.accountabilibuddy.shared.sync.SyncQr.LINK_START]). */
        const val SCHEME = "accountabilibuddy"
        const val ACTION_EDIT_ESSENTIALS = "com.accountabilibuddy.companion.action.EDIT_ESSENTIALS"
        const val SYNC_HOST = "sync"

        /** A permission request answered this fast (ms) was not shown: Health Connect stopped asking after repeated declines. */
        const val QUICK_ANSWER_MS = 700L
    }
}
