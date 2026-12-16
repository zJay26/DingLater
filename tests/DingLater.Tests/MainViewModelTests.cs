using DingLater.App.Services;
using DingLater.App.ViewModels;
using DingLater.Core.Models;
using DingLater.Core.Services;
using DingLater.Core.Storage;

namespace DingLater.Tests;

[TestClass]
public sealed class MainViewModelTests
{
    [TestMethod]
    public async Task RefreshAndSearch_ReuseUnchangedConversationsAndMessages()
    {
        var store = new MutableStore();
        store.Messages.Add(Stored("group", "person", "needle", ConversationScope.Group, DateTimeOffset.Now));
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        using var viewModel = new MainViewModel(inbox, new StartupService());
        await viewModel.RefreshAsync();
        var conversation = viewModel.SelectedConversation;
        var message = viewModel.SelectedMessage;
        var changes = 0;
        viewModel.Conversations.CollectionChanged += (_, _) => changes++;

        await viewModel.RefreshAsync();
        viewModel.SearchText = "  needle  ";

        Assert.AreSame(conversation, viewModel.SelectedConversation);
        Assert.AreSame(message, viewModel.SelectedMessage);
        Assert.AreEqual(0, changes);
        Assert.AreEqual(1, viewModel.InboxCount);
        viewModel.SearchText = "missing";
        viewModel.SearchText = string.Empty;
        Assert.AreSame(conversation, viewModel.SelectedConversation);
    }

    [TestMethod]
    public async Task RefreshBurst_CoalescesReadsWithoutDroppingChanges()
    {
        var store = new MutableStore();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeList = async () =>
        {
            started.TrySetResult();
            await release.Task;
        };
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        using var viewModel = new MainViewModel(inbox, new StartupService());
        var first = viewModel.RefreshAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var pending = Enumerable.Range(0, 40).Select(_ => viewModel.RefreshAsync()).ToArray();
        store.Messages.Add(Stored("group", "person", "new", ConversationScope.Group, DateTimeOffset.Now));
        release.SetResult();
        await Task.WhenAll(pending.Append(first)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(2, store.ListCount);
        Assert.AreEqual(1, viewModel.InboxCount);
        Assert.IsFalse(viewModel.IsBusy);
    }

    [TestMethod]
    public async Task Refresh_PreservesTheInitialReadErrorUntilTheInboxRecovers()
    {
        var store = new MutableStore
        {
            BeforeList = () => Task.FromException(new System.Security.Cryptography.CryptographicException())
        };
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        using var viewModel = new MainViewModel(inbox, new StartupService());
        await viewModel.RefreshAsync();
        StringAssert.Contains(viewModel.LastRefreshError, "本地收件箱中有消息无法解密");
        store.BeforeList = null;
        await viewModel.RefreshAsync();
        Assert.IsNull(viewModel.LastRefreshError);
    }

    [TestMethod]
    public async Task Dispose_DuringRefreshSuppressesLateUiUpdates()
    {
        var store = new MutableStore();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeList = async () => { started.TrySetResult(); await release.Task; };
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        var viewModel = new MainViewModel(inbox, new StartupService());
        var refresh = viewModel.RefreshAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        viewModel.Dispose();
        var changes = 0;
        viewModel.PropertyChanged += (_, _) => changes++;
        release.SetResult();
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        await viewModel.RefreshAsync();
        Assert.AreEqual(0, changes);
        Assert.AreEqual(1, store.ListCount);
    }

    [TestMethod]
    public async Task SnoozedSection_SortsConversationsAndMessagesByNextReminder()
    {
        var now = DateTimeOffset.Now;
        var store = new MutableStore();
        var later = Stored("group", "person", "later", ConversationScope.Group, now) with
        { State = InboxState.Snoozed, SnoozedUntil = now.AddHours(3) };
        var earlier = Stored("group", "person", "earlier", ConversationScope.Group, now.AddMinutes(-3)) with
        { State = InboxState.Snoozed, SnoozedUntil = now.AddHours(1) };
        var other = Stored("other", "person", "other", ConversationScope.Group, now.AddMinutes(1)) with
        { State = InboxState.Snoozed, SnoozedUntil = now.AddHours(2) };
        store.Messages.AddRange([later, other, earlier]);
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        using var viewModel = new MainViewModel(inbox, new StartupService());
        await viewModel.RefreshAsync();
        viewModel.Section = InboxSection.Snoozed;

        Assert.AreEqual("group", viewModel.Conversations[0].Title);
        Assert.AreEqual(earlier.Id, viewModel.SelectedMessage?.Id);
        Assert.AreEqual(earlier.SnoozedUntil, viewModel.SelectedConversation?.NextReminderAt);
    }

    [TestMethod]
    public async Task Refresh_GroupsSortsSearchesAndPreservesSelection()
    {
        var now = DateTimeOffset.Parse("2026-08-04T16:00:00+08:00");
        var store = new MutableStore();
        var direct = Stored("460140151", "毛俊翔", "1", ConversationScope.Direct, now);
        var groupOld = Stored("研发协作群", "小林", "评审已更新", ConversationScope.Group, now.AddMinutes(-5));
        var groupNew = Stored("研发协作群", "周远", "日志已定位", ConversationScope.Group, now.AddMinutes(2));
        store.Messages.AddRange([direct, groupOld, groupNew]);
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        await inbox.InitializeAsync();
        using var viewModel = new MainViewModel(inbox, new StartupService());

        await viewModel.RefreshAsync();

        Assert.HasCount(2, viewModel.Conversations);
        Assert.AreEqual("研发协作群", viewModel.Conversations[0].Title);
        Assert.AreEqual("毛俊翔", viewModel.Conversations[1].Title);
        Assert.AreEqual(groupNew.Id, viewModel.LatestInboxMessage?.Id);
        viewModel.SelectedConversation = viewModel.Conversations[1];
        viewModel.SelectedMessage = viewModel.SelectedConversation.Messages[0];
        var selectedId = viewModel.SelectedMessage.Id;

        store.Messages.Add(Stored("其他会话", "阿青", "更新", ConversationScope.Direct, now.AddMinutes(3)));
        await viewModel.RefreshAsync();
        Assert.AreEqual("毛俊翔", viewModel.SelectedConversation?.Title);
        Assert.AreEqual(selectedId, viewModel.SelectedMessage?.Id);

        viewModel.SearchText = "日志";
        Assert.HasCount(1, viewModel.Conversations);
        Assert.AreEqual("研发协作群", viewModel.Conversations[0].Title);
        viewModel.SearchText = "毛俊翔";
        Assert.HasCount(1, viewModel.Conversations);
        Assert.AreEqual("毛俊翔", viewModel.Conversations[0].Title);
    }

    [TestMethod]
    public async Task Activation_SelectsMessageAndSection()
    {
        var store = new MutableStore();
        var snoozed = Stored(
            "研发协作群",
            "周远",
            "日志已定位",
            ConversationScope.Group,
            DateTimeOffset.Parse("2026-08-04T16:00:00+08:00")) with
        {
            State = InboxState.Snoozed,
            SnoozedUntil = DateTimeOffset.Parse("2026-08-04T17:00:00+08:00")
        };
        store.Messages.Add(snoozed);
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        await inbox.InitializeAsync();
        using var viewModel = new MainViewModel(inbox, new StartupService());
        await viewModel.RefreshAsync();

        viewModel.SearchText = "does not match";
        viewModel.SelectFromActivation(snoozed.Id);

        Assert.AreEqual(string.Empty, viewModel.SearchText);
        Assert.AreEqual(InboxSection.Snoozed, viewModel.Section);
        Assert.AreEqual(snoozed.Id, viewModel.SelectedMessage?.Id);
    }

    [TestMethod]
    public async Task FailedImmediateSave_LeavesSettingsUnchanged()
    {
        var store = new MutableStore();
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        await inbox.InitializeAsync();
        using var viewModel = new MainViewModel(inbox, new StartupService());
        store.FailSettingsSave = true;

        var saved = await viewModel.SaveSettingAsync(settings => settings with
        {
            UiFontScale = UiFontScale.ExtraLarge,
            QuickSnoozeMinutes = 74
        });

        Assert.IsFalse(saved);
        Assert.AreEqual(UiFontScale.Standard, viewModel.Settings.UiFontScale);
        Assert.AreEqual(30, viewModel.Settings.QuickSnoozeMinutes);
    }

    [TestMethod]
    public async Task BulkActions_HandlePendingAndSnoozedThenDeleteHandled()
    {
        var now = DateTimeOffset.Parse("2026-08-04T16:00:00+08:00");
        var store = new MutableStore();
        store.Messages.Add(Stored("待处理", "甲", "正文", ConversationScope.Direct, now));
        store.Messages.Add(Stored("稍后", "乙", "正文", ConversationScope.Direct, now) with
        {
            State = InboxState.Snoozed,
            SnoozedUntil = now.AddHours(1)
        });
        store.Messages.Add(Stored("已处理", "丙", "正文", ConversationScope.Direct, now) with
        {
            State = InboxState.Handled
        });
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        await inbox.InitializeAsync();
        using var viewModel = new MainViewModel(inbox, new StartupService());
        await viewModel.RefreshAsync();

        Assert.AreEqual(1, await viewModel.MarkAllHandledAsync());
        Assert.AreEqual(0, viewModel.InboxCount);
        Assert.AreEqual(2, viewModel.HandledCount);
        Assert.AreEqual(1, viewModel.SnoozedCount);

        Assert.AreEqual(1, await viewModel.MarkAllHandledAsync(InboxSection.Snoozed));
        Assert.AreEqual(0, viewModel.SnoozedCount);
        Assert.AreEqual(3, viewModel.HandledCount);

        Assert.AreEqual(3, await viewModel.DeleteAllHandledAsync());
        Assert.AreEqual(0, viewModel.HandledCount);
    }

    [TestMethod]
    public async Task TrayPendingAndBulkAction_IgnoreSearchAndSelectedSection()
    {
        var now = DateTimeOffset.Now;
        var store = new MutableStore();
        store.Messages.Add(Stored("甲", "甲", "只匹配甲", ConversationScope.Direct, now));
        store.Messages.Add(Stored("乙", "乙", "乙的内容", ConversationScope.Direct, now));
        store.Messages.Add(Stored("丙", "丙", "稍后", ConversationScope.Direct, now) with
        {
            State = InboxState.Snoozed,
            SnoozedUntil = now.AddHours(1)
        });
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        await inbox.InitializeAsync();
        using var viewModel = new MainViewModel(inbox, new StartupService());
        await viewModel.RefreshAsync();
        viewModel.SearchText = "只匹配甲";
        Assert.AreEqual(1, viewModel.Conversations.Count);
        viewModel.Section = InboxSection.Handled;

        Assert.AreEqual(2, viewModel.PendingInboxMessages.Count);
        Assert.AreEqual(2, await viewModel.MarkAllHandledAsync(InboxSection.Inbox));
        Assert.AreEqual(0, viewModel.PendingInboxMessages.Count);
        Assert.AreEqual(2, viewModel.HandledCount);
        Assert.AreEqual(1, viewModel.SnoozedCount);
    }

    [TestMethod]
    public async Task DayRollover_RebuildsRelativeLabelsAndKeepsSelection()
    {
        var start = new DateTimeOffset(new DateTime(2026, 8, 4, 23, 50, 0, DateTimeKind.Local));
        var clock = new ManualClock(start);
        var store = new MutableStore();
        store.Messages.Add(Stored("group", "person", "body", ConversationScope.Group, start.AddMinutes(-5)));
        store.Messages.Add(Stored("other", "someone", "body", ConversationScope.Direct, start.AddMinutes(-9)));
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        using var viewModel = new MainViewModel(inbox, new StartupService(), clock: clock);
        await viewModel.RefreshAsync();
        viewModel.SelectedConversation = viewModel.Conversations[1];
        var before = viewModel.SelectedConversation;
        Assert.AreEqual("23:41", before.LatestAtText);

        viewModel.RefreshIfDayChanged();
        await viewModel.RefreshAsync();
        Assert.AreSame(before, viewModel.SelectedConversation, "Same-day refreshes must reuse unchanged threads.");

        clock.Now = start.AddMinutes(20);
        viewModel.RefreshIfDayChanged();
        await viewModel.RefreshAsync();

        Assert.AreNotSame(before, viewModel.SelectedConversation);
        Assert.AreEqual(before.Key, viewModel.SelectedConversation?.Key);
        Assert.AreEqual("昨天", viewModel.SelectedConversation?.LatestAtText);
    }

    [TestMethod]
    public async Task SectionSummary_CountsVisibleConversationsAndMessages()
    {
        var now = DateTimeOffset.Now;
        var store = new MutableStore();
        store.Messages.Add(Stored("研发协作群", "周远", "日志", ConversationScope.Group, now));
        store.Messages.Add(Stored("研发协作群", "小林", "评审", ConversationScope.Group, now.AddMinutes(-1)));
        store.Messages.Add(Stored("阿青", "阿青", "文件", ConversationScope.Direct, now.AddMinutes(-2)));
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        using var viewModel = new MainViewModel(inbox, new StartupService());
        await viewModel.RefreshAsync();

        Assert.AreEqual("2 个会话 · 3 条消息", viewModel.SectionSummary);
        viewModel.SearchText = "评审";
        Assert.AreEqual("找到 1 个会话 · 2 条消息", viewModel.SectionSummary);
        viewModel.SearchText = "不存在";
        Assert.AreEqual(string.Empty, viewModel.SectionSummary);
    }

    [TestMethod]
    public async Task CaptureStatus_ReportsWaitingThenPausedWithExplanation()
    {
        var store = new MutableStore();
        await using var inbox = new InboxService(store, new FakeReminders(), []);
        await inbox.InitializeAsync();
        using var viewModel = new MainViewModel(inbox, new StartupService());
        await viewModel.InitializeAsync();

        Assert.AreEqual(CaptureStatusKind.Waiting, viewModel.CaptureStatus);
        Assert.AreEqual("等待钉钉", viewModel.StatusText);
        Assert.IsFalse(string.IsNullOrWhiteSpace(viewModel.CaptureStatusDetail));

        Assert.IsTrue(await viewModel.ToggleCaptureAsync());

        Assert.AreEqual(CaptureStatusKind.Paused, viewModel.CaptureStatus);
        Assert.AreEqual("捕获已暂停", viewModel.StatusText);
        StringAssert.Contains(viewModel.CaptureStatusDetail, "稍后提醒不受影响");
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    private static StoredMessage Stored(
        string conversation,
        string sender,
        string body,
        ConversationScope scope,
        DateTimeOffset capturedAt)
    {
        return new StoredMessage(
            Guid.NewGuid(),
            new CapturedMessage(
                CaptureSourceKind.Synthetic,
                capturedAt,
                conversation,
                sender,
                body,
                MessageKind.Normal,
                1,
                "test",
                ConversationScope: scope),
            InboxState.Inbox,
            capturedAt.AddDays(7),
            null,
            capturedAt);
    }

    private sealed class FakeReminders : IReminderScheduler
    {
        public Task ScheduleAsync(StoredMessage message, DateTimeOffset dueAt, bool includePreview, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task CancelAsync(Guid messageId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CancelAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class MutableStore : IMessageStore
    {
        public List<StoredMessage> Messages { get; } = [];
        public AppSettings Settings { get; private set; } = new();
        public bool FailSettingsSave { get; set; }
        public Func<Task>? BeforeList { get; set; }
        public int ListCount { get; private set; }

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<StoreResult> AddAsync(CapturedMessage message, int retentionDays, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CaptureBatchResult> AppendCaptureBatchAsync(CaptureBatch batch, int retentionDays, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, long>> GetCaptureCheckpointsAsync(CaptureSourceKind source, string accountFingerprint, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async Task<IReadOnlyList<StoredMessage>> ListAsync(CancellationToken cancellationToken = default)
        {
            ListCount++;
            if (BeforeList is not null)
            {
                await BeforeList();
            }

            return Messages.ToList();
        }

        public Task<StoredMessage?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Messages.FirstOrDefault(message => message.Id == id));

        public Task<IReadOnlyList<StoredMessage>> ListSnoozedAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<StoredMessage>>(Messages.Where(message => message.State == InboxState.Snoozed).ToList());

        public Task UpdateStateAsync(Guid id, InboxState state, DateTimeOffset? snoozedUntil, DateTimeOffset updatedAt, CancellationToken cancellationToken = default)
        {
            var index = Messages.FindIndex(message => message.Id == id);
            Messages[index] = Messages[index] with { State = state, SnoozedUntil = snoozedUntil, UpdatedAt = updatedAt };
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<Guid>> UpdateStateForMessagesAsync(
            IReadOnlyList<Guid> ids, InboxState currentState, InboxState state, DateTimeOffset updatedAt, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> UpdateStateByStateAsync(InboxState currentState, InboxState state, DateTimeOffset updatedAt, CancellationToken cancellationToken = default)
        {
            var updated = 0;
            for (var index = 0; index < Messages.Count; index++)
            {
                if (Messages[index].State != currentState)
                {
                    continue;
                }

                Messages[index] = Messages[index] with { State = state, SnoozedUntil = null, UpdatedAt = updatedAt };
                updated++;
            }

            return Task.FromResult(updated);
        }

        public Task<IReadOnlyList<Guid>> ReleaseDueAsync(DateTimeOffset now, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<IReadOnlyList<Guid>> DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<int> CountExpiringWhenRetentionChangesAsync(int retentionDays, DateTimeOffset now, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<AppSettings> GetSettingsAsync(CancellationToken cancellationToken = default) => Task.FromResult(Settings);

        public async Task<IReadOnlyList<Guid>> SaveSettingsAndApplyRetentionAsync(AppSettings settings, DateTimeOffset now, CancellationToken cancellationToken = default)
        {
            await SaveSettingsAsync(settings, cancellationToken);
            return [];
        }

        public Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            if (FailSettingsSave)
            {
                throw new IOException("simulated");
            }

            Settings = settings;
            return Task.CompletedTask;
        }

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(Messages.RemoveAll(message => message.Id == id) == 1);

        public Task<int> DeleteByStateAsync(InboxState state, CancellationToken cancellationToken = default) =>
            Task.FromResult(Messages.RemoveAll(message => message.State == state));

        public Task DeleteAllAsync(CancellationToken cancellationToken = default)
        {
            Messages.Clear();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
