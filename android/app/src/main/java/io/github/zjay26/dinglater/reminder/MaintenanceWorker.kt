package io.github.zjay26.dinglater.reminder

import android.content.Context
import androidx.work.CoroutineWorker
import androidx.work.WorkerParameters
import io.github.zjay26.dinglater.DingLaterApplication
import kotlinx.coroutines.CancellationException

class MaintenanceWorker(context: Context, params: WorkerParameters) : CoroutineWorker(context, params) {
    override suspend fun doWork(): Result = try {
        val container = (applicationContext as DingLaterApplication).container
        container.refreshReminders()
        Result.success()
    } catch (cancelled: CancellationException) {
        throw cancelled
    } catch (_: Exception) {
        Result.retry()
    }

    companion object {
        const val WORK_NAME = "dinglater_daily_maintenance"
    }
}
