using System.Security.Cryptography;
using DingLater.App.Services;
using DingLater.App.ViewModels;
using DingLater.Core.Capture;
using DingLater.Core.Models;
using DingLater.Core.Security;
using DingLater.Core.Services;
using DingLater.Core.Storage;

namespace DingLater.Tests;

[TestClass]
public sealed class InboxServiceTests
{
    private string _directory = null!;

    [TestInitialize]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "DingLater.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void TearDown()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, true);
        }
    }

    [TestMethod]
    public async Task DeleteAll_CanClearUnreadableMessagesAndCancelsReminders()
    {
        var now = DateTimeOffset.Now;
        var source = new FakeCaptureSource();
        var reminders = new FakeReminders();
        await using var service = CreateService(reminders, source, new ManualTimeProvider(now));
        await service.InitializeAsync();
        var message = await AddDirectAsync(service, source, now);
        await service.SnoozeAsync(message.Id, now.AddMinutes(15));

        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_directory, "messages.db")}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE messages SET body = X'00' WHERE id = $id;";
        command.Parameters.AddWithValue("$id", message.Id.ToString("D"));
        await command.ExecuteNonQueryAsync();

        await source.EmitAsync(new CapturedMessage(CaptureSourceKind.Synthetic, now, "群", "人", "完好消息", MessageKind.Normal, 1, "test", SourceIdentity: "healthy"));
        Assert.AreEqual("完好消息", (await service.ListAsync()).Single().Captured.VisibleBody);
        await service.RestoreReminderScheduleAsync();
        await service.DeleteAllAsync();
        Assert.HasCount(0, await service.ListAsync());
        Assert.HasCount(0, reminders.Scheduled);
    }

    [TestMethod]
    public async Task Snooze_RejectsTimeAfterExpiry_AndSchedulesValidTime()
    {
        var now = DateTimeOffset.Parse("2026-08-03T10:00:00+08:00");
        var clock = new ManualTimeProvider(now);
        var reminders = new FakeReminders();
        var source = new FakeCaptureSource();
        await using var service = CreateService(reminders, source, clock);
        await service.InitializeAsync();
        await service.StartCaptureAsync();
        await source.EmitAsync(new CapturedMessage(CaptureSourceKind.Synthetic, now, "群", "人", "正文", MessageKind.Normal, 1, "test"));
        await WaitUntilAsync(async () => (await service.ListAsync()).Count == 1);
        var message = (await service.ListAsync()).Single();

        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => service.SnoozeAsync(message.Id, message.ExpiresAt.AddMinutes(1)));
        await Assert.ThrowsExactlyAsync<ArgumentOutOfRangeException>(() => service.SnoozeAsync(message.Id, message.ExpiresAt));
        var due = now.AddHours(2);
        await service.SnoozeAsync(message.Id, due);

        Assert.AreEqual(due, reminders.Scheduled[message.Id]);
        Assert.AreEqual(InboxState.Snoozed, (await service.GetAsync(message.Id))?.State);
    }

    [TestMethod]
    public async Task Dispose_WaitsForCommittedReminderChanges()
    {
        var cancelStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishCancel = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reminders = new FakeReminders { BeforeCancelAll = () => { cancelStarted.SetResult(); return finishCancel.Task; } };
        await using var service = CreateService(reminders, new FakeCaptureSource(), TimeProvider.System);
        await service.InitializeAsync();
        var clearing = service.DeleteAllAsync();
        await cancelStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var shutdown = service.DisposeAsync().AsTask();
        try
        {
            Assert.IsFalse(shutdown.IsCompleted);
        }
        finally
        {
            finishCancel.TrySetResult();
        }

        await Task.WhenAll(clearing, shutdown).WaitAsync(TimeSpan.FromSeconds(5));
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => service.ListAsync());
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => service.DeleteAllAsync());
    }

    [TestMethod]
    public async Task Snooze_NotifiesSubscribersAfterReleasingTheStateLock()
    {
        var now = DateTimeOffset.Now;
        var source = new FakeCaptureSource();
        var reminders = new FakeReminders();
        await using var service = CreateService(reminders, source, new ManualTimeProvider(now));
        await service.InitializeAsync();
        var message = await AddDirectAsync(service, source, now);
        void HandleChange(object? sender, EventArgs args)
        {
            service.InboxChanged -= HandleChange;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            service.MarkHandledAsync(message.Id, timeout.Token).GetAwaiter().GetResult();
        }

        service.InboxChanged += HandleChange;
        await service.SnoozeAsync(message.Id, now.AddMinutes(10));
        Assert.AreEqual(InboxState.Handled, (await service.GetAsync(message.Id))?.State);
        Assert.HasCount(0, reminders.Scheduled);
    }

    [TestMethod]
    public async Task MarkHandled_CancelsReminder_WithoutCallingCaptureSource()
    {
        var now = DateTimeOffset.Parse("2026-08-03T10:00:00+08:00");
        var clock = new ManualTimeProvider(now);
        var reminders = new FakeReminders();
        var source = new FakeCaptureSource();
        await using var service = CreateService(reminders, source, clock);
        await service.InitializeAsync();
        var storeMessage = await AddDirectAsync(service, source, now);

        await service.MarkHandledAsync(storeMessage.Id);

        CollectionAssert.Contains(reminders.Cancelled, storeMessage.Id);
        Assert.AreEqual(InboxState.Handled, (await service.GetAsync(storeMessage.Id))?.State);
        Assert.AreEqual(1, source.StartCount);
        Assert.AreEqual(0, source.StopCount);
    }

    [TestMethod]
    public async Task Delete_RemovesOnlySelectedMessage_CancelsReminder_AndRaisesChange()
    {
        var now = DateTimeOffset.Parse("2026-08-03T10:00:00+08:00");
        var clock = new ManualTimeProvider(now);
        var reminders = new FakeReminders();
        var source = new FakeCaptureSource();
        await using var service = CreateService(reminders, source, clock);
        await service.InitializeAsync();
        var first = await AddDirectAsync(service, source, now);
        await source.EmitAsync(new CapturedMessage(
            CaptureSourceKind.Synthetic,
            now.AddMinutes(1),
            "另一个会话",
            "另一个人",
            "保留正文",
            MessageKind.Normal,
            1,
            "test",
            SourceIdentity: "delete-test-2"));
        await WaitUntilAsync(async () => (await service.ListAsync()).Count == 2);
        var changes = 0;
        service.InboxChanged += (_, _) => changes++;

        await service.DeleteAsync(first.Id);

        CollectionAssert.Contains(reminders.Cancelled, first.Id);
        Assert.IsNull(await service.GetAsync(first.Id));
        Assert.HasCount(1, await service.ListAsync());
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public async Task BulkActions_MarkPendingAndSnoozed_CancelReminders_AndDeleteHandled()
    {
        var now = DateTimeOffset.Parse("2026-08-03T10:00:00+08:00");
        var clock = new ManualTimeProvider(now);
        var reminders = new FakeReminders();
        var source = new FakeCaptureSource();
        await using var service = CreateService(reminders, source, clock);
        await service.InitializeAsync();
        var pending = await AddDirectAsync(service, source, now);
        await source.EmitAsync(new CapturedMessage(
            CaptureSourceKind.Synthetic,
            now.AddMinutes(1),
            "稍后会话",
            "另一个人",
            "稍后正文",
            MessageKind.Normal,
            1,
            "test",
            SourceIdentity: "bulk-service-2"));
        await WaitUntilAsync(async () => (await service.ListAsync()).Count == 2);
        var snoozed = (await service.ListAsync()).Single(message => message.Id != pending.Id);
        await service.SnoozeAsync(snoozed.Id, now.AddHours(1));

        Assert.AreEqual(1, await service.MarkAllHandledAsync(InboxState.Inbox));
        Assert.AreEqual(InboxState.Handled, (await service.GetAsync(pending.Id))?.State);
        Assert.AreEqual(InboxState.Snoozed, (await service.GetAsync(snoozed.Id))?.State);

        Assert.AreEqual(1, await service.MarkAllHandledAsync(InboxState.Snoozed));
        CollectionAssert.Contains(reminders.Cancelled, snoozed.Id);
        Assert.AreEqual(InboxState.Handled, (await service.GetAsync(snoozed.Id))?.State);

        Assert.AreEqual(2, await service.DeleteHandledAsync());
        Assert.IsNull(await service.GetAsync(pending.Id));
        Assert.IsNull(await service.GetAsync(snoozed.Id));
    }

    [TestMethod]
    [DataRow(InboxSection.Inbox, InboxState.Inbox, InboxState.Snoozed)]
    [DataRow(InboxSection.Snoozed, InboxState.Snoozed, InboxState.Inbox)]
    public async Task MarkConversationHandled_IncludesNonmatchingMessages_AndKeepsOtherScopes(
        InboxSection section, InboxState currentState, InboxState otherState)
    {
        var now = DateTimeOffset.Parse("2026-08-03T10:00:00+08:00");
        var clock = new ManualTimeProvider(now);
        var reminders = new FakeReminders();
        var store = new SqliteMessageStore(
            Path.Combine(_directory, "messages.db"),
            new MessageCrypto(RandomNumberGenerator.GetBytes(32)));
        await using var service = new InboxService(store, reminders, [], clock);
        await service.InitializeAsync();

        var matching = await AddAsync("项目群", "搜索关键词", "account:1:1:group-a:10", currentState);
        var nonmatching = await AddAsync("项目群", "补充消息", "account:1:2:group-a:11", currentState);
        var otherSection = await AddAsync("项目群", "另一分类", "account:1:3:group-a:12", otherState);
        var otherConversation = await AddAsync("项目群", "另一个会话", "account:1:4:group-b:13", currentState);

        using var viewModel = new MainViewModel(service, new StartupService(), clock: clock);
        viewModel.Section = section;
        await viewModel.RefreshAsync();
        viewModel.SearchText = "搜索关键词";
        Assert.AreEqual(1, viewModel.Conversations.Count);
        Assert.AreEqual("项目群", viewModel.SelectedConversation?.Title);
        Assert.AreEqual(2, viewModel.SelectedConversation?.MessageCount);

        Assert.AreEqual(2, await viewModel.MarkConversationHandledAsync());

        Assert.AreEqual(InboxState.Handled, (await service.GetAsync(matching.Id))?.State);
        var updated = await service.GetAsync(nonmatching.Id);
        Assert.AreEqual(InboxState.Handled, updated?.State);
        Assert.IsNull(updated?.SnoozedUntil);
        Assert.AreEqual(otherState, (await service.GetAsync(otherSection.Id))?.State);
        Assert.AreEqual(currentState, (await service.GetAsync(otherConversation.Id))?.State);
        var preservedReminder = otherState == InboxState.Snoozed ? otherSection.Id : otherConversation.Id;
        CollectionAssert.AreEqual(new[] { preservedReminder }, reminders.Scheduled.Keys.ToArray());

        async Task<StoredMessage> AddAsync(string conversation, string body, string identity, InboxState state)
        {
            var result = await store.AddAsync(new CapturedMessage(
                CaptureSourceKind.DingTalkDatabase, now, conversation, "甲", body, MessageKind.Normal, 1, "test",
                SourceIdentity: identity, ConversationScope: ConversationScope.Group), 7);
            if (state == InboxState.Snoozed)
            {
                await service.SnoozeAsync(result.Message.Id, now.AddHours(1));
            }

            return result.Message;
        }
    }

    [TestMethod]
    public async Task Maintenance_ReleasesDueMessage_AndRaisesInboxChanged()
    {
        var now = DateTimeOffset.Parse("2026-08-03T10:00:00+08:00");
        var clock = new ManualTimeProvider(now);
        var reminders = new FakeReminders();
        var source = new FakeCaptureSource();
        await using var service = CreateService(reminders, source, clock);
        await service.InitializeAsync();
        var message = await AddDirectAsync(service, source, now);
        await service.SnoozeAsync(message.Id, now.AddMinutes(10));
        var changes = 0;
        service.InboxChanged += (_, _) => changes++;

        clock.Value = now.AddMinutes(11);
        await service.RunMaintenanceAsync();

        Assert.AreEqual(InboxState.Inbox, (await service.GetAsync(message.Id))?.State);
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public async Task PreviewPreference_ReschedulesExistingSnoozes()
    {
        var now = DateTimeOffset.Parse("2026-08-03T10:00:00+08:00");
        var clock = new ManualTimeProvider(now);
        var reminders = new FakeReminders();
        var source = new FakeCaptureSource();
        await using var service = CreateService(reminders, source, clock);
        await service.InitializeAsync();
        var message = await AddDirectAsync(service, source, now);
        await service.SnoozeAsync(message.Id, now.AddHours(1));
        Assert.IsFalse(reminders.Preview[message.Id]);

        await service.SaveSettingsAsync(service.Settings with { ShowReminderPreview = true }, applyRetention: false);

        Assert.IsTrue(reminders.Preview[message.Id]);
        Assert.AreEqual(2, reminders.ScheduleCount[message.Id]);
    }

    [TestMethod]
    public async Task RetentionChange_RefreshesExpiryOfStillValidScheduledReminder()
    {
        var now = DateTimeOffset.Parse("2026-09-07T10:00:00+08:00");
        var reminders = new FakeReminders();
        var source = new FakeCaptureSource();
        await using var service = CreateService(reminders, source, new ManualTimeProvider(now));
        await service.InitializeAsync();
        var message = await AddDirectAsync(service, source, now);
        await service.SnoozeAsync(message.Id, now.AddHours(1));

        await service.SaveSettingsAsync(service.Settings with { RetentionDays = 1 }, applyRetention: true);

        Assert.AreEqual(now.AddDays(1), reminders.Messages[message.Id].ExpiresAt);
        Assert.AreEqual(2, reminders.ScheduleCount[message.Id]);
    }

    [TestMethod]
    public async Task ShorterRetention_ReleasesSnoozeThatWouldOutliveExpiry()
    {
        var now = DateTimeOffset.Parse("2026-08-03T10:00:00+08:00");
        var clock = new ManualTimeProvider(now);
        var reminders = new FakeReminders();
        var source = new FakeCaptureSource();
        await using var service = CreateService(reminders, source, clock);
        await service.InitializeAsync();
        var message = await AddDirectAsync(service, source, now);
        await service.SnoozeAsync(message.Id, now.AddDays(3));

        await service.SaveSettingsAsync(service.Settings with { RetentionDays = 1 }, applyRetention: true);

        var updated = await service.GetAsync(message.Id);
        Assert.IsNotNull(updated);
        Assert.AreEqual(InboxState.Inbox, updated.State);
        Assert.IsNull(updated.SnoozedUntil);
        CollectionAssert.Contains(reminders.Cancelled, message.Id);
    }

    [TestMethod]
    public async Task StartCapture_RollsBackSubscriptionsAndStartedSources_WhenLaterSourceFails()
    {
        var now = DateTimeOffset.Parse("2026-08-03T10:00:00+08:00");
        var first = new FakeCaptureSource();
        var second = new FakeCaptureSource { ThrowOnStart = true };
        await using var service = CreateService(
            new FakeReminders(),
            [first, second],
            new ManualTimeProvider(now));
        await service.InitializeAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.StartCaptureAsync());

        Assert.AreEqual(1, first.StopCount);
        Assert.AreEqual(1, second.StopCount);
        Assert.AreEqual(0, first.BatchSubscriberCount);
        Assert.AreEqual(0, second.BatchSubscriberCount);

        second.ThrowOnStart = false;
        await service.StartCaptureAsync();

        Assert.AreEqual(1, first.BatchSubscriberCount);
        Assert.AreEqual(1, second.BatchSubscriberCount);
        await service.StopCaptureAsync();
        Assert.AreEqual(0, first.BatchSubscriberCount);
        Assert.AreEqual(0, second.BatchSubscriberCount);
    }

    [TestMethod]
    public async Task StopCapture_CleansEverySubscription_WhenOneSourceFailsToStop()
    {
        var now = DateTimeOffset.Parse("2026-08-03T10:00:00+08:00");
        var first = new FakeCaptureSource { ThrowOnStop = true };
        var second = new FakeCaptureSource();
        await using var service = CreateService(
            new FakeReminders(),
            [first, second],
            new ManualTimeProvider(now));
        await service.InitializeAsync();
        await service.StartCaptureAsync();

        await Assert.ThrowsExactlyAsync<AggregateException>(() => service.StopCaptureAsync());

        Assert.AreEqual(1, first.StopCount);
        Assert.AreEqual(1, second.StopCount);
        Assert.AreEqual(0, first.BatchSubscriberCount);
        Assert.AreEqual(0, second.BatchSubscriberCount);
    }

    private InboxService CreateService(FakeReminders reminders, FakeCaptureSource source, TimeProvider clock)
        => CreateService(reminders, [source], clock);

    private InboxService CreateService(
        FakeReminders reminders,
        IEnumerable<FakeCaptureSource> sources,
        TimeProvider clock)
    {
        var store = new SqliteMessageStore(
            Path.Combine(_directory, "messages.db"),
            new MessageCrypto(RandomNumberGenerator.GetBytes(32)));
        return new InboxService(store, reminders, sources, clock);
    }

    private static async Task<StoredMessage> AddDirectAsync(InboxService service, FakeCaptureSource source, DateTimeOffset now)
    {
        await service.StartCaptureAsync();
        await source.EmitAsync(new CapturedMessage(CaptureSourceKind.Synthetic, now, "群", "人", "正文", MessageKind.Normal, 1, "test"));
        await WaitUntilAsync(async () => (await service.ListAsync()).Count == 1);
        return (await service.ListAsync()).Single();
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        Assert.Fail("Timed out waiting for asynchronous capture.");
    }

    private sealed class FakeReminders : IReminderScheduler
    {
        internal Dictionary<Guid, DateTimeOffset> Scheduled { get; } = [];
        internal Dictionary<Guid, StoredMessage> Messages { get; } = [];
        internal Dictionary<Guid, bool> Preview { get; } = [];
        internal Dictionary<Guid, int> ScheduleCount { get; } = [];
        internal List<Guid> Cancelled { get; } = [];
        internal Func<Task>? BeforeCancelAll { get; init; }
        public Task ScheduleAsync(StoredMessage message, DateTimeOffset dueAt, bool includePreview, CancellationToken cancellationToken = default)
        {
            Scheduled[message.Id] = dueAt;
            Messages[message.Id] = message;
            Preview[message.Id] = includePreview;
            ScheduleCount[message.Id] = ScheduleCount.GetValueOrDefault(message.Id) + 1;
            return Task.CompletedTask;
        }

        public Task CancelAsync(Guid messageId, CancellationToken cancellationToken = default)
        {
            Cancelled.Add(messageId);
            Scheduled.Remove(messageId);
            return Task.CompletedTask;
        }

        public Task CancelAllAsync(CancellationToken cancellationToken = default)
        {
            Cancelled.AddRange(Scheduled.Keys);
            Scheduled.Clear();
            return BeforeCancelAll?.Invoke() ?? Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task FailedResume_RestoresPausedSettingAndAllowsRetry()
    {
        var source = new FakeCaptureSource { ThrowOnStart = true };
        await using var service = CreateService(new FakeReminders(), source, new ManualTimeProvider(DateTimeOffset.Now));
        await service.InitializeAsync();
        await service.SetCapturePausedAsync(true);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.SetCapturePausedAsync(false));

        Assert.IsTrue(service.Settings.CapturePaused);
        Assert.AreEqual(0, source.BatchSubscriberCount);
        source.ThrowOnStart = false;
        await service.SetCapturePausedAsync(false);
        Assert.IsFalse(service.Settings.CapturePaused);
        Assert.AreEqual(1, source.BatchSubscriberCount);
    }

    [TestMethod]
    public async Task CancelledCapture_DoesNotAcknowledgeUncommittedBatch()
    {
        var source = new FakeCaptureSource();
        await using var service = CreateService(new FakeReminders(), source, new ManualTimeProvider(DateTimeOffset.Now));
        await service.InitializeAsync();
        await service.StartCaptureAsync();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var message = new CapturedMessage(CaptureSourceKind.Synthetic, DateTimeOffset.Now, "group", "sender", "body", MessageKind.Normal, 1, "test");

        await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => source.EmitAsync(message, cancelled.Token));
        Assert.HasCount(0, await service.ListAsync());
    }

    private sealed class FakeCaptureSource : ICaptureSource
    {
        private CaptureBatchHandler? _batchCaptured;

        public string Name => "fake";
        public CaptureHealth Health { get; private set; } = new("fake", CaptureHealthState.Stopped, "", DateTimeOffset.Now);
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int BatchSubscriberCount => _batchCaptured?.GetInvocationList().Length ?? 0;
        public bool ThrowOnStart { get; set; }
        public bool ThrowOnStop { get; set; }
        public event CaptureBatchHandler? BatchCaptured
        {
            add => _batchCaptured += value;
            remove => _batchCaptured -= value;
        }

        public event EventHandler<CaptureHealth>? HealthChanged;
        public Task StartAsync(CancellationToken cancellationToken = default)
        {
            StartCount++;
            if (ThrowOnStart)
            {
                throw new InvalidOperationException("Synthetic start failure.");
            }

            Health = Health with { State = CaptureHealthState.Healthy };
            HealthChanged?.Invoke(this, Health);
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            StopCount++;
            if (ThrowOnStop)
            {
                throw new InvalidOperationException("Synthetic stop failure.");
            }

            return Task.CompletedTask;
        }

        public Task EmitAsync(CapturedMessage message, CancellationToken cancellationToken = default) => _batchCaptured is { } handler
            ? handler(this, CaptureBatch.Single(message), cancellationToken)
            : Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ManualTimeProvider(DateTimeOffset value) : TimeProvider
    {
        public DateTimeOffset Value { get; set; } = value;
        public override DateTimeOffset GetUtcNow() => Value.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
    }
}
