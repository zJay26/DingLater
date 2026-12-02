package io.github.zjay26.dinglater.reminder

import io.github.zjay26.dinglater.data.SnoozedReminder
import org.junit.Assert.assertEquals
import org.junit.Test
import java.time.Instant

class ReminderPolicyTest {
    @Test
    fun `restore keeps future alarms and delivers overdue reminders still within retention`() {
        val reminders = listOf(
            SnoozedReminder("future", 150, 200),
            SnoozedReminder("overdue", 90, 200),
            SnoozedReminder("expired", 80, 100),
            SnoozedReminder("invalid", 200, 200)
        )
        val now = Instant.ofEpochMilli(100)
        assertEquals(
            listOf("future" to Instant.ofEpochMilli(150), "overdue" to now),
            remindersToRestore(reminders, now)
        )
    }
}
