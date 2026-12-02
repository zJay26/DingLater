package io.github.zjay26.dinglater.reminder

import android.Manifest
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import io.github.zjay26.dinglater.AppContainer
import io.github.zjay26.dinglater.DingLaterApplication
import io.github.zjay26.dinglater.MainActivity
import io.github.zjay26.dinglater.R
import io.github.zjay26.dinglater.security.LocalKeyUnavailableException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

class ReminderReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val messageId = intent.getStringExtra(ReminderScheduler.EXTRA_MESSAGE_ID) ?: return
        val pending = goAsync()
        CoroutineScope(Dispatchers.IO).launch {
            try {
                val container = (context.applicationContext as DingLaterApplication).container
                container.withMessageLock {
                    try {
                        deliver(context, container, messageId)
                    } catch (_: LocalKeyUnavailableException) {
                        container.preferences.setCaptureKeyFaulted(true)
                    }
                }
            } catch (exception: Exception) {
                android.util.Log.w("DingLater", "无法投递提醒（${exception.javaClass.simpleName}）")
            } finally {
                pending.finish()
            }
        }
    }

    private suspend fun deliver(context: Context, container: AppContainer, messageId: String) {
        val settings = container.preferences.currentSettings()
        val canNotify = Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED
        val message = container.repository.releaseDue(messageId, settings.retentionDays, canNotify && settings.showReminderPreview) ?: return
        if (canNotify) {
            val openApp = PendingIntent.getActivity(
                context,
                0,
                Intent(context, MainActivity::class.java)
                    .setData(ReminderScheduler.messageUri(message.id))
                    .putExtra(ReminderScheduler.EXTRA_MESSAGE_ID, message.id)
                    .addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP),
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            val notification = NotificationCompat.Builder(context, DingLaterApplication.REMINDER_CHANNEL_ID)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(message.conversation?.let { "该回复了 · $it" } ?: "DingLater 提醒")
                .setContentText(message.body ?: "打开 DingLater 查看")
                .setContentIntent(openApp)
                .setAutoCancel(true)
                .setCategory(NotificationCompat.CATEGORY_REMINDER)
                .apply {
                    message.body?.let { setStyle(NotificationCompat.BigTextStyle().bigText(it)) }
                }
                .build()
            NotificationManagerCompat.from(context).notify(message.id, 0, notification)
        }
    }
}
