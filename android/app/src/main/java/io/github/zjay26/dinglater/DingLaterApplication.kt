package io.github.zjay26.dinglater

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import androidx.room.Room
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import io.github.zjay26.dinglater.data.AppPreferences
import io.github.zjay26.dinglater.data.DingLaterDatabase
import io.github.zjay26.dinglater.data.MessageRepository
import io.github.zjay26.dinglater.reminder.MaintenanceWorker
import io.github.zjay26.dinglater.reminder.ReminderScheduler
import io.github.zjay26.dinglater.security.FingerprintService
import io.github.zjay26.dinglater.security.SecretBox
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.util.concurrent.TimeUnit

class DingLaterApplication : Application() {
    lateinit var container: AppContainer
        private set

    override fun onCreate() {
        super.onCreate()
        val database = Room.databaseBuilder(this, DingLaterDatabase::class.java, "dinglater.db")
            .build()
        val preferences = AppPreferences(this)
        val secretBox = SecretBox()
        val fingerprints = FingerprintService()
        val repository = MessageRepository(database.messages(), secretBox, fingerprints)
        container = AppContainer(
            preferences = preferences,
            repository = repository,
            reminders = ReminderScheduler(this),
            secretBox = secretBox,
            fingerprints = fingerprints
        )
        createReminderChannel()
        WorkManager.getInstance(this).enqueueUniquePeriodicWork(
            MaintenanceWorker.WORK_NAME,
            ExistingPeriodicWorkPolicy.KEEP,
            PeriodicWorkRequestBuilder<MaintenanceWorker>(24, TimeUnit.HOURS).build()
        )
    }

    private fun createReminderChannel() {
        val channel = NotificationChannel(
            REMINDER_CHANNEL_ID,
            getString(R.string.reminder_channel_name),
            NotificationManager.IMPORTANCE_DEFAULT
        ).apply { description = getString(R.string.reminder_channel_description) }
        getSystemService(NotificationManager::class.java).createNotificationChannel(channel)
    }

    companion object {
        const val REMINDER_CHANNEL_ID = "dinglater_reminders"
    }
}

class AppContainer(
    val preferences: AppPreferences,
    val repository: MessageRepository,
    val reminders: ReminderScheduler,
    val secretBox: SecretBox,
    val fingerprints: FingerprintService
) {
    // Capture, key reset and alarm delivery share the same database and Android services.
    private val messageLock = Mutex()

    suspend fun <T> withMessageLock(action: suspend () -> T): T = withContext(Dispatchers.IO) {
        messageLock.withLock { action() }
    }

    suspend fun refreshReminders(retentionDays: Int? = null) = withMessageLock {
        if (retentionDays != null) preferences.setRetentionDays(retentionDays)
        val days = retentionDays ?: preferences.currentSettings().retentionDays
        repository.applyRetention(days).forEach(reminders::cancel)
        reminders.reschedule(repository.listSnoozed())
    }
}
