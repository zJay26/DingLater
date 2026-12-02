package io.github.zjay26.dinglater.data

import androidx.room.Dao
import androidx.room.AutoMigration
import androidx.room.Database
import androidx.room.Entity
import androidx.room.Index
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.RoomDatabase
import androidx.room.Transaction
import kotlinx.coroutines.flow.Flow

@Entity(
    tableName = "messages",
    indices = [
        Index(value = ["fingerprint"], unique = true),
        Index(value = ["state", "capturedAt"]),
        Index(value = ["messageAt"])
    ]
)
data class MessageEntity(
    @PrimaryKey val id: String,
    val fingerprint: String,
    val capturedAt: Long,
    val messageAt: Long?,
    val expiresAt: Long,
    val updatedAt: Long,
    val state: String,
    val snoozedUntil: Long?,
    val quality: String,
    val sourcePackage: String,
    val sourceIdentity: ByteArray,
    val dingTalkVersion: String,
    val conversationIsGroup: Boolean?,
    val conversation: ByteArray,
    val sender: ByteArray,
    val body: ByteArray
)

data class SnoozedReminder(val id: String, val snoozedUntil: Long, val expiresAt: Long)

data class SavedFingerprint(val fingerprint: String, val sourceIdentity: ByteArray)

data class EncryptedReminderPreview(val conversation: ByteArray, val body: ByteArray)

private const val DUE_REMINDER =
    "id = :id AND state = 'SNOOZED' AND snoozedUntil <= :now AND expiresAt > :now AND capturedAt > :captureCutoff"

@Dao
interface MessageDao {
    @Query("SELECT * FROM messages ORDER BY capturedAt DESC")
    fun observeAll(): Flow<List<MessageEntity>>

    @Query("SELECT * FROM messages WHERE id = :id LIMIT 1")
    suspend fun get(id: String): MessageEntity?

    @Query("SELECT id FROM messages WHERE :state IS NULL OR state = :state")
    suspend fun listIds(state: String?): List<String>

    @Insert(onConflict = OnConflictStrategy.IGNORE)
    suspend fun insert(entity: MessageEntity): Long

    @Query("SELECT EXISTS(SELECT 1 FROM messages WHERE fingerprint = :fingerprint)")
    suspend fun hasFingerprint(fingerprint: String): Boolean

    @Query("SELECT fingerprint, sourceIdentity FROM messages WHERE messageAt = :time AND sourcePackage = :source AND quality = 'MESSAGING_STYLE'")
    suspend fun messagingFingerprintsAt(source: String, time: Long): List<SavedFingerprint>

    @Query("UPDATE messages SET state = :state, snoozedUntil = :snoozedUntil, updatedAt = :updatedAt WHERE id = :id")
    suspend fun updateState(id: String, state: String, snoozedUntil: Long?, updatedAt: Long): Int

    @Query("UPDATE messages SET state = 'SNOOZED', snoozedUntil = :dueAt, updatedAt = :now WHERE id = :id AND :dueAt < expiresAt")
    suspend fun snooze(id: String, dueAt: Long, now: Long): Int

    @Query("UPDATE messages SET state = :nextState, snoozedUntil = NULL, updatedAt = :updatedAt WHERE state = :currentState")
    suspend fun updateAllByState(currentState: String, nextState: String, updatedAt: Long): Int

    @Query("DELETE FROM messages WHERE id = :id")
    suspend fun delete(id: String): Int

    @Query("DELETE FROM messages WHERE state = :state")
    suspend fun deleteByState(state: String): Int

    @Query("DELETE FROM messages")
    suspend fun deleteAll()

    @Query("DELETE FROM messages WHERE expiresAt <= :now")
    suspend fun deleteExpired(now: Long): Int

    @Query("SELECT conversation, body FROM messages WHERE " + DUE_REMINDER)
    suspend fun duePreview(id: String, now: Long, captureCutoff: Long): EncryptedReminderPreview?

    @Query("UPDATE messages SET state = 'INBOX', snoozedUntil = NULL, updatedAt = :now WHERE " + DUE_REMINDER)
    suspend fun releaseDue(id: String, now: Long, captureCutoff: Long): Int

    @Query("SELECT id, snoozedUntil, expiresAt FROM messages WHERE state = 'SNOOZED' AND snoozedUntil IS NOT NULL ORDER BY snoozedUntil")
    suspend fun listSnoozed(): List<SnoozedReminder>

    @Query("UPDATE messages SET expiresAt = capturedAt + :retentionMillis WHERE expiresAt != capturedAt + :retentionMillis")
    suspend fun updateRetention(retentionMillis: Long)

    @Query("SELECT id FROM messages WHERE expiresAt <= :now OR (state = 'SNOOZED' AND snoozedUntil >= expiresAt)")
    suspend fun listInvalidReminderIds(now: Long): List<String>

    @Query("UPDATE messages SET state = 'INBOX', snoozedUntil = NULL, updatedAt = :now WHERE state = 'SNOOZED' AND snoozedUntil >= expiresAt")
    suspend fun releaseInvalidReminders(now: Long)

    @Transaction
    suspend fun applyRetention(retentionMillis: Long, now: Long): List<String> {
        updateRetention(retentionMillis)
        val cancelled = listInvalidReminderIds(now)
        deleteExpired(now)
        releaseInvalidReminders(now)
        return cancelled
    }
}

@Database(
    entities = [MessageEntity::class], version = 2, exportSchema = true,
    autoMigrations = [AutoMigration(from = 1, to = 2)]
)
abstract class DingLaterDatabase : RoomDatabase() {
    abstract fun messages(): MessageDao
}
