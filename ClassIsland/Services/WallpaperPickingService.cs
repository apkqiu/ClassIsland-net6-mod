#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassIsland.Core;
using ClassIsland.Core.Helpers.Native;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

using Application = System.Windows.Application;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace ClassIsland.Services;

/// <summary>
/// 壁纸主题色提取服务。
///
/// <para>线程模型：</para>
/// <list type="bullet">
/// <item>重活（截图 / 颜色量化 / 排序 / BitmapImage 转换）全部在 ThreadPool 上执行。</item>
/// <item>绑定属性（<see cref="WallpaperImage"/>、<see cref="WallpaperColorPlatte"/>）
///       以及 Settings 缓存的写入，统一通过 <see cref="Dispatcher"/> 回到 UI 线程。</item>
/// <item>用 <see cref="SemaphoreSlim"/> 保证同一时刻只有一个提取流程在跑。</item>
/// </list>
/// </summary>
public sealed class WallpaperPickingService : IHostedService, INotifyPropertyChanged, IDisposable
{
    private const string DesktopWindowClassName = "Progman";
    private const int MaxColorCount = 5;

    private readonly SettingsService _settingsService;
    private readonly ILogger<WallpaperPickingService> _logger;
    private readonly DispatcherTimer _updateTimer;
    private readonly SemaphoreSlim _runLock = new(1, 1);
    private readonly Dispatcher? _dispatcher;

    private ObservableCollection<Color> _wallpaperColorPlatte = new();
    private BitmapImage _wallpaperImage = new();
    private int _isWorkingFlag;
    private bool _disposed;

    public RegistryNotifier RegistryNotifier { get; }

    public WallpaperPickingService(SettingsService settingsService, ILogger<WallpaperPickingService> logger)
    {
        _settingsService = settingsService;
        _logger = logger;
        _dispatcher = Application.Current?.Dispatcher;

        _updateTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(
                Math.Max(1, settingsService.Settings.WallpaperAutoUpdateIntervalSeconds))
        };
        _updateTimer.Tick += OnUpdateTimerTick;

        RegistryNotifier = new RegistryNotifier(
            RegistryNotifier.HKEY_CURRENT_USER,
            "Control Panel\\Desktop");
        RegistryNotifier.RegistryKeyUpdated += OnRegistryKeyUpdated;

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        settingsService.Settings.PropertyChanged += OnSettingsPropertyChanged;
        AppBase.Current.AppStopping += OnAppStopping;

        RegistryNotifier.Start();
        UpdateTimerEnableState();
    }

    #region 公共属性

    public ObservableCollection<Color> WallpaperColorPlatte
    {
        get => _wallpaperColorPlatte;
        private set
        {
            if (ReferenceEquals(value, _wallpaperColorPlatte)) return;
            _wallpaperColorPlatte = value;
            OnPropertyChanged();
        }
    }

    public BitmapImage WallpaperImage
    {
        get => _wallpaperImage;
        private set
        {
            if (ReferenceEquals(value, _wallpaperImage)) return;
            _wallpaperImage = value;
            OnPropertyChanged();
        }
    }

    public bool IsWorking
    {
        get => Volatile.Read(ref _isWorkingFlag) != 0;
        private set
        {
            var flag = value ? 1 : 0;
            if (Interlocked.Exchange(ref _isWorkingFlag, flag) == flag) return;
            OnPropertyChanged();
        }
    }

    #endregion

    #region 静态工具方法

    /// <summary>
    /// 将 RGB 颜色转换成 HSV。色相 hue 目前未被使用，保留 out 参数以兼容旧调用。
    /// </summary>
    public static void ColorToHsv(Color color, out double hue, out double saturation, out double value)
    {
        var max = Math.Max(color.R, Math.Max(color.G, color.B));
        var min = Math.Min(color.R, Math.Min(color.G, color.B));

        hue = 0;
        saturation = (max == 0) ? 0 : 1d - (1d * min / max);
        value = max / 255d;
    }

    public static Bitmap? GetScreenShot(string className)
    {
        var hwnd = NativeWindowHelper.FindWindowByClass(className);
        if (hwnd == IntPtr.Zero) return null;
        return WindowCaptureHelper.CaptureWindowBitBlt(hwnd);
    }

    #endregion

    #region 核心流程

    /// <summary>
    /// 触发一次壁纸主题色提取。若已有实例在运行则立即返回（不会排队）。
    /// </summary>
    public async Task GetWallpaperAsync()
    {
        // 非阻塞地尝试获取执行权；获取不到说明已有一次提取正在进行
        if (!await _runLock.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        IsWorking = true;
        _logger.LogInformation("正在提取壁纸主题色。");

        try
        {
            // 1) 后台：截图 + 颜色量化 + 排序，产出不可变的 (BitmapImage, List<Color>)
            var result = await Task.Run(CaptureAndProcessWallpaper).ConfigureAwait(false);

            if (result is null)
            {
                _logger.LogError("获取壁纸失败。");
                return;
            }

            // 2) UI 线程：把结果写进绑定属性 + 同步缓存
            await ApplyResultAsync(result.Value).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "无法提取壁纸主题色");
        }
        finally
        {
            // 无论成功 / 失败 / 取消，都保证能复位并释放锁
            IsWorking = false;
            _runLock.Release();
        }
    }

    /// <summary>
    /// 在线程池上执行：截图 → 颜色量化 → 排序。返回可跨线程使用的只读结果。
    /// </summary>
    private (BitmapImage Image, List<Color> Colors)? CaptureAndProcessWallpaper()
    {
        var settings = _settingsService.Settings;

        Bitmap? bitmap = settings.ColorSource == 3
            ? GetFullScreenShot(ResolveCaptureScreen(settings))
            : settings.IsFallbackModeEnabled
                ? GetFallbackWallpaper()
                : GetScreenShot(string.IsNullOrEmpty(settings.WallpaperClassName)
                    ? DesktopWindowClassName
                    : settings.WallpaperClassName);

        if (bitmap is null) return null;

        try
        {
            // 生成 BitmapImage 并 Freeze，之后就能安全地从任意线程使用
            var image = BitmapConveters.ConvertToBitmapImage(bitmap, bitmap.Width);
            if (image.CanFreeze && !image.IsFrozen)
            {
                image.Freeze();
            }

            var right = settings.TargetLightValue - 0.5;
            var left = settings.TargetLightValue + 0.5;

            var colors = ColorOctTreeNode.ProcessImage(bitmap)
                .OrderByDescending(i =>
                {
                    var c = (Color)ColorConverter.ConvertFromString(i.Key);
                    ColorToHsv(c, out _, out var s, out var v);
                    return (s + (v * (-(v - right) * (v - left) * 4))) * Math.Log2(i.Value);
                })
                .ThenByDescending(i => i.Value)
                .Take(MaxColorCount)
                .Select(i => (Color)ColorConverter.ConvertFromString(i.Key))
                .ToList();

            return (image, colors);
        }
        finally
        {
            // GDI+ 资源必须及时释放
            bitmap.Dispose();
        }
    }

    /// <summary>
    /// 把后台计算好的结果应用到 UI 绑定属性 + Settings 缓存。整体在 UI 线程上执行。
    /// </summary>
    private Task ApplyResultAsync((BitmapImage Image, List<Color> Colors) result)
    {
        return InvokeOnDispatcherAsync(() =>
        {
            WallpaperImage = result.Image;

            WallpaperColorPlatte.Clear();
            foreach (var color in result.Colors)
            {
                WallpaperColorPlatte.Add(color);
            }

            SyncCachedPlatte();
        });
    }

    /// <summary>
    /// 把当前色板同步到 Settings 缓存。调用前应确保在 UI 线程上。
    /// </summary>
    private void SyncCachedPlatte()
    {
        var settings = _settingsService.Settings;
        var idx = settings.SelectedPlatteIndex;

        var needsUpdate =
            idx < 0
            || settings.WallpaperColorPlatte.Count <= idx
            || WallpaperColorPlatte.Count <= idx
            || settings.WallpaperColorPlatte[idx] != WallpaperColorPlatte[idx];

        if (!needsUpdate) return;

        settings.WallpaperColorPlatte.Clear();
        foreach (var color in WallpaperColorPlatte)
        {
            settings.WallpaperColorPlatte.Add(color);
        }
        settings.SelectedPlatteIndex = 0;
    }

    private static Screen ResolveCaptureScreen(dynamic settings)
    {
        var screens = Screen.AllScreens;
        var index = (int)settings.WindowDockingMonitorIndex;
        return index >= 0 && index < screens.Length
            ? screens[index]
            : Screen.PrimaryScreen!;
    }

    /// <summary>
    /// 直接抓取指定屏幕的全部像素。
    /// </summary>
    private Bitmap? GetFullScreenShot(Screen screen)
    {
        try
        {
            var baseImage = new Bitmap(screen.Bounds.Width, screen.Bounds.Height);
            using var g = Graphics.FromImage(baseImage);
            g.CopyFromScreen(new Point(0, 0), new Point(0, 0), screen.Bounds.Size);
            return baseImage;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "获取屏幕截图失败。");
            return null;
        }
    }

    /// <summary>
    /// 兼容模式：从注册表读取壁纸文件路径并按比例缩放。
    /// </summary>
    public Bitmap? GetFallbackWallpaper()
    {
        _logger.LogInformation("正在以兼容模式获取壁纸。");

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey("Control Panel\\Desktop");
            var path = (string?)key?.GetValue("WallPaper");
            if (path is null) return null;

            var bounds = Screen.PrimaryScreen!.Bounds;
            using var image = Image.FromFile(path);

            var scale = image.Width > image.Height
                ? 1.0 * bounds.Height / image.Height
                : 1.0 * bounds.Width / image.Width;

            return new Bitmap(image, (int)(image.Width * scale), (int)(image.Height * scale));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "以兼容模式获取壁纸失败。");
            return null;
        }
    }

    #endregion

    #region 事件处理器（全部 async void 都必须自带 try/catch）

    private async void OnUpdateTimerTick(object? sender, EventArgs e)
    {
        try
        {
            _logger.LogInformation("自动提取主题色Timer触发。");
            await GetWallpaperAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "自动提取主题色失败。");
        }
    }

    private async void OnRegistryKeyUpdated()
    {
        try
        {
            _logger.LogInformation("壁纸注册表项更新触发。");
            await GetWallpaperAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "注册表触发提取失败。");
        }
    }

    private async void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.Desktop) return;

        try
        {
            _logger.LogInformation("UserPreferenceChanged事件更新触发。");
            await GetWallpaperAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "UserPreferenceChanged 触发提取失败。");
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SettingsService.Settings.WallpaperAutoUpdateIntervalSeconds):
                UpdateTimerInterval();
                break;
            case nameof(SettingsService.Settings.IsWallpaperAutoUpdateEnabled):
            case nameof(SettingsService.Settings.ColorSource):
                UpdateTimerEnableState();
                break;
        }
    }

    private void OnAppStopping(object? sender, EventArgs e) => Dispose();

    #endregion

    #region 定时器控制

    private void UpdateTimerInterval()
    {
        RunOnTimerDispatcher(() =>
        {
            var seconds = Math.Max(1, _settingsService.Settings.WallpaperAutoUpdateIntervalSeconds);
            _updateTimer.Interval = TimeSpan.FromSeconds(seconds);
        });
    }

    private void UpdateTimerEnableState()
    {
        RunOnTimerDispatcher(() =>
        {
            var settings = _settingsService.Settings;
            var shouldRun =
                (settings.ColorSource == 1 && settings.IsWallpaperAutoUpdateEnabled)
                || settings.ColorSource == 3;

            if (shouldRun) _updateTimer.Start();
            else _updateTimer.Stop();
        });
    }

    private void RunOnTimerDispatcher(Action action)
    {
        var dispatcher = _updateTimer.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    #endregion

    #region IHostedService

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    #endregion

    #region IDisposable

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        // 1) 定时器
        try { _updateTimer.Stop(); } catch { /* ignore */ }
        _updateTimer.Tick -= OnUpdateTimerTick;

        // 2) 系统 & 设置事件
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _settingsService.Settings.PropertyChanged -= OnSettingsPropertyChanged;
        AppBase.Current.AppStopping -= OnAppStopping;

        // 3) 注册表监听
        RegistryNotifier.RegistryKeyUpdated -= OnRegistryKeyUpdated;
        try { RegistryNotifier.Stop(); } catch { /* ignore */ }

        // 4) 信号量
        try { _runLock.Dispose(); } catch { /* ignore */ }
    }

    #endregion

    #region INotifyPropertyChanged

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        var handler = PropertyChanged;
        if (handler is null) return;

        if (_dispatcher is null || _dispatcher.CheckAccess())
        {
            handler(this, new PropertyChangedEventArgs(propertyName));
        }
        else
        {
            // 保证绑定更新发生在 UI 线程
            _dispatcher.BeginInvoke(() =>
                handler(this, new PropertyChangedEventArgs(propertyName)));
        }
    }

    #endregion

    #region Dispatcher 辅助

    /// <summary>
    /// 在 UI 线程上执行 <paramref name="action"/>；若已经在 UI 线程或没有 Dispatcher，
    /// 直接同步执行。
    /// </summary>
    private Task InvokeOnDispatcherAsync(Action action)
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        return dispatcher.InvokeAsync(action).Task;
    }

    #endregion
}