package io.github.zjay26.dinglater.reminder

import android.app.AlarmManager
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.net.Uri
import io.github.zjay26.dinglater.data.SnoozedReminder
import java.time.Instant

class ReminderScheduler(private val context: Context) {
    private val alarms = context.getSystemService(AlarmManager::class.java)
    private val notifications = context.getSystemService(NotificationManager::class.java)

    fun schedule(messageId: String, dueAt: Instant) {
        cancelLegacyAlarm(messageId)
        val intent = reminderIntent(messageId).setData(messageUri(messageId))
        alarms.setAndAllowWhileIdle(
            AlarmManager.RTC_WAKEUP,
            dueAt.toEpochMilli(),
            PendingIntent.getBroadcast(context, 0, intent, PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
        )
    }

    fun cancel(messageId: String) {
        val intent = reminderIntent(messageId).setData(messageUri(messageId))
        existingAlarm(0, intent)?.let(alarms::cancel)
        cancelLegacyAlarm(messageId)
        notifications.cancel(messageId, 0)
        notifications.cancel(messageId.hashCode())
    }

    fun reschedule(messages: List<SnoozedReminder>) {
        remindersToRestore(messages, Instant.now()).forEach { (messageId, dueAt) -> schedule(messageId, dueAt) }
    }

    private fun cancelLegacyAlarm(messageId: String) {
        existingAlarm(messageId.hashCode(), reminderIntent(messageId))?.let(alarms::cancel)
    }

    private fun reminderIntent(messageId: String) = Intent(context, ReminderReceiver::class.java)
        .setAction(ACTION_REMIND)
        .putExtra(EXTRA_MESSAGE_ID, messageId)

    private fun existingAlarm(code: Int, intent: Intent): PendingIntent? = PendingIntent.getBroadcast(
        context, code, intent, PendingIntent.FLAG_NO_CREATE or PendingIntent.FLAG_IMMUTABLE
    )

    companion object {
        internal fun messageUri(id: String): Uri = Uri.fromParts("dinglater", id, null)
        const val ACTION_REMIND = "io.github.zjay26.dinglater.REMIND"
        const val EXTRA_MESSAGE_ID = "message_id"
    }
}
