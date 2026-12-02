package io.github.zjay26.dinglater.data

import androidx.room.testing.MigrationTestHelper
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class MigrationSchemaInstrumentedTest {
    @get:Rule
    val helper = MigrationTestHelper(
        InstrumentationRegistry.getInstrumentation(),
        DingLaterDatabase::class.java
    )

    @Test
    fun versionOneRowsSurviveTheReminderAndDeduplicationUpdate() {
        helper.createDatabase("migration-schema-test", 1).use { db ->
            db.execSQL("""INSERT INTO messages VALUES ('saved','fp',1,1,200,2,'SNOOZED',100,'BIG_TEXT','pkg',X'01','v',0,X'02',X'03',X'04')""")
        }
        helper.runMigrationsAndValidate("migration-schema-test", 2, true).use { db ->
            db.query("SELECT snoozedUntil, hex(body) FROM messages WHERE id='saved'").use { rows ->
                org.junit.Assert.assertTrue(rows.moveToFirst())
                org.junit.Assert.assertEquals(100L, rows.getLong(0))
                org.junit.Assert.assertEquals("04", rows.getString(1))
            }
        }
    }
}
