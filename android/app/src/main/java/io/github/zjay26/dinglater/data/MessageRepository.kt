package io.github.zjay26.dinglater.data

import io.github.zjay26.dinglater.model.CapturedMessage
import io.github.zjay26.dinglater.model.InboxState
import io.github.zjay26.dinglater.model.PayloadQuality
import io.github.zjay26.dinglater.model.StoredMessage
import io.github.zjay26.dinglater.security.FingerprintService
import io.github.zjay26.dinglater.security.DamagedCiphertextException
import io.github.zjay26.dinglater.security.SecretBox
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.flow.map
import java.time.Duration
import java.time.Instant
import java.util.UUID

data class AppendResult(val message: StoredMessage?, val inserted: Boolean, val fingerprintPrefix: String)

data class DueReminder(val id: String, val conversation: String? = null, val body: String? = null)

class MessageRepository(
    private val dao: MessageDao,
    private val secretBox: SecretBox,
    private val fingerprints: FingerprintService
) {
    fun observeAll(): Flow<List<StoredMessage>> = dao.observeAll()
        .map { entities -> entities.mapNotNull(::readMessage) }
        .flowOn(Dispatchers.IO)

    suspend fun get(id: String): StoredMessage? = dao.get(id)?.let(::readMessage)

    suspend fun append(message: CapturedMessage, retentionDays: Int): AppendResult {
        val fingerprint = fingerprint(message, message.sourceIdentity)
        if (dao.hasFingerprint(fingerprint) || matchesLegacyEntry(message)) {
            return AppendResult(null, false, fingerprint.take(12))
        }
        val now = message.capturedAt
        val stored = StoredMessage(
            id = UUID.randomUUID().toString(),
            captured = message,
            state = InboxState.INBOX,
            expiresAt = now.plus(Duration.ofDays(retentionDays.toLong())),
            snoozedUntil = null,
            updatedAt = now
        )
        val inserted = dao.insert(encrypt(stored, fingerprint)) != -1L
        return AppendResult(if (inserted) stored else null, inserted, fingerprint.take(12))
    }

    private fun fingerprint(message: CapturedMessage, identity: String) = fingerprints.fingerprint(
        message.sourcePackage, identity, message.messageAt?.toEpochMilli()?.toString().orEmpty(),
        message.conversation, message.sender, message.visibleBody
    )

    // v1 used the position in the whole notification. A rolling history can change that
    // position. Match existing encrypted rows without rewriting or merging the user's data.
    private suspend fun matchesLegacyEntry(message: CapturedMessage): Boolean {
        val time = message.messageAt?.toEpochMilli() ?: return false
        val suffix = message.sourceIdentity.substringAfterLast('|')
        if (message.quality != PayloadQuality.MESSAGING_STYLE || !suffix.startsWith("m:$time:")) return false
        val occurrence = suffix.substringAfterLast(':').toIntOrNull() ?: return false
        val legacyPrefix = message.sourceIdentity.substringBeforeLast('|') + "|$time:"
        var matches = 0
        for (saved in dao.messagingFingerprintsAt(message.sourcePackage, time)) {
            val identity = try {
                secretBox.decrypt(saved.sourceIdentity)
            } catch (_: DamagedCiphertextException) {
                continue
            }
            if (identity.startsWith(legacyPrefix) && identity.removePrefix(legacyPrefix).toIntOrNull() != null &&
                saved.fingerprint == fingerprint(message, identity)
            ) {
                matches++
                if (matches > occurrence) return true
            }
        }
        return false
    }

    suspend fun snooze(id: String, dueAt: Instant, now: Instant = Instant.now()) {
        require(dueAt.toEpochMilli() > now.toEpochMilli()) { "提醒时间必须晚于当前时间" }
        require(dao.snooze(id, dueAt.toEpochMilli(), now.toEpochMilli()) == 1) {
            "消息已删除或提醒时间超出保留期限"
        }
    }

    suspend fun markHandled(id: String, now: Instant = Instant.now()) =
        dao.updateState(id, InboxState.HANDLED.name, null, now.toEpochMilli())

    suspend fun restoreInbox(id: String, now: Instant = Instant.now()) =
        dao.updateState(id, InboxState.INBOX.name, null, now.toEpochMilli())

    suspend fun markAllHandled(state: InboxState, now: Instant = Instant.now()): Int {
        require(state == InboxState.INBOX || state == InboxState.SNOOZED)
        return dao.updateAllByState(state.name, InboxState.HANDLED.name, now.toEpochMilli())
    }

    suspend fun delete(id: String): Int = dao.delete(id)

    suspend fun listIds(state: InboxState? = null): List<String> = dao.listIds(state?.name)

    suspend fun deleteByState(state: InboxState): Int = dao.deleteByState(state.name)

    suspend fun deleteAll() = dao.deleteAll()

    suspend fun applyRetention(days: Int, now: Instant = Instant.now()): List<String> =
        dao.applyRetention(Duration.ofDays(days.coerceIn(1, 365).toLong()).toMillis(), now.toEpochMilli())

    suspend fun listSnoozed(): List<SnoozedReminder> = dao.listSnoozed()

    suspend fun releaseDue(id: String, retentionDays: Int, includePreview: Boolean, now: Instant = Instant.now()): DueReminder? {
        val nowMillis = now.toEpochMilli()
        // A process restart can interrupt the expiry rewrite after the preference was saved.
        val cutoff = now.minus(Duration.ofDays(retentionDays.coerceIn(1, 365).toLong())).toEpochMilli()
        val reminder = if (includePreview) {
            val preview = dao.duePreview(id, nowMillis, cutoff) ?: return null
            try {
                DueReminder(id, secretBox.decrypt(preview.conversation), secretBox.decrypt(preview.body))
            } catch (_: DamagedCiphertextException) {
                DueReminder(id)
            }
        } else DueReminder(id)
        return reminder.takeIf { dao.releaseDue(id, nowMillis, cutoff) == 1 }
    }

    private fun encrypt(message: StoredMessage, fingerprint: String) = MessageEntity(
        id = message.id,
        fingerprint = fingerprint,
        capturedAt = message.captured.capturedAt.toEpochMilli(),
        messageAt = message.captured.messageAt?.toEpochMilli(),
        expiresAt = message.expiresAt.toEpochMilli(),
        updatedAt = message.updatedAt.toEpochMilli(),
        state = message.state.name,
        snoozedUntil = message.snoozedUntil?.toEpochMilli(),
        quality = message.captured.quality.name,
        sourcePackage = message.captured.sourcePackage,
        sourceIdentity = secretBox.encrypt(message.captured.sourceIdentity),
        dingTalkVersion = message.captured.dingTalkVersion,
        conversationIsGroup = message.captured.conversationIsGroup,
        conversation = secretBox.encrypt(message.captured.conversation),
        sender = secretBox.encrypt(message.captured.sender),
        body = secretBox.encrypt(message.captured.visibleBody)
    )

    private fun readMessage(entity: MessageEntity): StoredMessage? = try {
        decrypt(entity)
    } catch (_: DamagedCiphertextException) {
        null
    }

    private fun decrypt(entity: MessageEntity) = StoredMessage(
        id = entity.id,
        captured = CapturedMessage(
            capturedAt = Instant.ofEpochMilli(entity.capturedAt),
            messageAt = entity.messageAt?.let(Instant::ofEpochMilli),
            conversation = secretBox.decrypt(entity.conversation),
            sender = secretBox.decrypt(entity.sender),
            visibleBody = secretBox.decrypt(entity.body),
            quality = runCatching { PayloadQuality.valueOf(entity.quality) }.getOrDefault(PayloadQuality.VISIBLE_TEXT),
            sourcePackage = entity.sourcePackage,
            sourceIdentity = secretBox.decrypt(entity.sourceIdentity),
            dingTalkVersion = entity.dingTalkVersion,
            conversationIsGroup = entity.conversationIsGroup
        ),
        state = runCatching { InboxState.valueOf(entity.state) }.getOrDefault(InboxState.INBOX),
        expiresAt = Instant.ofEpochMilli(entity.expiresAt),
        snoozedUntil = entity.snoozedUntil?.let(Instant::ofEpochMilli),
        updatedAt = Instant.ofEpochMilli(entity.updatedAt)
    )
}
