package io.github.zjay26.dinglater

import android.Manifest
import android.app.NotificationManager
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.core.content.ContextCompat
import io.github.zjay26.dinglater.reminder.ReminderScheduler
import io.github.zjay26.dinglater.ui.DingLaterApp
import io.github.zjay26.dinglater.ui.DingLaterTheme

class MainActivity : ComponentActivity() {
    private val viewModel by viewModels<MainViewModel> { MainViewModel.Factory(application) }
    private var requestedMessageId by mutableStateOf<String?>(null)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        requestedMessageId = (savedInstanceState ?: intent.extras)?.getString(ReminderScheduler.EXTRA_MESSAGE_ID)
        setContent {
            DingLaterTheme {
                val context = LocalContext.current
                val notificationPermission = rememberLauncherForActivityResult(
                    ActivityResultContracts.RequestPermission()
                ) { viewModel.refreshSystemState() }
                DingLaterApp(
                    viewModel = viewModel,
                    requestedMessageId = requestedMessageId,
                    consumeMessageRequest = {
                        requestedMessageId = null
                        intent.removeExtra(ReminderScheduler.EXTRA_MESSAGE_ID)
                    },
                    openNotificationAccess = {
                        context.startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS))
                    },
                    requestReminderPermission = {
                        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
                            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                        ) {
                            notificationPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
                        }
                    },
                    openReminderSettings = {
                        val enabled = getSystemService(NotificationManager::class.java).areNotificationsEnabled()
                        val settings = if (enabled) Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS else Settings.ACTION_APP_NOTIFICATION_SETTINGS
                        context.startActivity(Intent(settings).apply {
                            putExtra(Settings.EXTRA_APP_PACKAGE, packageName)
                            if (enabled) putExtra(Settings.EXTRA_CHANNEL_ID, DingLaterApplication.REMINDER_CHANNEL_ID)
                        })
                    }
                )
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        requestedMessageId = intent.getStringExtra(ReminderScheduler.EXTRA_MESSAGE_ID)
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        outState.putString(ReminderScheduler.EXTRA_MESSAGE_ID, requestedMessageId)
    }

    override fun onResume() {
        super.onResume()
        viewModel.refreshSystemState()
    }
}
