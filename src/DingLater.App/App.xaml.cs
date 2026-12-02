using System.ComponentModel;
using System.Security.Cryptography;
#if DEBUG
using DingLater.App.Capture;
#endif
using DingLater.App.Services;
using DingLater.App.Services.AlwaysOnTop;
using DingLater.App.ViewModels;
using DingLater.App.Views;
using DingLater.Core.Capture.DingTalkDatabase;
using DingLater.Core.Models;
using DingLater.Core.Security;
using DingLater.Core.Services;
using DingLater.Core.Storage;
using DingLater.Core.Updates;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DingLater.App;

public partial class App : Application
{
    private SingleInstanceCoordinator? _singleInstance;
    private InboxService? _inbox;
    private MainViewModel? _viewModel;
    private UpdateViewModel? _updates;
    private MainWindow? _mainWindow;
    private ShellPage? _shellPage;
    private TrayIconService? _tray;
    private AlwaysOnTopService? _alwaysOnTop;
    private DispatcherQueueTimer? _maintenanceTimer;
    private DispatcherQueueTimer? _packageSmokeTimer;
    private WindowsReminderScheduler? _reminderScheduler;
    private MessageCrypto? _messageCrypto;
    private string? _pendingActivation;
    private bool _exiting;
    private bool _packageSmokeTest;
    private string? _smokeDataRoot;

    public App()
    {
#if DEBUG
        // UI verification aid for Debug builds only: DINGLATER_THEME=Light|Dark forces the app theme.
        if (Enum.TryParse<ApplicationTheme>(Environment.GetEnvironmentVariable("DINGLATER_THEME"), ignoreCase: true, out var theme))
        {
            RequestedTheme = theme;
        }
#endif
        InitializeComponent();
        UnhandledException += App_UnhandledException;
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (commandLine is ["--apply-update", var requestPath])
        {
            try
            {
                await UpdateHandoff.ApplyAsync(requestPath);
            }
            catch (Exception exception)
            {
                _mainWindow = new MainWindow();
                _mainWindow.Activate();
                await _mainWindow.ShowErrorAsync("DingLater 更新未完成", exception.Message);
                _mainWindow.ForceClose();
            }

            Exit();
            return;
        }

        _mainWindow = new MainWindow();
        _mainWindow.Activate();

        if (commandLine.Any(arg => string.Equals(arg, "--package-smoke-test", StringComparison.OrdinalIgnoreCase)))
        {
            _packageSmokeTest = true;
            await StartPackageSmokeTestAsync();
            var handoffIndex = Array.IndexOf(commandLine, "--update-handoff-smoke-test");
            if (handoffIndex >= 0 && handoffIndex + 1 < commandLine.Length)
            {
                _packageSmokeTimer?.Stop();
                try
                {
                    var source = Path.GetFullPath(commandLine[handoffIndex + 1]);
                    var manifest = await PortableUpdatePackage.ReadManifestAsync(source, CancellationToken.None);
                    var version = Version.Parse(manifest.Version);
                    var release = new UpdateRelease(version, new Uri(GitHubUpdateClient.RepositoryUrl), new Uri(GitHubUpdateClient.RepositoryUrl), "smoke.zip", 1, new string('0', 64));
                    await UpdateHandoff.StartAsync(new PreparedUpdate(release, Path.Combine(source, "smoke.zip"), source));
                }
                catch (Exception exception)
                {
                    Environment.ExitCode = 1;
                    await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "handoff-smoke.error"), exception.Message);
                }

                await ExitApplicationAsync();
            }

            return;
        }

        var startupLaunch = commandLine.Any(arg => string.Equals(arg, "--startup", StringComparison.OrdinalIgnoreCase));
        var activation = commandLine.FirstOrDefault(arg => arg.StartsWith("dinglater://", StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        var demoMode = IsDemoBuild();
        _singleInstance = new SingleInstanceCoordinator(demoMode ? "Demo" : null);
        if (!_singleInstance.IsPrimary)
        {
            if (!await _singleInstance.ForwardAsync(string.IsNullOrWhiteSpace(activation) ? "show" : activation))
            {
                await _mainWindow.ShowErrorAsync(
                    "无法打开 DingLater",
                    "已有实例正在运行，但本次激活未能转交。请从系统托盘打开 DingLater，或退出后重试。");
            }

            _mainWindow.ForceClose();
            Exit();
            return;
        }

        _singleInstance.ActivationReceived += SingleInstance_ActivationReceived;
        _singleInstance.StartListening();
        _pendingActivation = activation;

        try
        {
            var dataRoot = demoMode
                ? Path.Combine(Path.GetTempPath(), "DingLater-Debug")
                : AppDataLocator.Resolve();
            if (!demoMode)
            {
                await LegacyMsixDataMigrator.MigrateIfNeededAsync(dataRoot);
            }

            var keyProvider = new FileMasterKeyProvider(
                Path.Combine(dataRoot, "keys", "master.key"),
                new DpapiSecretProtector());
            var databasePath = Path.Combine(dataRoot, "dinglater.db");
            var masterKey = File.Exists(databasePath) ? keyProvider.ReadExisting() : keyProvider.GetOrCreate();
            MessageCrypto messageCrypto;
            try
            {
                messageCrypto = new MessageCrypto(masterKey);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(masterKey);
            }

            _messageCrypto = messageCrypto;
            var store = new SqliteMessageStore(databasePath, messageCrypto);
            _reminderScheduler = new WindowsReminderScheduler();
#if DEBUG
            var syntheticSource = new SyntheticCaptureSource();
            var databaseSource = new DingTalkDatabaseSource(store);
            _inbox = new InboxService(store, _reminderScheduler, demoMode ? [syntheticSource] : [databaseSource]);
#else
            var databaseSource = new DingTalkDatabaseSource(store);
            _inbox = new InboxService(store, _reminderScheduler, [databaseSource]);
#endif
            await _inbox.InitializeAsync();
            ApplyTypography(_inbox.Settings.UiFontScale);

            var startupService = new StartupService();
            if (demoMode)
            {
                await _inbox.DeleteAllAsync();
                await _inbox.SaveSettingsAsync(_inbox.Settings with
                {
                    OnboardingCompleted = true,
                    CaptureConsentVersion = 1
                }, applyRetention: false);
            }
            else if (!_inbox.Settings.OnboardingCompleted || _inbox.Settings.CaptureConsentVersion < 1)
            {
                var onboarding = new OnboardingPage(startupService, _inbox);
                _mainWindow.SetContent(onboarding);
                if (!await onboarding.Completion)
                {
                    await ExitApplicationAsync();
                    return;
                }
            }

            _viewModel = new MainViewModel(_inbox, startupService, _mainWindow.Dispatch);
            _viewModel.FontScaleChanged += ViewModel_FontScaleChanged;
            await _viewModel.InitializeAsync();
            CreateUpdateViewModel();
            RebuildShell();

            _tray = new TrayIconService();
            _mainWindow.HideRequested += MainWindow_HideRequested;
            _tray.OpenRequested += (_, _) => _mainWindow.Dispatch(_mainWindow.ShowFromBackground);
            _tray.PauseToggleRequested += async (_, _) => await _viewModel.ToggleCaptureAsync();
            _tray.ExitRequested += Tray_ExitRequested;
            _tray.MessageOpenRequested += (_, id) => _mainWindow.Dispatch(() => OpenMessage(id));
            _tray.InboxOpenRequested += (_, _) => _mainWindow.Dispatch(OpenInbox);
            _tray.MarkAllHandledAsync = () => _viewModel.MarkAllHandledAsync(InboxSection.Inbox);
            _tray.SetPaused(_inbox.Settings.CapturePaused);
            _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            InitializeAlwaysOnTop();
            UpdateTrayStatus();
            _reminderScheduler.ReminderDue += ReminderScheduler_ReminderDue;
            try
            {
                await _inbox.RestoreReminderScheduleAsync();
            }
            catch (CryptographicException)
            {
                _shellPage?.ShowError("稍后提醒未能恢复。本地消息无法解密，请检查数据备份。如需重新开始，可在设置中删除全部本地消息。");
            }

            await _inbox.StartCaptureAsync();
#if DEBUG
            if (demoMode)
            {
                await syntheticSource.SeedAsync();
                await Task.Delay(120);
                await _viewModel.RefreshAsync();
            }
#endif
            _maintenanceTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _maintenanceTimer.Interval = TimeSpan.FromMinutes(1);
            _maintenanceTimer.Tick += async (_, _) =>
            {
                if (_exiting)
                {
                    return;
                }

                _viewModel.RefreshIfDayChanged();
                await _inbox.RunMaintenanceAsync();
                if (!demoMode && _updates is not null)
                {
                    await _updates.CheckIfDueAsync();
                }
            };
            _maintenanceTimer.Start();
            if (!demoMode)
            {
                _ = _updates!.CheckIfDueAsync();
            }

            if (startupLaunch)
            {
                _mainWindow.HideToTray();
            }

            ProcessActivation(_pendingActivation);
        }
        catch (Exception exception)
        {
            try
            {
                await _mainWindow.ShowErrorAsync(
                    "DingLater 启动失败",
                    $"{exception.GetType().Name}：{exception.Message}");
            }
            finally
            {
                await ExitApplicationAsync();
            }
        }
    }

    private void RebuildShell()
    {
        if (_viewModel is null || _mainWindow is null)
        {
            return;
        }

        _shellPage = new ShellPage(_viewModel, _updates!);
        _mainWindow.SetContent(_shellPage);
    }

    private void CreateUpdateViewModel()
    {
        var version = typeof(App).Assembly.GetName().Version!;
        _updates = new UpdateViewModel(new GitHubUpdateClient(), new Version(version.Major, version.Minor, version.Build),
            () => _viewModel!.Settings, mutation => _viewModel!.SaveSettingAsync(mutation));
        _updates.InstallRequested = async update =>
        {
            await UpdateHandoff.StartAsync(update);
            await ExitApplicationAsync();
        };
    }

    private void ViewModel_FontScaleChanged(object? sender, UiFontScale scale)
    {
        ApplyTypography(scale);
        RebuildShell();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(MainViewModel.CapturePaused) && _viewModel is not null)
        {
            _tray?.SetPaused(_viewModel.CapturePaused);
        }

        if (args.PropertyName == nameof(MainViewModel.Settings))
        {
            _updates?.SettingsChanged();
            ApplyAlwaysOnTopSettings();
        }

        if (args.PropertyName is nameof(MainViewModel.PendingInboxMessages)
            or nameof(MainViewModel.Settings))
        {
            _mainWindow?.Dispatch(UpdateTrayStatus);
        }
    }

    private void UpdateTrayStatus()
    {
        if (_tray is null || _viewModel is null)
        {
            return;
        }

        _tray.SetPendingMessages(
            _viewModel.PendingInboxMessages,
            _viewModel.Settings.ShowReminderPreview);
    }

    private void InitializeAlwaysOnTop()
    {
        if (_mainWindow is null || _viewModel is null) return;
        var smokeHotkey = IsTopmostSmokeTest();
        _alwaysOnTop = new AlwaysOnTopService(
            WinRT.Interop.WindowNative.GetWindowHandle(_mainWindow),
            action => _mainWindow.DispatcherQueue.TryEnqueue(() => action()),
            modifiers: smokeHotkey ? 0x0007u : 0x000Au,
            key: 0x54u);
        _alwaysOnTop.StatusChanged += (_, status) =>
        {
            _viewModel.SetAlwaysOnTopStatus(status.Message, status.IsError);
            if (status.IsError) _tray?.ShowUtilityError(status.Message);
        };
        if (_tray is not null)
        {
            _tray.UtilitySettingsRequested += (_, _) => _mainWindow.Dispatch(() =>
            {
                _mainWindow.ShowFromBackground();
                _shellPage?.OpenSettings();
            });
        }

        ApplyAlwaysOnTopSettings();
        _viewModel.SetAlwaysOnTopStatus(_alwaysOnTop.Status.Message, _alwaysOnTop.Status.IsError);
    }

    private void ApplyAlwaysOnTopSettings()
    {
        if (_alwaysOnTop is null || _viewModel is null) return;
        _alwaysOnTop.RestoreOnExit = _viewModel.Settings.RestoreTopmostOnExit;
        _alwaysOnTop.SetEnabled(_viewModel.Settings.AlwaysOnTopEnabled);
    }

    private bool IsTopmostSmokeTest() => _packageSmokeTest
        && Environment.GetCommandLineArgs().Contains("--topmost-smoke-test", StringComparer.OrdinalIgnoreCase);

    private static void ApplyTypography(UiFontScale scale)
    {
        scale = Enum.IsDefined(scale) ? scale : UiFontScale.Standard;
        var dictionaries = Current.Resources.MergedDictionaries;
        var existing = dictionaries.FirstOrDefault(dictionary =>
            dictionary.Source?.OriginalString.Contains("/Styles/Typography.", StringComparison.OrdinalIgnoreCase) == true);
        var replacement = new ResourceDictionary
        {
            Source = new Uri($"ms-appx:///Styles/Typography.{scale}.xaml")
        };
        if (existing is null)
        {
            dictionaries.Add(replacement);
            return;
        }

        var index = dictionaries.IndexOf(existing);
        dictionaries[index] = replacement;
    }

    private void MainWindow_HideRequested(object? sender, EventArgs e)
        => _mainWindow?.HideToTray();

    private void Tray_ExitRequested(object? sender, EventArgs e)
        => _ = ExitApplicationAsync();

    private void SingleInstance_ActivationReceived(object? sender, string activation) =>
        _mainWindow?.Dispatch(() => ProcessActivation(activation));

    private void ReminderScheduler_ReminderDue(object? sender, ReminderDueEventArgs args) =>
        _mainWindow?.Dispatch(() => _tray?.ShowReminder(args.Message, args.IncludePreview));

    private void ProcessActivation(string? activation)
    {
        if (_mainWindow is null || _shellPage is null)
        {
            _pendingActivation = activation;
            return;
        }

        if (DingLaterActivation.TryParseMessageId(activation, out var id))
        {
            OpenMessage(id);
        }
        else if (!string.IsNullOrWhiteSpace(activation))
        {
            _mainWindow.ShowFromBackground();
        }
    }

    private void OpenMessage(Guid id)
    {
        _mainWindow?.ShowFromBackground();
        _shellPage?.OpenMessage(id);
    }

    private void OpenInbox()
    {
        _mainWindow?.ShowFromBackground();
        _shellPage?.OpenInbox();
    }

    private async Task ExitApplicationAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        try
        {
            _maintenanceTimer?.Stop();
            _packageSmokeTimer?.Stop();
            _updates?.Dispose();
            _alwaysOnTop?.Dispose();
            _alwaysOnTop = null;
            if (_reminderScheduler is not null)
            {
                _reminderScheduler.ReminderDue -= ReminderScheduler_ReminderDue;
            }

            try
            {
                var tray = _tray;
                _tray = null;
                tray?.Dispose();
            }
            catch
            {
                // Exit must continue even if the native tray window is already gone.
            }

            if (_viewModel is not null)
            {
                _viewModel.FontScaleChanged -= ViewModel_FontScaleChanged;
                _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
                _viewModel.Dispose();
            }

            if (_inbox is not null)
            {
                try
                {
                    await _inbox.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch
                {
                    // A stuck source must not leave a background-only process behind.
                }
            }

            _reminderScheduler?.Dispose();
            _messageCrypto?.Dispose();
            _messageCrypto = null;
            _singleInstance?.Dispose();
        }
        finally
        {
            _mainWindow?.ForceClose();
            Exit();
        }
    }

    private async Task StartPackageSmokeTestAsync()
    {
        if (_mainWindow is null)
        {
            Exit();
            return;
        }

        // Exercise the shipping shell and its templates using only isolated synthetic data.
        var traySmoke = Environment.GetCommandLineArgs().Contains("--tray-hover-smoke-test", StringComparer.OrdinalIgnoreCase);
        _smokeDataRoot = Path.Combine(Path.GetTempPath(), "DingLater-PackageSmoke", Guid.NewGuid().ToString("N"));
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            _messageCrypto = new MessageCrypto(key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var store = new SqliteMessageStore(Path.Combine(_smokeDataRoot, "smoke.db"), _messageCrypto);
        _reminderScheduler = new WindowsReminderScheduler();
        _inbox = new InboxService(store, _reminderScheduler, []);
        await _inbox.InitializeAsync();
        // Package/UI checks must not steal the resident app's shortcut.
        await _inbox.SaveSettingsAsync(_inbox.Settings with { AlwaysOnTopEnabled = IsTopmostSmokeTest() }, applyRetention: false);
        if (IsTopmostSmokeTest()) _mainWindow.Title = "DingLater · 窗口置顶测试（合成数据）";
        var now = DateTimeOffset.Now;
        if (!traySmoke)
        {
            // A realistic, entirely fictional inbox that exercises every message template.
            await InterfacePreviewData.SeedAsync(store, now);
        }
        else
        {
            foreach (var state in new[] { InboxState.Snoozed, InboxState.Handled })
            {
                var result = await store.AddAsync(new CapturedMessage(
                    CaptureSourceKind.Synthetic, now, "示例项目群", "示例联系人",
                    "这是一条合成测试消息，用于验证便携版界面、搜索和提醒显示。", MessageKind.Normal, 1, "package-smoke",
                    SourceIdentity: state.ToString(), ConversationScope: ConversationScope.Group), 7);
                await store.UpdateStateAsync(result.Message.Id, state, state == InboxState.Snoozed ? now.AddMinutes(30) : null, now);
            }

            var people = new[]
            {
                (Name: "张晓", Count: 4, Body: "明天下午三点方便一起过一下方案吗？"),
                (Name: "李明", Count: 3, Body: "更新后的报价单已发你，请确认。"),
                (Name: "陈雨", Count: 2, Body: "这版界面我整理了几点建议，晚点聊。"),
                (Name: "王磊", Count: 2, Body: "周五上线前还需要再跑一轮回归。"),
                (Name: "赵宁", Count: 1, Body: "会议纪要已经同步到文档了。")
            };
            for (var person = 0; person < people.Length; person++)
            {
                for (var message = 0; message < people[person].Count; message++)
                {
                    await store.AddAsync(new CapturedMessage(CaptureSourceKind.Synthetic,
                        now.AddMinutes(-person * 6 - message), people[person].Name, people[person].Name,
                        message == 0 ? people[person].Body : "这位联系人的较早待处理消息。",
                        MessageKind.Normal, 1, "tray-hover-smoke",
                        SourceIdentity: $"tray:{person}:{message}", ConversationScope: ConversationScope.Direct), 7);
                }
            }
        }

        _viewModel = new MainViewModel(_inbox, new StartupService(), action => _mainWindow.Dispatch(action));
        // Interactive smoke runs are documented for checking every font scale, so apply scale changes here too.
        _viewModel.FontScaleChanged += ViewModel_FontScaleChanged;
        await _viewModel.RefreshAsync();
        CreateUpdateViewModel();
        RebuildShell();
        _tray = new TrayIconService();
        _mainWindow.HideRequested += MainWindow_HideRequested;
        _tray.MessageOpenRequested += (_, id) => _mainWindow.Dispatch(() => OpenMessage(id));
        _tray.InboxOpenRequested += (_, _) => _mainWindow.Dispatch(OpenInbox);
        _tray.MarkAllHandledAsync = () => _viewModel.MarkAllHandledAsync(InboxSection.Inbox);
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        InitializeAlwaysOnTop();
        _tray.SetPendingMessages(_viewModel.PendingInboxMessages, includePreview: traySmoke);
        _mainWindow.ShowFromBackground();
        TrayHoverWindow? traySmokeWindow = null;
        if (traySmoke)
        {
            _mainWindow.HideToTray();
            var workArea = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
            traySmokeWindow = _tray.ShowHoverForSmokeTest(new System.Drawing.Rectangle(workArea.X + workArea.Width - 160,
                workArea.Y + workArea.Height + 2, 24, 24));
        }
        _packageSmokeTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        var interactive = Environment.GetCommandLineArgs().Contains("--interactive-smoke-test", StringComparer.OrdinalIgnoreCase);
        var settingsVisited = false;
        _packageSmokeTimer.Interval = interactive
            ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(2);
        _packageSmokeTimer.IsRepeating = false;
        _packageSmokeTimer.Tick += async (_, _) =>
        {
            _packageSmokeTimer?.Stop();
            if (traySmoke && !interactive && traySmokeWindow is not null)
            {
                try
                {
                    traySmokeWindow.VerifyRenderedState(12, 5);
                    if (traySmokeWindow.IsForeground) throw new InvalidOperationException("悬停浮层抢占了窗口焦点。");
                    await traySmokeWindow.SaveLayoutPreviewAsync(Path.Combine(AppContext.BaseDirectory, "tray-hover-B-actual.png"));
                    var bounds = traySmokeWindow.FlyoutBounds;
                    _viewModel.Section = InboxSection.Snoozed;
                    _viewModel.SearchText = "不会命中的检索词";
                    await traySmokeWindow.MarkAllAsync();
                    await Task.Delay(150);
                    traySmokeWindow.VerifyRenderedState(0, 0);
                    if (_viewModel.InboxCount != 0 || _viewModel.SnoozedCount != 1 || _viewModel.HandledCount != 13)
                    {
                        throw new InvalidOperationException("全部已处理影响了错误的消息分类。");
                    }
                    await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "tray-hover-smoke.json"),
                        System.Text.Json.JsonSerializer.Serialize(new
                        {
                            Passed = true,
                            BeforePending = 12,
                            BeforeContacts = 5,
                            AfterPending = 0,
                            SnoozedPreserved = 1,
                            Handled = 13,
                            NonActivating = true,
                            bounds.Width,
                            bounds.Height
                        }));
                }
                catch (Exception exception)
                {
                    Environment.ExitCode = 1;
                    await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "tray-hover-smoke.error"), exception.ToString());
                }
                await ExitApplicationAsync();
                CleanupPackageSmokeData();
                return;
            }
            if (!interactive && !settingsVisited)
            {
                settingsVisited = true;
                _shellPage?.OpenSettings();
                _packageSmokeTimer?.Start();
                return;
            }

            await ExitApplicationAsync();
            CleanupPackageSmokeData();
        };
        _packageSmokeTimer.Start();
    }

    private void CleanupPackageSmokeData()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var smokePrefix = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "DingLater-PackageSmoke"))
            + Path.DirectorySeparatorChar;
        if (_smokeDataRoot is not null && Directory.Exists(_smokeDataRoot)
            && Path.GetFullPath(_smokeDataRoot).StartsWith(smokePrefix, StringComparison.OrdinalIgnoreCase))
        {
            Directory.Delete(_smokeDataRoot, recursive: true);
        }
    }

    private async void App_UnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        if (_packageSmokeTest)
        {
            e.Handled = true;
            Environment.ExitCode = 1;
            await File.WriteAllTextAsync(Path.Combine(AppContext.BaseDirectory, "package-smoke.error"), e.Exception.ToString());
            await ExitApplicationAsync();
            return;
        }

        if (_mainWindow is null)
        {
            e.Handled = false;
            return;
        }

        e.Handled = true;
        await _mainWindow.ShowErrorAsync("DingLater 遇到错误", e.Exception.Message);
    }

    private static bool IsDemoBuild()
    {
#if DEBUG
        return Environment.GetCommandLineArgs().Any(arg =>
                   string.Equals(arg, "--demo", StringComparison.OrdinalIgnoreCase))
               || string.Equals(
                   Environment.GetEnvironmentVariable("DINGLATER_DEMO"),
                   "1",
                   StringComparison.Ordinal);
#else
        return false;
#endif
    }
}
