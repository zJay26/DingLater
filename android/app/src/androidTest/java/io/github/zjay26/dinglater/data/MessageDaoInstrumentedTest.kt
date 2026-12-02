package io.github.zjay26.dinglater.data

import android.content.Context
import androidx.room.Room
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import io.github.zjay26.dinglater.security.FingerprintService
import io.github.zjay26.dinglater.security.SecretBox
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import java.time.Instant

@RunWith(AndroidJUnit4::class)
class MessageDaoInstrumentedTest {
    private lateinit var database: DingLaterDatabase
    private lateinit var dao: MessageDao

    @Before
    fun setUp() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        database = Room.inMemoryDatabaseBuilder(context, DingLaterDatabase::class.java)
            .allowMainThreadQueries()
            .build()
        dao = database.messages()
    }

    @After
    fun tearDown() = database.close()

    @Test
    fun stateTransitionsRetentionCleanupAndDuplicateProtection() = runBlocking {
        assertTrue(dao.insert(entity("one", "fingerprint-one", state = "INBOX", expiresAt = 200)) >= 0)
        assertEquals(-1L, dao.insert(entity("duplicate", "fingerprint-one", state = "INBOX", expiresAt = 300)))

        dao.updateState("one", "SNOOZED", 150, 120)
        assertEquals("SNOOZED", dao.get("one")?.state)
        assertEquals(0, dao.releaseDue("one", 149, 0))
        assertEquals(1, dao.releaseDue("one", 150, 0))
        assertEquals(0, dao.releaseDue("one", 150, 0))
        assertEquals("INBOX", dao.get("one")?.state)

        dao.updateRetention(50)
        assertEquals(150L, dao.get("one")?.expiresAt)
        assertEquals(1, dao.deleteExpired(150))
        assertTrue(dao.observeAll().first().isEmpty())
    }

    @Test
    fun shorterRetentionReleasesImpossibleRemindersAndExpiredAlarmsCannotClaimMessages() = runBlocking {
        dao.insert(entity("one", "first", "INBOX", 400))
        dao.insert(entity("two", "second", "INBOX", 400))
        assertEquals(0, dao.snooze("one", 400, 110))
        assertEquals(1, dao.snooze("one", 200, 110))
        assertEquals(1, dao.snooze("two", 140, 110))
        assertEquals(0, dao.releaseDue("one", 200, 100))
        assertEquals(listOf("one"), dao.applyRetention(100, 150))
        assertEquals("INBOX", dao.get("one")?.state)
        assertEquals("SNOOZED", dao.get("two")?.state)
        assertEquals(0, dao.releaseDue("two", 200, 0))
        assertTrue(dao.applyRetention(100, 200).toSet() == setOf("one", "two"))
        assertTrue(dao.listIds(null).isEmpty())
    }

    @Test
    fun unreadablePreviewCanStillBeDeliveredWithoutOpeningMessageContent() = runBlocking {
        val repository = MessageRepository(dao, SecretBox(), FingerprintService())
        dao.insert(entity("one", "first", "INBOX", 400))
        dao.snooze("one", 150, 110)
        val now = Instant.ofEpochMilli(151)
        val box = SecretBox()
        dao.insert(entity("good", "second", "INBOX", 400).copy(conversation = box.encrypt("会话"),
            sender = box.encrypt("人"), body = box.encrypt("正文"), sourceIdentity = box.encrypt("source")))
        assertEquals(listOf("good"), repository.observeAll().first().map { it.id })
        assertNull(repository.get("one"))
        assertEquals(DueReminder("one"), repository.releaseDue("one", 1, includePreview = true, now = now))
        assertNull(repository.releaseDue("one", 1, includePreview = false, now = now))
    }

    private fun entity(id: String, fingerprint: String, state: String, expiresAt: Long) = MessageEntity(
        id = id,
        fingerprint = fingerprint,
        capturedAt = 100,
        messageAt = 100,
        expiresAt = expiresAt,
        updatedAt = 100,
        state = state,
        snoozedUntil = null,
        quality = "BIG_TEXT",
        sourcePackage = "com.alibaba.android.rimet",
        sourceIdentity = byteArrayOf(1),
        dingTalkVersion = "test",
        conversationIsGroup = false,
        conversation = byteArrayOf(2),
        sender = byteArrayOf(3),
        body = byteArrayOf(4)
    )
}
