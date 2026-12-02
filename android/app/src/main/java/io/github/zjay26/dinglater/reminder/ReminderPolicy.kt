package io.github.zjay26.dinglater.reminder

import io.github.zjay26.dinglater.data.SnoozedReminder
import java.time.Instant

internal fun remindersToRestore(reminders: List<SnoozedReminder>, now: Instant): List<Pair<String, Instant>> =
    reminders.mapNotNull { reminder ->
        if (reminder.expiresAt <= now.toEpochMilli() || reminder.snoozedUntil >= reminder.expiresAt) null
        else reminder.id to maxOf(now, Instant.ofEpochMilli(reminder.snoozedUntil))
    }
