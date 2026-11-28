using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Diagnostics;
using System.Windows.Input;
using System.Windows.Threading;

using ClassIsland.Controls.ActionSettingsControls;
using ClassIsland.Controls.AttachedSettingsControls;
using ClassIsland.Controls.Components;
using ClassIsland.Controls.RuleSettingsControls;
using ClassIsland.Controls.TriggerSettingsControls;
using ClassIsland.Core;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Core.Commands;
using ClassIsland.Core.Controls;
using ClassIsland.Core.Controls.CommonDialog;
using ClassIsland.Core.Controls.Ruleset;
using ClassIsland.Core.Enums;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Core.Models.Ruleset;
using ClassIsland.Models;
using ClassIsland.Models.Actions;
using ClassIsland.Models.Automation.Triggers;
using ClassIsland.Models.Rules;
using ClassIsland.Services;
using ClassIsland.Services.ActionHandlers;
using ClassIsland.Services.Automation.Triggers;
using ClassIsland.Services.Logging;
using ClassIsland.Services.SpeechService;
using ClassIsland.Shared;
using ClassIsland.Shared.Abstraction.Services;
using ClassIsland.Shared.Helpers;
using ClassIsland.Shared.IPC.Abstractions.Services;
using ClassIsland.Views;
using ClassIsland.Views.SettingPages;

using dotnetCampus.Ipc.CompilerServices.GeneratedProxies;
using MaterialDesignThemes.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OfficeOpenXml;
using Walterlv.Threading;
using Walterlv.Windows;

using LogLevel = Microsoft.Extensions.Logging.LogLevel;
using ClassIsland.Services.NotificationProviders;


#if DEBUG
using JetBrains.Profiler.Api;
#endif

#if IsMsix
using Windows.ApplicationModel;
using Windows.Storage;
#endif

namespace ClassIsland;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : AppBase, IAppHost
{
    internal Dispatcher? ThreadedUiDispatcher { get; set; }
    public bool IsSentryEnabled = false;
    public static bool IsAssetsTrimmedInternal { get; } =
#if TrimAssets
        true;
#else
        false;
#endif

    private CrashWindow? CrashWindow;
    public Mutex? Mutex { get; set; }
    public bool IsMutexCreateNew { get; set; } = false;
    private ILogger<App>? Logger { get; set; }

    public static readonly string AppRootFolderPath =
#if IsMsix
        ApplicationData.Current.LocalFolder.Path;
#else
        "./";
#endif

    public static readonly string AppDataFolderPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClassIsland");

    public static readonly string AppLogFolderPath = Path.Combine(AppRootFolderPath, "Logs");
    public static readonly string AppConfigPath = Path.Combine(AppRootFolderPath, "Config");

    public static readonly string AppCacheFolderPath =
#if IsMsix
        ApplicationData.Current.LocalCacheFolder.Path;
#else
        Path.Combine(AppRootFolderPath, "Cache");
#endif

    public static readonly string AppTempFolderPath =
#if IsMsix
        ApplicationData.Current.TemporaryFolder.Path;
#else
        Path.Combine(AppRootFolderPath, "Temp");
#endif

    public static T GetService<T>() => IAppHost.GetService<T>();

    private bool _isStartedCompleted = false;

    internal static bool IsCrashed { get; set; } = false;
    internal static bool _isCriticalSafeModeEnabled = false;

    public override bool IsDevelopmentBuild =>
#if DevelopmentBuild
        true
#else
        false
#endif
    ;

    public override bool IsMsix => _isMsix;

    public static readonly bool _isMsix =
#if IsMsix
        true
#else
        false
#endif
    ;

    public override string OperatingSystem => "windows";

    public override string Platform =>
#if PLATFORM_x64
        "x64"
#elif PLATFORM_x86
        "x86"
#elif PLATFORM_ARM64
        "arm64"
#elif PLATFORM_ARM
        "arm"
#elif PLATFORM_Any
        "any"
#else
#if PublishBuilding
#error "在发布构建中不应出现未知架构"
#endif
        "unknown"
#endif
    ;

    public App()
    {
    }

    static App()
    {
        DependencyPropertyHelper.ForceOverwriteDependencyPropertyDefaultValue(
            ToolTipService.InitialShowDelayProperty, 0);

        DependencyPropertyHelper.ForceOverwriteDependencyPropertyDefaultValue(
            ShadowAssist.CacheModeProperty, null);
    }

    public static ApplicationCommand ApplicationCommand { get; set; } = new();

    public Settings Settings { get; set; } = new();

    private void TaskSchedulerOnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        Dispatcher.Invoke(() => ProcessUnhandledException(e.Exception));
    }

    private void App_OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            ProcessUnhandledException(e.Exception);
        }
        catch
        {
            Exit += (_, _) => DiagnosticService.ProcessCriticalException(e.Exception);
            Stop();
        }

        e.Handled = true;
    }

    private static void CurrentDomainOnProcessExit(object? sender, EventArgs e)
    {
        if (IsCrashed)
        {
            return;
        }

        try
        {
            var startupCountFilePath = Path.Combine(AppRootFolderPath, ".startup-count");
            if (File.Exists(startupCountFilePath))
            {
                File.Delete(startupCountFilePath);
            }
        }
        catch
        {
            // ignored
        }
    }

    internal void ProcessUnhandledException(Exception e, bool critical = false)
    {
#if DEBUG
        if (e.GetType() == typeof(ResourceReferenceKeyNotFoundException))
        {
            return;
        }
#endif

        Logger?.LogCritical(e, "发生严重错误");
        IsCrashed = true;

        var safe = _isCriticalSafeModeEnabled
                   && (!(IAppHost.TryGetService<IWindowRuleService>()?.IsForegroundWindowClassIsland() ?? false));

        if (!critical)
        {
            Logger?.LogError(e, "未处理异常，已记录日志。");
        }

        if (!safe)
        {
            CrashWindow = new CrashWindow
            {
                CrashInfo = e.ToString(),
                AllowIgnore = _isStartedCompleted && !critical,
                IsCritical = critical
            };

            CrashWindow.ShowDialog();
            return;
        }

        switch (Settings.CriticalSafeModeMethod)
        {
            case 2 when critical:
            case 3 when critical:
            case 0:
                Logger?.LogInformation("因教学安全模式设定，应用将自动退出");
                Stop();
                break;

            case 1:
                Logger?.LogInformation("因教学安全模式设定，应用将自动静默重启");
                Restart(["-q", "-m"]);
                break;

            case 2:
                Logger?.LogInformation("因教学安全模式设定，应用将忽略异常并显示一条通知");
                IAppHost.Host?.Services.GetService<ITaskBarIconService>()
                    ?.ShowNotification("崩溃报告",
                        $"ClassIsland 发生了一个无法处理的错误：{e.Message}");
                break;

            case 3:
                Logger?.LogInformation("因教学安全模式设定，应用将直接忽略异常");
                break;

            default:
                Logger?.LogWarning("无效的教学安全模式设置：{}", Settings.CriticalSafeModeMethod);
                break;
        }
    }

    // =====================================================================
    // 启动流程
    // =====================================================================

    private string? _startupCountFilePath;

    private async void App_OnStartup(object sender, StartupEventArgs e)
    {
        DiagnosticService.BeginStartup();

        InitializeProcessEnvironment();
        InitializeCulture();

        if (!CheckSingleInstance())
        {
            return;
        }

        if (!await CheckRunningDirectoryAsync())
        {
            return;
        }

        if (await TryEnterRecoveryModeAsync())
        {
            return;
        }

        FileFolderService.CreateFolders();
        var isSystemSpeechSystemExist = DetectSystemSpeech();

        BuildHost(isSystemSpeechSystemExist);

        Logger = GetService<ILogger<App>>();
        Logger.LogInformation("ClassIsland {}", AppVersionLong);

        RegisterLifetimeEvents();
        RegisterVerboseDiagnostics();

#if DEBUG
        MemoryProfiler.GetSnapshot("Host built");
#endif

        RegisterUriNavigationCommandBindings();

        await LoadSettingsAsync(isSystemSpeechSystemExist);

        await InitializeThreadedUiDispatcherAsync();
        Logger.LogInformation("初始化应用。");

        ApplyTransientSettings();
        ShowSplashIfNeeded();

        GetService<ISplashService>().CurrentProgress = 30;
        GetService<ISplashService>().SetDetailedStatus("正在启动挂起检查服务");
        GetService<IHangService>();

        GetService<ISplashService>().SetDetailedStatus("正在创建任务栏图标");
        TryCreateTaskbarIcon();

        GetService<ISplashService>().CurrentProgress = 45;
        GetService<ISplashService>().SetDetailedStatus("正在加载档案");

        await GetService<IProfileService>().LoadProfileAsync();

        // 预热核心服务
        GetService<IWeatherService>();
        GetService<IExactTimeService>();

        _ = GetService<WallpaperPickingService>().GetWallpaperAsync();
        _ = IAppHost.Host.StartAsync();

        await InitializeMainWindowAsync();

        await ProcessPostStartupTasksAsync();
    }

    // ---------- 启动步骤：环境准备 ----------

    private void InitializeProcessEnvironment()
    {
        MyWindow.ShowOssWatermark = ApplicationCommand.ShowOssWatermark;
        ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

        Environment.CurrentDirectory = System.Windows.Forms.Application.StartupPath;
        System.Windows.Forms.Application.EnableVisualStyles();

        ConsoleService.InitializeConsole();

        BindingDiagnostics.BindingFailed += BindingDiagnosticsOnBindingFailed;
    }

    private static void InitializeCulture()
    {
        Thread.CurrentThread.CurrentUICulture = new CultureInfo("zh-CN");
        Thread.CurrentThread.CurrentCulture = new CultureInfo("zh-CN");

        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(
                System.Windows.Markup.XmlLanguage.GetLanguage(
                    CultureInfo.CurrentUICulture.IetfLanguageTag)));
    }

    // ---------- 启动步骤：单实例 / 运行目录 / 恢复模式 ----------

    private bool CheckSingleInstance()
    {
        if (IsMutexCreateNew)
        {
            return true;
        }

        if (!ApplicationCommand.WaitMutex)
        {
            ProcessInstanceExisted();
            Environment.Exit(0);
            return false;
        }

        return true;
    }

    private async Task<bool> CheckRunningDirectoryAsync()
    {
        try
        {
            var testWritePath = Path.Combine(AppRootFolderPath, "./.test-write");
            await File.WriteAllTextAsync(testWritePath, "");
            File.Delete(testWritePath);
        }
        catch (Exception ex)
        {
            CommonDialog.ShowError($"ClassIsland无法写入当前目录：{ex.Message}\n\n请将本软件解压到一个合适的位置后再运行。");
            Environment.Exit(0);
            return false;
        }

        DwmIsCompositionEnabled(out var isDwmEnabled);
        if (!isDwmEnabled)
        {
            CommonDialog.ShowError(
                "运行ClassIsland需要开启Aero效果。请在【控制面板】->【个性化】中启用Aero主题，然后再尝试运行ClassIsland。");
            Environment.Exit(0);
            return false;
        }

        return true;
    }

    /// <summary>
    /// 处理启动计数与恢复模式。若进入恢复模式并已展示窗口，返回 true。
    /// </summary>
    private async Task<bool> TryEnterRecoveryModeAsync()
    {
        _startupCountFilePath = Path.Combine(AppRootFolderPath, ".startup-count");

        var startupCount = File.Exists(_startupCountFilePath)
            ? (int.TryParse(await File.ReadAllTextAsync(_startupCountFilePath), out var count) ? count + 1 : 1)
            : 1;

        if (startupCount >= 5 && ApplicationCommand is { Recovery: false, Quiet: false })
        {
            var enterRecovery = new CommonDialogBuilder()
                .SetIconKind(CommonDialogIconKind.Hint)
                .SetContent("ClassIsland 多次启动失败，您需要进入恢复模式以尝试修复 ClassIsland 吗？")
                .AddCancelAction()
                .AddAction("进入恢复模式", PackIconKind.WrenchCheckOutline, true)
                .ShowDialog();

            if (enterRecovery == 1)
            {
                ApplicationCommand.Recovery = true;
            }
        }

        if (ApplicationCommand.Recovery)
        {
            if (File.Exists(_startupCountFilePath))
            {
                File.Delete(_startupCountFilePath);
            }

            var recoveryWindow = new RecoveryWindow();
            recoveryWindow.Show();
            return true;
        }

        await File.WriteAllTextAsync(_startupCountFilePath, startupCount.ToString());
        AppDomain.CurrentDomain.ProcessExit += CurrentDomainOnProcessExit;
        return false;
    }

    // ---------- 启动步骤：Host ----------

    private static bool DetectSystemSpeech()
    {
        try
        {
            using var s = new SpeechSynthesizer();
            s.SetOutputToDefaultAudioDevice();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void BuildHost(bool isSystemSpeechSystemExist)
    {
        IAppHost.Host = Host.CreateDefaultBuilder()
            .UseContentRoot(AppContext.BaseDirectory)
            .ConfigureServices((_, services) => ConfigureServices(services, isSystemSpeechSystemExist))
            .Build();
    }

    private void RegisterLifetimeEvents()
    {
        var lifetime = IAppHost.GetService<IHostApplicationLifetime>();

        lifetime.ApplicationStarted.Register(() => Logger.LogInformation("App started."));
        lifetime.ApplicationStopping.Register(() => Logger.LogInformation("App stopping."));
        lifetime.ApplicationStopped.Register(() => Logger.LogInformation("App stopped."));
        lifetime.ApplicationStopping.Register(Stop);
    }

    private void RegisterVerboseDiagnostics()
    {
        if (!ApplicationCommand.Verbose)
        {
            return;
        }

        AppDomain.CurrentDomain.FirstChanceException += (_, args) =>
            Logger.LogTrace(args.Exception, "发生内部异常");

        AppDomain.CurrentDomain.AssemblyLoad += (_, args) =>
            Logger.LogTrace("加载程序集：{} ({})",
                args.LoadedAssembly.FullName, args.LoadedAssembly.Location);
    }

    private void RegisterUriNavigationCommandBindings()
    {
        CommandManager.RegisterClassCommandBinding(
            typeof(Window),
            new CommandBinding(UriNavigationCommands.UriNavigationCommand, UriNavigationCommandExecuted));

        CommandManager.RegisterClassCommandBinding(
            typeof(Page),
            new CommandBinding(UriNavigationCommands.UriNavigationCommand, UriNavigationCommandExecuted));
    }

    // ---------- 启动步骤：设置 / UI 线程 / 主题 ----------

    private async Task LoadSettingsAsync(bool isSystemSpeechSystemExist)
    {
        await GetService<SettingsService>().LoadSettingsAsync();

        Settings = GetService<SettingsService>().Settings;
        Settings.IsSystemSpeechSystemExist = isSystemSpeechSystemExist;
        Settings.IsNetworkConnect = InternetGetConnectedState(out var _);
        Settings.DiagnosticStartupCount++;

        if (ApplicationCommand.PrevSessionMemoryKilled)
        {
            Settings.DiagnosticMemoryKillCount++;
            Settings.DiagnosticLastMemoryKillTime = DateTime.Now;
        }
    }

    private async Task InitializeThreadedUiDispatcherAsync()
    {
        var awaiter = AsyncBox.RelatedAsyncDispatchers.GetOrAdd(
            Dispatcher,
            dispatcher => UIDispatcher.RunNewAsync("AsyncBox"));

        await Task.Run(() =>
        {
            while (!awaiter.IsCompleted)
            {
            }
        });

        ThreadedUiDispatcher = awaiter.Result;
    }

    private void ApplyTransientSettings()
    {
        TransitionAssist.DisableTransitionsProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(Settings.IsTransientDisabled));

        IThemeService.IsTransientDisabled = Settings.IsTransientDisabled;
        IThemeService.IsWaitForTransientDisabled = Settings.IsWaitForTransientDisabled;
    }

    private void ShowSplashIfNeeded()
    {
        if (!Settings.IsSplashEnabled || ApplicationCommand.Quiet)
        {
            return;
        }

        ThreadedUiDispatcher?.Invoke(() => GetService<SplashWindow>().Show());
    }

    private void TryCreateTaskbarIcon()
    {
        try
        {
            GetService<ITaskBarIconService>().MainTaskBarIcon.ForceCreate(false);
        }
        catch (Exception ex)
        {
            Logger?.LogError(ex, "创建任务栏图标失败。");
        }
    }

    // ---------- 启动步骤：主窗口 ----------

    private async Task InitializeMainWindowAsync()
    {
        Logger.LogInformation("正在初始化MainWindow。");
        GetService<ISplashService>().SetDetailedStatus("正在启动主界面所需的服务");
        GetService<ISplashService>().CurrentProgress = 55;

#if DEBUG
        MemoryProfiler.GetSnapshot("Pre MainWindow init");
#endif

        var mw = GetService<MainWindow>();
        MainWindow = mw;
        mw.StartupCompleted += OnMainWindowStartupCompleted;

#if DEBUG
        MemoryProfiler.GetSnapshot("Pre MainWindow show");
#endif

        GetService<ISplashService>().CurrentProgress = 80;
        GetService<ISplashService>().SetDetailedStatus("正在初始化主界面（步骤 2/2）");
        mw.Show();

        GetService<IWindowRuleService>();
        GetService<SignalTriggerHandlerService>();

        RegisterUriNavigation();

        GetService<IIpcService>().IpcProvider.CreateIpcJoint<IFooService>(new FooService());

        await Task.CompletedTask;
    }

    private void OnMainWindowStartupCompleted(object? sender, EventArgs e)
    {
        GetService<ISplashService>().CurrentProgress = 98;
        GetService<ISplashService>().SetDetailedStatus("正在进行启动后操作");

        AppStarted?.Invoke(this, EventArgs.Empty);

        GetService<IIpcService>().IpcProvider.StartServer();
        GetService<IIpcService>().JsonRoutedProvider.StartServer();

        GetService<IAutomationService>();
        GetService<IRulesetService>().NotifyStatusChanged();

        if (_startupCountFilePath != null && File.Exists(_startupCountFilePath))
        {
            File.Delete(_startupCountFilePath);
        }

        if (ConfigureFileHelper.Errors.FirstOrDefault(x => x.Critical) != null)
        {
            GetService<ITaskBarIconService>().ShowNotification(
                "配置文件损坏",
                "ClassIsland 部分配置文件已损坏且无法加载，这些配置文件已恢复至默认值。点击此消息以查看详细信息和从过往备份中恢复配置文件。",
                clickedCallback: () =>
                    GetService<IUriNavigationService>().NavigateWrapped(
                        new Uri("classisland://app/config-errors")));
        }

        if (Settings.IsSplashEnabled)
        {
            GetService<ISplashService>().EndSplash();
        }

        _isStartedCompleted = true;
    }

    private void RegisterUriNavigation()
    {
        var uriNavigationService = GetService<IUriNavigationService>();

        uriNavigationService.HandleAppNavigation("settings",
            args => GetService<SettingsWindowNew>().OpenUri(args.Uri));

        uriNavigationService.HandleAppNavigation("profile",
            args => GetService<MainWindow>().OpenProfileSettingsWindow());

        uriNavigationService.HandleAppNavigation("profile/import-excel",
            args => GetService<ExcelImportWindow>().Show());

        uriNavigationService.HandleAppNavigation("config-errors",
            args => GetService<ConfigErrorsWindow>().ShowDialog());
    }

    private async Task ProcessPostStartupTasksAsync()
    {
        try
        {
            await GetService<FileFolderService>().ProcessAutoBackupAsync();
        }
        catch (Exception ex)
        {
            Logger?.LogError(ex, "无法创建自动备份。");
        }
    }

    // =====================================================================
    // 服务注册
    // =====================================================================

    private void ConfigureServices(IServiceCollection services, bool isSystemSpeechSystemExist)
    {
        // ---- 核心服务 ----
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ITaskBarIconService, TaskBarIconService>();
        services.AddSingleton<WallpaperPickingService>();
        services.AddSingleton<INotificationHostService, NotificationHostService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<MiniInfoProviderHostService>();
        services.AddSingleton<IWeatherService, WeatherService>();
        services.AddSingleton<FileFolderService>();
        services.AddSingleton<IAttachedSettingsHostService, AttachedSettingsHostService>();
        services.AddSingleton<IProfileService, ProfileService>();
        services.AddSingleton<ISplashService, SplashService>();
        services.AddSingleton<IHangService, HangService>();
        services.AddSingleton<ConsoleService>();
        services.AddSingleton<DiagnosticService>();
        services.AddSingleton<AppLogService>();
        services.AddSingleton<IComponentsService, ComponentsService>();
        services.AddSingleton<ILessonsService, LessonsService>();
        services.AddSingleton<IUriNavigationService, UriNavigationService>();
        services.AddHostedService<MemoryWatchDogService>();
        services.AddSingleton<IRulesetService, RulesetService>();
        services.AddSingleton<IActionService, ActionService>();
        services.AddSingleton<IWindowRuleService, WindowRuleService>();
        services.AddSingleton<IAutomationService, AutomationService>();
        services.AddSingleton<IExactTimeService, ExactTimeService>();
        services.AddSingleton<IProfileAnalyzeService, ProfileAnalyzeService>();
        services.AddSingleton<IIpcService, IpcService>();
        services.AddSingleton<UriTriggerHandlerService>();
        services.AddSingleton<SignalTriggerHandlerService>();

        // ---- 语音服务 ----
        services.AddSingleton<ISpeechService, SystemSpeechService>();

        // ---- Views ----
        services.AddSingleton<MainWindow>();
        services.AddSingleton<SplashWindow>();
        services.AddTransient<FeatureDebugWindow>();
        services.AddSingleton<TopmostEffectWindow>(BuildTopmostEffectWindow);
        services.AddSingleton<AppLogsWindow>();
        services.AddSingleton<SettingsWindowNew>();
        services.AddSingleton<ProfileSettingsWindow>(s => new ProfileSettingsWindow
        {
            MainViewModel = s.GetService<MainWindow>()?.ViewModel ?? new()
        });
        services.AddTransient<ClassPlanDetailsWindow>();
        services.AddTransient<WindowRuleDebugWindow>();
        services.AddTransient<ConfigErrorsWindow>();

        // ---- 设置页面 ----
        services.AddSettingsPage<GeneralSettingsPage>();
        services.AddSettingsPage<ComponentsSettingsPage>();
        services.AddSettingsPage<AppearanceSettingsPage>();
        services.AddSettingsPage<NotificationSettingsPage>();
        services.AddSettingsPage<WindowSettingsPage>();
        services.AddSettingsPage<WeatherSettingsPage>();
        services.AddSettingsPage<AutomationSettingsPage>();
        services.AddSettingsPage<StorageSettingsPage>();
        services.AddSettingsPage<DebugPage>();
        services.AddSettingsPage<DebugBrushesSettingsPage>();
        services.AddSettingsPage<AboutSettingsPage>();
        // ---- 主界面组件 ----
        services.AddComponent<TextComponent, TextComponentSettingsControl>();
        services.AddComponent<SeparatorComponent>();
        services.AddComponent<ScheduleComponent, ScheduleComponentSettingsControl>();
        services.AddComponent<DateComponent>();
        services.AddComponent<ClockComponent, ClockComponentSettingsControl>();
        services.AddComponent<WeatherComponent, WeatherComponentSettingsControl>();
        services.AddComponent<CountDownComponent, CountDownComponentSettingsControl>();
        services.AddComponent<SlideComponent, SlideComponentSettingsControl>();
        services.AddComponent<GroupComponent>();

        // ---- 提醒提供方 ----
        services.AddHostedService<ClassNotificationProvider>();
        services.AddHostedService<AfterSchoolNotificationProvider>();
        services.AddHostedService<WeatherNotificationProvider>();
        services.AddHostedService<ActionNotificationProvider>();

        // ---- Transients ----
        services.AddTransient<ExcelImportWindow>();
        services.AddTransient<WallpaperPreviewWindow>();

        // ---- Logging ----
        services.AddLogging(builder =>
        {
            builder.AddConsole();

            var debug = false;
#if DEBUG
            debug = true;
#endif

            if (ApplicationCommand.Verbose || debug)
            {
                builder.SetMinimumLevel(LogLevel.Trace);
            }
        });

        services.AddSingleton<ILoggerProvider, AppLoggerProvider>();
        services.AddSingleton<ILoggerProvider, FileLoggerProvider>();

        // ---- AttachedSettings ----
        services.AddAttachedSettingsControl<AfterSchoolNotificationAttachedSettingsControl>();
        services.AddAttachedSettingsControl<ClassNotificationAttachedSettingsControl>();
        services.AddAttachedSettingsControl<LessonControlAttachedSettingsControl>();
        services.AddAttachedSettingsControl<WeatherNotificationAttachedSettingsControl>();

        // ---- 触发器 ----
        services.AddTrigger<SignalTrigger, SignalTriggerSettingsControl>();
        services.AddTrigger<UriTrigger, UriTriggerSettingsControl>();
        services.AddTrigger<RulesetChangedTrigger>();
        services.AddTrigger<CronTrigger, CronTriggerSettingsControl>();
        services.AddTrigger<AppStartupTrigger>();
        services.AddTrigger<AppStoppingTrigger>();
        services.AddTrigger<OnClassTrigger>();
        services.AddTrigger<OnBreakingTimeTrigger>();
        services.AddTrigger<OnAfterSchoolTrigger>();
        services.AddTrigger<CurrentTimeStateChangedTrigger>();

        // ---- 规则 ----
        services.AddRule("classisland.test.true", "总是为真", onHandle: _ => true);
        services.AddRule("classisland.test.false", "总是为假", onHandle: _ => false);

        services.AddRule<StringMatchingSettings, RulesetStringMatchingSettingsControl>(
            "classisland.windows.className", "前台窗口类名", PackIconKind.WindowMaximize);

        services.AddRule<StringMatchingSettings, RulesetStringMatchingSettingsControl>(
            "classisland.windows.text", "前台窗口标题", PackIconKind.FormatTitle);

        services.AddRule<WindowStatusRuleSettings, WindowStatusRuleSettingsControl>(
            "classisland.windows.status", "前台窗口状态是", PackIconKind.DockWindow);

        services.AddRule<StringMatchingSettings, RulesetStringMatchingSettingsControl>(
            "classisland.windows.processName", "前台窗口进程", PackIconKind.ApplicationCogOutline);

        services.AddRule<CurrentSubjectRuleSettings, CurrentSubjectRuleSettingsControl>(
            "classisland.lessons.currentSubject", "科目是", PackIconKind.BookOutline);

        services.AddRule<CurrentSubjectRuleSettings, CurrentSubjectRuleSettingsControl>(
            "classisland.lessons.nextSubject", "下节课科目是", PackIconKind.BookArrowRightOutline);

        services.AddRule<CurrentSubjectRuleSettings, CurrentSubjectRuleSettingsControl>(
            "classisland.lessons.previousSubject", "上节课科目是", PackIconKind.BookArrowLeftOutline);

        services.AddRule<TimeStateRuleSettings, TimeStateRuleSettingsControl>(
            "classisland.lessons.timeState", "当前时间状态是", PackIconKind.ClockOutline);

        services.AddRule<CurrentWeatherRuleSettings, CurrentWeatherRuleSettingsControl>(
            "classisland.weather.currentWeather", "当前天气是", PackIconKind.WeatherCloudy);

        services.AddRule<StringMatchingSettings, RulesetStringMatchingSettingsControl>(
            "classisland.weather.hasWeatherAlert", "存在气象预警", PackIconKind.WeatherCloudyAlert);

        services.AddRule<RainTimeRuleSettings, RainTimeRuleSettingsControl>(
            "classisland.weather.rainTime", "距离降水开始/结束还剩", PackIconKind.WeatherHeavyRain);

        // ---- 行动 ----
        services.AddAction<SignalTriggerSettings, BroadcastSignalActionSettingsControl>(
            "classisland.broadcastSignal", "广播信号", PackIconKind.Broadcast);

        services.AddAction<CurrentComponentConfigActionSettings, CurrentComponentConfigActionSettingsControl>(
            "classisland.settings.currentComponentConfig", "组件配置方案", PackIconKind.WidgetsOutline);

        services.AddAction<ThemeActionSettings, ThemeActionSettingsControl>(
            "classisland.settings.theme", "应用主题", PackIconKind.ThemeLightDark);

        services.AddAction<WindowDockingLocationActionSettings, WindowDockingLocationActionSettingsControl>(
            "classisland.settings.windowDockingLocation", "窗口停靠位置", PackIconKind.Monitor);

        services.AddAction<RunActionSettings, RunActionSettingsControl>(
            "classisland.os.run", "运行", PackIconKind.OpenInApp);

        services.AddAction<NotificationActionSettings, NotificationActionSettingsControl>(
            "classisland.showNotification", "显示提醒", PackIconKind.BellOutline);

        services.AddAction<SleepActionSettings, SleepActionSettingsControl>(
            "classisland.action.sleep", "等待时长", PackIconKind.TimerSand);

        services.AddAction<WeatherNotificationActionSettings, WeatherNotificationActionSettingControl>(
            "classisland.notification.weather", "显示天气提醒", PackIconKind.SunWirelessOutline);

        services.AddAction("classisland.app.quit", "退出 ClassIsland", PackIconKind.ExitToApp,
            (_, _) => Current.Stop());

        // ---- 行动处理 ----
        services.AddHostedService<RunActionHandler>();
        services.AddHostedService<AppSettingsActionHandler>();
        services.AddHostedService<SleepActionHandler>();

    }

    // =====================================================================
    // Topmost 效果窗口工厂
    // =====================================================================

    private TopmostEffectWindow BuildTopmostEffectWindow(IServiceProvider x)
    {
        var dispatcher = (Settings.NotificationUseStandaloneEffectUiThread ? ThreadedUiDispatcher : Dispatcher)
                         ?? Dispatcher;

        return dispatcher.Invoke(() =>
        {
            return new TopmostEffectWindow(
                x.GetRequiredService<ILogger<TopmostEffectWindow>>(),
                x.GetRequiredService<SettingsService>());
        });
    }

    // =====================================================================
    // URI 导航 / 单实例弹窗
    // =====================================================================

    private void UriNavigationCommandExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        var uri = "";
        if (e.Parameter is string uriRaw)
        {
            uri = uriRaw;
        }

        try
        {
            IAppHost.GetService<IUriNavigationService>().NavigateWrapped(new Uri(uri));
        }
        catch (Exception ex)
        {
            Logger?.LogError(ex, "无法导航到 {}", uri);
            CommonDialog.ShowError($"无法导航到 {uri}：{ex.Message}");
        }
    }

    private void ProcessInstanceExisted()
    {
        InstanceExistedWindow popup = new();
        bool needRestart = popup.ShowDialog() ?? false;

        if (!needRestart)
        {
            return;
        }

        try
        {
            var proc = Process.GetProcessesByName(
                    Path.GetFileNameWithoutExtension(Environment.ProcessPath))
                .Where(x => x.Id != Environment.ProcessId);

            foreach (var i in proc)
            {
                i.Kill(true);
            }

            Process.Start(new ProcessStartInfo(Environment.ProcessPath ?? "")
            {
                ArgumentList = { "-m" }
            });
        }
        catch (Exception e)
        {
            CommonDialog.ShowError(
                $"无法重新启动应用，可能当前运行的实例正在以管理员身份运行。请使用任务管理器终止正在运行的实例，然后再试一次。\n\n{e.Message}");
        }
    }
    private void BindingDiagnosticsOnBindingFailed(object? sender, BindingFailedEventArgs e)
    {
        if (e.EventType == TraceEventType.Verbose)
        {
            Logger?.LogTrace($"{e.Message}");
        }
        else
        {
            Logger?.LogWarning($"{e.Message}");
        }
    }

    public static void ReleaseLock()
    {
        var app = (App)Current;
        app.Mutex?.ReleaseMutex();
    }

    public override void Stop()
    {
        Dispatcher.Invoke(async () =>
        {
            AppStopping?.Invoke(this, EventArgs.Empty);
            IAppHost.Host?.Services.GetService<ILessonsService>()?.StopMainTimer();
            IAppHost.Host?.StopAsync(TimeSpan.FromSeconds(5));
            IAppHost.Host?.Services.GetService<SettingsService>()?.SaveSettings("停止当前应用程序。");
            IAppHost.Host?.Services.GetService<IAutomationService>()?.SaveConfig("停止当前应用程序。");
            IAppHost.Host?.Services.GetService<IProfileService>()?.SaveProfile();

            Current.Shutdown();

            if (AsyncBox.RelatedAsyncDispatchers.TryGetValue(Dispatcher, out var asyncDispatcherAwaiter))
            {
                var asyncDispatcher = await asyncDispatcherAwaiter;
                if (!asyncDispatcher.HasShutdownStarted)
                {
                    asyncDispatcher.InvokeShutdown();
                }
            }
        });
    }

    public override bool IsAssetsTrimmed() => IsAssetsTrimmedInternal;

    public override event EventHandler? AppStarted;
    public override event EventHandler? AppStopping;

    public override void Restart(bool quiet = false)
    {
        if (quiet)
        {
            Restart(["-m", "-q"]);
        }
        else
        {
            Restart(["-m"]);
        }
    }

    public override void Restart(string[] parameters)
    {
        Stop();

        var path = Environment.ProcessPath;
        if (path == null)
        {
            return;
        }

        var replaced = path.Replace(".dll", ".exe");
        var startInfo = new ProcessStartInfo(replaced);

        foreach (var i in parameters)
        {
            startInfo.ArgumentList.Add(i);
        }

        Process.Start(startInfo);
    }
}