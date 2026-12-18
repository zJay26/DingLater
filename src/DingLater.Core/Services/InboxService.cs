using DingLater.Core.Capture;
using DingLater.Core.Models;
using DingLater.Core.Storage;

namespace DingLater.Core.Services;

public sealed class InboxService : IAsyncDisposable
{
    private readonly IMessageStore _store;
    private readonly IReminderScheduler _reminders;
    private readonly IReadOnlyList<ICaptureSource> _sources;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly SemaphoreSlim _stateGate = new(1, 1);
    private AppSettings _settings = new();
    private bool _started;
    private volatile bool _disposed;

    public InboxService(
        IMessageStore store,
        IReminderScheduler reminders,
        IEnumerable<ICaptureSource> sources,
        TimeProvider? timeProvider = null)
    {
        _store = store;
        _reminders = reminders;
        _sources = sources.ToList();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public event EventHandler? InboxChanged;
    public event EventHandler<CaptureHealth>? HealthChanged;

    public AppSettings Settings => _settings;
    public IReadOnlyList<CaptureHealth> Health => _sources.Select(source => source.Health).ToList();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _store.InitializeAsync(cancellationToken).ConfigureAwait(false);
        _settings = await _store.GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        await RunMaintenanceAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task StartCaptureAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started || _settings.CapturePaused)
            {
                return;
            }

            var subscribedSources = new List<ICaptureSource>();
            try
            {
                foreach (var source in _sources)
                {
                    source.BatchCaptured += OnBatchCapturedAsync;
                    source.HealthChanged += OnHealthChanged;
                    subscribedSources.Add(source);
                    await source.StartAsync(cancellationToken).ConfigureAwait(false);
                }

                _started = true;
            }
            catch (Exception startupException)
            {
                var failures = new List<Exception> { startupException };
                foreach (var source in subscribedSources.AsEnumerable().Reverse())
                {
                    try
                    {
                        await source.StopAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception rollbackException)
                    {
                        failures.Add(rollbackException);
                    }
                    finally
                    {
                        source.BatchCaptured -= OnBatchCapturedAsync;
                        source.HealthChanged -= OnHealthChanged;
                    }
                }

                _started = false;
                if (failures.Count > 1)
                {
                    throw new AggregateException("捕获源启动失败，且部分回滚操作也未完成。", failures);
                }

                throw;
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopCaptureAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_started)
            {
                return;
            }

            var failures = new List<Exception>();
            foreach (var source in _sources.AsEnumerable().Reverse())
            {
                try
                {
                    await source.StopAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
                finally
                {
                    source.BatchCaptured -= OnBatchCapturedAsync;
                    source.HealthChanged -= OnHealthChanged;
                }
            }

            _started = false;
            if (failures.Count > 0)
            {
                throw new AggregateException("一个或多个捕获源未能正常停止。", failures);
            }
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public Task<IReadOnlyList<StoredMessage>> ListAsync(CancellationToken cancellationToken = default) =>
        _store.ListAsync(cancellationToken);

    public Task<StoredMessage?> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        _store.GetAsync(id, cancellationToken);

    private async Task<StateLease> LockStateAsync(CancellationToken cancellationToken)
    {
        await _stateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        if (_disposed)
        {
            _stateGate.Release();
            throw new ObjectDisposedException(nameof(InboxService));
        }

        return new StateLease(_stateGate);
    }

    private readonly struct StateLease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    public async Task SnoozeAsync(Guid id, DateTimeOffset dueAt, CancellationToken cancellationToken = default)
    {
        using (await LockStateAsync(cancellationToken).ConfigureAwait(false))
        {
            var message = await RequireMessageAsync(id, cancellationToken).ConfigureAwait(false);
            var now = _timeProvider.GetLocalNow();
            if (dueAt <= now)
            {
                throw new ArgumentOutOfRangeException(nameof(dueAt), "稍后时间必须晚于当前时间。");
            }

            if (dueAt >= message.ExpiresAt)
            {
                throw new ArgumentOutOfRangeException(nameof(dueAt), "稍后时间必须早于消息到期时间。");
            }

            await _store.UpdateStateAsync(id, InboxState.Snoozed, dueAt, now, cancellationToken).ConfigureAwait(false);
            await _reminders.ScheduleAsync(
                message with { State = InboxState.Snoozed, SnoozedUntil = dueAt, UpdatedAt = now },
                dueAt,
                _settings.ShowReminderPreview,
                CancellationToken.None).ConfigureAwait(false);
        }

        InboxChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task MarkHandledAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using (await LockStateAsync(cancellationToken).ConfigureAwait(false))
        {
            await _store.UpdateStateAsync(id, InboxState.Handled, null, _timeProvider.GetLocalNow(), cancellationToken).ConfigureAwait(false);
            await _reminders.CancelAsync(id, CancellationToken.None).ConfigureAwait(false);
        }

        InboxChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<int> MarkConversationHandledAsync(
        string conversationKey,
        InboxState currentState,
        CancellationToken cancellationToken = default)
    {
        if (currentState is not InboxState.Inbox and not InboxState.Snoozed)
        {
            throw new ArgumentOutOfRangeException(nameof(currentState), "只能批量处理待处理或稍后提醒消息。");
        }

        IReadOnlyList<Guid> updatedIds = [];
        try
        {
            using var lease = await LockStateAsync(cancellationToken).ConfigureAwait(false);
            var messages = await _store.ListAsync(cancellationToken).ConfigureAwait(false);
            var ids = messages.Where(message => message.State == currentState && message.ConversationKey == conversationKey)
                .Select(message => message.Id)
                .ToArray();
            if (ids.Length == 0)
            {
                return 0;
            }

            updatedIds = await _store.UpdateStateForMessagesAsync(
                ids, currentState, InboxState.Handled, _timeProvider.GetLocalNow(), cancellationToken).ConfigureAwait(false);
            foreach (var id in updatedIds)
            {
                await _reminders.CancelAsync(id, CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            if (updatedIds.Count > 0)
            {
                InboxChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        return updatedIds.Count;
    }

    public async Task<int> MarkAllHandledAsync(
        InboxState currentState,
        CancellationToken cancellationToken = default)
    {
        if (currentState is not InboxState.Inbox and not InboxState.Snoozed)
        {
            throw new ArgumentOutOfRangeException(nameof(currentState), "只能批量处理待处理或稍后提醒消息。");
        }

        int updated;
        using (await LockStateAsync(cancellationToken).ConfigureAwait(false))
        {
            updated = await _store.UpdateStateByStateAsync(
                currentState,
                InboxState.Handled,
                _timeProvider.GetLocalNow(),
                cancellationToken).ConfigureAwait(false);
            if (currentState == InboxState.Snoozed)
            {
                await _reminders.CancelAllAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        if (updated > 0)
        {
            InboxChanged?.Invoke(this, EventArgs.Empty);
        }

        return updated;
    }

    public async Task RestoreInboxAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using (await LockStateAsync(cancellationToken).ConfigureAwait(false))
        {
            await _store.UpdateStateAsync(id, InboxState.Inbox, null, _timeProvider.GetLocalNow(), cancellationToken).ConfigureAwait(false);
            await _reminders.CancelAsync(id, CancellationToken.None).ConfigureAwait(false);
        }

        InboxChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using (await LockStateAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await _store.DeleteAsync(id, cancellationToken).ConfigureAwait(false))
            {
                throw new KeyNotFoundException($"Message {id:D} does not exist.");
            }

            await _reminders.CancelAsync(id, CancellationToken.None).ConfigureAwait(false);
        }

        InboxChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<int> DeleteHandledAsync(CancellationToken cancellationToken = default)
    {
        var deleted = await _store.DeleteByStateAsync(InboxState.Handled, cancellationToken).ConfigureAwait(false);
        if (deleted > 0)
        {
            InboxChanged?.Invoke(this, EventArgs.Empty);
        }

        return deleted;
    }

    public Task<int> CountRetentionImpactAsync(int retentionDays, CancellationToken cancellationToken = default) =>
        _store.CountExpiringWhenRetentionChangesAsync(retentionDays, _timeProvider.GetLocalNow(), cancellationToken);

    public async Task SaveSettingsAsync(AppSettings settings, bool applyRetention, CancellationToken cancellationToken = default)
    {
        bool retentionChanged;
        using (await LockStateAsync(cancellationToken).ConfigureAwait(false))
        {
            settings = settings.Normalize();
            var previewChanged = settings.ShowReminderPreview != _settings.ShowReminderPreview;
            retentionChanged = applyRetention && settings.RetentionDays != _settings.RetentionDays;
            IReadOnlyList<Guid> cancelled = [];
            // Capture must see the same retention setting as the committed database.
            await _captureGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (retentionChanged)
                {
                    cancelled = await _store.SaveSettingsAndApplyRetentionAsync(
                        settings, _timeProvider.GetLocalNow(), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await _store.SaveSettingsAsync(settings, cancellationToken).ConfigureAwait(false);
                }

                _settings = settings;
            }
            finally
            {
                _captureGate.Release();
            }

            // Finish notification cleanup even when the caller cancels after the commit.
            foreach (var id in cancelled)
            {
                await _reminders.CancelAsync(id, CancellationToken.None).ConfigureAwait(false);
            }

            if (previewChanged || retentionChanged)
            {
                await RestoreReminderScheduleCoreAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        if (retentionChanged)
        {
            InboxChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task SetCapturePausedAsync(bool paused, CancellationToken cancellationToken = default)
    {
        await _stateGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var previous = _settings;
            var updated = previous with { CapturePaused = paused };
            await _store.SaveSettingsAsync(updated, cancellationToken).ConfigureAwait(false);
            _settings = updated;
            try
            {
                if (paused)
                {
                    await StopCaptureAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await StartCaptureAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch when (!paused)
            {
                var rollback = previous with { CapturePaused = true };
                _settings = rollback;
                await _store.SaveSettingsAsync(rollback, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _stateGate.Release();
            InboxChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task DeleteAllAsync(CancellationToken cancellationToken = default)
    {
        using (await LockStateAsync(cancellationToken).ConfigureAwait(false))
        {
            await _store.DeleteAllAsync(cancellationToken).ConfigureAwait(false);
            await _reminders.CancelAllAsync(CancellationToken.None).ConfigureAwait(false);
        }

        InboxChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RunMaintenanceAsync(CancellationToken cancellationToken = default)
    {
        bool changed;
        using (await LockStateAsync(cancellationToken).ConfigureAwait(false))
        {
            var now = _timeProvider.GetLocalNow();
            var expired = await _store.DeleteExpiredAsync(now, cancellationToken).ConfigureAwait(false);
            foreach (var id in expired)
            {
                await _reminders.CancelAsync(id, CancellationToken.None).ConfigureAwait(false);
            }

            var released = await _store.ReleaseDueAsync(now, cancellationToken).ConfigureAwait(false);
            changed = expired.Count > 0 || released.Count > 0;
        }

        if (changed)
        {
            InboxChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task RestoreReminderScheduleAsync(CancellationToken cancellationToken = default)
    {
        using var lease = await LockStateAsync(cancellationToken).ConfigureAwait(false);
        await RestoreReminderScheduleCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RestoreReminderScheduleCoreAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetLocalNow();
        foreach (var message in await _store.ListSnoozedAsync(cancellationToken).ConfigureAwait(false))
        {
            if (message.State == InboxState.Snoozed
                && message.SnoozedUntil is { } dueAt
                && dueAt > now && dueAt < message.ExpiresAt)
            {
                await _reminders.ScheduleAsync(
                    message,
                    dueAt,
                    _settings.ShowReminderPreview,
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stateGate.WaitAsync().ConfigureAwait(false);
        using var lease = new StateLease(_stateGate);
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var failures = new List<Exception>();
        try
        {
            await StopCaptureAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        foreach (var source in _sources)
        {
            try
            {
                await source.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }
        }

        try
        {
            await _store.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        if (failures.Count > 0)
        {
            throw new AggregateException("DingLater 后台服务未能完全释放。", failures);
        }
    }

    private async Task OnBatchCapturedAsync(
        object sender,
        CaptureBatch batch,
        CancellationToken cancellationToken)
    {
        await _captureGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        CaptureBatchResult result;
        try
        {
            result = await _store.AppendCaptureBatchAsync(
                batch, _settings.RetentionDays, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _captureGate.Release();
        }

        if (result.InsertedMessages.Count > 0)
        {
            InboxChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnHealthChanged(object? sender, CaptureHealth health) => HealthChanged?.Invoke(this, health);

    private async Task<StoredMessage> RequireMessageAsync(Guid id, CancellationToken cancellationToken)
    {
        return await _store.GetAsync(id, cancellationToken).ConfigureAwait(false)
               ?? throw new KeyNotFoundException($"Message {id:D} does not exist.");
    }
}
