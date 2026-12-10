using System.Diagnostics;
﻿using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MechrevoLite;
using MechrevoLite.Battery;
using MechrevoLite.Diagnostics;
using MechrevoLite.Display;
using MechrevoLite.Gpu;
using MechrevoLite.Gpu.NVidia;
using L_Mechrevo.WpfP0.Services;
using System.Windows.Interop;
using System.Windows.Threading;

using L_Mechrevo.WpfP0.Resources;
namespace L_Mechrevo.WpfP0;

/// <summary>核显省电行的渲染快照：硬件读取在后台完成，界面只按快照刷。</summary>
internal readonly record struct IgpuVisualSnapshot(int GpuMode, bool HotSwap, bool PendingRestart, int SaveMode, bool SwitchSupported);
internal sealed class DragGhostAdorner : Adorner
{
    private readonly VisualBrush _brush;
    private readonly Size _size;
    private Point _position;

    public DragGhostAdorner(UIElement adorned, FrameworkElement source)
        : base(adorned)
    {
        _brush = new VisualBrush(source);
        _size = new Size(Math.Max(1, source.ActualWidth), Math.Max(1, source.ActualHeight));
        IsHitTestVisible = false;
    }

    public void SetPosition(Point point)
    {
        _position = new Point(point.X - _size.Width / 2, point.Y - _size.Height / 2);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        drawingContext.PushOpacity(0.82);
        drawingContext.DrawRectangle(_brush, null, new Rect(_position, _size));
        drawingContext.Pop();
    }
}

public partial class OriginalStyleWindow : Window
{
    private bool _dark = true;
    private bool _syncingBrightness;
    private bool _syncingCalibration;
    private OverlayWindow? _overlayWindow;
    private readonly L_Mechrevo.WpfP0.Services.BackendHost _backendHost = new();
    private MainWindow? _wideWindow;
    private readonly DispatcherTimer _wideWindowCacheTimer = new()
    {
        Interval = TimeSpan.FromSeconds(1)
    };
    private readonly DispatcherTimer _miniRenderCacheTimer = new()
    {
        Interval = TimeSpan.FromSeconds(1)
    };
    private object? _miniCachedContent;
    private AppServices? _services;
    private IDashboardCommands? _dashboardCommands;
    internal event Action? BackendReady;
    internal BackendProbe? CurrentBackend => _backendProbe;

    /// <summary>是否提供「GCU 模式 / EC 模式」切换：门控在后端求值，界面只读结论。</summary>
    /// <summary>设置里是否显示「控制模式」卡片：非同方模具（宝龙达等）不显示。</summary>
    /// <para>GCU 未连接时后端能力位可能给不出结论，这里再按机器事实兜一层，避免卡片整块消失。</para>
    /// <summary>本机有没有「显卡模式」三档切换选项（核显/混合/独显）：设置里的「核显模式显示」卡片跟它一起开关。</summary>
    /// <para>没有可切的目标时关联的行显示策略也没有意义，所以整张卡片都不出现。</para>
    internal bool GpuModeSwitchRowAvailable
    {
        get
        {
            if (_gpuModeRowVisibleCache.HasValue)
            {
                return _gpuModeRowVisibleCache.Value;
            }

            try
            {
                var hw = _backendProbe?.Hw;
                bool igpuOnlyMachine = hw != null
                    && L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.NoDgpu
                    && !hw.DgpuEverPresent;
                bool gpuSwitchSupported = L_Mechrevo.WpfP0.Services.WpfBackend.FeatureOrHardware(
                    "GpuModeSwitch",
                    hw?.CanOfferGpuModeSwitch ?? (L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("DgpuDirect")
                        || L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("IgpuOnly")
                        || L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("GpuHotSwap")));
                return gpuSwitchSupported && !igpuOnlyMachine;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>显卡段刷新时回填，跟 GpuModeRow 的可见性同源。</summary>
    private bool? _gpuModeRowVisibleCache;

    /// <summary>声明表里写死没有 Logo 灯通道（code-01 / wujie-x 这类）。</summary>
    internal bool LogoDeclaredNone => WpfBackend.IsDeclaredAbsent("logoLight");
    internal bool LightbarDeclaredNone => WpfBackend.IsDeclaredAbsent("lightbar");

    internal bool IsTongfangFamilyForSettings => WpfBackend.ShowControlModeCard;

    /// <summary>控制模式卡片的判定依据，仅用于诊断日志。</summary>
    internal string ControlModeCardReason => L_Mechrevo.WpfP0.Services.WpfBackend.ControlModeSwitchReason;
    private bool _overlayPreloaded;
    private volatile bool _appClosing;
    private bool _gpuBootChecksStarted;
    private bool _wideMode;
    private TrayIconService? _trayIcon;
    private HotkeyService? _hotkeyService;
    private bool _firstRunChecked;
    private bool _updateCheckStarted;
    private bool _perfRestoreStarted;
    private CustomModeWindow? _customModeWindow;
    private readonly DispatcherTimer _lightingIdleTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    // 小窗传感器读数：250 ms 问一次共享快照，只有"快照真的变了"才更新那两行（不挂 2 s 的整页心跳）。
    private readonly DispatcherTimer _miniSensorTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    // UI 线程看门狗：定时器本身跑在 UI 线程上，所以“该来没来”就等于界面被占住了。
    private readonly DispatcherTimer _uiWatchdog = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly System.Diagnostics.Stopwatch _uiWatch = System.Diagnostics.Stopwatch.StartNew();
    private long _uiWatchLast;
    private L_Mechrevo.WpfP0.Services.SensorSnapshot? _lastMiniSnapshot;
    private long _miniLastPushTick;
    private bool _lightingIdleSuspended;
    private long _lastLightingConnectionGeneration = -1;
    private WeakReference<BackendProbe>? _lastLightingProbe;
    private long _lastLightingRestoreTick;
    private readonly long _bootTick = Environment.TickCount64;
    private bool _gcuStartupDeferred;
    private readonly bool?[] _pendingChannelPower = new bool?[4];
    private readonly long[] _pendingChannelTick = new long[4];
    private System.Windows.Interop.HwndSource? _powerBroadcastSource;
    // ⭐ task-30：盖子开关监听（独立 message-only 窗口；不挂主窗 WndProc）
    private L_Mechrevo.WpfP0.Services.LidSwitchService? _lidSwitch;
    private bool[]? _lightingIdleSwitchSnapshot;
    private bool _lightingPowerSuspended;
    private bool _sleepKeyboardLightWasOn;
    private bool _lightingPowerBusy;
    private bool _syncingLiquid;
    private WaterCoolerRoutingService? _waterCoolerRouting;
    private bool _syncingLiquidLight;
    private Grid? _liquidLightRow;
    private ComboBox? _liquidLightCombo;
    private Button? _liquidLightColorButton;
    private TextBlock? _liquidLightStatus;
    private bool _syncingLighting;
    private bool _welcomeEffectBusy;
    private bool _welcomeSentForBoot;
    private bool _welcomeSentForWake;
    private long _lastWakeRestoreTick;
    private readonly System.Threading.SemaphoreSlim _keyboardLightApplyLock = new(1, 1);
    private readonly System.Threading.SemaphoreSlim _hidApplyLock = new(1, 1);
    private int _lightingReassertGeneration;
    private int _capabilityWarmupGeneration;
    private int _hidApplyGeneration;
    private object? _stateHookedHw;
    private bool? _pendingKeyboardPower;
    private long _pendingKeyboardPowerTick;
    private long _keyboardLightUiLockUntil;
    private bool _syncingPerfConfig;
    private int _pendingMode = -1;
    private int _lastNucEcMode = -2;
    private int _lastObservedGcuMode = -2;
    private int _lastObservedGcuRawMode = -2;

    /// <summary>进入自定义档那一刻固件报的档位字节（-2=不在自定义）：用来区分"回读噪声"与"真的外部切档"。</summary>
    private static int _customEnterRawMode = -2;

    /// <summary>
    /// 自定义档在固件里没有槽位的机型（高亮只能听软件记忆，固件回读永远只有平衡/性能/静音）：
    /// 硬件层能力位 + Intel 星耀的静态身份（XingyaoLocalReady 要等后端就绪才置位，启动早期会漏）。
    /// 判据只在这里定义一次，别在各分支里再手写一遍。
    /// </summary>
    /// <summary>固件里没有独立自定义档位的机型（无界全系）：按机型身份判定，⛔ 不依赖后端是否就绪。</summary>
    private static bool HasNoFirmwareCustomSlot()
    {
        var caps = MechrevoLite.Contracts.MechrevoDeviceCapabilities.Current;
        string text = ((caps.Model ?? string.Empty) + "|" + (caps.BaseboardProduct ?? string.Empty)
            + "|" + (caps.SystemFamily ?? string.Empty) + "|" + (caps.SystemSku ?? string.Empty)).ToUpperInvariant();
        return text.Contains("WUJIE") || text.Contains("无界");
    }
    private static bool LocalOnlyCustomMachine =>
        L_Mechrevo.WpfP0.Services.WpfBackend.MachineCustomModeIsLocalOnly
        || (L_Mechrevo.WpfP0.Services.WpfBackend.IsIntelCpu()
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily
            && L_Mechrevo.WpfP0.Services.WpfBackend.IsXingyaoPlatform)
        // 无界这类机型即使后端没就绪（EC-only 首页）也没有固件自定义槽位：按静态身份兜一层。
        || HasNoFirmwareCustomSlot();
    private long _lastPerfKeyOsdTick;
    private long _lastSwitchModeOsdTick;
    private int _lastKeyboardBrightnessOsd = -2;
    /// <summary>上一次已按模式套用过风扇档的模式 id（用于“切档时套用各自记忆”）。</summary>
    private string? _fanTierModeApplied;
    private bool? _lastKeyboardPowerForOsd;
    private long _keyboardOsdSilentUntil = Environment.TickCount64 + 8000;
    private static long _keyboardBrightnessOsdSuppressUntil;

    internal static void SuppressKeyboardBrightnessOsd(int milliseconds)
    {
        if (milliseconds > 0)
        {
            _keyboardBrightnessOsdSuppressUntil = Environment.TickCount64 + milliseconds;
        }
    }
    private int _lastTouchpadOsd = -2;
    private int _lastFnLockOsd = -2;
    private long _lastAirplaneHotkeyTick;
    private long _lastNumpadHotkeyTick;
    private long _lastBrightnessHotkeyTick;
    private int _lastKbdHotkeyLevel = -1;
    private readonly HashSet<MechrevoLite.Helpers.RadioSwitchKind> _radioOsdPrimed = new();
    private bool _modeSwitchInFlight;

    /// <summary>点自定义到档位生效之间置位：这期间不重绘档位高亮。</summary>
    private bool _customUiOpening;
    private int _modeRequestId;
    private string _ecLocalModeDetail = "";

    /// <summary>EC 直连点内置档：先按基线恢复上一个档改过的系统项，再写 EC 档位。</summary>
    private async Task<bool> ApplyEcLocalModeAsync(int mode)
    {
        await MechrevoLite.Mode.PerfModeService.RestoreSystemsForEcLocalSwitchAsync(mode);
        bool applied = L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryApplyMode(mode, out string detail);
        _ecLocalModeDetail = detail ?? "";
        return applied;
    }
    private long _pendingModeTick;
    private int _lastDbVisualMode = int.MinValue;
    private bool _powerSessionEventsHooked;
    private bool _sessionLocked;
    private bool _lastPowerLineOnline;
    private int _powerSettleGeneration;
    private long _resumeShowSuppressUntil;
    private int _cleanExitMarked;
    private string _customWindowModeId = "";
    private bool _perfConfigBuilt;
    private bool _moreSwitchesHasGcuOsd;
    private bool _moreSwitchesHasCopilot;
    private bool _gpuPromptOpen;
    private bool _syncingDisplayEffect;
    private bool _syncingBatteryLimit;
    // 核显省电行状态读取节流（读显卡模式约 0.2-0.3 秒，不必每次心跳都读）。
    private long _lastIgpuVisualMs;
    private int _igpuVisualRefreshBusy;

    /// <summary>滑块停手 500ms 后才下发，拖动过程中不反复写 EC、不反复钉门控。</summary>
    private DispatcherTimer? _batteryLimitDebounce;

    private int _batteryLimitPendingPercent = -1;

    // 电池三档：用户刚点过的档位与时间戳（2.5 秒内不被后端回包覆盖）。
    private int _batteryModeLockedMode = -1;

    /// <summary>用户选档后的锁定窗口：这段时间内高亮只认用户选的档。</summary>
    private const long BatteryModeLockMs = 2500;

    private bool BatteryModeLocked => _batteryModeLockedMode >= 0
        && Environment.TickCount64 - _batteryModeLockedAt < BatteryModeLockMs;

    private void LockBatteryMode(int mode, string source)
    {
        _batteryModeLockedMode = mode;
        _batteryModeLockedAt = Environment.TickCount64;
        Logger.WriteLine("[battery-ui] 用户选档 mode=" + mode + " 来源=" + source + " ⇒ 锁 " + BatteryModeLockMs + "ms");
    }

    private static void LogBatteryHighlight(int mode, string source)
    {
        Logger.WriteErrorIfChanged("battery-ui-hl", "[battery-ui] 高亮 mode=" + mode + " 来源=" + source);
    }
    private long _batteryModeLockedAt;
    private bool _batteryLimitLoaded;
    private bool _xingyaoChargeLoaded;
    private bool? _chargeLimitChannelProbe;
    private long _chargeLimitChannelProbeTick;
    private BackendProbe? _backendProbe;
    private IDisposable? _performanceKey;
    // 托盘/后台默认 2s；悬浮窗打开时临时提到 1s。
    private readonly DispatcherTimer _backendTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
    // GCU 性能键兜底：不依赖界面可见性/ACPI 事件，700ms 观察实际档位。
    private readonly DispatcherTimer _gcuModeOsdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly DispatcherTimer _miniHeightSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
    private const string MiniHeightConfigKey = "mini_window_height";
    private bool _restoringMiniHeight;
    private bool _syncingMainScrollBar;
    private readonly DispatcherTimer _backendRetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
    private bool _sensorDemandSuspended;
    private int _sensorDemandBusy;
    private readonly DispatcherTimer _statusResetTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
    private readonly string _statusResetText = L_Mechrevo.WpfP0.Services.WpfBackend.ReleaseVersion.Split('-')[^1];
    private bool _connectAttempting;
    private enum BackendRoute { None, Gcu, Ec, Local }
    private BackendRoute _backendRoute = BackendRoute.None;

    /// <summary>EC 模式已开启（不代表路由已经落到 EC）。</summary>
    private bool IsEcModeActive => L_Mechrevo.WpfP0.Services.WpfBackend.GcuActive;

    /// <summary>当前是否处于 EC-only 本地路由（EC 模式已接管且路由落在 EC）。</summary>
    private bool IsEcLocalRoute =>
        IsEcModeActive && _backendRoute == BackendRoute.Ec;

    /// <summary>
    /// 本机能否用 EC 直写控制档位：除了"路由落在 EC"，还包括
    /// 「声明是 GCU、但 GCU 实际连不上 ⇒ 已落到 EC-only 首页」这种情况。
    /// </summary>
    private bool EcLocalControl =>
        IsEcLocalRoute || (IsEcModeActive && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected);
    private int _lastEcOnlyVisual = -1;

    /// <summary>待确认的 EC 视觉档：连续两次读到同一个新值才认，防止写入中间态把档位打回去。</summary>
    private int _pendingEcOnlyVisual = -1;
    private int _gcuConnectFailures;
    private const string QuickTilesConfigKey = "perf_quick_tiles";
    private const string QuickTilesEmptySentinel = "-";
    private static readonly string[] DefaultQuickTileKeys = { "fanboost", "webcam", "micmute", "winkey", "monitoroff" };
    private static readonly (string Key, string Label, string Glyph)[] QuickTileCatalog =
    {
        ("touchpad", QuickSwitchService.Label("touchpad", "触摸板"), "\uE7C9"), ("touchpadtoggle", QuickSwitchService.Label("touchpadtoggle", "触摸板切换键"), "\uE7C9"),
        ("wifi", "WiFi", "\uE701"), ("bt", QuickSwitchService.Label("bt", "蓝牙"), "\uE702"),
        ("webcam", QuickSwitchService.Label("webcam", "摄像头"), "\uE722"), ("micmute", QuickSwitchService.Label("micmute", "麦克风"), "\uE720"),
        ("numpad", QuickSwitchService.Label("numpad", "小键盘锁"), "Num"), ("winkey", QuickSwitchService.Label("winkey", "禁用Win键"), "winlogo"),
        ("fnkey", QuickSwitchService.Label("fnkey", "Fn键锁"), "Fn"), ("capslock", QuickSwitchService.Label("capslock", "大小写锁定"), "Aa"),
        ("osd", QuickSwitchService.Label("osd", "OSD提示"), "\uE7F4"), ("gcuosd", "GCU-OSD", "\uE7F4"), ("copilot", QuickSwitchService.Label("copilot", "Copilot键锁"), "copilot"),
        ("usb", QuickSwitchService.Label("usb", "关机USB供电"), "\uE88E"), ("acrecovery", QuickSwitchService.Label("acrecovery", "来电自启"), "\uE7E8"),
        ("highperf", QuickSwitchService.Label("highperf", "高性能电源"), "\uE945"), ("apuboost", QuickSwitchService.Label("apuboost", WpfStrings.QuickApuBoost), "\uE9D9"),
        ("fanboost", QuickSwitchService.Label("fanboost", "强冷"), "fanboost"), ("deepsleep", QuickSwitchService.Label("deepsleep", "深度睡眠"), "\uE708"),
        ("gamewhitelist", QuickSwitchService.Label("gamewhitelist", "游戏白名单"), "\uE7FC"), ("cpuadvperf", QuickSwitchService.Label("cpuadvperf", "解锁BIOS菜单"), "\uE7EF"),
        ("transparency", QuickSwitchService.Label("transparency", "系统透明效果"), "\uE790"),
        ("darktheme", QuickSwitchService.Label("darktheme", "系统深色主题"), "\uE793"), ("monitoroff", QuickSwitchService.Label("monitoroff", "息屏"), "\uE7F4"),
        ("winupdate", QuickSwitchService.Label("winupdate", "禁用Win更新"), "\uE895")
    };

    /// <summary>复用快捷磁贴目录里的图标，供 OSD 等复用，避免另造一套图标。</summary>
    internal static string QuickGlyph(string key)
    {
        foreach ((string Key, string Label, string Glyph) item in QuickTileCatalog)
        {
            if (string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return item.Glyph;
            }
        }
        return "\uE7F4";
    }

    public OriginalStyleWindow()
    {
        InitializeComponent();
        UiTrace.Start(Dispatcher);
        AutoRefreshSwitch.Visibility = SupportsAutoRefresh ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _ = Task.Run(WpfBackend.LogMachineProbeOnce);
        Closed += (_, _) => L_Mechrevo.WpfP0.Services.KeyboardKeyProbe.Stop();
        MainScroll.PreviewMouseWheel += MainScroll_PreviewMouseWheel;
        L_Mechrevo.WpfP0.Services.WindowWorkAreaPolicy.ClampOnLoaded(this);
        RestoreSavedMiniHeight();
        _miniHeightSaveTimer.Tick += (_, _) =>
        {
            _miniHeightSaveTimer.Stop();
            SaveMiniHeight();
        };
        SizeChanged += (_, _) => { L_Mechrevo.WpfP0.Services.WindowInteractionState.Note(); ScheduleMiniHeightSave(); };
        LocationChanged += (_, _) => L_Mechrevo.WpfP0.Services.WindowInteractionState.Note();
        PreviewMouseWheel += (_, _) => L_Mechrevo.WpfP0.Services.WindowInteractionState.Note();
        _statusResetTimer.Tick += (_, _) =>
        {
            _statusResetTimer.Stop();
            if (StatusText != null)
            {
                StatusText.Text = _statusResetText;
            }
        };
        System.ComponentModel.DependencyPropertyDescriptor? statusTextDescriptor =
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
        statusTextDescriptor?.AddValueChanged(StatusText, (_, _) => ScheduleStatusReset());
        Loaded += (_, _) => ScheduleStatusReset();
        Loaded += (_, _) => StartSilentUpdateCheckIfAllowed();
        Closed += (_, _) =>
        {
            _statusResetTimer.Stop();
            SaveMiniHeight();
        };
        _dark = ResolveStartupDarkTheme();
        AppTheme.Apply(_dark);
        ApplySavedAccent();
        ThemeButton.Content = _dark ? WpfStrings.LightTheme : WpfStrings.DarkTheme;
        FontFamily = (System.Windows.Media.FontFamily)Application.Current.Resources["AppFontFamily"];
        InitializeQuickTileDrag();
        HookPowerSessionEvents();
        InitializeLidSwitchMonitor();
        Closed += (_, _) =>
        {
            _powerBroadcastSource?.RemoveHook(PowerBroadcastHook);
            _lidSwitch?.Dispose();
            _lidSwitch = null;
            UnhookPowerSessionEvents();
            MarkCleanExitForShutdown("窗口 Closed");
            if (_stateHookedHw != null)
            {
                L_Mechrevo.WpfP0.Services.WpfBackend.UnhookHwStateChanged(_stateHookedHw, OnHardwareLightingStateChanged, OnHardwareModeChanged);
                _stateHookedHw = null;
            }
        };
        SourceInitialized += (_, _) =>
        {
            HideMinMaxButtons();
            ApplyDarkTitleBar(_dark);
            ApplyRoundedCorners();
        };
        ApplyDarkTitleBar(_dark);
        ApplyDockOpacity();
        MigrateButtonOpacityDefault();
        ApplyButtonOpacity();
        _gcuModeOsdTimer.Tick += (_, _) => TimedUiAction("PollGcuModeOsd", PollGcuModeOsd);
        _gcuModeOsdTimer.Start();
        MechrevoLite.Helpers.MicrophoneService.MutedChanged += OnMicMutedChanged;
        MechrevoLite.Helpers.MicrophoneService.StartMonitoring();
        Closed += (_, _) => StopAcpiAndMicrophoneMonitoring();
        LockKeyOsdService.Changed += OnLockKeyChanged;
        MechrevoLite.Helpers.RadioSwitch.StateChanged += OnRadioStateChanged;
        _backendTimer.Tick += (_, _) =>
        {
            if (_backendProbe == null)
            {
                return;
            }
            // 离电档位灰态：纯属性赋值，2s 一次代价可忽略（窗口不可见时也要保持正确）。
            ApplyPerfBatteryLock();
            bool consumer = HasVisibleSensorConsumer();
            ApplySensorDemandState(consumer);
            if (!consumer)
            {
                _trayIcon?.SetTooltip("L-Mechrevo");
                L_Mechrevo.WpfP0.Services.MemoryTrimService.TrimIfIdle(idle: true);
                return;
            }
            _ = RefreshFromBackendAsync();
        };
        _lightingIdleTimer.Tick += (_, _) => _ = CheckLightingIdleAsync();
        _lightingIdleTimer.Start();
        _uiWatchLast = _uiWatch.ElapsedMilliseconds;
        _uiWatchdog.Tick += (_, _) =>
        {
            long nowTick = _uiWatch.ElapsedMilliseconds;
            long drift = nowTick - _uiWatchLast - 100;
            _uiWatchLast = nowTick;
            if (drift >= 400)
            {
                Logger.WriteError("[ui-stall] UI 线程卡 " + drift + "ms");
            }
        };
        _uiWatchdog.Start();
        MechrevoLite.Update.UpdateChecker.UpdateAvailabilityChanged += OnUpdateAvailabilityChanged;
        Closed += (_, _) => MechrevoLite.Update.UpdateChecker.UpdateAvailabilityChanged -= OnUpdateAvailabilityChanged;
        Loaded += (_, _) => SetUpdateBadge(MechrevoLite.Update.UpdateChecker.HasAvailableUpdate);
        Logger.WriteError("[boot-trace] 主窗口就绪");
        _backendRetryTimer.Tick += async (_, _) =>
        {
            if (WpfBackend.GcuConnectRetrySuppressed)
            {
                _backendRetryTimer.Stop();
                return;
            }
            if (_backendProbe == null)
            {
                await ConnectBackendAsync();
            }
            else
            {
                _backendRetryTimer.Stop();
            }
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) RefreshFromBackend();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                bool consumer = HasVisibleSensorConsumer();
                ApplySensorDemandState(consumer);
                if (!consumer)
                {
                    L_Mechrevo.WpfP0.Services.MemoryTrimService.TrimIfIdle(idle: true);
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        };
        Closed += (_, _) =>
        {
            _backendTimer.Stop();
            ApplySensorDemandState(consumer: false);
            _backendRetryTimer.Stop();
            _lightingIdleTimer.Stop();
            _waterCoolerRouting?.Dispose();
            _waterCoolerRouting = null;
            _backendProbe?.Dispose();
            _backendProbe = null;
            _backendHost.Dispose();
            _trayIcon?.Dispose();
            _trayIcon = null;
            _hotkeyService?.Dispose();
            _hotkeyService = null;
        };
        MechrevoLite.Helpers.ToastBridge.FailureCallback = message =>
        {
            if (StartupPopupGate.SuppressAutomaticPopup)
            {
                Logger.WriteLine("[startup] startup 参数：抑制错误 Toast：" + message);
                return;
            }
            if (L_Mechrevo.WpfP0.Services.WpfBackend.GcuWarmupActive && L_Mechrevo.WpfP0.Services.WpfBackend.GcuConnectedNow)
            {
                // 预热期（首次装载 GCU / 带 GCU 包装 LM / 从 EC 切回 GCU）功能位可能还没报齐，
                // 下发失败多为「功能未就绪」，不弹错误提示，只留日志。
                // ⚠️ 只对「GCU 已连上」的预热期生效；连不上不适用预热。
                Logger.WriteLine("[gcu-warmup] 预热期抑制错误 Toast（" + L_Mechrevo.WpfP0.Services.WpfBackend.GcuWarmupReason + "）：" + message);
                return;
            }
            ToastService.Show(message, failure: true);
        };
        MechrevoLite.Helpers.ToastBridge.NoticeCallback = message =>
        {
            if (StartupPopupGate.SuppressAutomaticPopup)
            {
                Logger.WriteLine("[startup] startup 参数：抑制通知 Toast：" + message);
                return;
            }
            ToastService.Show(message);
        };
        _trayIcon = new TrayIconService();
        _trayIcon.SetTheme(_dark);
        _trayIcon.ShowRequested += ShowFromTray;
        _trayIcon.SettingsRequested += () => new SettingsWindow(this).ShowDialog();
        _trayIcon.OverlayRequested += ToggleTrayOverlay;
        _trayIcon.OverlayLockRequested += ToggleTrayOverlayLock;
        _trayIcon.ExitRequested += () =>
        {
            Close();
            Application.Current.Shutdown();
        };
        _trayIcon.ModeRequested += RequestMode;
        _trayIcon.ModeRequestedEx += (mode, silentTurbo) =>
        {
            if (_backendProbe == null)
            {
                return;
            }
            _pendingMode = mode;
            _pendingModeTick = Environment.TickCount64;
            _ = SwitchModeAsync(mode, silentTurbo);
        };
        _trayIcon.StateProvider = BuildTrayMenuState;
        _trayIcon.FanBoostRequested += () =>
        {
            if (_backendProbe?.Hw != null)
            {
                bool current = _backendProbe.QuickState("fanboost");
                _ = _services != null
                    ? _services.Performance.SwitchFanBoostRawAsync(!current)
                    : _backendProbe.SwitchQuickAsync("fanboost", !current);
            }
        };
        _trayIcon.KeyboardLightingRequested += () => KeyboardLightEdit_Click(this, new RoutedEventArgs());
        _trayIcon.DiagnosticsRequested += () => _ = ExportDiagnosticPackAsync();
        _trayIcon.GpuModeRequested += mode =>
        {
            ToggleButton? target = mode switch
            {
                0 => GpuEcoButton,
                1 => GpuHybridButton,
                2 => GpuDirectButton,
                _ => null
            };
            if (target != null)
            {
                GpuMode_Click(target, new RoutedEventArgs());
            }
        };
        _trayIcon.CustomModeRequested += id => _ = ActivateTrayCustomAsync(id);
        _trayIcon.SilentTurboRequested += () => _ = TraySilentTurboAsync();
        Loaded += (_, _) => RestoreOverlayVisible();
        // 最小化/失焦时释放鼠标捕获：否则最小化前拖过悬浮窗/滑块，
        // 左键会被隐藏窗口一直捕获，桌面程序点不动，直到再次打开 LM。
        Deactivated += (_, _) => ReleaseAllMouseCapture();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                ReleaseAllMouseCapture();
                ScheduleIdleMemoryTrim();
            }
        };
        // 悬浮窗改为按需创建：启动期不再预加载，降低常驻内存。
        SourceInitialized += (_, _) =>
        {
            try
            {
                if (PresentationSource.FromVisual(this) is HwndSource inputSource)
                {
                    BuiltInKeyboardInput.Initialize(inputSource);
                    L_Mechrevo.WpfP0.Services.WpfBackend.SetPerKeyKeyDownProvider(BuiltInKeyboardInput.IsKeyDown);
                }
                _hotkeyService = new HotkeyService(this);
                _hotkeyService.ModeRequested += RequestMode;
                _hotkeyService.OverlayRequested += ToggleTrayOverlay;
                _hotkeyService.SettingsRequested += () => new SettingsWindow(this).ShowDialog();
                _hotkeyService.ShowRequested += ShowFromTray;
            }
            catch (Exception ex)
            {
                StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text + ex.Message;
            }
        };
        if (ModeGrid != null && ModeGrid.Children.Count > 1 && ModeGrid.Children[1] is ToggleButton defaultMode)
        {
            defaultMode.IsChecked = true;
            UpdateModeBorders(defaultMode);
            HighlightSegment(GpuDirectButton);
            HighlightSegment(BatteryLongButton);
        }
        MainScroll.SizeChanged += delegate
        {
            UpdateContentWidth();
            SyncMainScrollBar();
        };
        MainScroll.ScrollChanged += (_, _) => SyncMainScrollBar();
        SourceInitialized += (_, _) =>
        {
            WindowBackdrop.Apply(this);
            ApplyBackdropBackgroundState();
            _powerBroadcastSource = System.Windows.Interop.HwndSource.FromHwnd(
                new System.Windows.Interop.WindowInteropHelper(this).Handle);
            _powerBroadcastSource?.AddHook(PowerBroadcastHook);
        };
        Loaded += delegate
        {
            Dispatcher.BeginInvoke(new Action(UpdateContentWidth), System.Windows.Threading.DispatcherPriority.Loaded);
            ApplySavedQuickTiles();
            ApplyMoreSectionState();
            ApplySectionCollapseStates();
            RefreshBrightness();
            InitBatteryControls();
            InitLightingControls();
            NormalizeSegmentDefaults();
            ApplyDarkTitleBar(_dark);
            ApplyRoundedCorners();
            bool backgroundEnabled = MechrevoLite.AppConfig.Is("ui_bg_enabled");
            BackgroundToggle.IsChecked = backgroundEnabled;
            UpdateBackgroundVisibility();
            if (backgroundEnabled)
            {
                ReloadBackgroundImage();
            }
            _ = Dispatcher.BeginInvoke(new Action(() => _ = ConnectBackendAsync()), System.Windows.Threading.DispatcherPriority.Background);
            _ = RestoreFanBoostQuickOnStartupAsync();
            // 小窗读数自己的节拍：只读传感器缓存快照，不跟着 2 s 的整页心跳走。
            _miniSensorTimer.Tick += (_, _) => TimedUiAction("PumpMiniSensorLines", PumpMiniSensorLines);
            _miniSensorTimer.Start();
            // 静默开机启动只驻留托盘，不在这里弹宽屏；否则会出现“宽屏一闪又消失”。
            if (!L_Mechrevo.WpfP0.Services.StartupPopupGate.IsStartupLaunch
                && string.Equals(AppConfig.GetString("last_window_mode"), "wide", StringComparison.OrdinalIgnoreCase))
            {
                _ = Dispatcher.BeginInvoke(new Action(ShowWideWindow), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
        };
    }

    private const int GWL_STYLE = -16;
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WS_MAXIMIZEBOX = 0x00010000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    private void TitleClose_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        ScheduleIdleMemoryTrim();
    }

    private long _lastIdleMemoryTrimMs;

    /// <summary>
    /// 窗口收起来（关闭到托盘/最小化）后，若确实没有任何可见的传感器窗口，
    /// 空闲一会儿把工作集还给系统。托盘常驻程序靠这一步把常驻内存降下来。
    /// </summary>
    private void ScheduleIdleMemoryTrim()
    {
        if (Environment.TickCount64 - _lastIdleMemoryTrimMs < 300000)
        {
            return;
        }
        _lastIdleMemoryTrimMs = Environment.TickCount64;
        MechrevoLite.Helpers.MemoryHelper.TrimLater(TimeSpan.FromSeconds(60), () => !HasVisibleSensorConsumer());
    }

    private bool _customModeCycleBusy;
    private bool _wideOpening;

    /// <summary>
    /// Ctrl+Alt+4：连续按依次循环「自定义 1/2/3...」，每次都按保存的配置重新下发一次，
    /// OSD 标题固定为「性能模式」，内容显示该自定义档的名字（不是笼统的“自定义”）。
    /// </summary>
    private async Task CycleCustomModeFromHotkeyAsync()
    {
        if (_customModeCycleBusy)
        {
            return;
        }
        MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
        if (perf == null)
        {
            return;
        }
        List<MechrevoLite.Mode.PerfModeDefinition> customs = perf.Modes
            .Where(mode => mode.IsCustom)
            .ToList();
        if (customs.Count == 0)
        {
            RequestMode(3);
            return;
        }
        string currentId = perf.DisplayedModeId;
        int currentIndex = customs.FindIndex(mode => string.Equals(mode.Id, currentId, StringComparison.Ordinal));
        MechrevoLite.Mode.PerfModeDefinition target = customs[(currentIndex + 1) % customs.Count];
        _customModeCycleBusy = true;
        try
        {
            MechrevoLite.Mode.PerfApplyOutcome? outcome = await perf.ActivateAsync(
                target.Id, "hotkey custom cycle", forceParameters: true);
            if (outcome != null)
            {
                _pendingMode = 3;
                _pendingModeTick = Environment.TickCount64;
                RefreshFromBackend();
                OsdService.Show(string.Empty, WpfStrings.OsdPerformance, MechrevoLite.Mode.PerfModeText.Name(target));
            }
            else
            {
                StatusText.Text = WpfStrings.MainWindow_xaml_Text_20 + target.Id;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_20 + ex.Message;
        }
        finally
        {
            _customModeCycleBusy = false;
        }
    }

    private void RequestMode(int mode)
    {
        if (_backendProbe == null)
        {
            return;
        }
        _pendingMode = mode;
        _pendingModeTick = Environment.TickCount64;
        _ = SwitchModeAsync(mode);
    }

    internal bool WideSilentTurboVisible => ShouldShowSilentTurbo(_backendProbe?.Capabilities);

    internal bool WideTurboVisible => ShouldShowTurboMode(_backendProbe?.Capabilities);

    /// <summary>
    /// 50 系默认显示静音狂暴/高能狂暴；其他机型默认显示狂暴。
    /// 只有 GCU 明确上报不支持（ProfileAvailable=true 且对应位=0）才隐藏，
    /// 避免首次装 GCU 服务未完全启动时把能力位误判为“不支持”。
    /// </summary>
    private static bool ShouldShowTurboMode(MechrevoDeviceCapabilities? caps)
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        if (UiQaShowAll.Enabled) return true;
        if (L_Mechrevo.WpfP0.Services.WpfBackend.GcuActive
            && hw != null
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsWujieSmuApu
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
            && !XingyaoPerfApplicable())
        {
            // EC 直连/接管时性能档由本地 EC 实现（clamp 0x10 = 狂暴），GCU 的 TurboMode 能力位在这里不适用。
            // 不再按代际排除：改为读回档位寄存器做实测证据，读得到且取值在已知档位集合内才认为有狂暴档。
            if (EcClampEvidence()) return true;
        }
        if (AppConfig.Is("perf_allow_on_battery")
            && System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
                != System.Windows.Forms.PowerLineStatus.Online)
        {
            return true;
        }
        // 星耀 PTL 的三档由 WMAA 提供；GCU WJXY 的 TurboModeSupport=0 不能拿来做 UI 判据。
        if (XingyaoPerfApplicable()) return true;
        if (caps == null) return true;
        if (!L_Mechrevo.WpfP0.Services.WpfBackend.SupportsFeatureWithCapability("PerformanceProfile", "ProfileAvailable")) return true;
        if (L_Mechrevo.WpfP0.Services.WpfBackend.SupportsFeatureWithCapability("TurboMode", "TurboMode")) return true;
        // 宝龙达/特殊机型仍按已有能力位处理
        return L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda;
    }

    /// <summary>
    /// EC 直连下的"有没有狂暴档"实测：只读回档位寄存器（mode 1963 / clamp 1873），
    /// 能读通且取值落在已知档位集合内即认为该机固件实现了档位切换（含狂暴 0x10）。读不到就按原判据走。
    /// </summary>
    private static bool EcClampEvidence()
    {
        try
        {
            if (!L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryReadVisualMode(out _))
            {
                return false;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
    private static bool ShouldShowSilentTurbo(MechrevoDeviceCapabilities? caps)
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        if (UiQaShowAll.Enabled) return true;
        if (L_Mechrevo.WpfP0.Services.WpfBackend.GcuActive
            && L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen50)
        {
            return true;
        }
        // 50 系：托盘与界面的「静音狂暴」以本机通道是否应答为准（能力位可能没填）。
        if (L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen50
            && L_Mechrevo.WpfP0.Services.WpfBackend.TurboSubModeSupported())
        {
            return true;
        }
        if (caps == null) return L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen50;
        bool gen50 = L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen50;
        bool silentDeclared = L_Mechrevo.WpfP0.Services.WpfBackend.SupportsFeatureWithCapability("SilentTurbo", "SilentTurboAvailability");
        return L_Mechrevo.WpfP0.Services.WpfBackend.SilentTurboState switch
        {
            1 => silentDeclared,
            0 => false,
            _ => gen50
        };
    }

    internal int WideCurrentMode => _backendProbe != null ? ResolveDisplayMode(_backendProbe) : VisualModeForId(MechrevoLite.Mode.ModeSettings.ActiveModeId);

    internal bool WideSilentTurboActive => WideCurrentMode == 1 && WideSilentTurboVisible
        && ReadRememberedTurboSubMode();

    internal void WideSetSilentTurbo()
    {
        _ = SwitchModeAsync(1, true);
    }

    internal string WideCustomModeId => ResolveCustomModeId();

    internal void WideActivateCustomMode()
    {
        _ = WideActivateCustomModeAsync();
    }

    /// <summary>电脑实体性能模式按键的替代行为：快捷开关 / 轮换自定义配置；只在 EC 模式生效。</summary>
    private async Task<bool> TryHandlePerformanceKeyOverrideAsync()
    {
        string action = AppConfig.GetString("perf_key_action") ?? "mode";
        if (!L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive)
        {
            Logger.WriteErrorIfChanged("perfkey-override-nonec", "[perfkey] 改绑动作=" + action + " · 当前不是 EC 模式 ⇒ 交给默认循环");
            return false;
        }
        if (string.Equals(action, "quick", StringComparison.OrdinalIgnoreCase))
        {
            string key = AppConfig.GetString("perf_key_quick") ?? "";
            if (string.IsNullOrWhiteSpace(key))
            {
                key = "fanboost";
            }
            bool ok = await DashboardCommands.ToggleQuickAsync(key);
            StatusText.Text = (ok ? WpfStrings.L("已触发快捷开关：", "Triggered quick switch: ")
                : WpfStrings.L("快捷开关失败：", "Quick switch failed: ")) + QuickSwitchService.DisplayLabel(key);
            return true;
        }
        if (string.Equals(action, "app", StringComparison.OrdinalIgnoreCase))
        {
            bool ok = AppLauncherService.LaunchRememberedOrPick();
            StatusText.Text = ok
                ? WpfStrings.L("已启动应用。", "Application launched.")
                : WpfStrings.L("应用未启动。", "Application not launched.");
            return true;
        }
        if (string.Equals(action, "cycle", StringComparison.OrdinalIgnoreCase))
        {
            MechrevoLite.Mode.PerfModeService? perf = EnsurePerfModeService();
            if (perf == null)
            {
                Logger.WriteErrorIfChanged("perfkey-override-noservice",
                    "[perfkey] 改绑动作=cycle · 自定义档服务不可用 ⇒ 回退默认档位循环");
                StatusText.Text = WpfStrings.L("自定义档服务未就绪，已按默认循环切档。", "Custom profile service not ready; used default cycle.");
                return false;
            }
            List<MechrevoLite.Mode.PerfModeDefinition> customs = perf.Modes
                .Where(mode => mode.IsCustom)
                .ToList();
            Logger.WriteErrorIfChanged("perfkey-override-cycle-" + customs.Count,
                "[perfkey] 改绑动作=cycle · 自定义档数=" + customs.Count + " · 当前档=" + perf.ActiveModeId);
            if (customs.Count == 0)
            {
                Logger.WriteErrorIfChanged("perfkey-override-cycle-none",
                    "[perfkey] 改绑动作=cycle · 本机没有任何自定义档 ⇒ 回退默认档位循环");
                StatusText.Text = WpfStrings.L(
                    "本机还没有自定义配置，已按默认循环切档。",
                    "No custom profile yet; used default cycle.");
                return false;
            }
            // 不在自定义档时先切到列表里的第一个自定义档；已在自定义档则按列表顺序轮换（到末尾回到第一个）。
            int current = customs.FindIndex(mode => string.Equals(mode.Id, perf.ActiveModeId, StringComparison.OrdinalIgnoreCase));
            MechrevoLite.Mode.PerfModeDefinition next = current < 0
                ? customs[0]
                : customs[(current + 1) % customs.Count];
            MechrevoLite.Mode.PerfApplyOutcome? outcome = await perf.ActivateAsync(next.Id, "custom-button-cycle", forceParameters: true);
            bool switched = outcome?.AnyFailed == false;
            StatusText.Text = (switched ? WpfStrings.L("已切换自定义配置：", "Custom profile switched: ")
                : WpfStrings.L("切换自定义配置失败：", "Custom profile switch failed: ")) + (next.UserName ?? next.Id);
            if (switched)
            {
                // 物理键看不到窗口，切到哪个配置要靠 OSD 说清楚。
                OsdService.Show(string.Empty, WpfStrings.OsdPerformance, next.UserName ?? next.Id);
            }
            return true;
        }
        return false;
    }

    /// <summary>取自定义档服务；启动时若没建成（后端连接顺序不同），这里补建一次，失败返回 null。</summary>
    private MechrevoLite.Mode.PerfModeService? EnsurePerfModeService()
    {
        MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
        if (perf != null)
        {
            return perf;
        }
        try
        {
            if (!L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerfModeService())
            {
                Logger.WriteError("[perfkey] 自定义档服务补建失败");
                return null;
            }
            MechrevoLite.Mode.PerfModeService? created = MechrevoLite.Mode.PerfModeService.Instance;
            Logger.WriteError("[perfkey] 自定义档服务缺省补建成功");
            return created;
        }
        catch (Exception ex)
        {
            Logger.WriteError("[perfkey] 自定义档服务补建失败：" + ex.GetType().Name + " " + ex.Message);
            return null;
        }
    }
    private async Task WideActivateCustomModeAsync()
    {
        MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
        string id = ResolveCustomModeId();
        if (perf != null && !string.IsNullOrWhiteSpace(id)
            && id.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                MechrevoLite.Mode.PerfApplyOutcome? outcome = await perf.ActivateAsync(id, "wide-home", forceParameters: true);
                if (outcome?.ModeSwitched == true)
                {
                    RefreshFromBackend();
                    RefreshWideCustomEditor();
                    return;
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[perfmode] 宽屏切自定义失败，回退 ChangeMode(3): " + ex.Message);
            }
        }
        await SwitchModeAsync(3);
        RefreshWideCustomEditor();
    }

    internal void RefreshWideCustomEditor()
    {
        _wideWindow?.RefreshCustomModeEditor();
    }

    internal void WideSetMode(int mode, bool? silentTurbo = null)
    {
        if (mode == 1 && silentTurbo.HasValue && _backendProbe != null)
        {
            _pendingMode = mode;
            _pendingModeTick = Environment.TickCount64;
            _ = SwitchModeAsync(1, silentTurbo);
            return;
        }
        RequestMode(mode);
    }

    internal void WideSetGpuMode(int mode)
    {
        ToggleButton? target = mode switch
        {
            0 => GpuEcoButton,
            1 => GpuHybridButton,
            2 => GpuDirectButton,
            _ => null
        };
        if (target != null)
        {
            GpuMode_Click(target, new RoutedEventArgs());
        }
    }

    internal async void WideSetRefresh(int hertz)
    {
        if (_backendProbe == null)
        {
            return;
        }
        // 旧版定稿：刷新率唯一动作走 Win32（ChangeDisplaySettingsEx），GCU 仅 best-effort 镜像；
        // 手选档位不关闭“自动刷新率”，只提示可能被插拔电源覆盖。
        bool autoOn = AppConfig.Is("screen_auto");
        bool ok;
        int rc = 0;
        try
        {
            // 对当前活动显示设备直接调用 Win32 ChangeDisplaySettingsEx；
            // 不再先 FindLaptopScreen 把外接屏场景导到错误目标。
            rc = ScreenNative.SetRefreshRate(null, hertz);
            ok = ScreenNative.IsDisplayChangeSuccess(rc);
            if (!ok)
            {
                Logger.WriteLine("[refresh] Win32 切换返回 rc=" + rc);
            }
        }
        catch (Exception ex)
        {
            ok = false;
            Logger.WriteLine("[refresh] Win32 切换失败：" + ex.Message);
        }
        if (ok)
        {
            // 旧版：ChangeDisplaySettingsEx 后模式异步落地，短重试回读；对不上目标时仍高亮用户点的那档。
            int readback = -1;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(150);
                }
                readback = MechrevoLite.Display.ScreenNative.GetRefreshRate(null);
                if (readback > 0 && Math.Abs(readback - hertz) <= 2)
                {
                    break;
                }
            }
            int highlight = readback > 0 && Math.Abs(readback - hertz) <= 2 ? readback : hertz;
            SelectMiniRefreshButton(highlight);
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected)
        {
            _ = _backendProbe.SwitchRefreshRateAsync(hertz);
        }
        if (autoOn && ok)
        {
            ToastService.Show(WpfStrings.DisplayRefreshAutoWarn);
        }
        StatusText.Text = ok
            ? (autoOn ? WpfStrings.DisplayRefreshSentPrefix + hertz + " Hz · " + WpfStrings.DisplayRefreshAutoWarn : WpfStrings.DisplayRefreshSentPrefix + hertz + " Hz")
            : WpfStrings.DisplayRefreshFailedPrefix + hertz + " Hz";
        if (ok && rc == 1)
        {
            StatusText.Text += " · " + WpfStrings.L("需要重启后生效", "Restart required");
        }
        SyncRefreshRateState();
    }

    internal (string Effect, string Name)[] WideKeyboardEffects()
    {
        try
        {
            var hw = WpfBackend.Hw;
            if (hw != null && IsHidKeyboard())
            {
                return LightingCatalog.VisibleHidEffects(hw.Capabilities.KeyboardType)
                    .Select(item => ("hid:" + item.Mode, item.Name))
                    .ToArray();
            }
            if (EcKeyboardActive)
            {
                return EcKeyboardEffects();
            }
            if (hw != null && hw.IsNucOnly
                && WpfBackend.rgb?.IsConnected != true
                && L_Mechrevo.WpfP0.Services.WpfBackend.IsNucSingleZoneKeyboard())
            {
                // 单区常量：1 常亮 / 2 硬件彩虹 / 3 硬件呼吸 / 4 软件六色轮播。
                return (_services?.Lighting.SingleZoneFirmwareKeyboardEffects ?? Array.Empty<(string Id, string Label)>())
                    .Select(item => (item.Id, item.Label))
                    .ToArray();
            }
            int type = hw?.Capabilities.KeyboardType ?? 0;
            (string Id, string Label)[] firmware = (_services?.Lighting.VisibleFirmwareKeyboardEffects(type)
                ?? Array.Empty<(string Id, string Label)>())
                .Select(item => (item.Id, item.Label))
                .ToArray();
            if (firmware.Length == 0)
            {
                // 白色背光键盘没有固件灯效，仍保留电源/亮度入口。
                return new[] { ("Single", WpfStrings.LightSingleWhiteBacklight) };
            }
            return firmware;
        }
        catch
        {
            return Array.Empty<(string, string)>();
        }
    }

    internal async Task<bool> WideApplyWhiteBacklightAsync(int level, bool on)
    {
        if (EcKeyboardWhite)
        {
            return ApplyEcWhiteKeyboard(on ? (level >= 2 ? 2 : 1) : 0);
        }
        var service = _backendProbe?.Service ?? WpfBackend.Service;
        if (service == null)
        {
            return false;
        }
        try
        {
            if (!on)
            {
                return _backendProbe != null
                    ? await SetKeyboardPowerServiceAsync(false)
                    : await service.SetKeyboardPower(false);
            }
            if (_backendProbe != null)
            {
                await SetKeyboardPowerServiceAsync(true);
            }
            int hardwareLevel = level >= 2 ? 4 : 2;
            return await service.SetKeyboardBrightnessPreservingEffect(hardwareLevel);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsWhiteBacklightForOsd()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        try
        {
            if (EcKeyboardActive)
            {
                return EcKeyboardWhite;
            }
            if (hw == null || !hw.SupportsKeyboard || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda || IsHidKeyboard())
            {
                return false;
            }
            if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsWujieSmuApu)
            {
                return true;
            }
            return LightingFacts.VisibleFirmwareKeyboardEffects(hw.Capabilities.KeyboardType).Count == 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsGradeLightTopicForOsd(string topic)
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.Hw;
        return (string.Equals(topic, "HidLightbar/Ctrl", StringComparison.Ordinal)
                || string.Equals(topic, "HidLightbar_Logo/Ctrl", StringComparison.Ordinal))
            && hw != null
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
            && L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen40;
    }

    internal static string LightChannelTitle(string topic)
    {
        return topic switch
        {
            "Keyboard/Ctrl" => WpfStrings.LightingKeyboard,
            "HidLightbar/Ctrl" => WpfStrings.LightingStrip,
            "HidLightbar_Logo/Ctrl" => WpfStrings.LightingLogo,
            "HidLightbar_Hinge/Ctrl" => WpfStrings.LightingHinge,
            "HidLightbar_Sync/Ctrl" => WpfStrings.LightingSync,
            _ => WpfStrings.OsdLighting
        };
    }

    internal static string LightChannelGlyph(string topic)
    {
        // 键盘 / 灯带 / Logo / 铰链 / 同步使用各自图标，避免全部套显示器图标。
        return topic switch
        {
            "Keyboard/Ctrl" => "\uE765",
            "HidLightbar/Ctrl" => "\uE706",
            "HidLightbar_Logo/Ctrl" => "\uE82F",
            "HidLightbar_Hinge/Ctrl" => "\uE781",
            "HidLightbar_Sync/Ctrl" => "\uE895",
            _ => "\uE706"
        };
    }

    internal static string LightLevelText(string topic, int light, bool white)
    {
        if (white)
        {
            return Math.Clamp(light, 1, 2) + "/2";
        }
        if (string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal)
            || IsGradeLightTopicForOsd(topic))
        {
            // HID 单键键盘亮度是连续的 ⇒ 大于 4 的一律按百分比显示，⛔ 不出现「87/4」。
            return light > 4 ? Math.Clamp(light, 0, 100) + "%" : Math.Clamp(light, 0, 4) + "/4";
        }
        return Math.Clamp(light * 25, 0, 100) + "%";
    }

    internal async Task<bool> WideApplyLightAsync(string topic, string effect, int light, int speed, int colorArgb, bool on, bool channelPowerOsd = false)
    {
        if (L_Mechrevo.WpfP0.Services.LightPreviewMode.Enabled)
        {
            // 预览版不下发：只回报成功，硬件一条命令都不发。
            Logger.WriteErrorIfChanged("light-preview", "[light-preview] 跳过下发 · " + topic + " effect=" + effect
                + " light=" + light + " speed=" + speed + " on=" + on);
            return true;
        }
        var hw = _backendProbe?.Hw;
        BackendProbe? probe = _backendProbe;
        InvalidateBackendRefresh();
        if (probe == null)
        {
            return false;
        }
        try
        {
            // 开关只报通道名+开/关；亮度/颜色/速度才报档位，避免开关也弹“亮度 1/4”。
            if (channelPowerOsd && string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal))
            {
                // 开关已经弹过“开/关”，轮询不要再把亮度 0→上次档位补一条亮度 OSD。
                _lastKeyboardBrightnessOsd = -2;
                _lastKeyboardPowerForOsd = null;
                _keyboardOsdSilentUntil = Environment.TickCount64 + 2000;
            }
            if (channelPowerOsd)
            {
                OsdService.Show(LightChannelGlyph(topic), LightChannelTitle(topic),
                    on ? WpfStrings.StateOn : WpfStrings.StateOff);
            }
            else
            {
                bool osdWhite = string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal) && IsWhiteBacklightForOsd();
                OsdService.Show(LightChannelGlyph(topic), WpfStrings.OsdLighting,
                    on ? LightLevelText(topic, light, osdWhite) : WpfStrings.StateOff);
            }
            if (string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal))
            {
                if (IsHidKeyboard() && effect.StartsWith("hid:", StringComparison.Ordinal))
                {
                    int hidMode = int.TryParse(effect.AsSpan(4), out int parsedMode) ? parsedMode : 1;
                    var rgb = L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerKeyRgb();
                    if (rgb == null)
                    {
                        return false;
                    }
                    rgb.Brightness = Math.Clamp(light <= 4 ? light * 25 : light, 1, 100);
                    System.Drawing.Color hidColor = System.Drawing.Color.FromArgb(colorArgb);
                    // HID 每模式的速度/颜色由 HID 编辑器维护；宽屏卡只切模式，⛔ 不用固件速度覆盖。
                    switch (hidMode)
                    {
                        case 0:
                            rgb.BreathColor = hidColor;
                            break;
                        case 3:
                            rgb.ReactiveColor = hidColor;
                            break;
                        case 9:
                            rgb.StaticColor = hidColor;
                            break;
                    }
                    return await ApplyHidKeyboardAsync(hidMode, on);
                }
                if (_services == null)
                {
                    return false;
                }
                IntentResult keyboardResult = await _services.Intents.DispatchAsync(
                    new SetKeyboardIntent(effect, light, speed, colorArgb, on));
                return keyboardResult.Ok;
            }

            if (_services == null)
            {
                return false;
            }
            IntentResult lightResult = await _services.Intents.DispatchAsync(
                new SetLightIntent(topic, effect, light, speed, colorArgb, on));
            return lightResult.Ok;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>宽屏/迷你窗共享命令入口（第二步命令收口）。</summary>
    internal IDashboardCommands DashboardCommands =>
        _dashboardCommands ??= new DashboardCommands(_services, _backendProbe, () => EnsureWaterCoolerRouting());

    internal async Task<bool> WideToggleQuickAsync(string key)
    {
        return await DashboardCommands.ToggleQuickAsync(key);
    }

    internal string WidePerformanceText
    {
        get
        {
            try
            {
                return CurrentModeText.Text;
            }
            catch
            {
                return WpfStrings.CurrentPrefix + "—";
            }
        }
    }

    internal string WideGpuModeText
    {
        get
        {
            try
            {
                if (GpuEcoButton.IsChecked == true) return WpfStrings.CurrentPrefix + WpfStrings.GpuEcoMode;
                if (GpuDirectButton.IsChecked == true) return WpfStrings.CurrentPrefix + WpfStrings.GpuDirectMode;
                if (GpuHybridButton.IsChecked == true) return WpfStrings.CurrentPrefix + WpfStrings.GpuHybridMode;
                return WpfStrings.CurrentPrefix + "—";
            }
            catch
            {
                return WpfStrings.CurrentPrefix + "—";
            }
        }
    }

    /// <summary>
    /// 宽屏导入/删除自定义 ICC 后，把「档位」列表与本机实际 ICC 文件同步（只增删下拉项，⛔ 不应用、不写配置）。
    /// <para>宽屏的档位按钮由本窗口的下拉项生成，导入动作发生在宽屏，因此需要这一步补上「自定义」档位。</para>
    /// </summary>
    internal void WideSyncCustomCalibrationTiers()
    {
        try
        {
            List<string> files = IccHelper.ListCustomIccFiles()
                .Where(file => !IccHelper.IsFactoryIcc(file))
                .ToList();
            for (int i = CalibrationCombo.Items.Count - 1; i >= 1; i--)
            {
                if (CalibrationCombo.Items[i] is not ComboBoxItem item || item.Tag is not int tag || tag != 999)
                {
                    continue;
                }
                string text = item.Content?.ToString() ?? "";
                bool stillExists = false;
                foreach (string file in files)
                {
                    if (string.Equals(file, text, StringComparison.OrdinalIgnoreCase))
                    {
                        stillExists = true;
                        break;
                    }
                }
                if (!stillExists)
                {
                    CalibrationCombo.Items.RemoveAt(i);
                }
            }
            foreach (string file in files)
            {
                bool exists = false;
                foreach (object entry in CalibrationCombo.Items)
                {
                    if (entry is ComboBoxItem item && item.Tag is int tag && tag == 999
                        && string.Equals(item.Content?.ToString(), file, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists)
                {
                    CalibrationCombo.Items.Add(new ComboBoxItem { Content = file, Tag = 999 });
                }
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[calib] 档位同步失败（已吞掉）：" + ex.Message);
        }
    }

    /// <summary>
/// 导入/删除自定义 ICC 之后统一刷新两个窗口的校色档位：小窗下拉重建，宽屏档位按钮重建。
/// <para>只刷界面，不应用、不写配置。</para>
/// </summary>
internal void NotifyCustomCalibrationChanged()
{
    try
    {
        WideSyncCustomCalibrationTiers();
        ReloadCalibrationUi();
    }
    catch (Exception ex)
    {
        Logger.WriteLine("[calib] 刷新小窗档位失败（已吞掉）：" + ex.Message);
    }
    try
    {
        _wideWindow?.ReloadCalibrationOptions();
    }
    catch (Exception ex)
    {
        Logger.WriteLine("[calib] 刷新宽屏档位失败（已吞掉）：" + ex.Message);
    }
}

internal (bool Enabled, (string Label, object? Tag)[] Options, int Selected) WideCalibration()
    {
        List<(string, object?)> options = new();
        foreach (object item in CalibrationCombo.Items)
        {
            if (item is ComboBoxItem comboItem)
            {
                options.Add((comboItem.Content?.ToString() ?? "", comboItem.Tag));
            }
        }
        return (CalibrationSwitch.IsChecked == true, options.ToArray(), CalibrationCombo.SelectedIndex);
    }

    internal void WideSetCalibrationEnabled(bool enabled)
    {
        CalibrationSwitch.IsChecked = enabled;
        CalibrationSwitch_Click(CalibrationSwitch, new RoutedEventArgs());
    }

    internal void WideSetCalibrationIndex(int index)
    {
        if (index >= 0 && index < CalibrationCombo.Items.Count)
        {
            CalibrationCombo.SelectedIndex = index;
        }
    }

    internal void WideOpenCalibrationSettings()
    {
        CalibrationSettings_Click(CalibrationSettingsButton, new RoutedEventArgs());
    }

    internal (bool Enabled, (string Label, object? Tag)[] Options, int Selected) WideDisplayEffect()
    {
        List<(string, object?)> options = new();
        foreach (object item in DisplayEffectCombo.Items)
        {
            if (item is ComboBoxItem comboItem)
            {
                options.Add((comboItem.Content?.ToString() ?? "", comboItem.Tag));
            }
        }
        return (DisplayEffectSwitch.IsChecked == true, options.ToArray(), DisplayEffectCombo.SelectedIndex);
    }

    internal void WideSetDisplayEffectEnabled(bool enabled)
    {
        DisplayEffectSwitch.IsChecked = enabled;
        DisplayEffectSwitch_Click(DisplayEffectSwitch, new RoutedEventArgs());
    }

    internal string WideSelectedDisplayEffectMode()
    {
        try
        {
            return SelectedDisplayEffectMode();
        }
        catch
        {
            return "";
        }
    }

    internal void WideSetDisplayEffectIndex(int index)
    {
        if (index >= 0 && index < DisplayEffectCombo.Items.Count)
        {
            DisplayEffectCombo.SelectedIndex = index;
        }
    }

    /// <summary>宽屏点选色彩增强档位：立即下发，不依赖 ComboBox 的 SelectionChanged 是否被抑制。</summary>
    internal async Task WideApplyDisplayEffectModeAsync(int index)
    {
        if (_backendProbe == null || index < 0 || index >= DisplayEffectCombo.Items.Count)
        {
            return;
        }
        _syncingDisplayEffect = true;
        DisplayEffectCombo.SelectedIndex = index;
        _syncingDisplayEffect = false;
        await ApplySelectedDisplayEffectModeAsync();
    }

    internal void WideOpenDisplayEffectEditor()
    {
        DisplayEffectEdit_Click(DisplayEffectEditButton, new RoutedEventArgs());
    }

    internal (bool Toggle, int Value) WideBatteryLimitSlider()
    {
        return (ChargeSliderToggle.IsChecked == true, (int)Math.Round(BatteryLimitSlider.Value));
    }

    internal void WideSetBatteryLimitSlider(int value)
    {
        BatteryLimitSlider.Value = Math.Clamp(value, 40, 100);
    }

    internal event Action? WideUiVisibilityChanged;

    internal bool WideIgpuSavingSupported => L_Mechrevo.WpfP0.Services.WpfBackend.SupportsGpuHotSwap
        && (_backendProbe?.CurrentGpuMode ?? -1) == 1
        && _backendProbe?.HasPendingGpuRestart != true;

    internal int WideIgpuSavingMode => L_Mechrevo.WpfP0.Services.WpfBackend.IgpuOnlySaveMode;

    internal async Task WideSetIgpuSavingAsync(string mode)
    {
        await SwitchIgpuSavingAsync(mode);
    }

    internal bool WideDisplayEffectSupported
    {
        get
        {
            try
            {
                // 色彩增强有本地 Win32 gamma/矩阵通道，任何后端都应可用。
                if (_backendProbe?.Hw != null)
                {
                    return true;
                }
                bool legacy = L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily
                    || _backendProbe?.Hw?.DisplayEffectProfiles.Count > 0
                    || L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("ColorCalibration")
                    || (IsEcModeActive
                        && _backendProbe?.Hw != null
                        && !_backendProbe.Hw.UsesBaolongda);
                return _services?.Display.ResolveColorEnhancementSupport(legacy) ?? legacy;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 充电阈值 UI 分流：宝龙达白名单直接可用；其它机型只有 EC 通道**真实可读**时才显示，
    /// 避免出现“能点但读取失败：需要 PawnIO/本机型不支持”的控件。
    /// </summary>

    internal bool WideChargeLimitVisible
    {
        get
        {
            try
            {
                // 宝龙达阈值面板（BatteryLimitWriter）与 GCU 的 EC 限充是两套：这里只回答宝龙达面板。
                return _backendProbe?.Hw != null && MechrevoLite.BatteryLimitPanel.IsSupportedBoard(_backendProbe.Hw);
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 限充为步进三档方案（位对式）⇒ 只给三档按钮，不给「无极限充」滑块/实验行。
    /// <para>该方案只有固定档位，没有可写的百分比寄存器 ⇒ 滑块填任何值都只能折算成三档，留着反而误导。</para>
    /// </summary>
    internal static bool ChargeLimitUsesSteppedLevels => WpfBackend.ChargeLimitUsesSteppedLevels;

    /// <summary>
    /// ⭐⭐ 2026-10-26（task-18）：电池「无极限充（实验行 ＋ 滑块）」是否应显示/创建 ✅
    /// <para>⭐ 判据与旧 WinForms <c>SettingsForm.ChargeSliderSupported()</c> 逐条对齐：</para>
    /// <list type="number">
    /// <item>⭐ 10/16/20/30 系（GcuVariant 家族 <c>1020</c> / <c>30</c>）写 EC 可能损坏硬件 ⇒ 不建行
    /// （<see cref="EcChargeLimit.IsLegacyGenerationBlocked" />，与 EC 侧同一判据）；</item>
    /// <item>⭐ 无界只有 **8040 系**开放（其它无界如 7040 系不建此开关/滑块）；</item>
    /// <item>⭐ 显卡代际 **Gen30 / Unknown** ⇒ 不建行；Gen40 / Gen50 / NoDgpu ⇒ 开放。</item>
    /// </list>
    /// <para>⚠️ 这里**不读**任何“关闭 EC 直写”配置：该逃生开关已移除，EC 直写只由机型/代际判据决定。</para>
    /// <para>⚠️ P0 首页充电阈值卡片本身只对宝龙达白名单板开放（<see cref="WideChargeLimitVisible" />）⇒
    /// 非宝龙达 GCU 机型连卡片都不建，实验行自然一并隐藏（保留 GCU 三档按钮，行为不变）。</para>
    /// </summary>
    internal bool WideChargeExperimentSupported
    {
        get
        {
            try
            {
                // 步进三档方案：没有百分比寄存器 ⇒ 无极限充滑块不建行（三档按钮照常）。
                if (ChargeLimitUsesSteppedLevels)
                {
                    return false;
                }
                if (!WideChargeLimitVisible && !WideEcTransportSupported)
                {
                    return false;
                }
                if (L_Mechrevo.WpfP0.Services.WpfBackend.EcChargeLegacyBlocked)
                {
                    return false;
                }
                if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsWujieSmuApu && !IsWujie8040Series())
                {
                    return false;
                }
                // 宝龙达使用专属「限制充电」面板（限制充电开关 + 充/停充阈值），
                // 不再叠加 GCU 的三档/EC 滑块。
                if (ChargeLimitUsesWmiMailbox)
                {
                    return false;
                }
                MechrevoLite.Gpu.DgpuGenerationKind generation = MechrevoLite.Gpu.GpuGenerationProvider.Current().Generation;
                // 2026-11-16（已定）：30 系不再隐藏无极限充；仍然排除识别不出独显的 Unknown。
                return generation != MechrevoLite.Gpu.DgpuGenerationKind.Unknown;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>⭐ task-18：无界 8040 系判定（与旧 WinForms IsWujie8040Series 同一判据：WujieSmuApu + CPU 名 8xxx）。</summary>
    private static bool IsWujie8040Series()
    {
        try
        {
            string cpuName = PawnIO.CpuInfo.Name ?? "";
            return System.Text.RegularExpressions.Regex.IsMatch(cpuName, @"\b8[0-9]{3}[A-Z]*\b");
        }
        catch
        {
            return false;
        }
    }

    internal (bool LimitEnabled, string Low, string High, string Status, bool Experiment) WideChargeLimit()
    {
        return (ChargeLimitSwitch.IsChecked == true, ChargeLimitLowBox.Text, ChargeLimitHighBox.Text,
            ChargeLimitStatus.Text, ChargeSliderToggle.IsChecked == true);
    }

    internal void WideSetChargeLimitEnabled(bool enabled)
    {
        ChargeLimitSwitch.IsChecked = enabled;
        ChargeLimitSwitch_Click(ChargeLimitSwitch, new RoutedEventArgs());
    }

    internal void WideApplyChargeLimit(string low, string high)
    {
        ChargeLimitLowBox.Text = low;
        ChargeLimitHighBox.Text = high;
        ChargeLimitApply_Click(ChargeLimitApplyButton, new RoutedEventArgs());
    }

    internal void WideSetChargeExperiment(bool enabled)
    {
        ChargeSliderToggle.IsChecked = enabled;
        ChargeSliderToggle_Click(ChargeSliderToggle, new RoutedEventArgs());
    }

    internal void WideEditQuickTiles()
    {
        CustomTile_Click(CustomTile, new RoutedEventArgs());
    }

    internal async Task WideDockActionAsync(string name)
    {
        switch (name)
        {
            case "悬浮窗":
                ToggleTrayOverlay();
                break;
            case "诊断":
                await ExportDiagnosticPackAsync();
                break;
            case "检查更新":
                await CheckForUpdatesAsync();
                break;
        }
    }

    internal async Task<string> WideCheckForUpdatesAsync()
    {
        return await CheckForUpdatesAsync();
    }

    private async Task<string> CheckForUpdatesAsync()
    {
        try
        {
            StatusText.Text = WpfStrings.UpdateChecking;
            MechrevoLite.Update.UpdateInfo? info = await MechrevoLite.Update.UpdateChecker.CheckSourcesAsync(force: true);
            if (info == null)
            {
                string noResult = WpfStrings.UpdateCheckFailedPrefix + WpfStrings.UpdateCheckNoResult;
                StatusText.Text = noResult;
                return noResult;
            }
            if (!info.UpdateAvailable)
            {
                // 没有更新也把窗口打开，显示服务器上最新那版的内容，而不是只留一行状态字。
                string latest = WpfStrings.UpdateLatestPrefix + L_Mechrevo.WpfP0.Services.WpfBackend.ReleaseVersion;
                StatusText.Text = latest;
                new UpdateWindow(info) { Owner = this }.ShowDialog();
                return latest;
            }
            new UpdateWindow(info) { Owner = this }.ShowDialog();
            return WpfStrings.L("发现新版本", "New version available");
        }
        catch (Exception ex)
        {
            string failed = WpfStrings.UpdateCheckFailedPrefix + ex.Message;
            StatusText.Text = failed;
            return failed;
        }
    }

    internal (string Group, (string Key, string Label, bool On)[] Items)[] WideMoreSwitches()
    {
        if (_services != null)
        {
            return _services.QuickSwitches.Groups
                .Select(group => (group.Title, group.Items
                    .Where(item => _services.QuickSwitches.Supports(item.Key))
                    .Select(item => (item.Key, item.Label, _services.QuickSwitches.GetState(item.Key)))
                    .ToArray()))
                .ToArray();
        }
        (string Title, (string Key, string Label)[] Items)[] groups =
        {
            (WpfStrings.QuickGroupInput, new (string, string)[]
            {
                ("touchpad", QuickSwitchService.Label("touchpad", "触摸板")), ("wifi", "WiFi"), ("bt", QuickSwitchService.Label("bt", "蓝牙")), ("webcam", QuickSwitchService.Label("webcam", "摄像头")),
                ("micmute", QuickSwitchService.Label("micmute", "麦克风")), ("numpad", QuickSwitchService.Label("numpad", "小键盘锁")), ("touchpadtoggle", QuickSwitchService.Label("touchpadtoggle", "触摸板切换键"))
            }),
            (WpfStrings.QuickGroupKeyboard, new (string, string)[]
            {
                ("winkey", QuickSwitchService.Label("winkey", "禁用Win键")), ("fnkey", QuickSwitchService.Label("fnkey", "Fn键锁")), ("capslock", QuickSwitchService.Label("capslock", "大小写锁定")),
                ("osd", QuickSwitchService.Label("osd", "OSD提示")), ("gcuosd", QuickSwitchService.Label("gcuosd", "GCU-OSD")),
                ("copilot", QuickSwitchService.Label("copilot", "Copilot键锁"))
            }),
            (WpfStrings.QuickGroupPower, new (string, string)[]
            {
                ("usb", QuickSwitchService.Label("usb", "关机USB供电")), ("acrecovery", QuickSwitchService.Label("acrecovery", "来电自启")), ("highperf", QuickSwitchService.Label("highperf", "高性能电源")),
                ("apuboost", QuickSwitchService.Label("apuboost", WpfStrings.QuickApuBoost)), ("fanboost", QuickSwitchService.Label("fanboost", "风扇强冷")), ("deepsleep", QuickSwitchService.Label("deepsleep", "深度睡眠")),
                ("gamewhitelist", QuickSwitchService.Label("gamewhitelist", "游戏白名单")), ("cpuadvperf", QuickSwitchService.Label("cpuadvperf", "解锁BIOS菜单")),
                ("transparency", QuickSwitchService.Label("transparency", "系统透明效果")),
                ("darktheme", QuickSwitchService.Label("darktheme", "系统深色主题")), ("monitoroff", QuickSwitchService.Label("monitoroff", "息屏（不睡眠）")),
                ("winupdate", QuickSwitchService.Label("winupdate", "禁用Win更新"))
            }),
            (WpfStrings.QuickGroupSleep, new (string, string)[]
            {
                ("sleepnetoff", QuickSwitchService.Label("sleepnetoff", "待机断开网络")), ("sleepaway", QuickSwitchService.Label("sleepaway", "封杀离开模式")),
                ("sleepsysreq", QuickSwitchService.Label("sleepsysreq", "忽略系统策略")), ("sleeprtcwake", QuickSwitchService.Label("sleeprtcwake", "禁用RTC唤醒")),
                ("sleepdeep", QuickSwitchService.Label("sleepdeep", "ACPI深度睡眠")), ("sleephibernate", QuickSwitchService.Label("sleephibernate", "30分钟转休眠"))
            })
        };
        List<(string, (string, string, bool)[])> result = new();
        foreach ((string title, (string Key, string Label)[] items) in groups)
        {
            List<(string, string, bool)> visible = new();
            foreach ((string key, string label) in items)
            {
                if (_backendProbe != null && !_backendProbe.SupportsQuick(key)) continue;
                visible.Add((key, label, _backendProbe?.QuickState(key) == true));
            }
            if (visible.Count > 0)
            {
                result.Add((title, visible.ToArray()));
            }
        }
        return result.ToArray();
    }

    internal (string Label, int Seconds)[] WideLightIdleOptions()
    {
        List<(string, int)> options = new();
        foreach ((string Label, int Mins, int IdleSeconds) option in LightingCatalog.LightingCloseTimerOptions)
        {
            options.Add((option.Label, option.IdleSeconds));
        }
        return options.ToArray();
    }

    internal int WideLightIdleSeconds()
    {
        if (_services != null)
        {
            return _services.Lighting.LightIdleSeconds;
        }
        return AppConfig.Get("lighting_idle_seconds", 0);
    }

    internal void WideSetLightIdleSeconds(int seconds)
    {
        if (_services != null) { DashboardCommands.SetLightIdleSeconds(seconds); return; }
        AppConfig.Set("lighting_idle_seconds", seconds);
        AppConfig.Flush();
        if (L_Mechrevo.WpfP0.Services.WpfBackend.rgb != null)
        {
            L_Mechrevo.WpfP0.Services.WpfBackend.rgb.CloseTimerMinutes = seconds / 60;
            L_Mechrevo.WpfP0.Services.WpfBackend.rgb.SaveConfig();
        }
        _ = ReconcileLightingPowerAsync();
    }

    internal bool WideLightOffOnBattery => AppConfig.Is("lighting_off_on_battery");

    internal void WideSetLightOffOnBattery(bool on)
    {
        if (_services != null)
        {
            DashboardCommands.SetLightOffOnBattery(on);
        }
        else
        {
            AppConfig.Set("lighting_off_on_battery", on ? 1 : 0);
            AppConfig.Flush();
        }
        _ = ReconcileLightingPowerAsync();
    }

    internal (string Key, string Label, string Glyph, bool On)[] WideQuickTiles()
    {
        List<(string, string, string, bool)> result = new();
        List<string> keys = new();
        if (QuickTileGrid != null)
        {
            foreach (object child in QuickTileGrid.Children)
            {
                if (child is ToggleButton tile && tile.Tag is string tileKey)
                {
                    keys.Add(tileKey);
                }
            }
        }
        if (keys.Count == 0)
        {
            keys.AddRange(new[] { "wifi", "bt", "webcam", "micmute" });
        }
        foreach (string key in keys)
        {
            // 每项都要读系统/硬件通道，单项慢就把耗时记到对应 key 上（>40ms 才记）。
            using (L_Mechrevo.WpfP0.Services.UiTrace.Phase("quick-" + key))
            {
                if (_backendProbe != null && !_backendProbe.SupportsQuick(key))
                {
                    continue;
                }
                (string Key, string Label, string Glyph) info = QuickTileCatalog.FirstOrDefault(item => item.Key == key);
                if (info.Key == null)
                {
                    continue;
                }
                bool on = _backendProbe?.QuickState(key) == true;
                result.Add((key, QuickSwitchService.Label(key, info.Label), info.Glyph, on));
            }
        }
        return result.ToArray();
    }

    /// <summary>宝龙达的充电上限是专属「限制充电」三档面板；通用三档/EC 滑块只给 GCU 机型。</summary>
    internal bool WideBatteryModeVisible => _backendProbe?.Hw != null;

    internal (string Info, int Mode, string Charge) WideBattery()
    {
        try
        {
            int mode = _services?.Battery.CurrentMode ?? _backendProbe?.BatteryMode ?? -1;
            var hw = _backendProbe?.Hw;
            bool thresholdBackend = ChargeLimitUsesWmiMailbox;
            // 宝龙达三档是“写阈值”语义：高亮由上下限文本框反推；GCU 保持原固件三档逻辑。
            if (thresholdBackend && ChargeLimitInputRow.Visibility == Visibility.Visible)
            {
                mode = BaolongdaPresetMode();
            }
            // 星耀三档同样按自身 PMC2 文本框反推。
            if (IsXingyaoPlatform
                && XingyaoChargeHighBox.Visibility == Visibility.Visible
                && int.TryParse(XingyaoChargeHighBox.Text.Trim(), out int xyHigh))
            {
                mode = XingyaoChargeEnable.IsChecked == true ? ModeForPercentExact(xyHigh) : 0;
            }
            // 无极限充/EC 限充生效时，三档是 EC 上限值来源，高亮必须跟选定百分比走。
            if (ChargeSliderToggle.IsChecked == true)
            {
                mode = ModeForPercent(MechrevoLite.Battery.BatteryControl.SelectedModePercent());
            }
            else
            {
                // GCU 的 BatteryProtection 回包可能滞后/不刷新；
                // 三档高亮以用户最后选中的记忆档为准，避免点完立刻被旧回包弹回去。
                bool gcuMode = hw != null
                    && L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected
                    && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
                    && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily
                    && !IsXingyaoPlatform;
                if (gcuMode)
                {
                    mode = ModeForPercent(MechrevoLite.Battery.BatteryControl.SelectedModePercent());
                }
            }
            return (BatteryInfo.Text, mode, ChargeLimitStatus.Text);
        }
        catch
        {
            return (WpfStrings.BatteryInfoDash, -1, "");
        }
    }

    private static int ModeForPercent(int percent)
    {
        if (percent >= 90) return 0;
        if (percent >= 70) return 1;
        return 2;
    }

    /// <summary>三档高亮只认精确预设（100/80/60）：阈值被改成别的值时不亮任何一档。</summary>
    /// <summary>宝龙达三档：上下限与开关仍等于预设组合才高亮，改过值就不亮任何一档。</summary>
    private int BaolongdaPresetMode()
    {
        if (ChargeLimitSwitch == null || ChargeLimitLowBox == null || ChargeLimitHighBox == null)
        {
            return -1;
        }
        if (!int.TryParse(ChargeLimitLowBox.Text.Trim(), out int low)
            || !int.TryParse(ChargeLimitHighBox.Text.Trim(), out int high))
        {
            return -1;
        }
        if (ChargeLimitSwitch.IsChecked != true)
        {
            return 0;
        }
        if (low == 75 && high == 80)
        {
            return 1;
        }
        if (low == 55 && high == 60)
        {
            return 2;
        }
        return -1;
    }

    /// <summary>宝龙达阈值文本被改动：立即按预设比对刷新三档高亮。</summary>
    private void ChargeLimitBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingBatteryLimit || !ChargeLimitUsesWmiMailbox)
        {
            return;
        }
        ApplyBatteryModeHighlight(BaolongdaPresetMode(), fromPanel: true);
    }

    private static int ModeForPercentExact(int percent)
    {
        if (percent >= 100) return 0;
        if (percent == 80) return 1;
        if (percent == 60) return 2;
        return -1;
    }

    private void SetBatteryLimitTexts(int low, int high, bool enabled)
    {
        try
        {
            _syncingBatteryLimit = true;
            if (ChargeLimitLowBox != null)
            {
                ChargeLimitLowBox.Text = Math.Clamp(low, 0, 99).ToString();
            }
            if (ChargeLimitHighBox != null)
            {
                ChargeLimitHighBox.Text = Math.Clamp(high, 2, 100).ToString();
            }
            if (ChargeLimitSwitch != null)
            {
                ChargeLimitSwitch.IsChecked = enabled;
            }
            if (BatteryLimitSlider != null)
            {
                BatteryLimitSlider.Value = Math.Clamp(high, 40, 100);
            }
        }
        catch
        {
        }
        finally
        {
            _syncingBatteryLimit = false;
        }
    }

    /// <summary>狂暴档记忆上次子模式：true=静音狂暴，false=高能狂暴。</summary>
    private static bool ReadRememberedTurboSubMode()
    {
        try
        {
            return MechrevoLite.AppConfig.Get("turbo_submode_silent", 0) == 1;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>无极滑块只有正好 60/80/100 才联动三档；其它值不亮任何档位。</summary>
    private void ApplyBatterySliderHighlight(int value)
    {
        // 用户刚点过档位时，滑块反推不能把高亮清掉（后端回读会晚一拍）。
        if (BatteryModeLocked)
        {
            ApplyBatteryModeHighlight(_batteryModeLockedMode);
            return;
        }
        int? mode = value switch
        {
            100 => 0,
            80 => 1,
            60 => 2,
            _ => null
        };
        if (mode.HasValue)
        {
            ApplyBatteryModeHighlight(mode.Value);
            return;
        }
        BatteryLongButton.IsChecked = false;
        BatteryBalancedButton.IsChecked = false;
        BatteryWorkButton.IsChecked = false;
        if (BatteryLongButton.Parent is Panel panel)
        {
            ClearSegmentBorders(panel);
        }
    }

    private void ApplyBatteryModeHighlight(int mode, bool fromPanel = false)
    {
        // 用户刚点过档位：这段时间内高亮只认用户选的档，不被后端回包或滑块反推改掉。
        // 面板值比对（宝龙达上下限）例外：改了阈值就要立刻取消高亮。
        bool locked = !fromPanel && BatteryModeLocked;
        if (locked)
        {
            mode = _batteryModeLockedMode;
        }
        // 无极限充开启时，三档按钮只是 60/80/100 的快捷高亮；
        // 滑块在其它阈值时保持三个按钮都不高亮，避免误显示成某一档。
        else if (!fromPanel && ChargeSliderToggle?.IsChecked == true && BatteryLimitSlider != null)
        {
            int percent = (int)Math.Round(BatteryLimitSlider.Value);
            mode = percent switch
            {
                100 => 0,
                80 => 1,
                60 => 2,
                _ => -1
            };
        }
        LogBatteryHighlight(mode, locked ? "锁定" : "后端");
        BatteryLongButton.IsChecked = mode == 0;
        BatteryBalancedButton.IsChecked = mode == 1;
        BatteryWorkButton.IsChecked = mode == 2;
        ToggleButton? selected = mode switch
        {
            0 => BatteryLongButton,
            1 => BatteryBalancedButton,
            2 => BatteryWorkButton,
            _ => null
        };
        if (selected != null)
        {
            HighlightSegment(selected);
        }
        else if (BatteryLongButton.Parent is Panel panel)
        {
            ClearSegmentBorders(panel);
        }
    }

    internal void WideSetBatteryMode(int mode)
    {
        ToggleButton? target = mode switch
        {
            0 => BatteryLongButton,
            1 => BatteryBalancedButton,
            2 => BatteryWorkButton,
            _ => null
        };
        if (target != null)
        {
            BatteryMode_Click(target, new RoutedEventArgs());
        }
    }

    internal (string Info, int CurrentHz, int MaxHz, bool Auto, int Brightness) WideDisplay()
    {
        try
        {
            string? laptopScreen = MechrevoLite.Display.ScreenNative.FindLaptopScreen(false);
            System.Windows.Forms.Screen? screen = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(
                s => string.Equals(s.DeviceName, laptopScreen, StringComparison.OrdinalIgnoreCase))
                ?? System.Windows.Forms.Screen.PrimaryScreen;
            System.Drawing.Rectangle bounds = screen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 0, 0);
            int current = MechrevoLite.Display.ScreenNative.GetRefreshRate(laptopScreen);
            if (current < 0)
            {
                current = MechrevoLite.Display.ScreenNative.GetRefreshRate(null);
            }
            if (current < 0)
            {
                current = L_Mechrevo.WpfP0.Services.WpfBackend.CurrentHz;
            }
            string info = bounds.Width + " × " + bounds.Height + " · " + Math.Max(0, current) + " Hz";
            return (info, current, _refreshHighHz, AutoRefreshSwitch.IsChecked == true, (int)Math.Round(BrightnessSlider.Value));
        }
        catch
        {
            return (WpfStrings.PlaceholderDisplayDash, -1, -1, false, 100);
        }
    }

    internal int[] WideRefreshRates()
    {
        try
        {
            // 23.5.1：当前显示设备（内屏或外接屏）的 Windows API 档位。
            IReadOnlyList<int> rates = MechrevoLite.Display.ScreenNative.GetAvailableRefreshRates(null, allowCurrentDeviceFallback: true);
            return rates.Distinct().OrderBy(v => v).ToArray();
        }
        catch
        {
            return Array.Empty<int>();
        }
    }

    internal void WideSetBrightness(int brightness)
    {
        int value = Math.Clamp(brightness, 0, 100);
        _syncingBrightness = true;
        BrightnessSlider.Value = value;
        _syncingBrightness = false;
        // 程序化回写滑块时上面的 ValueChanged 会被 _syncingBrightness 跳过；宽屏必须在这里
        // 真正下发亮度，否则两个滑块都只是改 UI、硬件不变。
        InvalidateBackendRefresh();
        try
        {
            if (_services != null) { DashboardCommands.SetBrightness(value); } else { ScreenBrightness.Set(value); }
            OsdService.Show(QuickGlyph("monitoroff"), WpfStrings.OsdBrightness, value + "%");
        }
        catch
        {
        }
    }

    internal void WideSetAutoRefresh(bool enabled)
    {
        AutoRefreshSwitch.IsChecked = enabled;
        AutoRefresh_Click(AutoRefreshSwitch, new RoutedEventArgs());
    }

    internal (string CpuTemp, string GpuTemp, string CpuFan, string GpuFan, string CpuUsage, string GpuUsage, string CpuFanDuty, string GpuFanDuty, string CpuFreq, string GpuFreq, string FanMax, string CpuPower, string GpuPower, string GpuMemFreq) WideSensors()
    {
        // ⭐ P0-3：统一走共享 ISensorService 快照（⛔ 不再直接读 HardwareControl 静态传感器）；
        //   后端未连接/异常 ⇒ Empty ⇒ 全 "--"（与原行为一致）。UI 文本格式保持不变 ✅
        SensorSnapshot snapshot = _services?.Sensors.Read() ?? SensorSnapshot.Empty;
        if (!snapshot.HardwareAvailable)
        {
            return ("--", "--", "--", "--", "--", "--", "--", "--", "--", "--", "--", "--", "--", "--");
        }
        try
        {
            double? cpuPower = snapshot.CpuPowerWatts;
            double? gpuPower = snapshot.GpuPowerWatts;
            int? memClock = snapshot.GpuMemoryClockMhz;
            static string Num(int v, string unit) => v >= 0 ? v + " " + unit : "--";
            return (Num(snapshot.CpuTempC, "℃"), Num(snapshot.GpuTempC, "℃"),
                Num(snapshot.CpuFanRpm, "RPM"), Num(snapshot.GpuFanRpm, "RPM"),
                snapshot.CpuUsagePercent + "%", snapshot.GpuUsagePercent + "%",
                snapshot.CpuFanDutyPercent + "%", snapshot.GpuFanDutyPercent + "%",
                snapshot.CpuFrequencyMhz + " MHz", snapshot.GpuCoreFrequencyMhz + " MHz",
                snapshot.FanRpmMaxForPercent.ToString(),
                (cpuPower.HasValue ? cpuPower.Value.ToString("0.0") : "--") + " W",
                (gpuPower.HasValue ? gpuPower.Value.ToString("0.0") : "--") + " W",
                (memClock.HasValue && memClock.Value > 0 ? memClock.Value.ToString("0") : "--") + " MHz");
        }
        catch
        {
            return ("--", "--", "--", "--", "--", "--", "--", "--", "--", "--", "--", "--", "--", "--");
        }
    }

    /// <summary>EC 通道硬件是否存在；⛔ 不读任何“关闭 EC 直写”配置。</summary>
    private bool EcTransportHardwareAvailable()
    {
        try
        {
            var hw = _backendProbe?.Hw;
            return hw != null && !ChargeLimitUsesWmiMailbox
                && (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily
                    || L_Mechrevo.WpfP0.Services.WpfBackend.RuntimeModelSupported
                    || MechrevoLite.BatteryLimitPanel.IsSupportedBoard(hw)
                    || L_Mechrevo.WpfP0.Services.WpfBackend.EcChargeProbeChannelAvailable);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>限充由后端声明为宝龙达 WMI 邮箱通道（专属「限制充电」面板，不走 EC 直写/三档）。</summary>
    private bool ChargeLimitUsesWmiMailbox => _services?.Battery.ChargeLimitUsesWmiMailbox == true;

    /// <summary>GCU 机型的 EC 限充传输开关（与宝龙达阈值面板是两套）。</summary>
    internal bool WideEcTransportSupported => EcTransportHardwareAvailable();

    internal bool SupportsMiniled => ReadMiniledSupport(_backendProbe, _services);

    private static bool ReadMiniledSupport(BackendProbe? probe, AppServices? services)
    {
        // 本地 ACPI 探测成功即显示，不受后端声明压制。
        if (probe?.Hw != null && L_Mechrevo.WpfP0.Services.WpfBackend.QueryLocalDimmingSupport())
        {
            return true;
        }
        // 本地明确读不到通道（读成功但支持位为空）⇒ 以本地为准，不让能力表硬撑显示。
        if (L_Mechrevo.WpfP0.Services.WpfBackend.LocalDimmingChannelState == false)
        {
            return false;
        }
        bool legacy = L_Mechrevo.WpfP0.Services.WpfBackend.SupportsLocalDimming
            || L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("LocalDimming");
        return services?.Display.ResolveMiniLedSupport(legacy) ?? legacy;
    }

    /// <summary>OEM 校色：GCU/EC 后端声明的校色能力。</summary>
    internal bool SupportsOemCalibration =>
        L_Mechrevo.WpfP0.Services.WpfBackend.SupportsFeature("ColorCalibration", _backendProbe?.SupportsColorCalibration == true);

    /// <summary>自动刷新率至少要有两档 Windows 刷新率才可用；探测失败时显示，只有明确单档才隐藏。</summary>
    internal bool SupportsAutoRefresh => L_Mechrevo.WpfP0.Services.DisplayPlatformFacts.IsAutoRefreshVisible();

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        MechrevoLite.ScreenGateProbe.Invalidate();
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnDisplaySettingsChanged(sender, e)));
            return;
        }
        if (!IsLoaded)
        {
            return;
        }
        InvalidateBackendRefresh();
        AutoRefreshSwitch.Visibility = SupportsAutoRefresh ? Visibility.Visible : Visibility.Collapsed;
        SyncRefreshRateState();
    }

    internal bool MiniledOn => L_Mechrevo.WpfP0.Services.WpfBackend.LocalDimmingOn;

    /// <summary>
    /// 切换分区控光（界面只下发意图）。
    /// <para>⭐ 记忆归硬件层（<c>MechrevoService.SwitchLocalDimming</c> 写 <c>miniled_on</c>），
    /// 开机由 <c>DisplayToggleRestore</c> 重放；⛔ 界面不再直接写配置。</para>
    /// </summary>
    internal async Task<bool> SetMiniledAsync(bool on)
    {
        BackendProbe? probe = _backendProbe;
        InvalidateBackendRefresh();
        if (probe?.Hw == null)
        {
            return false;
        }
        return await probe.SwitchLocalDimmingAsync(on);
    }

    private bool _syncingMiniled;

    private async void Miniled_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingMiniled)
        {
            return;
        }
        // ⭐ 记忆里是"开"但这一轮没成功下发过（开机重放失败/固件吞了这一下）⇒ 这一下应当补发"开"，
        //   而不是按勾选状态反着关（用户看到的就是"显示开着但没生效，关了再开才行"）。
        bool intentOn = L_Mechrevo.WpfP0.Services.WpfBackend.LocalDimmingOn;
        bool applied = L_Mechrevo.WpfP0.Services.WpfBackend.LocalDimmingAppliedOn;
        bool target = !(intentOn && applied);
        if (!SupportsMiniled)
        {
            // 通道没探到就不下发，避免在不适用的机型上盲写。
            StatusText.Text = WpfStrings.L("未检测到分区控光通道，本次未下发", "Local dimming channel not detected; nothing sent");
            RefreshMiniledSwitch();
            return;
        }
        MiniledSwitch.IsEnabled = false;
        try
        {
            bool ok = await SetMiniledAsync(target);
            StatusText.Text = ok
                ? WpfStrings.L(target ? "分区控光已开启" : "分区控光已关闭", target ? "Local dimming on" : "Local dimming off")
                : WpfStrings.L("分区控光切换失败", "Local dimming switch failed");
        }
        finally
        {
            MiniledSwitch.IsEnabled = true;
            RefreshMiniledSwitch();
        }
    }

    /// <summary>
    /// 强冷只有快捷开关一个入口，固件不保留这一位 ⇒ 开机按上次的选择补发一次。
    /// </summary>
    private async Task RestoreFanBoostQuickOnStartupAsync()
    {
        try
        {
            if (!MechrevoLite.AppConfig.Exists("fanboost_quick"))
            {
                return;
            }
            await Task.Delay(1500);
            bool want = MechrevoLite.AppConfig.Get("fanboost_quick") == 1;
            var probe = _backendProbe;
            if (probe == null || !probe.SupportsQuick("fanboost"))
            {
                return;
            }
            if (probe.QuickState("fanboost") == want)
            {
                return;
            }
            bool ok = await probe.SwitchQuickAsync("fanboost", want);
            Logger.WriteError("[fan] 强冷开机按记忆恢复为" + (want ? "开" : "关") + " ⇒ " + ok);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[fan] 强冷开机恢复失败（已吞掉）：" + ex.Message);
        }
    }

    /// <summary>同步分区控光/Overdrive 这一行：各自按能力显示，两个都没有就整行隐藏。</summary>
    private void RefreshMiniledSwitch(bool? sampledMiniled = null, bool? sampledOverdrive = null)
    {
        if (MiniledRow == null || MiniledSwitch == null)
        {
            return;
        }
        bool miniledSupported = sampledMiniled ?? SupportsMiniled;
            // 分区控光与 Overdrive 互不绑定：各自按自己的能力决定显示与否。
            MiniledRow.Visibility = miniledSupported ? Visibility.Visible : Visibility.Collapsed;
        if (MiniledLabel != null)
        {
            MiniledLabel.Visibility = miniledSupported ? Visibility.Visible : Visibility.Collapsed;
        }
        MiniledSwitch.Visibility = miniledSupported ? Visibility.Visible : Visibility.Collapsed;
        _syncingMiniled = true;
        try
        {
            MiniledSwitch.IsChecked = MiniledOn;
            MiniledSwitch.IsEnabled = miniledSupported;
        }
        finally
        {
            _syncingMiniled = false;
        }
        if (MiniledHint != null)
        {
            // 记忆是开、开机重放也跑过了却没下发成功 ⇒ 说明这一下没生效，提示用户点一下重发（点一下就会生效）。
            bool needRetry = MiniledOn
                && !L_Mechrevo.WpfP0.Services.WpfBackend.LocalDimmingAppliedOn
                && L_Mechrevo.WpfP0.Services.WpfBackend.DisplayToggleReplayDone;
            MiniledHint.Text = needRetry
                ? WpfStrings.L("开机没生效，点一下重新下发", "Not applied at startup; toggle once")
                : string.Empty;
            MiniledHint.Visibility = needRetry ? Visibility.Visible : Visibility.Collapsed;
        }
        RefreshOverdriveSwitch(sampledOverdrive);
    }

    private bool _syncingOverdrive;

    /// <summary>
    /// 切换 LCD Overdrive（界面只下发意图）。
    /// <para>⭐ 记忆归硬件层（GCU 走 <c>MechrevoService.SwitchLcdOverdrive</c>，EC 走 <c>AcpiDisplaySwitch</c>），
    /// 开机由 <c>DisplayToggleRestore</c> 重放；⛔ 界面不再直接写配置。</para>
    /// </summary>
    internal Task<bool> SetOverdriveAsync(bool on) => SetLcdOverdriveAsync(on);

    private async void Overdrive_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingOverdrive)
        {
            return;
        }
        // 同分区控光：记忆为开但没下发成功 ⇒ 这一下补发"开"。
        bool odIntentOn = L_Mechrevo.WpfP0.Services.WpfBackend.LcdOverdriveOn;
        bool odApplied = L_Mechrevo.WpfP0.Services.WpfBackend.LcdOverdriveAppliedOn;
        bool target = !(odIntentOn && odApplied);
        if (!SupportsLcdOverdrive)
        {
            StatusText.Text = WpfStrings.L("未检测到 Overdrive 通道，本次未下发", "LCD Overdrive channel not detected; nothing sent");
            RefreshOverdriveSwitch();
            return;
        }
        OverdriveSwitch.IsEnabled = false;
        try
        {
            bool ok = await SetOverdriveAsync(target);
            StatusText.Text = ok
                ? WpfStrings.L(target ? "Overdrive 已开启" : "Overdrive 已关闭", target ? "LCD Overdrive on" : "LCD Overdrive off")
                : WpfStrings.L("Overdrive 切换失败", "LCD Overdrive switch failed");
        }
        finally
        {
            OverdriveSwitch.IsEnabled = true;
            RefreshOverdriveSwitch();
        }
    }

    /// <summary>同步 Overdrive 这一格：常显（便于核对通道），状态取硬件当前值。</summary>
    private void RefreshOverdriveSwitch(bool? sampledSupport = null)
    {
        if (OverdriveSwitch == null)
        {
            return;
        }
        bool supported = sampledSupport ?? SupportsLcdOverdrive;
        if (OverdriveLabel != null)
        {
            OverdriveLabel.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        }
        OverdriveSwitch.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        _syncingOverdrive = true;
        try
        {
            OverdriveSwitch.IsChecked = LcdOverdrive;
            OverdriveSwitch.IsEnabled = supported;
        }
        finally
        {
            _syncingOverdrive = false;
        }
        if (OverdriveHint != null)
        {
            bool odRetry = LcdOverdrive
                && !L_Mechrevo.WpfP0.Services.WpfBackend.LcdOverdriveAppliedOn
                && L_Mechrevo.WpfP0.Services.WpfBackend.DisplayToggleReplayDone;
            OverdriveHint.Text = odRetry
                ? WpfStrings.L("开机没生效，点一下重新下发", "Not applied at startup; toggle once")
                : string.Empty;
            OverdriveHint.Visibility = odRetry ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // FHD/HDR 当前没有真实写入通道；在补齐前不声明支持，也不触发配置写/重启。
    internal bool SupportsFhd => false;

    internal bool FhdOn => false;

    internal bool SupportsHdrControl => false;

    internal bool HdrControlOn => false;

    internal async void ToggleMiniled()
    {
        try
        {
            BackendProbe? probe = _backendProbe;
            if (probe?.Hw == null || !L_Mechrevo.WpfP0.Services.WpfBackend.SupportsLocalDimming)
            {
                return;
            }
            bool target = !L_Mechrevo.WpfP0.Services.WpfBackend.LocalDimmingOn;
            bool ok = await SetMiniledAsync(target);
            StatusText.Text = ok
                ? (target ? WpfStrings.OriginalStyleWindow_xaml_Text_2 : WpfStrings.OriginalStyleWindow_xaml_Text_2)
                : WpfStrings.OriginalStyleWindow_xaml_Text_3;
            RefreshFromBackend();
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_3 + ex.Message;
        }
    }

    internal void ToggleHdrControl()
    {
        Logger.WriteLine("[display] HDR 控制未实现，忽略");
    }

    internal void ToggleFhd()
    {
        Logger.WriteLine("[display] FHD 切换未实现，忽略");
    }

    private void ShowFromTray()
    {
        if (string.Equals(AppConfig.GetString("last_window_mode"), "wide", StringComparison.OrdinalIgnoreCase))
        {
            ShowWideWindow();
            return;
        }
        ShowCompactWindow();
    }

    internal void ShowMainFromExternal()
    {
        if (Environment.TickCount64 < _resumeShowSuppressUntil)
        {
            Logger.WriteLine("[power] 唤醒/会话恢复抑制窗口内收到唤起请求 ⇒ 不显示主界面");
            return;
        }
        if (string.Equals(AppConfig.GetString("last_window_mode"), "wide", StringComparison.OrdinalIgnoreCase))
        {
            ShowWideWindow();
            return;
        }
        ShowCompactWindow();
    }

    private (CheckBox? Toggle, int Index) FindLightPowerSwitch(string topic) => topic switch
    {
        LightingTopics.Keyboard => (KeyboardLightSwitch, -1),
        LightingTopics.Lightbar => (LightStripSwitch, 0),
        LightingTopics.Logo => (LogoLightSwitch, 1),
        LightingTopics.Hinge => (LightHingeSwitch, 2),
        LightingTopics.Sync => (LightSyncSwitch, 3),
        _ => (null, -1)
    };

    internal bool? DisplayedLightPower(string topic) => FindLightPowerSwitch(topic).Toggle?.IsChecked;

    internal void ObserveLightPower(string topic, Window editor, Action<bool> update)
    {
        if (FindLightPowerSwitch(topic).Toggle is not { } toggle)
        {
            return;
        }
        void OnChanged(object sender, RoutedEventArgs e) => update(toggle.IsChecked == true);
        toggle.Checked += OnChanged;
        toggle.Unchecked += OnChanged;
        editor.Closed += (_, _) =>
        {
            toggle.Checked -= OnChanged;
            toggle.Unchecked -= OnChanged;
        };
        update(toggle.IsChecked == true);
    }

    internal void BindLightPower(string topic, ToggleButton target)
    {
        if (FindLightPowerSwitch(topic).Toggle is { } source)
        {
            target.SetBinding(ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding(nameof(ToggleButton.IsChecked))
            {
                Source = source,
                Mode = System.Windows.Data.BindingMode.OneWay
            });
        }
    }

    internal void ShowAppliedLightPower(string topic, bool on)
    {
        var (toggle, index) = FindLightPowerSwitch(topic);
        if (toggle == null || toggle.IsChecked == on)
        {
            return;
        }
        // 沿用主开关的等待回读机制，避免状态包尚未更新时覆盖已确认的显示。
        if (index >= 0)
        {
            InvalidateBackendRefresh();
            _pendingChannelPower[index] = on;
        }
        else
        {
            InvalidateBackendRefresh();
            _pendingKeyboardPower = on;
        }
        toggle.IsChecked = on;
    }

    private void OpenLightEditor(string topic, string title, (string Effect, string Name)[] effects)
    {
        try
        {
            _ = L_Mechrevo.WpfP0.Services.WpfBackend.Service?.RequestLightStatus(topic);
            if (L_Mechrevo.WpfP0.Services.LightPreviewMode.Enabled && effects.Length == 0)
            {
                // 预览版没有真实后端，给一组默认灯效，避免下拉框空白。
                effects = new[] { ("0", "常亮"), ("1", "呼吸"), ("2", "流光"), ("3", "跑马") };
            }
            // 白光键盘（含声明表标定的无界 X）走白光分支：只留电源 + 两档亮度，⛔ 不再挂单分区那套。
            var editor = new LightEditorWindow(topic, title, effects, EcKeyboardWhite,
                (applyTopic, applyEffect, applyLight, applySpeed, applyColor, applyOn) =>
                    WideApplyLightAsync(applyTopic, applyEffect, applyLight, applySpeed, applyColor, applyOn))
            { Owner = this };
            editor.ObservePowerFrom(this);
            editor.ShowDialog();
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_7 + ex.Message;
        }
    }

    private static void ReleaseAllMouseCapture()
    {
        try
        {
            Mouse.Capture(null);
        }
        catch
        {
        }
    }

    private void UpdateOverlayDockHighlight()
    {
        try
        {
            if (DockOverlayButton == null)
            {
                return;
            }
            DockOverlayButton.Background = _overlayWindow?.IsVisible == true
                ? (System.Windows.Media.Brush)FindResource("ControlBrush")
                : System.Windows.Media.Brushes.Transparent;
        }
        catch
        {
        }
    }

    private void EnsureOverlayWindow()
    {
        if (_overlayWindow != null)
        {
            return;
        }
        _overlayWindow = new OverlayWindow(GetOverlaySnapshot);
        _overlayWindow.Closed += (_, _) =>
        {
            _overlayWindow = null;
            // 程序退出时 Close 不是用户主动隐藏，不能把“上次悬浮窗打开”改成 0。
            if (!_appClosing)
            {
                SaveOverlayVisible(false);
            }
            UpdateBackendTimerInterval();
        };
        _overlayWindow.IsVisibleChanged += (_, _) =>
        {
            UpdateBackendTimerInterval();
            UpdateOverlayDockHighlight();
            // 右键隐藏也走这里；程序退出触发的隐藏不写盘，否则下次启动会被记成关闭。
            if (!_appClosing)
            {
                SaveOverlayVisible(_overlayWindow?.IsVisible == true);
            }
        };
    }

    private void PreloadOverlayWindow()
    {
        if (_overlayPreloaded)
        {
            return;
        }
        _overlayPreloaded = true;
        try
        {
            EnsureOverlayWindow();
        }
        catch
        {
        }
    }

    private TrayMenuState BuildTrayMenuState()
    {
        BackendProbe? probe = _backendProbe;
        int mode = probe != null ? ResolveDisplayMode(probe) : VisualModeForId(MechrevoLite.Mode.ModeSettings.ActiveModeId);
        MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
        List<TrayCustomItem> customs = new();
        string customRoot = WpfStrings.TrayCustom;
        try
        {
            if (perf != null)
            {
                foreach (MechrevoLite.Mode.PerfModeDefinition custom in perf.Modes.Where(m => m.IsCustom))
                {
                    bool active = string.Equals(perf.DisplayedModeId, custom.Id, StringComparison.Ordinal);
                    string label = string.IsNullOrWhiteSpace(custom.UserName)
                        ? MechrevoLite.Mode.PerfModeText.Name(custom)
                        : custom.UserName;
                    customs.Add(new TrayCustomItem(custom.Id, label, active));
                    if (active)
                    {
                        customRoot = WpfStrings.TrayCustom + ": " + label;
                    }
                }
            }
        }
        catch
        {
        }
        return new TrayMenuState(
            mode,
            customRoot,
            customs,
            probe?.SupportsQuick("fanboost") == true,
            probe?.QuickState("fanboost") == true,
            GpuSection.Visibility == Visibility.Visible,
            probe?.CurrentGpuMode ?? -1,
            KeyboardLightRow.Visibility == Visibility.Visible,
            _overlayWindow?.IsVisible == true,
            WideSilentTurboVisible,
            L_Mechrevo.WpfP0.Services.WpfBackend.SilentTurboActive,
            WideTurboVisible,
            L_Mechrevo.WpfP0.Services.WpfBackend.SupportsDgpuDirectIfKnown ?? L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag(probe?.Capabilities, "DgpuDirect"),
            L_Mechrevo.WpfP0.Services.WpfBackend.CanOfferIgpuOnlyIfKnown ?? L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag(probe?.Capabilities, "IgpuOnly"),
            _overlayWindow?.IsLocked ?? OverlayWindow.ReadSavedLocked());
    }

    private async Task TraySilentTurboAsync()
    {
        if (_backendProbe?.Service == null)
        {
            return;
        }
        await SwitchModeAsync(1, silentTurbo: true);
        RefreshFromBackend();
    }

    private async Task ActivateTrayCustomAsync(string id)
    {
        try
        {
            MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
            if (perf == null)
            {
                return;
            }
            MechrevoLite.Mode.PerfApplyOutcome? outcome = await perf.ActivateAsync(id, "tray", forceParameters: true);
            if (outcome?.AnyFailed == true)
            {
                ToastService.Show(WpfStrings.PerfCustomSwitchFailed, failure: true);
            }
            else
            {
                StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_8;
            }
        }
        catch (Exception ex)
        {
            ToastService.Show(WpfStrings.PerfCustomSwitchFailedPrefix + ex.Message, failure: true);
        }
        RefreshFromBackend();
    }

    internal void ToggleOverlayFromSettings()
    {
        ToggleTrayOverlay();
    }

    internal void ApplyOverlayAppearance(double opacity, int mode, int intervalMs, bool resetPosition)
    {
        EnsureOverlayWindow();
        _overlayWindow?.ApplyAppearance(opacity, mode, intervalMs, resetPosition);
    }

    /// <summary>设置界面改悬浮窗显示项目时调用；悬浮窗还没创建就只存配置，创建时按配置恢复。</summary>
    internal void ApplyOverlayItems(int mask)
    {
        try
        {
            MechrevoLite.AppConfig.Set("overlay_items", mask | OverlayWindow.ItemsMarker);
            MechrevoLite.AppConfig.Flush();
        }
        catch
        {
        }
        _overlayWindow?.ApplyItemMask(mask);
    }

    private void ToggleTrayOverlay()
    {
        EnsureOverlayWindow();
        if (_overlayWindow == null)
        {
            return;
        }
        if (_overlayWindow.IsVisible)
        {
            _overlayWindow.Hide();
            SaveOverlayVisible(false);
            UpdateOverlayDockHighlight();
            return;
        }
        _overlayWindow.Show();
        SaveOverlayVisible(true);
        UpdateOverlayDockHighlight();
    }

    internal bool WideOverlayLocked => _overlayWindow?.IsLocked ?? OverlayWindow.ReadSavedLocked();

    internal void SetOverlayLockedFromSettings(bool locked)
    {
        try
        {
            EnsureOverlayWindow();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[overlay] 创建悬浮窗失败（设置锁定状态仅保存配置）：" + ex.Message);
        }
        if (_overlayWindow != null)
        {
            _overlayWindow.SetLocked(locked);
        }
        else
        {
            MechrevoLite.AppConfig.Set("overlay_locked", locked ? 1 : 0);
            MechrevoLite.AppConfig.Flush();
        }
        _trayIcon?.RefreshMenu();
    }

    private void ToggleTrayOverlayLock()
    {
        bool locked = !(_overlayWindow?.IsLocked ?? OverlayWindow.ReadSavedLocked());
        try
        {
            EnsureOverlayWindow();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[overlay] 创建悬浮窗失败（锁定状态仅保存配置）：" + ex.Message);
        }
        if (_overlayWindow != null)
        {
            _overlayWindow.SetLocked(locked);
        }
        else
        {
            try
            {
                MechrevoLite.AppConfig.Set("overlay_locked", locked ? 1 : 0);
                MechrevoLite.AppConfig.Flush();
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[overlay] overlay_locked 写入失败：" + ex.Message);
            }
        }
        _trayIcon?.RefreshMenu();
    }

    private static void SaveOverlayVisible(bool visible)
    {
        try
        {
            MechrevoLite.AppConfig.Set("overlay_wpf_visible", visible ? 1 : 0);
            MechrevoLite.AppConfig.Flush();
        }
        catch
        {
        }
    }

    private void RestoreOverlayVisible()
    {
        try
        {
            // 0.293.5.1 旧键迁移：旧 config 用 overlay=1 表示上次悬浮窗打开。
            if (!MechrevoLite.AppConfig.Exists("overlay_wpf_visible")
                && MechrevoLite.AppConfig.Is("overlay"))
            {
                SaveOverlayVisible(true);
            }
            if (MechrevoLite.AppConfig.Get("overlay_wpf_visible", 0) == 0)
            {
                return;
            }
            EnsureOverlayWindow();
            _overlayWindow?.Show();
            UpdateOverlayDockHighlight();
        }
        catch
        {
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _appClosing = true;
        FlushPendingBatteryLimit();
        base.OnClosing(e);
        if (e.Cancel)
        {
            _appClosing = false;
            return;
        }
        StopAcpiAndMicrophoneMonitoring();
    }

    private void StopAcpiAndMicrophoneMonitoring()
    {
        MechrevoLite.Helpers.MicrophoneService.MutedChanged -= OnMicMutedChanged;
        MechrevoLite.Helpers.MicrophoneService.StopMonitoring();
        _performanceKey?.Dispose();
        _performanceKey = null;
    }

    private IntPtr PowerBroadcastHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // ⛔ 消息号与 wParam 的判定都在 Core 的策略里：先判消息再取 wParam，避免溢出。
        if (!WpfBackend.IsResumeMessage(msg, msg == WpfBackend.WmPowerBroadcast ? wParam.ToInt64() : 0))
        {
            return IntPtr.Zero;
        }
        // 与 SystemEvents.PowerModeChanged 双通道触发：5 秒内只处理一次。
        long now = Environment.TickCount64;
        if (!WpfBackend.ShouldHandleResume(now, _lastWakeRestoreTick, 5000))
        {
            return IntPtr.Zero;
        }
        _lastWakeRestoreTick = now;
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            await Task.Delay(1500);
            _welcomeSentForWake = false;
            await RestoreLightingOnStartupAsync();
            await RestoreKeyboardLightAfterWakeAsync();
            await MaybeAutoWelcomeAsync(wake: true);
        }));
        return IntPtr.Zero;
    }

    // ⭐⭐ task-30：盖子开关监听（旧 Program.cs:1175 注册 LIDSWITCH_STATE_CHANGE 的 WPF 等价）✅
    //   旧版把通知注册在 settingsForm.Handle 上、由窗体的 WndProc 处理；WPF 这里用**独立 message-only 窗口**
    //   （LidSwitchService 内部 HWND_MESSAGE）⇒ ⛔ 不占用/不改本窗 WndProc，生命周期随窗口创建/Closed 释放。
    private void InitializeLidSwitchMonitor()
    {
        try
        {
            _lidSwitch = new L_Mechrevo.WpfP0.Services.LidSwitchService();
            _lidSwitch.LidStateChanged += OnLidStateChanged;
            bool registered = _lidSwitch.Start();
            bool selfCheck = L_Mechrevo.WpfP0.Services.LidSwitchService.RunSelfCheck(out string selfCheckDetail);
            Logger.WriteLine("[lid] 服务：" + (registered ? "已注册 LIDSWITCH_STATE_CHANGE" : "未注册（安全 no-op，不伪造）")
                + " · 自检=" + selfCheck + "（" + selfCheckDetail + WpfStrings.ClosingParen
                + (registered ? "" : " · 原因=" + _lidSwitch.LastError));
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[lid] 启动失败（已吞掉，不影响启动）：" + ex.Message);
        }
    }

    private void OnLidStateChanged(object? sender, L_Mechrevo.WpfP0.Services.LidStateChangedEventArgs e)
    {
        // 钩子运行在 UI 线程；再排一次 Dispatcher，避免在消息处理里长时间 await 硬件下发。
        _ = Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                await ApplyLidStateAsync(e.Closed);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[lid] 处理异常（已吞掉）：" + ex.Message);
            }
        });
    }

    /// <summary>
    /// 旧 <c>SettingsForm.cs:12273</c> LIDSWITCH 处理的 WPF 等价：
    /// 合盖 = <c>BatteryControl.AutoBattery()</c> + 关键盘背光（旧 <c>Aura.ApplyBrightness(0,"Lid")</c>）；
    /// 开盖 = 恢复键盘背光（旧 <c>InputDispatcher.GetBacklight()</c>）+ 旧 <c>InputDispatcher.InitFNLock()</c>
    /// （Core 无同源 API ⇒ 安全跳过并记录，⛔ 不伪造）。
    /// <para>⚠️ 旧合盖分支**不**改性能模式/刷新率/电源计划；电源来源变化的模式重放已由 task-25
    /// <c>OnPowerSettledAsync → PerfModeService.ReplayAsync</c> 覆盖 ⇒ 本路径不重复做。</para>
    /// </summary>
    private async Task ApplyLidStateAsync(bool closed)
    {
        try
        {
            // 旧合盖分支第一句即 BatteryControl.AutoBattery()（与 SetAutoModes 同源；不涉及模式/刷新率）。
            BatteryControl.AutoBattery();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[lid] AutoBattery 失败（已吞掉）：" + ex.Message);
        }
        if (closed)
        {
            Logger.WriteLine("[lid] 合盖 ⇒ 关闭键盘背光（旧 Aura.ApplyBrightness(0,\"Lid\") 的 WPF 等价）");
            await SetKeyboardBacklightForLidAsync(on: false);
            return;
        }
        Logger.WriteLine("[lid] 开盖 ⇒ 恢复键盘背光（旧 InputDispatcher.GetBacklight() 的 WPF 等价：按当前开关重放）");
        Logger.WriteLine("[lid] 开盖：旧 InputDispatcher.InitFNLock 无 Core 等价 API ⇒ 跳过（不伪造）");
        await SetKeyboardBacklightForLidAsync(on: true);
    }

    /// <summary>盖子场景的键盘背光开关：HID/EC 分支均复用既有窗口实现，不新增硬件协议。</summary>
    private async Task SetKeyboardBacklightForLidAsync(bool on)
    {
        if (_backendProbe == null)
        {
            Logger.WriteLine("[lid] 后端未连接 ⇒ 键盘背光" + (on ? "恢复" : "关闭") + "跳过");
            return;
        }
        try
        {
            if (on)
            {
                if (KeyboardLightSwitch.IsChecked != true)
                {
                    Logger.WriteLine("[lid] 键盘灯开关是关的 ⇒ 开盖不擅自点亮");
                    return;
                }
                await ApplyKeyboardLightAsync(showStatus: false);
                return;
            }
            if (IsHidKeyboard())
            {
                var rgb = L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerKeyRgb();
                if (rgb == null)
                {
                    Logger.WriteLine("[lid] HID 键盘实例不可用 ⇒ 合盖关灯安全跳过（不伪造）");
                    return;
                }
                await Task.Run(rgb.StopCurrentEffect);
                rgb.KbPowerSyncFromHardware(false);
                return;
            }
            await SetKeyboardPowerServiceAsync(false);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[lid] 键盘背光" + (on ? "恢复" : "关闭") + "异常（已吞掉）：" + ex.Message);
        }
    }

    private async Task RestoreKeyboardLightAfterWakeAsync()
    {
        // 唤醒重放条件以"用户意图"为准（0.290.6 同判据：HID 键盘看 KbPowerOn），
        // ⛔ 不能只看 Suspend 当时的开关控件状态——它可能被空闲关灯/状态同步改成关。
        bool wakeIntentOn = _sleepKeyboardLightWasOn
            || L_Mechrevo.WpfP0.Services.WpfBackend.rgb?.KbPowerOn == true;
        if (!wakeIntentOn || _backendProbe == null)
        {
            return;
        }
        try
        {
            _syncingLighting = true;
            KeyboardLightSwitch.IsChecked = true;
            _syncingLighting = false;
            // 休眠会让 HID 句柄失效（写入不报错但设备不响应）⇒ 先重连再重放，不能只重放。
            bool hidReconnected = await Task.Run(WpfBackend.ReconnectHidKeyboardForResume);
            Logger.WriteError("[light] 唤醒重放：HID 重连=" + hidReconnected);
            await ApplyKeyboardLightAsync(showStatus: false);
        }
        catch
        {
        }
    }

    // ⭐⭐ task-25：电源/会话事件（旧 Program.SystemEvents_PowerModeChanged/OnPowerSettled/
    // SystemEvents_SessionSwitch/SystemEvents_SessionEnding 的 WPF 等价）✅
    private void HookPowerSessionEvents()
    {
        if (_powerSessionEventsHooked)
        {
            return;
        }
        _powerSessionEventsHooked = true;
        _lastPowerLineOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
            == System.Windows.Forms.PowerLineStatus.Online;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        if (Application.Current != null)
        {
            Application.Current.SessionEnding += OnAppSessionEnding;
        }
        Logger.WriteLine("[power] 已挂载 PowerModeChanged/SessionSwitch/UserPreferenceChanged/SessionEnding");
    }

    private void UnhookPowerSessionEvents()
    {
        if (!_powerSessionEventsHooked)
        {
            return;
        }
        _powerSessionEventsHooked = false;
        try { Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        try { Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
        try { Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged; } catch { }
        try
        {
            if (Application.Current != null)
            {
                Application.Current.SessionEnding -= OnAppSessionEnding;
            }
        }
        catch { }
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Suspend)
        {
            _sleepKeyboardLightWasOn = KeyboardLightSwitch.IsChecked == true;
            try { L_Mechrevo.WpfP0.Services.WpfBackend.ResetDgpuOverclockForSleep(); } catch { }
            try { MechrevoLite.HardwareControl.SuspendLocalSamplingForDisplayOff(); } catch { }
            Logger.WriteLine("[power] Suspend：记录键盘灯=" + (_sleepKeyboardLightWasOn ? WpfStrings.IgpuSavingOnPreview_Content : WpfStrings.OriginalStyleWindow_Content_5) + " · 已释放NVAPI/暂停采样");
            return;
        }
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
        {
            _lastWakeRestoreTick = Environment.TickCount64;
            MarkResumeShowSuppression("PowerModes.Resume");
            _welcomeSentForWake = false;
            _ = Task.Run(async () =>
            {
                await Task.Delay(1500).ConfigureAwait(false);
                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    await RestoreLightingOnStartupAsync();
                    await RestoreKeyboardLightAfterWakeAsync();
                    await MaybeAutoWelcomeAsync(wake: true);
                }));
            });
            _ = Task.Run(async () =>
            {
                // 显卡驱动在唤醒后会重新初始化，等稳定后再恢复采样/超频。
                await Task.Delay(8000).ConfigureAwait(false);
                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    try { MechrevoLite.HardwareControl.ResumeLocalSamplingAfterDisplayOn(); } catch { }
                    // 分区控光/OD 的固件状态是易失的：唤醒后按记忆重放一次（与开机同一条路径）。
                    try
                    {
                        await L_Mechrevo.WpfP0.Services.DisplayToggleRestore.RunOnceAsync().ConfigureAwait(true);
                        Logger.WriteLine("[display-restore] 唤醒后按记忆重放完成");
                    }
                    catch
                    {
                    }
                    try
                    {
                        if (_backendProbe != null && L_Mechrevo.WpfP0.Services.WpfBackend.GpuOverclockIntentOn
                            && ResolveDisplayMode(_backendProbe) == 1)
                        {
                            bool ok = await ApplyGpuOverclockSettingAsync(true);
                            Logger.WriteError("[gpu-oc] 唤醒后恢复超频 ⇒ " + ok);
                        }
                    }
                    catch
                    {
                    }
                    // 唤醒后 SMU 侧的每核负压 / FMax 已被固件重置过，按用户保存值补一次（开关关着就不下发）。
                    try
                    {
                        var cpuResult = await Task.Run(() => L_Mechrevo.WpfP0.Services.CpuTuningService.ReapplyAfterResume());
                        Logger.WriteLine("[cpu-co] 唤醒后重放 ⇒ success=" + cpuResult.Success + " · " + cpuResult.Detail);
                    }
                    catch (Exception ex)
                    {
                        Logger.WriteLine("[cpu-co] 唤醒后重放异常：" + ex.Message);
                    }
                }));
            });
        }
        // StatusChange / Resume 都走同一套 2s 电源稳定检查（旧 Program.SchedulePowerCheck）
        SchedulePowerSettle();
    }

    private void OnUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (!AppConfig.Is("ui_theme_follow_system"))
        {
            return;
        }
        Dispatcher.BeginInvoke(new Action(() =>
        {
            // 事件到达时用户可能刚刚关掉“跟随系统”，再确认一次。
            if (!AppConfig.Is("ui_theme_follow_system"))
            {
                return;
            }
            bool dark = ResolveStartupDarkTheme();
            if (dark != _dark)
            {
                ApplyThemeFromSettings(dark);
                Logger.WriteLine("[theme] 跟随系统：UserPreferenceChanged ⇒ " + (dark ? "深色" : "浅色"));
            }
        }));
    }

    private void OnSessionSwitch(object? sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLogon
            || e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock
            || e.Reason == Microsoft.Win32.SessionSwitchReason.ConsoleConnect)
        {
            MarkResumeShowSuppression("SessionSwitch:" + e.Reason);
            // ⭐ task-27：旧 Program.SystemEvents_SessionSwitch 的 SmartDisplayControl kill（Core 已有 API）
            try
            {
                MechrevoLite.Helpers.ProcessHelper.KillSmartDisplayControl();
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[power] KillSmartDisplayControl 失败（已吞掉）：" + ex.Message);
            }
            // Aura.ApplyAura 属旧 UI；WPF 灯光恢复由 ReconcileLightingPowerAsync 承担。
            _ = ReconcileLightingPowerAsync();
            if (_sessionLocked)
            {
                _sessionLocked = false;
                _ = CpuTempReapplyService.ReapplyAfterUnlockAsync();
                Logger.WriteLine("[power] 解锁后重放 CPU 温度墙（旧 AutoCPUTemp 等价）");
            }
            Logger.WriteLine("[power] SessionSwitch 恢复：" + e.Reason);
        }
        else if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionLock)
        {
            _sessionLocked = true;
            Logger.WriteLine("[power] SessionSwitch 锁定");
        }
    }

    private void OnAppSessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        MarkCleanExitForShutdown("SessionEnding");
        try
        {
            // 旧 Program.SystemEvents_SessionEnding：会话结束时把自动电池策略交回
            BatteryControl.AutoBattery();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[power] SessionEnding AutoBattery 失败（已吞掉）：" + ex.Message);
        }
    }

    private void MarkResumeShowSuppression(string reason)
    {
        _resumeShowSuppressUntil = Environment.TickCount64 + 90_000L;
        Logger.WriteLine("[power] 唤醒后 90 秒内抑制「第二实例唤起主界面」（来源=" + reason + WpfStrings.ClosingParen);
    }

    private void SchedulePowerSettle()
    {
        int generation = System.Threading.Interlocked.Increment(ref _powerSettleGeneration);
        _ = Task.Run(async () =>
        {
            await Task.Delay(2200).ConfigureAwait(false);
            await Dispatcher.InvokeAsync(() =>
            {
                if (generation == _powerSettleGeneration)
                {
                    _ = OnPowerSettledAsync();
                }
            });
        });
    }

    private async Task OnPowerSettledAsync()
    {
        bool online = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
            == System.Windows.Forms.PowerLineStatus.Online;
        if (online == _lastPowerLineOnline)
        {
            return;
        }
        _lastPowerLineOnline = online;
        ApplyPerfBatteryLock();
        Logger.WriteLine("[power] 电源来源变化 ⇒ " + (online ? WpfStrings.OverlayExternalPower : "电池"));
        try
        {
            BatteryControl.AutoBattery();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[power] AutoBattery 失败（已吞掉）：" + ex.Message);
        }
        try
        {
            // 旧 SetAutoModes 的等价：只按“按电源来源记住的档位”重放，不覆盖用户手选的当前档
            MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
            if (perf != null)
            {
                await perf.ReplayAsync(WpfStrings.PowerSourceChangedReason, powerSourceChanged: true, appSideOnly: false);
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[power] 自动性能模式失败（已吞掉）：" + ex.Message);
        }
        // ⭐ 离电档位收口（仅 EC 直连）：设置里禁止离电用狂暴/自定义 ⇒ 从狂暴/自定义切回静音。
        await EnforceEcBatteryModeLockAsync(WpfStrings.PowerSourceChangedReason);
        try
        {
            await ReconcileLightingPowerAsync();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[power] 灯光电源跟随失败（已吞掉）：" + ex.Message);
        }
        try
        {
            // 旧 SetAutoModes 仅在“真·插拔电源”时应用自动刷新率（screen_auto 未开时内部 no-op）
            ScreenControl.AutoScreen();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[power] 自动刷新率失败（已吞掉）：" + ex.Message);
        }
        try
        {
            if (MechrevoLite.AppConfig.Get("acpi_igpu_auto", 0) != 0
                && _backendProbe?.CurrentGpuMode == 1)
            {
                await SwitchAcpiIgpuSavingAsync("AUTO");
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[power] 自动核显省电失败（已吞掉）：" + ex.Message);
        }
    }

    private void MarkCleanExitForShutdown(string reason)
    {
        if (System.Threading.Interlocked.Exchange(ref _cleanExitMarked, 1) != 0)
        {
            return;
        }
        try
        {
            WpfBackend.MarkCpuCoCleanExit(reason);
            WpfBackend.MarkGpuOcCleanExit(reason);
            Logger.WriteLine("[power] 已写 clean-exit marker（" + reason + WpfStrings.ClosingParen);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[power] clean-exit marker 失败（已吞掉）：" + ex.Message);
        }
    }

    // ⭐ task-25：startup 参数（计划任务）下不弹首启引导/更新窗口，仅正常启动弹 ✅
    private static bool IsStartupLaunch()
    {
        return StartupPopupGate.IsStartupLaunch;
    }

    private void HideMinMaxButtons()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            return;
        }
        nint style = GetWindowLongPtr(hwnd, GWL_STYLE);
        long value = style.ToInt64();
        value &= ~(WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        SetWindowLongPtr(hwnd, GWL_STYLE, (nint)value);
    }

    private ToggleButton? _dragTile;
    private Point _dragStart;
    private AdornerLayer? _ghostLayer;
    private DragGhostAdorner? _ghostAdorner;

    private void InitializeQuickTileDrag()
    {
        QuickTileGrid.PreviewMouseLeftButtonDown += QuickTileGrid_PreviewMouseLeftButtonDown;
        QuickTileGrid.PreviewMouseMove += QuickTileGrid_PreviewMouseMove;
        QuickTileGrid.DragOver += (_, e) =>
        {
            _ghostAdorner?.SetPosition(e.GetPosition(QuickTileGrid));
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
        QuickTileGrid.Drop += QuickTileGrid_Drop;
    }

    private void QuickTileGrid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragTile = FindAncestor<ToggleButton>(e.OriginalSource as DependencyObject);
        if (_dragTile == CustomTile)
        {
            _dragTile = null;
            return;
        }
        _dragStart = e.GetPosition(QuickTileGrid);
    }

    private void QuickTileGrid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTile == null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        Point now = e.GetPosition(QuickTileGrid);
        if (Math.Abs(now.X - _dragStart.X) < 8 && Math.Abs(now.Y - _dragStart.Y) < 8)
        {
            return;
        }
        ToggleButton source = _dragTile;
        _dragTile = null;
        _ghostLayer = AdornerLayer.GetAdornerLayer(QuickTileGrid);
        _ghostAdorner = new DragGhostAdorner(QuickTileGrid, source);
        _ghostLayer?.Add(_ghostAdorner);
        _ghostAdorner.SetPosition(Mouse.GetPosition(QuickTileGrid));
        try
        {
            DragDrop.DoDragDrop(source, source, DragDropEffects.Move);
        }
        finally
        {
            _ghostLayer?.Remove(_ghostAdorner);
            _ghostAdorner = null;
            _ghostLayer = null;
        }
    }

    private void QuickTileGrid_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(ToggleButton)) is not ToggleButton source || source == CustomTile)
        {
            return;
        }
        ToggleButton? target = FindAncestor<ToggleButton>(e.OriginalSource as DependencyObject);
        if (target == null || target == CustomTile || target == source)
        {
            return;
        }
        QuickTileGrid.Children.Remove(source);
        int index = QuickTileGrid.Children.IndexOf(target);
        QuickTileGrid.Children.Insert(index < 0 ? 0 : index, source);
        QuickTileGrid.Columns = Math.Max(1, QuickTileGrid.Children.Count);
        SaveCurrentQuickTileOrder();
        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_9;
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null)
        {
            if (node is T typed)
            {
                return typed;
            }
            node = System.Windows.Media.VisualTreeHelper.GetParent(node);
        }
        return null;
    }

    private void NormalizeSegmentDefaults()
    {
        GpuEcoButton.IsChecked = false;
        GpuHybridButton.IsChecked = false;
        GpuDirectButton.IsChecked = true;
        HighlightSegment(GpuDirectButton);
        BatteryLongButton.IsChecked = true;
        BatteryBalancedButton.IsChecked = false;
        BatteryWorkButton.IsChecked = false;
        HighlightSegment(BatteryLongButton);
    }

    private void InitBatteryControls()
    {
        ApplyBatteryLimitVisibility();
        ChargeSliderToggle.IsChecked = !ChargeLimitUsesSteppedLevels && AppConfig.Is("charge_limit_slider");
        BatteryLimitSlider.Visibility = ChargeSliderToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (BatteryLimitSliderText != null) BatteryLimitSliderText.Visibility = ChargeSliderToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RefreshChargeGatePinRow(ChargeSliderToggle.IsChecked == true);
        _syncingBatteryLimit = true;
        int initialLimit = BatteryControl.ResolveDisplayLimitPercent();
        BatteryLimitSlider.Value = initialLimit;
        // 初始化时 ValueChanged 被 _syncingBatteryLimit 挡掉，必须手动同步右侧文本，
        // 否则会出现“滑块在 80、右侧数字仍写 100”。
        if (BatteryLimitSliderText != null)
        {
            BatteryLimitSliderText.Text = initialLimit + "%";
        }
        _syncingBatteryLimit = false;
        ApplyBatterySliderStage();
    }

    private void ApplyBatterySliderStage()
    {
        ToggleButton[] buttons = { BatteryLongButton, BatteryBalancedButton, BatteryWorkButton };
        foreach (ToggleButton button in buttons)
        {
            // 旧版：无极限充/EC 路生效时三档不置灰，点档位直接走 EC 并联动滑块。
            button.IsEnabled = true;
            button.Opacity = 1.0;
        }
    }

    /// <summary>「钉住充电门控」行只在无极限充滑块开启时出现，状态取自配置。</summary>
    private void RefreshChargeGatePinRow(bool sliderVisible)
    {
        if (ChargeGatePinToggle == null)
        {
            return;
        }
        // 无界：0x7C3 写成 4 会让功能键错乱（实测），钉住开关不显示（隐藏保留，功能代码不删）。
        bool hidePin = !WpfBackend.ChargeLimitSliderAllowed;
        ChargeGatePinToggle.Visibility = (sliderVisible && !hidePin) ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            ChargeGatePinToggle.IsChecked = WpfBackend.ChargeGateEnabled;
        }
        catch
        {
            ChargeGatePinToggle.IsChecked = false;
        }
    }

    private void ChargeGatePinToggle_Click(object sender, RoutedEventArgs e)
    {
        bool on = ChargeGatePinToggle.IsChecked == true;
        AppConfig.Set(WpfBackend.ChargeGateConfigKey, on ? 1 : 0);
        AppConfig.Flush();
        Logger.WriteError(on
            ? "[charge-gate] 界面开关打开：写完不再还原门控（0x7C3 保持 4）"
            : "[charge-gate] 界面开关关闭：门控改回临时模式，并立刻还原原值");
        if (!on)
        {
            WpfBackend.ChargeGateReleaseNow();
        }
    }

    private async Task WriteBackFullChargeAfterSliderOffAsync()
    {
        ServiceResult result = await ChargeLimitApplyService.WriteBackFullChargeAsync(_backendProbe?.Hw);
        // 空说明表示“已满充、无需提示”，保持状态栏原文案。
        if (result.Detail.Length > 0)
        {
            StatusText.Text = result.Detail;
        }
    }

    private void ApplyBatteryLimitVisibility()
    {
        // 声明表把限充写成 none ⇒ 本机没有这条路（寄存器布局未确认），电池整块先不显示。
        // 未声明的机型一律 false ⇒ 界面与改动前一致。
        if (!WpfBackend.ShowChargeLimitCard)
        {
            BatterySection.Visibility = Visibility.Collapsed;
            return;
        }
        bool supported = false;
        try
        {
            var hw = _backendProbe?.Hw;
            supported = hw != null
                && (BatteryLimitPanel.IsSupportedBoard(hw)
                    || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily
                    || EcTransportHardwareAvailable());
        }
        catch
        {
            supported = false;
        }
        Visibility visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        bool baolongda = ChargeLimitUsesWmiMailbox;
        BatteryModePanel.Visibility = Visibility.Visible;
        // 只有宝龙达的阈值行/文本框属于宝龙达；GCU 保持原来的固件三档逻辑。
        Visibility thresholdRows = (visibility == Visibility.Visible && baolongda)
            ? Visibility.Visible
            : Visibility.Collapsed;
        ChargeLimitRow.Visibility = thresholdRows;
        ChargeLimitInputRow.Visibility = thresholdRows;
        ChargeLimitStatus.Visibility = visibility;
        ChargeSliderToggle.Visibility = (visibility == Visibility.Visible && !baolongda && !ChargeLimitUsesSteppedLevels) ? Visibility.Visible : Visibility.Collapsed;
        RefreshXingyaoChargeLimitUi();
        if (!supported)
        {
            return;
        }
        if (!_batteryLimitLoaded)
        {
            _batteryLimitLoaded = true;
            _ = InitBatteryLimitControlsAsync();
        }
    }

    private void RefreshXingyaoChargeLimitUi()
    {
        try
        {
            if (!IsXingyaoPlatform)
            {
                XingyaoChargeRow.Visibility = Visibility.Collapsed;
                XingyaoChargeButtonRow.Visibility = Visibility.Collapsed;
                XingyaoChargeStatus.Visibility = Visibility.Collapsed;
                return;
            }
            // PTL 也开放：读不到也显示，允许现场尝试；非星耀一律不显示。
            XingyaoChargeRow.Visibility = Visibility.Visible;
            XingyaoChargeButtonRow.Visibility = Visibility.Visible;
            XingyaoChargeStatus.Visibility = Visibility.Visible;
            if (L_Mechrevo.WpfP0.Services.WpfBackend.XingyaoReadChargeLimit(out bool xyEnabled, out int xyT1, out int xyT2, out string xyDetail))
            {
                if (!_xingyaoChargeLoaded)
                {
                    _xingyaoChargeLoaded = true;
                    XingyaoChargeEnable.IsChecked = xyEnabled;
                    XingyaoChargeLowBox.Text = xyT1.ToString();
                    XingyaoChargeHighBox.Text = xyT2.ToString();
                }
                XingyaoChargeStatus.Text = xyDetail;
            }
            else
            {
                XingyaoChargeStatus.Text = "PMC2 读取失败：" + xyDetail + "（可点「保存阈值」尝试写入）";
            }
        }
        catch (Exception ex)
        {
            if (IsXingyaoPlatform)
            {
                XingyaoChargeRow.Visibility = Visibility.Visible;
                XingyaoChargeStatus.Visibility = Visibility.Visible;
                XingyaoChargeStatus.Text = "PMC2 状态读取异常：" + ex.GetType().Name;
            }
        }
    }

    private async void XingyaoChargeApply_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!int.TryParse(XingyaoChargeLowBox.Text.Trim(), out int t1)
                || !int.TryParse(XingyaoChargeHighBox.Text.Trim(), out int t2)
                || t1 < 0 || t1 > 100 || t2 < 0 || t2 > 100)
            {
                XingyaoChargeStatus.Text = "星耀限充参数必须是 0–100 的整数";
                return;
            }
            bool enabled = XingyaoChargeEnable.IsChecked == true;
            (bool ok, string detail) = await Task.Run(() =>
            {
                bool applied = L_Mechrevo.WpfP0.Services.WpfBackend.XingyaoApplyChargeLimit(enabled, t1, t2, out string d);
                return (applied, d);
            });
            XingyaoChargeStatus.Text = detail;
            StatusText.Text = ok ? "星耀充电上限已下发" : "星耀充电上限下发失败";
            Logger.WriteError("[xingyao-pmc2] " + detail);
        }
        catch (Exception ex)
        {
            XingyaoChargeStatus.Text = "星耀充电上限异常：" + ex.GetType().Name + " " + ex.Message;
        }
    }

    private async void XingyaoChargeRestore_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            (bool ok, string detail) = await Task.Run(() =>
            {
                bool applied = L_Mechrevo.WpfP0.Services.WpfBackend.XingyaoRestoreChargeLimit(out string d);
                return (applied, d);
            });
            XingyaoChargeStatus.Text = detail;
            if (ok)
            {
                XingyaoChargeEnable.IsChecked = false;
                StatusText.Text = "星耀充电限充已恢复默认";
            }
            else
            {
                StatusText.Text = "星耀充电限充恢复失败";
            }
            Logger.WriteError("[xingyao-pmc2] " + detail);
        }
        catch (Exception ex)
        {
            XingyaoChargeStatus.Text = "星耀恢复默认异常：" + ex.GetType().Name + " " + ex.Message;
        }
    }

    private async Task InitBatteryLimitControlsAsync()
    {
        try
        {
            var limitHw = _backendProbe?.Hw;
            if (limitHw == null || !BatteryLimitPanel.IsSupportedBoard(limitHw))
            {
                return;
            }
            ChargeLimitState? state = await Task.Run(() => _services?.ChargeLimit.Read());
            if (state?.Supported == true)
            {
                int low = state.LowPercent;
                int high = state.HighPercent;
                int mode = state.Mode;
                ChargeLimitLowBox.Text = Math.Clamp(low, 1, 99).ToString();
                ChargeLimitHighBox.Text = Math.Clamp(high, 2, 100).ToString();
                ChargeLimitSwitch.IsChecked = state.Enabled;
                string verdictText = "";
                if (mode == WpfBackend.BatteryLimitModeActive)
                {
                    verdictText = L_Mechrevo.WpfP0.Services.WpfBackend.ChargeLimitVerdictSuffix;
                }
                ChargeLimitStatus.Text = (mode == WpfBackend.BatteryLimitModeActive
                    ? WpfStrings.ChargeAppliedPrefix + high + WpfStrings.ChargeStartSeparator + low + "%" + WpfStrings.ClosingParen
                    : WpfStrings.ChargeNotEnabled) + verdictText;
            }
            else
            {
                ChargeLimitSwitch.IsEnabled = false;
                ChargeLimitApplyButton.IsEnabled = false;
                ChargeLimitLowBox.IsEnabled = false;
                ChargeLimitHighBox.IsEnabled = false;
                ChargeLimitStatus.Text = WpfStrings.OriginalStyleWindow_xaml_Text_16;
            }
        }
        catch (Exception ex)
        {
            ChargeLimitSwitch.IsEnabled = false;
            ChargeLimitApplyButton.IsEnabled = false;
            ChargeLimitStatus.Text = WpfStrings.OriginalStyleWindow_xaml_Text_17 + ex.Message;
        }
    }

    private async Task RefreshBatteryLimitStateAsync()
    {
        try
        {
            ChargeLimitState? state = await Task.Run(() => _services?.ChargeLimit.Read());
            if (state?.Supported == true)
            {
                ChargeLimitSwitch.IsChecked = state.Enabled;
                ChargeLimitStatus.Text = state.Enabled
                    ? WpfStrings.ChargeAppliedPrefix + state.HighPercent + WpfStrings.ChargeStartSeparator + state.LowPercent + "%" + WpfStrings.ClosingParen
                    : WpfStrings.ChargeNotEnabled;
            }
        }
        catch
        {
        }
    }

    private async void ChargeLimitSwitch_Click(object sender, RoutedEventArgs e)
    {
        bool enable = ChargeLimitSwitch.IsChecked == true;
        int low = 0;
        int high = 0;
        if (enable && !TryReadChargeThreshold(out low, out high, out string error))
        {
            ChargeLimitStatus.Text = error;
            ChargeLimitSwitch.IsChecked = false;
            return;
        }
        ChargeLimitSwitch.IsEnabled = false;
        ChargeLimitApplyButton.IsEnabled = false;
        try
        {
            ServiceResult result = await Task.Run(() => enable
                ? (_services != null ? DashboardCommands.EnableChargeLimitRaw(low, high) : EnableChargeLimitDirect(low, high))
                : (_services != null ? DashboardCommands.DisableChargeLimitRaw() : DisableChargeLimitDirect()));
            bool ok = result.Ok;
            string detail = result.Detail;
            if (ok)
            {
                if (enable)
                {
                    WpfBackend.SaveBatteryLimitRestore(true, low, high);
                    ChargeLimitStatus.Text = WpfStrings.OriginalStyleWindow_xaml_Text_18 + high + WpfStrings.ChargeStartSeparator + low + "%" + WpfStrings.ClosingParen;
                }
                else
                {
                    WpfBackend.SaveBatteryLimitRestore(false, 0, 0);
                    ChargeLimitStatus.Text = WpfStrings.OriginalStyleWindow_xaml_Text_20;
                }
            }
            else
            {
                ChargeLimitStatus.Text = (enable ? WpfStrings.OriginalStyleWindow_xaml_Text_19 : WpfStrings.OriginalStyleWindow_xaml_Text_21) + detail;
                await RefreshBatteryLimitStateAsync();
            }
        }
        catch (Exception ex)
        {
            ChargeLimitStatus.Text = WpfStrings.OriginalStyleWindow_xaml_Text_22 + ex.Message;
            await RefreshBatteryLimitStateAsync();
        }
        finally
        {
            ChargeLimitSwitch.IsEnabled = true;
            ChargeLimitApplyButton.IsEnabled = true;
            if (ChargeLimitUsesWmiMailbox)
            {
                ApplyBatteryModeHighlight(BaolongdaPresetMode(), fromPanel: true);
            }
        }
    }

    private async void ChargeLimitApply_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadChargeThreshold(out int low, out int high, out string error))
        {
            ChargeLimitStatus.Text = error;
            return;
        }
        ChargeLimitSwitch.IsEnabled = false;
        ChargeLimitApplyButton.IsEnabled = false;
        try
        {
            ServiceResult chargeApply = await Task.Run(() => _services != null
                ? DashboardCommands.EnableChargeLimitRaw(low, high)
                : EnableChargeLimitDirect(low, high));
            bool ok = chargeApply.Ok;
            string detail = chargeApply.Detail;
            if (ok)
            {
                WpfBackend.SaveBatteryLimitRestore(true, low, high);
                ChargeLimitSwitch.IsChecked = true;
                ChargeLimitStatus.Text = WpfStrings.OriginalStyleWindow_xaml_Text_23 + high + WpfStrings.ChargeStartSeparator + low + "%" + WpfStrings.ClosingParen;
            }
            else
            {
                ChargeLimitStatus.Text = WpfStrings.OriginalStyleWindow_xaml_Text_24 + detail;
            }
        }
        catch (Exception ex)
        {
            ChargeLimitStatus.Text = WpfStrings.OriginalStyleWindow_xaml_Text_25 + ex.Message;
        }
        finally
        {
            ChargeLimitSwitch.IsEnabled = true;
            ChargeLimitApplyButton.IsEnabled = true;
            if (ChargeLimitUsesWmiMailbox)
            {
                ApplyBatteryModeHighlight(BaolongdaPresetMode(), fromPanel: true);
            }
        }
    }

    private async void ChargeLimitRestore_Click(object sender, RoutedEventArgs e)
    {
        ChargeLimitSwitch.IsEnabled = false;
        ChargeLimitApplyButton.IsEnabled = false;
        ChargeLimitSwitch.IsChecked = false;
        try
        {
            ServiceResult result = await Task.Run(() => _services != null
                ? DashboardCommands.DisableChargeLimitRaw()
                : DisableChargeLimitDirect());
            ChargeLimitStatus.Text = result.Ok ? WpfStrings.OriginalStyleWindow_xaml_Text_20 : WpfStrings.OriginalStyleWindow_xaml_Text_21 + result.Detail;
            if (result.Ok)
            {
                WpfBackend.SaveBatteryLimitRestore(false, 0, 0);
            }
        }
        catch (Exception ex)
        {
            ChargeLimitStatus.Text = "恢复默认失败：" + ex.GetType().Name + " " + ex.Message;
        }
        finally
        {
            ChargeLimitSwitch.IsEnabled = true;
            ChargeLimitApplyButton.IsEnabled = true;
            if (ChargeLimitUsesWmiMailbox)
            {
                ApplyBatteryModeHighlight(BaolongdaPresetMode(), fromPanel: true);
            }
        }
    }

    private static ServiceResult EnableChargeLimitDirect(int low, int high)
        => ChargeLimitApplyService.ApplyThreshold(low, high);

    private static ServiceResult DisableChargeLimitDirect()
        => ChargeLimitApplyService.DisableThreshold();

    private async Task<bool> SetKeyboardEffectServiceAsync(string effect)
    {
        if (_services != null)
        {
            return (await _services.Lighting.SetKeyboardEffectAsync(effect)).Ok;
        }
        return _backendProbe != null && await _backendProbe.SetKeyboardEffectAsync(effect);
    }

    private async Task<bool> SetLightbarEffectServiceAsync(string effect)
    {
        if (_services != null)
        {
            return (await _services.Lighting.SetLightbarEffectAsync(effect)).Ok;
        }
        return _backendProbe != null && await _backendProbe.SetLightbarEffectAsync(effect);
    }

	/// <summary>GCU 不在线时的本地灯光兜底（灯带/Logo/铰链走 HID 或 EC 本地通道）。</summary>
	private bool TryApplyLocalLight(string topic, string effect, bool on)
	{
		try
		{
			if (_services == null)
			{
				return false;
			}

			int light = 4;
			int speed = 1;
			int color = unchecked((int)0xFFFFFFFF);
			bool ok = _services.Lighting.TryApplyLocalLightChannel(topic, effect, on, light, speed, color, out string detail);
			Logger.WriteErrorIfChanged("light-local-" + topic,
				"[light-local] " + topic + " effect=" + effect + " on=" + on
				+ " ⇒ " + (ok ? "已下发" : "失败：" + detail));
			return ok;
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[light-local] 兜底异常: " + ex.Message);
			return false;
		}
	}

    private async Task<bool> SetLogoEffectServiceAsync(string effect)
    {
		// EC 模式：直接走本地通道（MQTT 只在 GCU 模式用）。
		if (WpfBackend.EcModeActive)
		{
			return TryApplyLocalLight("HidLightbar_Logo/Ctrl", effect, true);
		}
        if (_services != null)
        {
            return (await _services.Lighting.SetLogoEffectAsync(effect)).Ok;
        }
        return _backendProbe != null && await _backendProbe.SetLogoEffectAsync(effect);
    }

    private async Task<bool> SetHingeEffectServiceAsync(string effect)
    {
		// EC 模式：直接走本地通道（MQTT 只在 GCU 模式用）。
		if (WpfBackend.EcModeActive)
		{
			return TryApplyLocalLight("HidLightbar_Hinge/Ctrl", effect, true);
		}
        if (_services != null)
        {
            return (await _services.Lighting.SetHingeEffectAsync(effect)).Ok;
        }
        return _backendProbe != null && await _backendProbe.SetHingeEffectAsync(effect);
    }

    private async Task<bool> SetSyncEffectServiceAsync(string effect)
    {
        if (_services != null)
        {
            return (await _services.Lighting.SetSyncEffectAsync(effect)).Ok;
        }
        return _backendProbe != null && await _backendProbe.SetSyncEffectAsync(effect);
    }

    private async Task<bool> SetKeyboardPowerServiceAsync(bool on)
    {
        if (_services != null)
        {
            return (await _services.Lighting.SetKeyboardPowerAsync(on)).Ok;
        }
        return _backendProbe != null && await _backendProbe.SetKeyboardPowerAsync(on);
    }

    private async Task<bool> SetLightPowerServiceAsync(string topic, bool on)
    {
		// EC 模式：灯光只走本地通道（MQTT 只在 GCU 模式用），不先发一条注定失败的报文。
		if (WpfBackend.EcModeActive)
		{
			string savedEffect = "Single";
			try { savedEffect = _services?.Lighting.LoadChannelEffect(topic, "Single") ?? "Single"; } catch { }
			return TryApplyLocalLight(topic, on ? savedEffect : "Off", on);
		}
        if (_services != null)
        {
            L_Mechrevo.WpfP0.Services.IntentResult result =
                await _services.Intents.DispatchAsync(new L_Mechrevo.WpfP0.Services.SetLightPowerIntent(topic, on));
            return result.Ok;
        }
        return _backendProbe != null && await _backendProbe.SetLightPowerAsync(topic, on);
    }

    private bool TryReadChargeThreshold(out int low, out int high, out string error)
    {
        low = 60;
        high = 80;
        error = "";
        if (!int.TryParse(ChargeLimitLowBox.Text.Trim(), out low) || low < 1 || low > 99)
        {
            error = WpfStrings.ChargeStartRangeError;
            return false;
        }
        if (!int.TryParse(ChargeLimitHighBox.Text.Trim(), out high) || high < 2 || high > 100)
        {
            error = WpfStrings.ChargeStopRangeError;
            return false;
        }
        if (low >= high)
        {
            error = WpfStrings.ChargeOrderInvalid;
            return false;
        }
        return true;
    }

    private async void ChargeSliderToggle_Click(object sender, RoutedEventArgs e)
    {
        bool on = ChargeSliderToggle.IsChecked == true;
        if (_services != null) { _services.ChargeLimit.SetSliderEnabled(on); } else { AppConfig.Set("charge_limit_slider", on ? 1 : 0); }
        BatteryLimitSlider.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (BatteryLimitSliderText != null) BatteryLimitSliderText.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        RefreshChargeGatePinRow(on);
        ApplyBatterySliderStage();
        if (on)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_26;
            return;
        }
        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_27;
        await WriteBackFullChargeAfterSliderOffAsync();
        ApplyBatteryModeHighlight(0);
        _syncingBatteryLimit = true;
        BatteryLimitSlider.Value = BatteryControl.ResolveDisplayLimitPercent();
        _syncingBatteryLimit = false;
    }

    private void BatteryLimitSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingBatteryLimit || BatteryLimitSlider == null || !IsLoaded)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        if (BatteryLimitSliderText != null) BatteryLimitSliderText.Text = value + "%";
        ArmBatteryLimitDebounce(value);
    }

    /// <summary>拖动中只记值、不落 EC；停手 500ms 后下发一次。</summary>
    private void ArmBatteryLimitDebounce(int percent)
    {
        if (_batteryLimitDebounce == null)
        {
            _batteryLimitDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _batteryLimitDebounce.Tick += BatteryLimitDebounce_Tick;
        }
        InvalidateBackendRefresh();
        _batteryLimitPendingPercent = percent;
        _batteryLimitDebounce.Stop();
        _batteryLimitDebounce.Start();
    }

    private void BatteryLimitDebounce_Tick(object? sender, EventArgs e)
    {
        _batteryLimitDebounce?.Stop();
        int percent = _batteryLimitPendingPercent;
        if (percent < 0)
        {
            return;
        }
        ApplyBatteryLimitNow(percent);
        _batteryLimitPendingPercent = -1;
    }

    /// <summary>窗口关闭前把还没下发的滑块值补发一次，避免"拖完立刻关窗口"丢设置。</summary>
    private void FlushPendingBatteryLimit()
    {
        _batteryLimitDebounce?.Stop();
        int percent = _batteryLimitPendingPercent;
        if (percent < 0)
        {
            return;
        }
        _batteryLimitPendingPercent = -1;
        ApplyBatteryLimitNow(percent);
    }

    private void ApplyBatteryLimitNow(int value)
    {
        ChargeSliderOutcome outcome = ChargeLimitApplyService.ApplySliderPercent(_backendProbe?.Hw, value);
        if (!outcome.Ok)
        {
            StatusText.Text = outcome.Detail;
            if (outcome.RollbackPercent is int rollback)
            {
                _syncingBatteryLimit = true;
                // -1 等越界值由控件范围夹回（旧代码同样靠 WPF 裁剪，这里显式化）。
                BatteryLimitSlider.Value = Math.Clamp((double)rollback, BatteryLimitSlider.Minimum, BatteryLimitSlider.Maximum);
                _syncingBatteryLimit = false;
            }
            return;
        }
        ApplyBatterySliderHighlight(value);
        StatusText.Text = outcome.Detail;
    }

    private void RefreshBrightness()
    {
        try
        {
            if (BrightnessSlider == null || BrightnessSlider.IsMouseCaptureWithin)
            {
                return;
            }
            if (ScreenBrightness.TryGet(out int brightness)) RenderBrightness(brightness);
        }
        catch
        {
            _syncingBrightness = false;
        }
    }

    private void RenderBrightness(int brightness)
    {
        if (BrightnessSlider == null || BrightnessSlider.IsMouseCaptureWithin
            || Math.Abs(BrightnessSlider.Value - brightness) < 0.5)
        {
            return;
        }
        _syncingBrightness = true;
        try
        {
            BrightnessSlider.Value = Math.Clamp(brightness, 0, 100);
            BrightnessText.Text = brightness + "%";
        }
        finally
        {
            _syncingBrightness = false;
        }
    }

    private void Brightness_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BrightnessText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        BrightnessText.Text = value + "%";
        if (_syncingBrightness)
        {
            return;
        }
        InvalidateBackendRefresh();
        try
        {
            if (_services != null) { _services.Display.SetBrightness(value); } else { ScreenBrightness.Set(value); }
            OsdService.Show(QuickGlyph("monitoroff"), WpfStrings.OsdBrightness, value + "%");
        }
        catch
        {
        }
    }

    private void UpdateContentWidth()
    {
        double width = MainScroll.ViewportWidth - 24;
        if (width <= 100)
        {
            width = MainScroll.ActualWidth - 30;
        }
        if (width <= 100)
        {
            return;
        }
        // 从宽屏切回迷你时 ViewportWidth 可能还是旧值；用当前窗口宽度兜底，避免子项按 1100 宽布局后被裁切。
        double windowCap = ActualWidth - 24;
        if (windowCap > 100 && width > windowCap)
        {
            width = windowCap;
        }
        ContentPanel.Width = width;
        if (!_wideMode)
        {
            // 迷你窗：显式约束两条 AdaptivePanel，避免 WrapPanel 子项按内容宽度撑开后被窗口右缘裁切。
            double inner = Math.Max(120, width);
            if (ModeGrid != null) ModeGrid.Width = inner;
            if (BatteryModePanel != null) BatteryModePanel.Width = inner;
        }
        else
        {
            // 宽屏必须清掉迷你窗留下的固定宽度，否则两模式机器只有 3 个可见按钮时
            // 仍按旧宽度等分，按钮贴左、右侧空出一格。
            if (ModeGrid != null) ModeGrid.Width = double.NaN;
            if (BatteryModePanel != null) BatteryModePanel.Width = double.NaN;
        }
        double childWidth = _wideMode ? Math.Max(340, (width - 8) / 2) : width;
        foreach (object child in ContentPanel.Children)
        {
            if (child is FrameworkElement element)
            {
                element.Width = childWidth;
            }
        }
    }

    private void ApplyWideMode(bool wide)
    {
        _wideMode = wide;
        if (wide)
        {
            MaxWidth = 1600;
            MinWidth = 920;
            Width = Math.Min(1100, SystemParameters.WorkArea.Width - 40);
            WideButton.Content = WpfStrings.OriginalStyleWindow_xaml_Content;
        }
        else
        {
            MaxWidth = 440;
            MinWidth = 440;
            Width = 440;
            WideButton.Content = WpfStrings.OriginalStyleWindow_xaml_Content_2;
        }
        Dispatcher.BeginInvoke(new Action(UpdateContentWidth), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private async void ModeButton_Click(object sender, RoutedEventArgs e)
    {
        bool nucDirect = L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily;
        if (nucDirect)
        {
            // 控制台以 CurrentProfile 事件/回读为准，不在点击瞬间改按钮。
            if (sender is ToggleButton clicked)
            {
                clicked.IsChecked = false;
            }
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_30
                + (sender as ToggleButton)?.Content?.ToString();
            int pendingMode = sender == SilentModeButton ? 2
                : sender == BalancedModeButton ? 0
                : sender == SilentTurboModeButton ? 1
                : sender == TurboModeButton ? 1
                : sender == ExtremeModeButton ? NucExtremeVisualMode
                : sender == CustomModeButton ? 3
                : -1;
            if (pendingMode >= 0 && _backendProbe != null)
            {
                if (pendingMode == 3)
                {
                    _pendingMode = 3;
                    _pendingModeTick = Environment.TickCount64;
                    await OpenCustomModeFormAsync(switchMode: true);
                }
                else
                {
                    _pendingMode = pendingMode;
                    _pendingModeTick = Environment.TickCount64;
                    _ = SwitchModeAsync(pendingMode, null);
                }
            }
            return;
        }
        foreach (object child in ModeGrid.Children)
        {
            if (child is ToggleButton button)
            {
                button.IsChecked = false;
            }
        }
        if (sender is ToggleButton selected)
        {
            selected.IsChecked = true;
            UpdateModeBorders(selected);
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_30 + (selected.Content as TextBlock)?.Text;
            int mode = selected == SilentModeButton ? 2
                : selected == BalancedModeButton ? 0
                : SilentTurboModeButton != null && selected == SilentTurboModeButton ? 1
                : selected == TurboModeButton ? 1
                : selected == ExtremeModeButton ? NucExtremeVisualMode
                : selected == CustomModeButton ? 3
                : -1;
            // 高能狂暴按钮永远显式要求 silent=false；不能读“上次记忆”，
            // 否则上次是静音狂暴时点高能会被重新切回静音按钮。
            bool? silentTurbo = SilentTurboModeButton != null && ReferenceEquals(selected, SilentTurboModeButton) ? true
                : ReferenceEquals(selected, TurboModeButton) ? false
                : null;
            if (ReferenceEquals(selected, CustomModeButton))
            {
                _pendingMode = 3;
                _pendingModeTick = Environment.TickCount64;
                // 从点击到自定义档真正生效之间，记忆与回读都还是旧档：这段窗口不重绘高亮，
                // 否则界面会先回弹到内置档，再跳回自定义。
                _customUiOpening = true;
                try
                {
                    await SwitchModeAsync(3);
                    await OpenCustomModeFormAsync(switchMode: true);
                }
                finally
                {
                    _customUiOpening = false;
                }
                return;
            }
            if (mode >= 0 && _backendProbe != null)
            {
                _pendingMode = mode;
                _pendingModeTick = Environment.TickCount64;
                _ = SwitchModeAsync(mode, silentTurbo);
            }
        }
    }

    private static void ClearSegmentBorders(Panel panel)
    {
        Brush gray = (Brush)Application.Current.Resources["CardBorderBrush"];
        Brush normal = (Brush)Application.Current.Resources["ControlBrush"];
        FontFamily regular = (FontFamily)Application.Current.Resources["AppFontFamily"];
        foreach (object child in panel.Children)
        {
            if (child is ToggleButton button)
            {
                button.BorderBrush = gray;
                button.BorderThickness = new Thickness(1);
                button.Background = normal;
                button.FontFamily = regular;
                button.FontWeight = FontWeights.Normal;
            }
        }
    }

    private static void HighlightSegment(ToggleButton selected, Color? overrideColor = null)
    {
        if (selected.Parent is not Panel grid)
        {
            return;
        }
        ClearSegmentBorders(grid);
        Brush gray = (Brush)Application.Current.Resources["CardBorderBrush"];
        Brush normal = (Brush)Application.Current.Resources["ControlBrush"];
        FontFamily regular = (FontFamily)Application.Current.Resources["AppFontFamily"];
        FontFamily bold = (FontFamily)Application.Current.Resources["AppFontBoldFamily"];
        Color color = overrideColor ?? ((SolidColorBrush)Application.Current.Resources["AccentBrush"]).Color;
        selected.BorderBrush = new SolidColorBrush(color);
        // 高亮仍用 1px 边框，避免 2px 改变布局宽度导致后面的按钮换行。
        selected.BorderThickness = new Thickness(1);
        selected.Background = normal;
        selected.FontFamily = bold;
        selected.FontWeight = FontWeights.Bold;
    }

    private void SyncCustomWindowMode(int mode)
    {
        if (_customModeWindow == null || !_customModeWindow.IsVisible)
        {
            return;
        }
        string id = mode switch
        {
            2 => MechrevoLite.Mode.PerfModeDefinition.BuiltInId(MechrevoLite.Mode.PerfModeKind.Silent),
            1 => MechrevoLite.Mode.PerfModeDefinition.BuiltInId(MechrevoLite.Mode.PerfModeKind.Turbo),
            0 => MechrevoLite.Mode.PerfModeDefinition.BuiltInId(MechrevoLite.Mode.PerfModeKind.Balanced),
            3 or 4 => ResolveCustomModeId(),
            _ => ""
        };
        if (string.IsNullOrWhiteSpace(id) || string.Equals(id, _customWindowModeId, StringComparison.Ordinal))
        {
            return;
        }
        _customWindowModeId = id;
        _customModeWindow.BindMode(id);
    }

    private readonly SemaphoreSlim _gpuDbGate = new(1, 1);
    private long _lastDbConnectionGeneration = -1;
    private WeakReference<BackendProbe>? _lastDbProbe;

    private async Task SyncGpuDbForModeAsync(int mode, string reason, bool periodic = false)
    {
        if (mode is < 0 or > 2 || _appClosing || _backendProbe is not { } probe) return;
        BackendRoute route = _backendRoute;
        var link = probe.ReadRefreshLink();
        if (link.Identity == null || (!link.GcuConnected && route != BackendRoute.Ec)) return;
        long generation = link.Generation;
        int modeRequest = _modeRequestId;
        long modeTick = _pendingModeTick;
        bool Current() => !_appClosing && ReferenceEquals(probe, _backendProbe)
            && link == probe.ReadRefreshLink() && route == _backendRoute
            && modeRequest == Volatile.Read(ref _modeRequestId) && modeTick == Volatile.Read(ref _pendingModeTick);
        if (periodic)
        {
            if (!await _gpuDbGate.WaitAsync(0)) return;
        }
        else
        {
            await _gpuDbGate.WaitAsync();
        }
        try
        {
            if (!Current() || (_lastDbVisualMode == mode && _lastDbConnectionGeneration == generation
                && _lastDbProbe != null && _lastDbProbe.TryGetTarget(out var lastProbe) && ReferenceEquals(lastProbe, probe)))
            {
                return;
            }
            bool attempted = await Task.Run(() =>
            {
                if (!WpfBackend.GpuDbAvailable || !Current()) return false;
                WpfBackend.GpuDbSyncForVisualMode(mode, reason);
                return true;
            });
            if (attempted)
            {
                _lastDbVisualMode = mode;
                _lastDbConnectionGeneration = generation;
                _lastDbProbe = new WeakReference<BackendProbe>(probe);
            }
        }
        catch (Exception ex)
        {
            Logger.WriteErrorIfChanged("db-sync", "[db] 同步失败：" + ex.Message);
        }
        finally
        {
            _gpuDbGate.Release();
        }
    }

    private async Task SwitchModeAsync(int mode, bool? silentTurbo = null)
    {
        int request = ++_modeRequestId;
        InvalidateBackendRefresh();
        _pendingMode = mode;
        _pendingModeTick = Environment.TickCount64;
        _modeSwitchInFlight = true;
        // 用户点档位就是意图：先记下来，下发成不成功都按这个意图走，
        // 免得切换失败后重启又按上一次的旧意图（例如自定义）重放。
        if (mode is 0 or 1 or 2)
        {
            MechrevoLite.Mode.PerfModeKind intentKind = mode switch
            {
                2 => MechrevoLite.Mode.PerfModeKind.Silent,
                1 => silentTurbo == true ? MechrevoLite.Mode.PerfModeKind.SilentTurbo : MechrevoLite.Mode.PerfModeKind.Turbo,
                _ => MechrevoLite.Mode.PerfModeKind.Balanced
            };
            MechrevoLite.Mode.PerfModeService.Instance?.RememberIntent(MechrevoLite.Mode.PerfModeDefinition.BuiltInId(intentKind));
        }
        bool turboSubModeSupported = L_Mechrevo.WpfP0.Services.WpfBackend.SilentTurboStateOf(_backendProbe?.Capabilities) == 1
            || (IsEcModeActive
                && L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen50);
            turboSubModeSupported = turboSubModeSupported || L_Mechrevo.WpfP0.Services.WpfBackend.TurboSubModeSupported();
        string osdMode = mode switch
        {
            2 => WpfStrings.ModeSilent,
            1 => silentTurbo == true
                ? WpfStrings.SilentTurbo
                : silentTurbo == false && turboSubModeSupported ? WpfStrings.TurboHighEnergy : WpfStrings.ModeTurbo,
            0 => WpfStrings.ModeBalanced,
            NucExtremeVisualMode => WpfStrings.NucExtremeTurbo,
            _ => WpfStrings.ModeCustom
        };
        // 无界自动曲线控制器会在启动后常驻；切到非自定义档必须停掉它，
        // 否则已经交还 EC 的档位仍会被 25Hz 定时器/EC 写入覆盖。
        if (mode != 3 && L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsWujieSmuApu)
        {
            L_Mechrevo.WpfP0.Services.WpfBackend.StopWujieFanActive("切换到非自定义档");
        }
        // 宝龙达软件闭环退出：先停当前档曲线并交回固件，否则 tick 仍会按最后曲线写转速。
        if (mode != 3 && L_Mechrevo.WpfP0.Services.WpfBackend.Hw is { UsesBaolongda: true })
        {
            L_Mechrevo.WpfP0.Services.WpfBackend.RestoreBaolongdaFanOnExit();
        }
        OsdService.Show(string.Empty, WpfStrings.OsdPerformance, osdMode);
        _lastSwitchModeOsdTick = Environment.TickCount64;
        _backendProbe?.MarkUserModeSwitch();
        try
        {
            bool nucDirect = IsNucLike();
            bool xingyaoDirect = mode != 3
                && XingyaoPerfApplicable();
            int result;
            if (xingyaoDirect)
            {
                bool applied = L_Mechrevo.WpfP0.Services.WpfBackend.XingyaoApplyVisualMode(mode, out string xyDetail);
                Logger.WriteError("[xingyao-mode] " + (applied ? "OK" : "FAIL") + "：" + xyDetail);
                if (!applied)
                {
                    StatusText.Text = "[星耀] " + xyDetail;
                }
                result = applied ? L_Mechrevo.WpfP0.Services.WpfBackend.ModeResultOk : L_Mechrevo.WpfP0.Services.WpfBackend.ModeResultFailed;
            }
            else if (nucDirect)
            {
                int previousMode = ResolveDisplayMode(_backendProbe);
                bool applied = L_Mechrevo.WpfP0.Services.WpfBackend.NucApplyMode(mode, out string detail);
                if (mode != NucExtremeVisualMode
                    && applied && L_Mechrevo.WpfP0.Services.WpfBackend.NucReadMode(out int reportedMode))
                {
                    if (reportedMode != mode)
                    {
                        Logger.WriteLine("[nuc-mode] 回读模式=" + reportedMode + " 与请求=" + mode + " 不一致，按回读为准");
                        mode = reportedMode;
                        _pendingMode = reportedMode;
                    }
                }
                if (previousMode == 3 && mode != 3)
                {
                    bool fanRestored = L_Mechrevo.WpfP0.Services.WpfBackend.NucFanRestoreDefault(out string fanDetail);
                    detail += " 退出自定义风扇恢复=" + fanRestored + " " + fanDetail;
                }
                Logger.WriteLine("[nuc-mode] 直写 EC " + (applied ? "OK" : "FAIL") + "：" + detail);
                result = applied ? L_Mechrevo.WpfP0.Services.WpfBackend.ModeResultOk : L_Mechrevo.WpfP0.Services.WpfBackend.ModeResultFailed;
            }
            else
            {
                bool smuLocalCustomMode = mode == 3
                    && (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsWujieSmuApu
                        || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu
                        || HasNoFirmwareCustomSlot());
                if (smuLocalCustomMode)
                {
                    // 本机没有独立的 EC 自定义档：不写 mode/trigger/自定义门控，只按本地参数生效。
                    Logger.WriteError("[gcu-ec] 自定义档：本机无固件自定义档 ⇒ 跳过 EC 门控/档位写入（只按本地参数生效）");
                    result = L_Mechrevo.WpfP0.Services.WpfBackend.ModeResultOk;
                }
                else if (EcLocalControl
                    && _backendProbe?.Hw != null
                    && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
                    && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily
                    && await ApplyEcLocalModeAsync(mode))
                {
                    // GCU 内置档由固件表接管：不要套用 NUC/UMI 那套默认功耗表，
                    // 那套会写 1963 低 4 位风扇模式，把 GCU 的模式字节写坏。
                    Logger.WriteError("[gcu-ec] EC 通道接管模式 " + mode + "：" + _ecLocalModeDetail);
                    result = L_Mechrevo.WpfP0.Services.WpfBackend.ModeResultOk;
                }
                else
                {
                    result = (int)await DashboardCommands.SetPerformanceModeResultAsync(mode);
                }
            }
            if (request != _modeRequestId)
            {
                return;
            }
            if (result == L_Mechrevo.WpfP0.Services.WpfBackend.ModeResultSuperseded)
            {
                _pendingMode = -1;
                return;
            }
            bool ok = result == L_Mechrevo.WpfP0.Services.WpfBackend.ModeResultOk;
            if (!nucDirect && !xingyaoDirect && ok && mode == 1 && silentTurbo == true && !turboSubModeSupported)
            {
                ok = false;
            }
            else if (!nucDirect && !xingyaoDirect && ok && mode == 1 && silentTurbo.HasValue && turboSubModeSupported)
            {
                if (EcLocalControl)
                {
                    ok = L_Mechrevo.WpfP0.Services.WpfBackend.GcuTrySetSilentTurbo(silentTurbo.Value, out string silentDetail);
                    Logger.WriteErrorIfChanged("silent-turbo-ec-path", "[silent-turbo] EC 本地路 · WMI ULong 可用=" + L_Mechrevo.WpfP0.Services.WpfBackend.TurboSubModeSupported() + " · 只写 1832 bit0");
                    if (!ok)
                    {
                        Logger.WriteError("[gcu-ec] 静音狂暴写入失败：" + silentDetail);
                    }
                }
                else
                {
                    ok = _backendProbe?.Service != null
                        && await _backendProbe.Service.SwitchTurboSubMode(silentTurbo.Value);
                }
                if (ok)
                {
                    AppConfig.Set("turbo_submode_silent", silentTurbo.Value ? 1 : 0);
                    AppConfig.Flush();
                }
            }
            BackendStatus.Text = ok ? WpfStrings.OriginalStyleWindow_xaml_Text_8 : WpfStrings.PerfModeFailed;
            if (ok)
            {
                // 切换模式时按用户记录的 PL4 判据对齐一次（EC 已一致则不写）。
                L_Mechrevo.WpfP0.Services.Pl4UnitAutoApply.ApplyIfNeeded("切换模式");
            }
            if (!ok)
            {
                // 旧版失败后会 RefreshCurrentModeAsync 再回填；不能拿缓存的 CurrentMode 直接回弹。
                if (!nucDirect)
                {
                    int actualMode = await _backendProbe!.RefreshCurrentModeAsync();
                    if (actualMode >= 0)
                    {
                        Logger.WriteLine("[perfmode] 切档失败，回读实际档=" + actualMode);
                    }
                }
                _pendingMode = -1;
            }
            if (ok)
            {
                MechrevoLite.Mode.PerfModeKind? kind = mode switch
                {
                    2 => MechrevoLite.Mode.PerfModeKind.Silent,
                    1 => silentTurbo == true
                        ? MechrevoLite.Mode.PerfModeKind.SilentTurbo
                        : MechrevoLite.Mode.PerfModeKind.Turbo,
                    0 => MechrevoLite.Mode.PerfModeKind.Balanced,
                    _ => null
                };
                if (kind.HasValue)
                {
                    string activeId = MechrevoLite.Mode.PerfModeDefinition.BuiltInId(kind.Value);
                    MechrevoLite.Mode.PerfModeService.Instance?.NotifyExternalSwitch(activeId);
                    // 这次是用户自己点的档位 ⇒ 连开机意图一起记，避免重启后被上一次的自定义意图盖回去。
                    MechrevoLite.Mode.PerfModeService.Instance?.RememberIntent(activeId);
                    // 先更新 ActiveModeId，再按当前档位完整配置应用 Windows 电源模式；
                    // 自定义配置里的 WindowsPowerMode 会覆盖高性能电源的默认映射。
                    MechrevoLite.Mode.PerfModeService.Instance?.ApplyWindowsPowerOverlayForActiveMode();
                }
                // 非 GCU 机型（NUC/UMI/星耀/宝龙达）也按 UI 档位直接兜底一次；
                // 不依赖 PerfModeStore 里是否能 Find 到 active id。
                if (mode is 0 or 1 or 2)
                {
                    MechrevoLite.Mode.PerfModeService.Instance?.ApplyWindowsPowerOverlayForUiMode(mode, silentTurbo == true);
                }
                if (!nucDirect)
                {
                    await SyncGpuDbForModeAsync(mode, "WPF 切档");
                    if (request != _modeRequestId || _appClosing) return;
                }
                // 超频只在狂暴档生效：进狂暴按记忆开启；离开狂暴只关硬件、保留 gpu_oc 记忆。
                // 自定义档（mode=3）的 OC 归档位参数自己管，这里不动。
                if (ok
                    && (IsEcModeActive || L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected)
                    && L_Mechrevo.WpfP0.Services.WpfBackend.GpuOverclockIntentOn)
                {
                    if (mode == 1)
                    {
                        await ApplyGpuOverclockSettingAsync(true);
                    }
                    else if (mode != 3)
                    {
                        L_Mechrevo.WpfP0.Services.WpfBackend.GpuOverclockEnabled = false;
                        bool off = await _backendProbe!.ApplyGpuOverclockAsync(false, rememberIntent: false);
                        Logger.WriteError("[gpu-oc] 非狂暴档关闭显卡超频（记忆保留）⇒ " + off);
                    }
                }
                SyncCustomWindowMode(mode);
                RefreshWideCustomEditor();
            }
        }
        finally
        {
            if (request == _modeRequestId)
            {
                _modeSwitchInFlight = false;
                RefreshPerfConfigSelections();
                RefreshFromBackend();
                _wideWindow?.RefreshFromOwner();
            }
        }
    }

    internal bool WideModeSwitchPending => _modeSwitchInFlight || _pendingMode >= 0;

    /// <summary>宽屏/迷你三档区域是否显示狂暴档；办公本不支持时保持隐藏。</summary>
    internal bool WideTurboModeVisible => TurboModeButton.Visibility == Visibility.Visible;

    internal bool WideExtremeModeVisible => ExtremeModeButton.Visibility == Visibility.Visible;

    private static int VisualModeForId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return -1;
        }
        if (id.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }
        return id switch
        {
            "silent" => 2,
            "balanced" => 0,
            "silentturbo" => 1,
            "turbo" => 1,
            _ => -1
        };
    }

    private static bool IsNucLike()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        return hw != null && (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily);
    }

    /// <summary>外部性能键切到内置档时，清掉仍残留的自定义显示态。</summary>
    private static void ClearStaleCustomDisplay(BackendProbe probe, string reason)
    {
        try
        {
            string? displayed = MechrevoLite.Mode.PerfModeService.Instance?.DisplayedModeId;
            if (displayed == null || !displayed.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            int raw = probe.CurrentMode;
            if (_customEnterRawMode >= 0 && raw == _customEnterRawMode)
            {
                // 固件档位字节自进入自定义起没变 ⇒ 只是"自定义档在固件里没槽位"的回读噪声，⛔ 不动软件记忆。
                return;
            }
            string id = raw switch
            {
                0 => "balanced",
                1 => "turbo",
                2 => "silent",
                _ => ""
            };
            if (id.Length == 0)
            {
                return;
            }
            MechrevoLite.Mode.PerfModeService.Instance?.NotifyExternalSwitch(id);
            Logger.WriteError("[perfkey] 外部切换退出自定义 ⇒ " + id + "（" + reason + "）");
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[perfkey] 清理自定义显示态失败：" + ex.Message);
        }
    }

    private void PollGcuModeOsd()
    {
        try
        {
            BackendProbe? probe = _backendProbe;
            var hw = probe?.Hw;
            if (hw != null)
            {
                PollKeyboardBrightnessOsd();
                PollTouchpadOsd();
                PollFnLockOsd();
            }
            bool nucPerf = _services?.Gpu.SupportsNucGpuMode == true;
            bool gcuPerf = hw != null
                && L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected
                && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
                && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily;
            if (probe == null || hw == null || (!gcuPerf && !nucPerf))
            {
                return;
            }
            int rawMode = probe.CurrentMode;
            bool customDisplayedNow = (MechrevoLite.Mode.PerfModeService.Instance?.DisplayedModeId?.StartsWith("custom", StringComparison.OrdinalIgnoreCase) ?? false)
                || (MechrevoLite.Mode.ModeSettings.ActiveModeId?.StartsWith("custom", StringComparison.OrdinalIgnoreCase) ?? false);
            if (customDisplayedNow)
            {
                // 基线只在"进入自定义/本机正在下发"时采样：下发过程中固件字节本来就会跳。
                if (_customEnterRawMode == -2 || _modeSwitchInFlight || _pendingMode >= 0)
                {
                    _customEnterRawMode = rawMode;
                }
            }
            else
            {
                _customEnterRawMode = -2;
            }
            if (_lastObservedGcuRawMode != -2 && rawMode >= 0 && rawMode != _lastObservedGcuRawMode)
            {
                ClearStaleCustomDisplay(probe, "GCU 档位 " + _lastObservedGcuRawMode + "->" + rawMode);
            }
            _lastObservedGcuRawMode = rawMode;
            int mode = ResolveDisplayMode(probe);
            if (_lastObservedGcuMode == -2)
            {
                _lastObservedGcuMode = mode;
                return;
            }
            if (mode < 0 || mode == _lastObservedGcuMode)
            {
                return;
            }
            int previous = _lastObservedGcuMode;
            _lastObservedGcuMode = mode;
            if (_modeSwitchInFlight || _pendingMode >= 0
                || Environment.TickCount64 - _lastPerfKeyOsdTick <= 1200)
            {
                return;
            }
            _lastPerfKeyOsdTick = Environment.TickCount64;
            OsdService.Show(string.Empty, WpfStrings.OsdPerformance, ModeOsdName(mode));
            Logger.WriteError("[perfkey] GCU 轮询档位变化 " + previous + " -> " + mode + " ⇒ OSD");
        }
        catch
        {
        }
    }

    private void OnAcpiBrightnessCode(int code)
    {
        try
        {
            long now = Environment.TickCount64;
            var nucHw = _backendProbe?.Hw;
            bool nucKeyboard = nucHw?.IsNucUmiFamily == true;
            if (nucKeyboard && (code == 177 || code == 178 || code == 185 || code == 193
                || (code >= 59 && code <= 63)))
            {
                if (now - _lastBrightnessHotkeyTick < 250)
                {
                    return;
                }
                _lastBrightnessHotkeyTick = now;
                int hidLevel = NucHidKeyboardBrightnessLevel();
                int next = (hidLevel + 1) % 5;
                _lastKbdHotkeyLevel = next;
                ApplyNucHidKeyboardBrightness(next);
                ShowNucKeyboardOsd(next);
                return;
            }
            if (code >= 59 && code <= 63)
            {
                if (now - _lastBrightnessHotkeyTick < 120)
                {
                    return;
                }
                _lastBrightnessHotkeyTick = now;
                int direct = code - 59;
                ApplyKeyboardBrightnessHotkey(direct);
                return;
            }
            if (code == 164)
            {
                if (now - _lastAirplaneHotkeyTick < 800)
                {
                    return;
                }
                _lastAirplaneHotkeyTick = now;
                ToggleAirplaneHotkey();
                return;
            }
            // Fn+SCRLK 实际产生 VK_SCROLL，由 LockKeyOsdService 监听 + NumpadOverlayService 映射；
            // 不再把 ACPI 1/3 当成 NumLock，否则 CapsLock 也会连带弹一次小键盘 OSD。
            // 性能键的码由 PerformanceKeyService 处理，这里不该再报"未处理"，否则日志会把已接管说成没接管。
            if (code == 176 || code == 192 || code == 201)
            {
                return;
            }
            if (code != 177 && code != 178 && code != 185)
            {
                Logger.WriteError("[acpikey] 未处理 ACPI ULong=" + code);
                return;
            }
            if (now - _lastBrightnessHotkeyTick < 120)
            {
                return;
            }
            _lastBrightnessHotkeyTick = now;
            var hw = _backendProbe?.Hw;
            bool nucCycle = _services?.Gpu.SupportsNucGpuMode == true;
            int current = hw?.KeyboardBrightness ?? -1;
            int hwLevel = current <= 4 ? current : (current < 0 ? 1 : Math.Clamp((int)Math.Round(current / 25.0), 0, 4));
            // ⚠️ HID 写入后 hw.KeyboardBrightness 不一定会立刻回读；
            // 若每次都从硬件值重算，会 100%→0 反复横跳，表现为永远 0/4。
            // 用 LM 上一次实际下发的档位作为循环基准。
            int level = _lastKbdHotkeyLevel >= 0 ? _lastKbdHotkeyLevel : hwLevel;
            if (nucCycle)
            {
                // NUC/UMI 的 Fn+F8 是单键循环，固件可能固定发 177；
                // 若再按“177=减一”处理，亮度到 0 后会永远卡在 0。
                int max = IsWhiteBacklightForOsd() ? 2 : 4;
                level = (level + 1) % (max + 1);
                Logger.WriteError("[kbd-osd] ACPI code=" + code + " NUC 循环 " + level + "/" + max);
            }
            else if (code == 177)
            {
                level = Math.Max(0, level - 1);
            }
            else if (code == 178)
            {
                level = Math.Min(4, level + 1);
            }
            else
            {
                level = (level + 1) % 5;
            }
            ApplyKeyboardBrightnessHotkey(level);
        }
        catch (Exception ex)
        {
            Logger.WriteError("[acpikey] 处理失败：" + ex.Message);
        }
    }

    private void ApplyKeyboardBrightnessHotkey(int level)
    {
        bool white = IsWhiteBacklightForOsd();
        // 白光键盘（EC 0x78C）只有关/暗/亮三态：按寄存器**真实档位**循环，不用软件计数器。
        // 按键本身会先写一次寄存器（早于 ACPI 通知），软件计数会和硬件错开，
        // 错开之后就会把"暗"写成"亮"，看起来像亮度键失灵。
        // 声明 hotkey=0：亮度键由固件直接改 0x78C，软件**不回写**。
        // 回写会和按键抢同一个字节：读到的是旧值、写的时候 EC 已被固件改过，
        // 表现就是"按一下先变暗，闪一下又跳回亮"。
        if (white && EcKeyboardActive && L_Mechrevo.WpfP0.Services.WpfBackend.EcKbdHotkeyByFirmware)
        {
            // 上报档位与 EC 实际值都记下来：两边一致说明按键由固件完成步进；
            // 若某方向不动（EC 值不变），就是固件没处理该方向，需要软件按方向补一步。
            Logger.WriteError("[kbd-osd] 白光亮度键（固件自管）按键上报=" + level);
            _ = ShowFirmwareBrightnessOsdAsync();
            return;
        }
        if (white && EcKeyboardActive
            && WpfBackend.EcKeyboardTryGet(out bool ecKbdOn, out int ecKbdLevel))
        {
            // 先看电源位（bit1），再看档位位：关灯时固件会把档位位留下来记忆（例如 0x23 = 关 + 记着"暗"），
            // 只按档位位递推就会把"已经关着"算成"亮"，OSD 显示 2/2 但灯是灭的。
            int next = !ecKbdOn ? 1 : ((ecKbdLevel <= 1) ? 2 : 0);
            bool ecWhiteOk = ApplyEcWhiteKeyboard(next);
            _lastKbdHotkeyLevel = next;
            // OSD 统一按 0~4 显示判据：关=0 / 暗=2 / 亮=4，内部再映射回 0/1/2。
            ShowKeyboardBrightnessOsd(next == 0 ? 0 : ((next == 1) ? 2 : 4));
            Logger.WriteError("[kbd-osd] 白光亮度键：0x78C 实际=" + (ecKbdOn ? ("亮/档" + ecKbdLevel) : "关")
                + " → 下一档=" + next + " ⇒ " + ecWhiteOk);
            return;
        }
        // 按键本身是 0..4；白光具体有几档由后端声明决定，这里只做按键范围裁剪。
        int clamped = Math.Clamp(level, 0, white ? 4 : 4);
        _lastKbdHotkeyLevel = clamped;
        ShowKeyboardBrightnessOsd(clamped);
        try
        {
            if (EcKeyboardActive && !EcKeyboardHid)
            {
                // EC 模式的单区/白光：没有 GCU 代写亮度，直接写 EC。
                bool ecOk = ApplyEcHotkeyBrightness(clamped);
                Logger.WriteError("[kbd-osd] ACPI 亮度走 EC " + clamped + (white ? "/2" : "/4") + " ⇒ " + ecOk);
                return;
            }
            var rgb = L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerKeyRgb();
            if (rgb != null)
            {
                rgb.Brightness = clamped * 25;
                rgb.ApplyBrightnessToDevice();
                // ApplyBrightnessToDevice 只发 Step3；真正的亮度缩放发生在效果帧里。
                // 不重启当前效果的话，关闭后再开只会发 Step3，灯仍然不亮。
                if (rgb.ActiveMode >= 0)
                {
                    rgb.StartModeForced(rgb.ActiveMode);
                }
                rgb.SaveConfig();
                Logger.WriteError("[kbd-osd] ACPI 亮度实际下发 " + clamped + "/4");
                return;
            }
            var service = _backendProbe?.Service;
            if (service != null)
            {
                _ = service.SetKeyboardBrightnessPreservingEffect(clamped);
                Logger.WriteError("[kbd-osd] ACPI 亮度走 GCU " + clamped + "/4");
            }
        }
        catch (Exception ex)
        {
            Logger.WriteError("[kbd-osd] 亮度下发失败：" + ex.Message);
        }
    }

    private void ToggleAirplaneHotkey()
    {
        try
        {
            bool wifiOn = MechrevoLite.Helpers.RadioSwitch.TryGet(
                MechrevoLite.Helpers.RadioSwitchKind.Wifi, out bool wifi, out _) && wifi;
            bool btOn = MechrevoLite.Helpers.RadioSwitch.TryGet(
                MechrevoLite.Helpers.RadioSwitchKind.Bluetooth, out bool bt, out _) && bt;
            bool turnOff = wifiOn || btOn;
            _ = Task.Run(async () =>
            {
                await MechrevoLite.Helpers.RadioSwitch.SetAsync(MechrevoLite.Helpers.RadioSwitchKind.Wifi, !turnOff);
                await MechrevoLite.Helpers.RadioSwitch.SetAsync(MechrevoLite.Helpers.RadioSwitchKind.Bluetooth, !turnOff);
            });
            OsdService.Show(QuickGlyph("wifi"), "飞行模式", turnOff ? WpfStrings.StateOn : WpfStrings.StateOff);
            Logger.WriteError("[acpikey] 164 飞行模式=" + turnOff);
        }
        catch (Exception ex)
        {
            Logger.WriteError("[acpikey] 飞行模式切换失败：" + ex.Message);
        }
    }

    private void ToggleNumLockHotkey(int code)
    {
        try
        {
            bool target = !MechrevoLite.Helpers.NativeLockKey.IsNumLockOn();
            if (MechrevoLite.Helpers.NativeLockKey.TrySetNumLock(target, out string note))
            {
                _lastNumpadHotkeyTick = Environment.TickCount64;
                // 注入按键是异步生效的：立刻登记目标值，避免界面下一次刷新还读到旧的 NumLock 状态。
                _backendProbe?.NoteQuickStateApplied("numpad", target);
                OsdService.Show(QuickGlyph("numpad"), QuickSwitchService.DisplayLabel("numpad"),
                    target ? WpfStrings.StateOn : WpfStrings.StateOff);
                Logger.WriteError("[acpikey] " + code + " NumLock=" + target + " " + note);
            }
        }
        catch (Exception ex)
        {
            Logger.WriteError("[acpikey] NumLock 切换失败：" + ex.Message);
        }
    }

    private void ShowKeyboardBrightnessOsd(int level)
    {
        int clamped = Math.Clamp(level, 0, 4);
        _lastKeyboardBrightnessOsd = clamped;
        bool white = IsWhiteBacklightForOsd();
        // 白光只有关/暗/亮三态，而亮度键是 0~4 档：1~2 都算"暗"、3~4 都算"亮"。
        // 直接把 0~4 夹到 0~2 会把"暗"显示成 2/2（实际只有 1 档）。
        int whiteShown = (clamped <= 0) ? 0 : ((clamped >= 3) ? 2 : 1);
        OsdService.Show(LightChannelGlyph("Keyboard/Ctrl"), WpfStrings.OsdLighting,
            white ? whiteShown + "/2" : clamped + "/4");
        Logger.WriteError("[kbd-osd] ACPI 亮度 → " + clamped + "/4");
    }

    /// <summary>
    /// 亮度键由固件自管（声明 hotkey=0）时只显示结果：等固件把 0x78C 写完再读一次，
    /// 不写任何寄存器。亮灭以电源位 bit1 判定，档位位只在亮着时参与显示。
    /// </summary>
    private async Task ShowFirmwareBrightnessOsdAsync()
    {
        try
        {
            await Task.Delay(120);
            if (!WpfBackend.EcKeyboardTryGet(out bool on, out int level))
            {
                return;
            }
            int shown = !on ? 0 : ((level >= 2) ? 4 : 2);
            _lastKbdHotkeyLevel = shown;
            ShowKeyboardBrightnessOsd(shown);
            Logger.WriteError("[kbd-osd] 白光亮度键由固件自管 ⇒ 0x78C 实际="
                + (on ? ("亮/档" + level) : "关") + " · 显示 " + shown);
        }
        catch (Exception ex)
        {
            Logger.WriteError("[kbd-osd] 固件自管亮度显示失败：" + ex.Message);
        }
    }

    /// <summary>NUC/UMI 单键 RGB 键盘：Fn+F8 循环 0/25/50/75/100% 五档。</summary>
    private void ShowNucKeyboardOsd(int level)
    {
        int clamped = Math.Clamp(level, 0, 4);
        _lastKeyboardBrightnessOsd = clamped;
        string text = clamped <= 0
            ? WpfStrings.L("关", "Off")
            : (clamped * 25) + "%";
        OsdService.Show(LightChannelGlyph("Keyboard/Ctrl"), WpfStrings.OsdLighting, text);
        Logger.WriteError("[kbd-osd] NUC HID 键盘亮度 → " + clamped + "/4 (" + (clamped * 25) + "%)");
    }

    private int NucHidKeyboardBrightnessLevel()
    {
        var rgb = WpfBackend.rgb;
        if (rgb == null || !rgb.IsConnected)
        {
            return Math.Clamp(_lastKbdHotkeyLevel, 0, 4);
        }
        int brightness = Math.Clamp(rgb.Brightness, 0, 100);
        return Math.Clamp((brightness + 12) / 25, 0, 4);
    }

    private void ApplyNucHidKeyboardBrightness(int level)
    {
        var rgb = WpfBackend.rgb;
        if (rgb == null || !rgb.IsConnected)
        {
            return;
        }
        int clamped = Math.Clamp(level, 0, 4);
        rgb.Brightness = clamped * 25;
        rgb.ApplyBrightnessToDevice();
        if (rgb.ActiveMode >= 0)
        {
            rgb.StartModeForced(rgb.ActiveMode);
        }
        rgb.SaveConfig();
        Logger.WriteError("[kbd-osd] NUC HID 亮度下发 " + clamped + "/4 (" + rgb.Brightness + "%)");
    }

    // OSD 交互参考：OpenRevo (https://github.com/faintonce/open-revo, GPL-3.0)。
    private void PollTouchpadOsd()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        try
        {
            object? raw = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status",
                "Enabled", null);
            if (raw == null)
            {
                return;
            }
            bool on = Convert.ToInt32(raw) != 0;
            if (_lastTouchpadOsd == -2)
            {
                _lastTouchpadOsd = on ? 1 : 0;
                return;
            }
            if ((_lastTouchpadOsd == 1) == on)
            {
                return;
            }
            _lastTouchpadOsd = on ? 1 : 0;
            L_Mechrevo.WpfP0.Services.WpfBackend.TrySetQuickSwitch("touchpad", on);
            OsdService.ShowTouchpad(QuickSwitchService.DisplayLabel("touchpad"),
                on ? WpfStrings.StateOn : WpfStrings.StateOff);
            UpdateQuickTileStates();
            _wideWindow?.RefreshFromOwner();
            Logger.WriteError("[touchpad-osd] PTP Enabled=" + on + " ⇒ OSD");
        }
        catch
        {
        }
    }

    private void PollFnLockOsd()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        try
        {
            bool fnKnown;
            bool fnOn = false;
            if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily)
            {
                fnKnown = L_Mechrevo.WpfP0.Services.WpfBackend.ReadTongfangFnLock(out fnOn);
            }
            else
            {
                fnKnown = L_Mechrevo.WpfP0.Services.WpfBackend.TryGetQuickSwitch("fnkey", out fnOn);
            }
            if (fnKnown)
            {
                if (_lastFnLockOsd == -2)
                {
                    _lastFnLockOsd = fnOn ? 1 : 0;
                    return;
                }
                if ((_lastFnLockOsd == 1) == fnOn)
                {
                    return;
                }
                _lastFnLockOsd = fnOn ? 1 : 0;
                OsdService.Show(QuickGlyph("fnkey"), QuickSwitchService.DisplayLabel("fnkey"),
                    fnOn ? WpfStrings.StateOn : WpfStrings.StateOff);
                UpdateQuickTileStates();
                _wideWindow?.RefreshFromOwner();
                Logger.WriteError("[fnkey-osd] FnLock=" + fnOn + " => OSD");
            }
        }
        catch
        {
        }
    }

    private void OnMicMutedChanged(bool muted)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_appClosing || _backendProbe == null)
            {
                return;
            }
            OsdService.ShowQuickSwitch("micmute", !muted);
            UpdateQuickTileStates();
            if (MoreGroupsPanel != null)
            {
                foreach (CheckBox box in EnumerateCheckBoxes(MoreGroupsPanel))
                {
                    if (box.Tag is "micmute")
                    {
                        box.IsChecked = !muted;
                    }
                }
                UpdateMoreSwitchCount();
            }
            _wideWindow?.RefreshFromOwner();
        }));
    }

    private void PollKeyboardBrightnessOsd()
    {
        if (!WpfBackend.TryGetKeyboardDisplayState(out int brightness, out bool powerOn))
        {
            return;
        }

        // 电源开关本身已经有“开/关”OSD；开关导致亮度从 0 跳到上次档位时，
        // 不要再叠加一条“亮度 x/4”。开机恢复灯光同理，静默期只同步基线。
        if (!_lastKeyboardPowerForOsd.HasValue)
        {
            _lastKeyboardPowerForOsd = powerOn;
            _lastKeyboardBrightnessOsd = brightness;
            return;
        }
        if (_lastKeyboardPowerForOsd.Value != powerOn)
        {
            _lastKeyboardPowerForOsd = powerOn;
            _lastKeyboardBrightnessOsd = brightness;
            return;
        }
        if (Environment.TickCount64 < _keyboardOsdSilentUntil)
        {
            _lastKeyboardBrightnessOsd = brightness;
            return;
        }
        if (Environment.TickCount64 < _keyboardBrightnessOsdSuppressUntil)
        {
            _lastKeyboardBrightnessOsd = brightness;
            return;
        }
        if (_lastKeyboardBrightnessOsd == -2)
        {
            _lastKeyboardBrightnessOsd = brightness;
            return;
        }
        if (brightness < 0 || brightness == _lastKeyboardBrightnessOsd)
        {
            _lastKeyboardBrightnessOsd = brightness;
            return;
        }
        int previous = _lastKeyboardBrightnessOsd;
        _lastKeyboardBrightnessOsd = brightness;
        // 亮度 0 也是有效状态：键盘灯被 Fn 键关掉。
        // hw.KeyboardBrightness 在不同后端可能是 0..4，也可能是 0..100；
        // 先统一折算为灯效档位，否则 25/50/75 会被 LightLevelText 压成 4。
        int level = brightness <= 4
            ? brightness
            : Math.Clamp((int)Math.Round(brightness / 25.0), 0, 4);
        bool white = IsWhiteBacklightForOsd();
        OsdService.Show(LightChannelGlyph("Keyboard/Ctrl"), WpfStrings.OsdLighting,
            LightLevelText("Keyboard/Ctrl", level, white));
        Logger.WriteError("[kbd-osd] Fn 亮度变化 " + previous + " -> " + brightness + " ⇒ OSD");
    }

    private static string ModeOsdName(int mode)
    {
        if (mode == 3 || mode == 4)
        {
            try
            {
                MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
                string? id = perf?.DisplayedModeId;
                MechrevoLite.Mode.PerfModeDefinition? custom = perf?.Modes
                    .FirstOrDefault(m => m.IsCustom && string.Equals(m.Id, id, StringComparison.Ordinal));
                if (custom != null)
                {
                    return MechrevoLite.Mode.PerfModeText.Name(custom);
                }
            }
            catch
            {
            }
            return WpfStrings.ModeCustom;
        }
        return mode switch
        {
            0 => WpfStrings.ModeBalanced,
            1 => WpfStrings.ModeTurbo,
            2 => WpfStrings.ModeSilent,
            NucExtremeVisualMode => WpfStrings.NucExtremeTurbo,
            _ => "—"
        };
    }

    /// <summary>NUC/UMI 外部性能键改变 EC 模式后，把 LM 的活动档同步回 EC 真值。</summary>
    private void SyncNucExternalMode(int? sampledMode)
    {
        try
        {
            if (sampledMode is not int ecMode || _modeSwitchInFlight || _pendingMode >= 0)
            {
                return;
            }
            bool firstObservation = _lastNucEcMode == -2;
            bool ecChanged = _lastNucEcMode != ecMode;
            _lastNucEcMode = ecMode;
            // 首次只记基线；但启动时 EC 已是某档，也要把 Windows 电源模式跟上。
            if (firstObservation)
            {
                int initialUiMode = ecMode == 1 ? 1 : (ecMode == 2 ? 2 : 0);
                MechrevoLite.Mode.PerfModeService.Instance?.ApplyWindowsPowerOverlayForUiMode(initialUiMode, false);
                return;
            }
            if (!ecChanged)
            {
                return;
            }
            string id = ecMode switch
            {
                1 => MechrevoLite.Mode.PerfModeDefinition.BuiltInId(MechrevoLite.Mode.PerfModeKind.Turbo),
                2 => MechrevoLite.Mode.PerfModeDefinition.BuiltInId(MechrevoLite.Mode.PerfModeKind.Silent),
                0 => MechrevoLite.Mode.PerfModeDefinition.BuiltInId(MechrevoLite.Mode.PerfModeKind.Balanced),
                _ => ""
            };
            if (id.Length == 0)
            {
                return;
            }
            // SMU 机型（无界/星耀 APU）没有独立固件档位：当前档由本机配置决定，
            // ⛔ 不能因为固件回读是平衡/狂暴就把界面上的自定义弹回内置档。
            if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu)
            {
                return;
            }
            string? active = MechrevoLite.Mode.ModeSettings.ActiveModeId;
            bool customActive = active?.StartsWith("custom", StringComparison.OrdinalIgnoreCase) == true;
            bool builtInMismatch = !customActive && !string.Equals(active, id, StringComparison.Ordinal);
            if (customActive || builtInMismatch)
            {
                Logger.WriteLine("[nuc-mode] 外部按键/EC 模式=" + ecMode + " ⇒ 同步活动档 " + active + " -> " + id);
                MechrevoLite.Mode.PerfModeService.Instance?.NotifyExternalSwitch(id);
                MechrevoLite.Mode.PerfModeService.Instance?.ApplyWindowsPowerOverlayForActiveMode();
                int uiMode = ecMode == 1 ? 1 : (ecMode == 2 ? 2 : 0);
                MechrevoLite.Mode.PerfModeService.Instance?.ApplyWindowsPowerOverlayForUiMode(uiMode, false);
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[nuc-mode] 外部模式同步失败：" + ex.Message);
        }
    }

    /// <summary>EC-only 兜底时，固件自己改了档位就把活动档同步过来，别让界面停在旧档。</summary>
    private void SyncEcOnlyExternalMode(int? sampledMode)
    {
        try
        {
            // EC-only 路由同样要跟随外部改档：之前把 IsEcLocalRoute 排除掉，固件自己切档时界面不会动。
            if (!IsEcModeActive || L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected)
            {
                _lastEcOnlyVisual = -1;
                return;
            }
            // 本程序刚写过 EC 的 3 秒内不回读判定，避免自己切换过程中的中间态被当成外部改档。
            if (L_Mechrevo.WpfP0.Services.WpfBackend.GcuSelfWroteRecently(3000))
            {
                return;
            }
            if (_modeSwitchInFlight || _pendingMode >= 0)
            {
                return;
            }
            // 声明 noVisualSync=1 的机型：EC 视觉档读不出真实档位（恒为 0），
            // 拿它做"外部改档"回读会把刚点的高亮又打回平衡 ⇒ 直接不做同步。
            if (!WpfBackend.SyncEcModeVisual)
            {
                _lastEcOnlyVisual = -1;
                return;
            }
            if (sampledMode is not int ecVisual)
            {
                return;
            }
            if (_lastEcOnlyVisual < 0)
            {
                _lastEcOnlyVisual = ecVisual;
                _pendingEcOnlyVisual = -1;
                return;
            }
            if (_lastEcOnlyVisual == ecVisual)
            {
                _pendingEcOnlyVisual = -1;
                return;
            }
            // ⚠️ 切档时 EC 视觉档会先跳到一个中间值再回落（这台机器回读恒为 0）；
            //   ⛔ 不能一次不同就当成外部改档，否则刚点的高亮会被自己打回去。
            //   ⇒ 必须连续两次读到同一个新值（约 2 秒）才承认变化。
            if (_pendingEcOnlyVisual != ecVisual)
            {
                _pendingEcOnlyVisual = ecVisual;
                return;
            }
            _pendingEcOnlyVisual = -1;
            _lastEcOnlyVisual = ecVisual;
            string? id = ecVisual switch
            {
                1 => MechrevoLite.Mode.PerfModeDefinition.BuiltInId(MechrevoLite.Mode.PerfModeKind.Turbo),
                2 => MechrevoLite.Mode.PerfModeDefinition.BuiltInId(MechrevoLite.Mode.PerfModeKind.Silent),
                0 => MechrevoLite.Mode.PerfModeDefinition.BuiltInId(MechrevoLite.Mode.PerfModeKind.Balanced),
                _ => null
            };
            if (string.IsNullOrEmpty(id))
            {
                return;
            }
            string? active = MechrevoLite.Mode.ModeSettings.ActiveModeId;
            if (string.Equals(active, id, StringComparison.Ordinal))
            {
                return;
            }
            if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu)
            {
                // SMU 机型没有独立固件档位：自定义档是本机配置，⛔ 不被固件回读覆盖。
                return;
            }
            Logger.WriteError("[ec-only] 固件档位变化 ⇒ 同步活动档 " + active + " -> " + id + "（EC 视觉档=" + ecVisual + "）");
            MechrevoLite.Mode.PerfModeService.Instance?.NotifyExternalSwitch(id);
            MechrevoLite.Mode.PerfModeService.Instance?.ApplyWindowsPowerOverlayForActiveMode();
            // 按键由固件自己处理时也要给用户反馈：档位一变化就弹 OSD。
            OsdService.Show(string.Empty, WpfStrings.OsdPerformance, ModeOsdName(ecVisual));
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[ec-only] 外部档位同步失败：" + ex.Message);
        }
    }

    /// <summary>显示用档位：先按各分支取原始回读，再用档位记忆压掉「自定义门控残留锁存」。</summary>
    private static int ResolveDisplayMode(BackendProbe probe)
    {
        return MaskStaleCustomLatch(ResolveDisplayModeRaw(probe));
    }

    /// <summary>
    /// 固件在退出自定义后会把自定义门控（0x0706）重新锁存成自定义槽位，回读常停在 0x41：
    /// 这时模式/温度档位字节都还是内置档，直接按回读显示会让高亮自己跳到自定义。
    /// 记忆里是内置档就按记忆显示；记忆里本来就是自定义则原样返回。
    /// </summary>
    private static int MaskStaleCustomLatch(int visualMode)
    {
        if (visualMode != 3)
        {
            return visualMode;
        }
        // 只在 EC 直连时兜底：GCU 在线时档位归 GCU 管，回读是什么就显示什么。
        if (!WpfBackend.EcModeActive
            || L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected)
        {
            return visualMode;
        }
        string? memorized = MechrevoLite.Mode.PerfModeService.Instance?.DisplayedModeId
            ?? MechrevoLite.Mode.ModeSettings.ActiveModeId;
        if (memorized == null || memorized.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
        {
            return visualMode;
        }
        int memorizedVisual = VisualModeForId(memorized);
        if (memorizedVisual < 0)
        {
            return visualMode;
        }
        Logger.WriteErrorIfChanged("ec-mode-latch-masked-" + memorized, "[ec-only] 回读=自定义但记忆=" + memorized + " ⇒ 按记忆显示" + memorizedVisual + "（自定义门控残留锁存，不改固件）");
        return memorizedVisual;
    }

    private static int ResolveDisplayModeRaw(BackendProbe probe)
    {
        // EC 通道且 GCU 已让出控制权时，直接读 EC，不依赖 GCU 状态包。
        // 这里判断 EC 模式，不是 EC 本地路由：GCU 未连接时优先读 EC。
        // SMU 机型（自定义档不落固件）不能走 EC 回读：GCU 掉线转 EC-only 时会把自定义档亮成内置档。
        if (L_Mechrevo.WpfP0.Services.WpfBackend.GcuActive
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu
            && L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryReadVisualMode(out int experimentalEcMode))
        {
            // 固件在退出自定义后会把自定义门控重新锁存，回读常停在 0x41：
            // 记忆里是内置档时按记忆显示，别让高亮自己跳到自定义。
            if (experimentalEcMode == 3)
            {
                string? memorized = MechrevoLite.Mode.PerfModeService.Instance?.DisplayedModeId
                    ?? MechrevoLite.Mode.ModeSettings.ActiveModeId;
                if (memorized != null && !memorized.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
                {
                    int memorizedVisual = VisualModeForId(memorized);
                    if (memorizedVisual >= 0)
                    {
                        return memorizedVisual;
                    }
                }
            }
            return experimentalEcMode;
        }
        // 自定义档在大多数 GCU 上不会回读成一个独立视觉档；以 PerfModeService
        // 的当前显示档为准，避免切到自定义后主界面又回落到内置档高亮。
        string displayedId = MechrevoLite.Mode.PerfModeService.Instance?.DisplayedModeId
            ?? MechrevoLite.Mode.ModeSettings.ActiveModeId;
        bool customDisplayed = displayedId?.StartsWith("custom", StringComparison.OrdinalIgnoreCase) == true;
        var hw = probe.Hw;
        // ⭐ 没有固件自定义槽位的机器（无界 / 星耀 APU / 宝龙达）：只要软件记忆里是自定义档，
        // 高亮就停在自定义 —— 固件回读永远只有平衡/性能/静音，不能把高亮掰回去。
        // 切到别的档时 ActiveModeId 已是那个档，会照常走下面的固件逻辑。
        if (LocalOnlyCustomMachine
            && (MechrevoLite.Mode.ModeSettings.ActiveModeId?.StartsWith("custom", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            return 3;
        }
        // 极致狂暴没有独立 EC 字节（Benchmark 与性能风扇同为 1），只能靠本进程标志；
        // 自定义编辑态优先显示自定义，避免打开自定义时误亮极致狂暴。
        if (!customDisplayed
            && IsNucLike()
            && L_Mechrevo.WpfP0.Services.WpfBackend.NucExtremeActive
            && L_Mechrevo.WpfP0.Services.WpfBackend.NucReadMode(out int extremeEc)
            && extremeEc == 1)
        {
            return NucExtremeVisualMode;
        }
        if (customDisplayed)
        {
            // 自定义档不落在固件里的后端：本机配置（ModeSettings.ActiveModeId）才是权威，
            // ⛔ 不能用固件回读（那永远是 平衡/静音/狂暴）去覆盖高亮。
            //   · 无界 APU / 星耀 APU：本机 SMU
            //   · Intel 星耀：本机 MSR
            //   · 宝龙达（含 30 系蛟龙）：WMI 功能号 23
            //   · 同方 EC 直连：EC 里有独立自定义档位，仍按固件回读（下面那支不变）
            bool customIsLocalOnly = LocalOnlyCustomMachine;
            if (customIsLocalOnly)
            {
                return 3;
            }
            // 自定义档在 GCU 上通常回读为 1；若已经回读成 0/2，说明外部已切到内置档，
            // 不能继续把界面钉在自定义档。
            int rawCustom = probe.CurrentMode;
            if (rawCustom == 0 || rawCustom == 2)
            {
                return rawCustom;
            }
            return 3;
        }
        if (XingyaoPerfApplicable()
            && L_Mechrevo.WpfP0.Services.WpfBackend.XingyaoReadVisualMode(out int xingyaoMode, out _))
        {
            return xingyaoMode;
        }
        if (IsNucLike())
        {
            // 等同于 CurrentProfile 事件：直接读 EC 1963 的模式字节。
            if (L_Mechrevo.WpfP0.Services.WpfBackend.NucReadMode(out int ecMode))
            {
                if (ecMode != 1)
                {
                    // 外部/Fn 键切到其它档：极致狂暴标志失效。
                    L_Mechrevo.WpfP0.Services.WpfBackend.NucClearExtremeMarker();
                }
                if (ecMode == 1 && L_Mechrevo.WpfP0.Services.WpfBackend.NucExtremeActive)
                {
                    return NucExtremeVisualMode;
                }
                return ecMode;
            }
            // 读不到时退回本地 ActiveModeId。
            string? localId = MechrevoLite.Mode.ModeSettings.ActiveModeId;
            if (string.IsNullOrWhiteSpace(localId))
            {
                localId = MechrevoLite.Mode.PerfModeService.Instance?.DisplayedModeId;
            }
            int local = VisualModeForId(localId);
            if (local >= 0)
            {
                return local;
            }
        }
        int mode = probe.CurrentMode;
        if (mode >= 0)
        {
            return mode;
        }
        int stored = VisualModeForId(MechrevoLite.Mode.PerfModeService.Instance?.DisplayedModeId
            ?? MechrevoLite.Mode.ModeSettings.ActiveModeId);
        return stored;
    }

    /// <summary>
    /// 启动时「GCU 装没装」的一次性提问：装了就什么都不做；没装就弹一次 ——
    /// 「是」= 走导入 GCU 包流程；「否」= 改用本机 EC 直控。
    /// <para>启动时只问一次；用户自己把控制模式切到 GCU 但本机没有 GCU 服务时也会问。</para>
    /// </summary>
    /// <param name="askOnce">启动时传 true：问过一次就不再问；用户手动切档时传 false：每次都问。</param>
    private bool _gcuChoiceAskedThisRun;
    private bool _gcuOfflineAsked;

    internal async Task AskGcuOrEcOnStartupAsync(bool askOnce)
    {
        try
        {
            if (askOnce && AppConfig.Get("gcu_startup_choice_v1", 0) == 1)
            {
                return;
            }
            if (!WpfBackend.ShouldOfferGcuImport(_backendProbe))
            {
                return;
            }
            _gcuChoiceAskedThisRun = true;
            using GcuOwnerWindow owner = new(this);
            System.Windows.Forms.DialogResult answer = System.Windows.Forms.MessageBox.Show(owner,
                MechrevoLite.Properties.Strings.GcuImportAsk,
                MechrevoLite.Properties.Strings.GcuImportTitle,
                System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question);
            if (askOnce)
            {
                AppConfig.Set("gcu_startup_choice_v1", 1);
                AppConfig.Flush();
            }
            if (answer == System.Windows.Forms.DialogResult.Yes)
            {
                // 用户已经明确要导入：直接进选包流程，不再重复问一遍。
                await GcuPackageImport.OfferAsync(owner, askConfirm: false);
                return;
            }
            // 选择 EC：切到本地后端并记住选择（设置里可再切回 GCU）。
            WpfBackend.EnterEcModeWhenGcuMissing("用户选择改用 EC 直控");
            Logger.WriteLine("[gcu-svc] 询问结果：用户选择改用 EC 直控（gcu_ec_direct=1）");
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[gcu-svc] 询问导入 GCU / 改用 EC 失败：" + ex.Message);
        }
    }

    private void Normalize30BuiltInProfiles()
    {
        try
        {
            var hw = _backendProbe?.Hw;
            if (hw == null || !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsIntelNuc || L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration != MechrevoLite.Gpu.DgpuGenerationKind.Gen30)
            {
                return;
            }
            if (AppConfig.Get("perf_30_builtin_reset_v1", 0) == 1)
            {
                return;
            }
            foreach (string id in new[] { "silent", "balanced", "turbo" })
            {
                MechrevoLite.Mode.PerfModeSettings settings = MechrevoLite.Mode.ModeSettings.Load(id);
                if (settings.NeedsFirmwareSlot)
                {
                    MechrevoLite.Mode.ModeSettings.Reset(id);
                    Logger.WriteLine("[perfmode] 30 系内置档被配置编辑器改写成固件槽：恢复内置默认 " + id);
                }
            }
            MechrevoLite.Mode.ModeSettings.SaveSlots(Array.Empty<MechrevoLite.Mode.FirmwareSlotState>());
            AppConfig.Set("perf_30_builtin_reset_v1", 1);
            AppConfig.Flush();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[perfmode] 30 内置档清理失败：" + ex.Message);
        }
    }

    private void EnsurePerformanceKeyService()
    {
        if (_performanceKey != null || _backendProbe?.Hw == null)
        {
            return;
        }
        // 无界机型默认由固件处理 Fn 功能行；只有声明了独立性能键的具体型号才订阅 ACPI 性能键事件。
        if (EcLocalControl && HasNoFirmwareCustomSlot()
            && !L_Mechrevo.WpfP0.Services.WpfBackend.PerformanceKeyApNotifyDeclared)
        {
            Logger.WriteErrorIfChanged("perfkey-skip-no-perfkey",
                "[perfkey] EC 模式且无独立性能键声明 ⇒ 不订阅 ACPI 事件（功能键归固件）");
            return;
        }

        var keyHw = _backendProbe.Hw;
        bool hasPerformanceKey = IsNucLike()
            || (keyHw.IsGcuConnected && !keyHw.UsesBaolongda && !keyHw.IsNucUmiFamily)
            || EcLocalControl;
        if (!hasPerformanceKey)
        {
            return;
        }
        _performanceKey = WpfBackend.StartAcpiKeyMonitor(
            () => Dispatcher.BeginInvoke(new Action(OnPerformanceKeyPressed)),
            code => Dispatcher.BeginInvoke(new Action(() => OnAcpiBrightnessCode(code))));
        // 性能键的 OSD 走 OsdService，而 OsdService 受 lm_osd_enabled 总开关控制；
        // 这里把开关状态记一行，免得下次只看到“按键无 OSD”却不知道是总开关关着。
        Logger.WriteLine("[perfkey] OSD 总开关 lm_osd_enabled="
            + MechrevoLite.AppConfig.Get("lm_osd_enabled", 1)
            + "（0=LM 所有 OSD 不弹，快捷磁贴「OSD提示」可改回）");
    }

    private async void OnPerformanceKeyPressed()
    {
        try
        {
            BackendProbe? probe = _backendProbe;
            if (probe == null)
            {
                return;
            }
            var hw = probe.Hw;
            bool nuc = IsNucLike();

            if (await TryHandlePerformanceKeyOverrideAsync())
            {
                return;
            }

            if (EcLocalControl)
            {
                int before = L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryReadVisualMode(out int ecMode) ? ecMode : ResolveDisplayMode(probe);
                // 先给固件/其它控制台一点时间落地：真的已经切了档就只跟随，避免同一次按键被切两档。
                await Task.Delay(400);
                probe = _backendProbe;
                if (probe == null)
                {
                    return;
                }
                int already = L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryReadVisualMode(out int fwMode) ? fwMode : ResolveDisplayMode(probe);
                if (already >= 0 && before >= 0 && already != before)
                {
                    Logger.WriteError("[perfkey] 档位已被外部切好 " + before + " -> " + already + " ⇒ 只同步界面");
                    SyncEcOnlyExternalMode(L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryReadVisualMode(out int sampledEc) ? sampledEc : null);
                    OsdService.Show(string.Empty, WpfStrings.OsdPerformance, ModeOsdName(already));
                    RefreshFromBackend();
                    _wideWindow?.RefreshFromOwner();
                    return;
                }
                int next = before switch { 2 => 0, 0 => 1, 1 => 3, 3 => 2, _ => 0 };
                if (!IsEcLocalRoute)
                {
                    Logger.WriteErrorIfChanged("perfkey-ec-fallback", "[perfkey] EC 直写（声明后端 GCU 但未连上）⇒ 本地循环切档");
                }
                // 狂暴档记忆上次子模式：只有本机确实有静音子模式通道时才带过去。
                bool? turboSilent = null;
                if (next == 1
                    && (L_Mechrevo.WpfP0.Services.WpfBackend.SilentTurboStateOf(probe.Capabilities) == 1
                        || L_Mechrevo.WpfP0.Services.WpfBackend.TurboSubModeSupported()))
                {
                    turboSilent = ReadRememberedTurboSubMode();
                }
                Logger.WriteError("[perfkey] EC 性能键循环 " + before + " -> " + next
                    + " (silentTurbo=" + (turboSilent.HasValue ? turboSilent.Value.ToString() : "记忆/不适用") + ")");
                await SwitchModeAsync(next, turboSilent);
                return;
            }

            if (nuc)
            {
                int ecBefore = -1;
                bool ecBeforeOk = L_Mechrevo.WpfP0.Services.WpfBackend.NucReadMode(out ecBefore);
                int before = ResolveDisplayMode(probe);
                if (before < 0 && ecBeforeOk)
                {
                    before = ecBefore;
                }
                // NUC 顺序：Performance -> BatterySaver -> Balanced -> Performance
                int next = before switch
                {
                    1 => 2,
                    2 => 0,
                    _ => 1
                };
                await Task.Delay(400);
                probe = _backendProbe;
                if (probe == null)
                {
                    return;
                }
                int after = ResolveDisplayMode(probe);
                bool ecAfterOk = WpfBackend.NucReadMode(out int ecAfter);
                bool ecChanged = ecAfterOk && ecBeforeOk && ecAfter != ecBefore;
                // 固件只要真的切了档（不一定是预测的 next，也可能是自定义档），
                // 就跟随实际档位出 OSD，不再主动覆盖固件结果。
                if ((after >= 0 && after != before) || ecChanged)
                {
                    SyncNucExternalMode(ecAfterOk ? ecAfter : null);
                    int visual = after >= 0 ? after : (ecAfter == 1 ? 1 : (ecAfter == 2 ? 2 : 0));
                    OsdService.Show(string.Empty, WpfStrings.OsdPerformance, ModeOsdName(visual));
                    RefreshFromBackend();
                    _wideWindow?.RefreshFromOwner();
                    Logger.WriteLine("[perfkey] NUC 固件已切档 " + before + " -> " + visual + " ⇒ 只同步界面 + OSD");
                    return;
                }
                // 情况 B：按键只发出 ACPI 事件、EC 模式没变 ⇒ LM 主动切一档。
                Logger.WriteLine("[perfkey] 按键后 EC 模式未变（before=" + before + " next=" + next + "）⇒ 主动切档");
                await SwitchModeAsync(next);
                return;
            }

            // GCU 游戏本：按键由固件/GCU 自己处理，LM 只观察。
            // 不再在这里开 5s 取样循环——ModeChanged 和 300ms 轮询会负责 OSD，
            // 避免按键后长时间占用后台任务、也避免连按时多个循环抢 ResolveDisplayMode。
            ClearStaleCustomDisplay(probe, "按下性能键");
            _lastObservedGcuRawMode = probe.CurrentMode;
            _lastObservedGcuMode = ResolveDisplayMode(probe);
            Logger.WriteError("[perfkey] GCU 按键交给 GCU/ModeChanged+轮询观察（当前=" + _lastObservedGcuMode + "）");

        }
        catch (Exception ex)
        {
            Logger.WriteLine("[perfkey] 切档失败：" + ex.Message);
        }
    }

    /// <summary>启动时恢复狂暴档的显卡超频；只在内置狂暴档且上次确实开启时执行。</summary>
    /// <summary>实验：GCU 停止时用离线后端对象撑起 EC-only 首页，模式/显卡按钮仍可用。</summary>
    private bool TryStartExperimentalOfflineBackend(string reason)
    {
        try
        {
            WpfBackend.MarkBoot("离线后端开始");
            L_Mechrevo.WpfP0.Services.WpfBackend.EcMarkActive();
            WpfBackend.MarkBoot("EC 后端就绪");
            try
            {
                WpfBackend.MarkBoot("路由声明");
            // EC-only 不经过后端探测；这里只读记录一次路由声明，供诊断包解释当前机型。
                Logger.WriteError("[gcu-ec] 路由声明（EC-only 只读）："
                    + L_Mechrevo.WpfP0.Services.WpfBackend.EcRouteDeclaration());
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[gcu-ec] 路由声明读取失败（已忽略）：" + ex.Message);
            }
            _ = System.Threading.Tasks.Task.Run(() => _services?.Lighting.RefreshLocalLightEvidence());
            var offlineHw = L_Mechrevo.WpfP0.Services.WpfBackend.CreateOfflineHw();
            BackendProbe probe = new(offlineHw, null);
            _backendProbe = probe;
            _backendRoute = BackendRoute.Ec;
            _services = new AppServices(probe);
            MechrevoLite.Program.hw = offlineHw;
            try
            {
                L_Mechrevo.WpfP0.Services.WpfBackend.AttachOfflineHw(offlineHw);
            }
            catch
            {
            }
            // 宝龙达模具走厂商 EC 窗口，不需要 ACPIDriver：任一通道可用即算就绪。
            bool vendorEcReady = L_Mechrevo.WpfP0.Services.WpfBackend.VendorEcAvailable;
            bool ecChannelReady = L_Mechrevo.WpfP0.Services.WpfBackend.EcChannelAvailable;
            BackendLine.Text = ecChannelReady
                ? WpfStrings.BackendNonGcuReady + " · " + (vendorEcReady
                    ? WpfStrings.L("EC 本地模式（厂商 EC 通道）", "EC local mode (vendor EC)")
                    : WpfStrings.L("EC 本地模式（GCU 未连接）", "EC local mode (GCU unavailable)"))
                : WpfStrings.BackendNonGcuNotReady + " · " + WpfStrings.L("EC 通道不可用（ACPIDriver 未安装）", "EC channel unavailable (ACPIDriver missing)");
            if (!ecChannelReady)
            {
                // 驱动缺失时 EC-only 只是"界面先起来"，读写全在失败兜底；如实标未就绪并说明下一步。
                Logger.WriteError("[gcu-ec] 注意：ACPIDriver 设备打不开 ⇒ EC-only 模式下 EC 读写会全部失败；"
                    + "安装目录已带驱动，见 [acpi-drv] 日志。");
            }
            try
            {
                MechrevoLite.HardwareControl.EnableLocalMonitoring();
                Logger.WriteError("[gcu-ec] EC-only 本地传感器采样已启用");
            }
            catch (Exception ex)
            {
                Logger.WriteError("[gcu-ec] EC-only 本地传感器采样启用失败：" + ex.GetType().Name + " " + ex.Message);
            }
            // 键盘灯分流必须在 ApplyCapabilities 之前确定，灯效列表/编辑入口按探测结果生成。
            EnsureEcKeyboardReady();
            ApplyCapabilities();
            EnsurePerformanceKeyService();
            SyncEcKeyboardSwitch();
            SetBackendStatus(
                ecChannelReady ? WpfStrings.BackendNonGcuReady : WpfStrings.BackendNonGcuNotReady,
                ecChannelReady ? "#4ADE80" : "#F59E0B",
                ecChannelReady
                    ? WpfStrings.L("EC 本地模式已就绪（无需 GCU）", "EC local mode ready (GCU not required)")
                    : WpfStrings.L("EC 通道不可用：ACPIDriver 未安装或未加载；安装目录已带驱动，程序会尝试自动安装",
                        "EC channel unavailable: ACPIDriver missing; the app will retry installation"));
            BackendReady?.Invoke();
            // EC 直连（GCU 没连上）这条路原来只恢复显卡超频、不跑档位恢复 ⇒ 档位永远停在上次固件默认档。
            try
            {
                if (MechrevoLite.Mode.PerfModeService.Instance == null)
                {
                    L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerfModeService();
                }
            }
            catch
            {
            }
            _ = RestorePerfModeOnStartupAsync();
            _ = RestoreGpuOverclockOnStartupAsync();
            _backendRetryTimer.Stop();
            _backendTimer.Start();
            Logger.WriteError("[gcu-ec] GCU 不可用 ⇒ 启动 EC-only 首页"
                + "（来源=" + L_Mechrevo.WpfP0.Services.WpfBackend.EcModeReason + "）");
            try { Logger.WriteLine("[hotkey] EC-only 启动 ⇒ AP 位调用结果=" + L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryEnableHotkeyNotify()); } catch { }
            L_Mechrevo.WpfP0.Services.KeyboardKeyProbe.Start();
            if (L_Mechrevo.WpfP0.Services.WpfBackend.GcuServiceProcessRunning())
            {
                Logger.WriteError("[gcu-ec] 注意：GCU 服务进程仍在运行（GCUService/GCUBridge）⇒ 性能键/EC 寄存器可能与本程序抢；建议启用隔离");
            }
            return true;
        }
        catch (Exception ex)
        {
            Logger.WriteError("[gcu-ec] EC-only 首页启动失败：" + ex.GetType().Name + " " + ex.Message);
            return false;
        }
    }

    private async Task RestoreGpuOverclockOnStartupAsync()
    {
        try
        {
            BackendProbe? probe = _backendProbe;
            var hw = probe?.Hw;
            if (probe == null || hw == null
                // 没有 GCU 且 EC 模式未开启时没有可恢复的后端。
                || (!L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected && !IsEcModeActive)
                || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
                || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily)
            {
                return;
            }
            // 自定义档的 OC 不写固件，必须在每次启动/重启后按保存的档位重新应用。
            string activeId = MechrevoLite.Mode.ModeSettings.ActiveModeId ?? "";
            if (activeId.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
            {
                MechrevoLite.Mode.PerfModeSettings custom = MechrevoLite.Mode.ModeSettings.Load(activeId);
                if (custom.GpuOverclockOn == true
                    && (custom.GpuCoreOffset.HasValue || custom.GpuMemoryOffset.HasValue))
                {
                    int core = custom.GpuCoreOffset ?? 105;
                    int mem = custom.GpuMemoryOffset ?? 500;
                    if (probe.IsGpuOcAlreadyApplied(core, mem))
                    {
                        Logger.WriteError("[gpu-oc] 启动恢复自定义档超频：当前已一致（core=" + core + " mem=" + mem + "）⇒ 跳过");
                        return;
                    }
                    bool customOk = await probe.ApplyGpuOverclockValuesAsync(true, core, mem).ConfigureAwait(true);
                    Logger.WriteError("[gpu-oc] 启动恢复自定义档超频 core=" + core + " mem=" + mem + " ⇒ " + customOk);
                    return;
                }
            }
            // 全局超频开关的记忆/重放归服务层：只在狂暴档补发一次，非狂暴档不生效（记忆保留）。
            await probe.ReplayGpuOcOnStartupAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[gpu-oc] 启动恢复失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 同方 EC 直连：固件里本来就有自定义档位，但重启后固件可能回落到内置档。
    /// 按软件记忆（perf_active）把固件切回自定义档 —— 界面只下发"要自定义"这个意图，
    /// 真正写 EC 由 SwitchModeAsync 走服务层/硬件层。
    /// </summary>
    private async Task RestoreEcLocalCustomOnStartupAsync()
    {
        if (!EcLocalControl)
        {
            return;
        }
        try
        {
            // 前提：关机之前就在自定义档（软件记忆 perf_active 就是关机前的档位）。
            // 关机前不是自定义（平衡/性能/静音）⇒ 一律不切。
            string? memorized = MechrevoLite.Mode.ModeSettings.ActiveModeId;
            if (memorized == null || !memorized.StartsWith("custom", StringComparison.OrdinalIgnoreCase))
            {
                Logger.WriteLine("[perfmode] EC 直连启动：关机前档位=" + (memorized ?? "(无记忆)") + "（非自定义）⇒ 不切档");
                return;
            }
            if (!L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryReadVisualMode(out int fwVisual) || fwVisual == 3)
            {
                return;
            }
            Logger.WriteError("[perfmode] EC 直连启动：固件当前档=" + fwVisual + " · 软件记忆=" + memorized + " ⇒ 按记忆切回自定义");
            await SwitchModeAsync(3).ConfigureAwait(true);
            Logger.WriteError("[perfmode] EC 直连启动：已按记忆切回自定义");
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[perfmode] EC 直连启动切回自定义失败（已吞掉）：" + ex.Message);
        }
    }

    /// <summary>
    /// EC 直连（GCU 离线）启动：档位的实际下发只能走 EC 通道，服务层重放在这种机型上可能拿到 false，
    /// 这里按档位意图再补发一次；固件回读已经一致就不下发。
    /// </summary>
    private async Task RestoreEcBootModeOnStartupAsync()
    {
        try
        {
            if (!EcLocalControl || _backendProbe?.Hw == null
                || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
                || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily)
            {
                return;
            }
            string? intent = L_Mechrevo.WpfP0.Services.WpfBackend.PerfBootIntentModeId;
            MechrevoLite.Mode.PerfModeDefinition? mode = intent == null
                ? null
                : L_Mechrevo.WpfP0.Services.WpfBackend.PerfFindMode(intent);
            if (mode == null || mode.IsCustom)
            {
                return;
            }
            int visual = mode.Kind switch
            {
                MechrevoLite.Mode.PerfModeKind.Turbo => 1,
                MechrevoLite.Mode.PerfModeKind.Silent => 2,
                _ => 0
            };
            bool readOk = L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryReadVisualMode(out int firmwareMode);
            if (readOk && firmwareMode == visual)
            {
                Logger.WriteLine("[perfmode] EC 直连启动：档位已一致（visual=" + visual + "）⇒ 不重发");
                return;
            }
            Logger.WriteError("[perfmode] EC 直连启动：按记忆补发档位 visual=" + visual
                + "（固件回读=" + (readOk ? firmwareMode.ToString() : "读不到") + "）");
            // 走完整切档路径（不是只写 EC 档位字节）：电源方案/参数/超频跟随一起到位。
            await SwitchModeAsync(visual).ConfigureAwait(true);
            await Task.Delay(600).ConfigureAwait(true);
            if (L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryReadVisualMode(out int after))
            {
                Logger.WriteError("[perfmode] EC 直连启动：补发后固件回读=" + after
                    + (after == visual ? "（一致）" : "（仍不一致）"));
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[perfmode] EC 直连启动补发档位失败（已吞掉）：" + ex.Message);
        }
        finally
        {
            // ⭐ 开机就是电池 + 设置里禁止离电用狂暴/自定义 ⇒ 收口到静音（GCU 模式内部会自己跳过）。
            await EnforceEcBatteryModeLockAsync("EC 直连启动");
        }
    }

    private async Task RestorePerfModeOnStartupAsync()
    {
        if (_perfRestoreStarted)
        {
            return;
        }
        _perfRestoreStarted = true;
        try
        {
            if (MechrevoLite.Mode.PerfModeService.Instance == null)
            {
                // 服务没建就先建：档位重放/自定义档还原都依赖它。
                try
                {
                    L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerfModeService();
                }
                catch
                {
                }
            }
            MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
            if (perf != null)
            {
                // ⭐ 抢在 Reconcile 之前：此刻 perf_active 还是关机前的那份软件记忆，
                //    EC 直连「关机前在自定义就帮忙切回去」直接读它即可，不需要另存快照。
                // GCU 装没装先在界面上问一次（导入 GCU 或改用 EC），结果会写进配置，下面的重放按它走。
                await AskGcuOrEcOnStartupAsync(askOnce: true).ConfigureAwait(true);
                // 先把历史上被写成固件槽的内置档清回内置默认，再按记忆重放：顺序反过来会把刚重放的参数清掉。
                Normalize30BuiltInProfiles();
                // 内置档在 40 系及以后不走固件槽：清掉旧配置里残留的功耗 / 温度墙字段（风扇曲线保留）。
                MechrevoLite.Mode.ModeSettings.StripBuiltInSlotFieldsOnce();
                await RestoreEcLocalCustomOnStartupAsync().ConfigureAwait(true);
                // ⭐ 也要抢在 Reconcile 之前：对账会按固件回读改写 perf_active，
                //    档位意图单独存在 perf_boot_intent，固件回默认档时按它补发一次。
                await perf.ReplayBootIntentOnStartupAsync().ConfigureAwait(true);
                // GCU 离线时档位命令走不了服务层，用 EC 通道按同一份意图补一次（一致则跳过）。
                await RestoreEcBootModeOnStartupAsync().ConfigureAwait(true);
                await perf.ReconcileForStartupAsync().ConfigureAwait(true);
                await perf.ReplayLocalProfileOnStartupAsync().ConfigureAwait(true);
                try
                {
                    perf.ApplyApuAntiDegradeOnStartup();
                }
                catch
                {
                }
            }
            // 上次切换中途退出（保底未完成）时，这次开机先补一次保底拉回；放到后台跑，别卡启动。
            string gpuRescueDetail = "";
            bool gpuRescued = await Task.Run(() =>
                L_Mechrevo.WpfP0.Services.WpfBackend.IgpuRetryPendingRescueOnStartup(out gpuRescueDetail));
            if (gpuRescued)
            {
                Logger.WriteError("[acpi-igpu] 开机保底拉回：" + gpuRescueDetail);
            }
            await RestoreGpuOverclockOnStartupAsync().ConfigureAwait(true);
            L_Mechrevo.WpfP0.Services.WpfBackend.GcuLogCurrentState("启动");
        }
        catch
        {
        }
        finally
        {
            Dispatcher.BeginInvoke(new Action(RefreshFromBackend));
        }
    }

    /// <summary>5 个模式按钮（50 系双狂暴 / NUC 极致狂暴）时缩小内边距，避免最后“自定义”被卡片边缘裁切。</summary>
    private void ApplyModeSegmentDensity()
    {
        int visible = 0;
        foreach (object child in ModeGrid.Children)
        {
            if (child is ToggleButton { Visibility: Visibility.Visible }) visible++;
        }
        bool dense = visible >= 5;
        bool hasSilentTurbo = SilentTurboModeButton != null
            && SilentTurboModeButton.Visibility == Visibility.Visible;
        // 小窗口性能模式按钮始终等宽：三/四/五模式都按可见按钮数均分。
        if (ModeGrid.UseContentWidths)
        {
            ModeGrid.UseContentWidths = false;
            ModeGrid.InvalidateMeasure();
        }
        foreach (object child in ModeGrid.Children)
        {
            if (child is not ToggleButton button) continue;
            bool longTurboLabel = dense && hasSilentTurbo
                && (ReferenceEquals(button, SilentTurboModeButton) || ReferenceEquals(button, TurboModeButton));
            // 只有「静音狂暴 + 高能狂暴」这类 5 键机型才收字号/间距；
            // NUC 极致狂暴等其它 5 键布局保持原来的 14px / 6px，不受本次改动影响。
            button.Padding = longTurboLabel
                ? new Thickness(4, 8, 4, 8)
                : (dense ? new Thickness(hasSilentTurbo ? 5 : 6, 8, hasSilentTurbo ? 5 : 6, 8)
                         : new Thickness(10, 8, 10, 8));
            button.FontSize = longTurboLabel ? 12 : (hasSilentTurbo && dense ? 13 : 14);
        }
        ModeGrid.Margin = dense ? new Thickness(0, 2, 0, 0) : new Thickness(0, 2, 0, 0);
    }

    private void RefreshModeHighlights()
    {
        foreach (object child in ModeGrid.Children)
        {
            if (child is ToggleButton button && button.IsChecked == true)
            {
                UpdateModeBorders(button);
                return;
            }
        }
        ClearSegmentBorders(ModeGrid);
    }

    /// <summary>
    /// 离电档位收口条件：设置里「允许离电使用狂暴/自定义模式」关闭 + EC 直连 + 当前吃电池。
    /// <para>⛔ 与 GCU 支持无关 —— 要求「GCU 没置灰也置灰」；但 GCU 模式本身不参与离电切档。</para>
    /// </summary>
    private bool PerfBatteryLockActive
    {
        get
        {
            try
            {
                return !AppConfig.Is("perf_allow_on_battery") && IsEcModeActive && !PowerLineOnlineNow;
            }
            catch
            {
                return false;
            }
        }
    }

    private static bool PowerLineOnlineNow
    {
        get
        {
            try
            {
                return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
                    == System.Windows.Forms.PowerLineStatus.Online;
            }
            catch
            {
                // 读不到电源状态就按插电处理：⛔ 不要因为一次读取失败把狂暴/自定义锁死。
                return true;
            }
        }
    }

    /// <summary>按收口条件刷新狂暴/自定义（含 50 系静音狂暴）的灰态；⛔ 纯界面状态，不下发任何硬件命令。</summary>
    private void ApplyPerfBatteryLock()
    {
        bool locked = PerfBatteryLockActive;
        ApplyModeButtonLock(TurboModeButton, locked);
        ApplyModeButtonLock(CustomModeButton, locked,
            WpfStrings.L("右键直接打开自定义窗口", "Right-click to open the custom window"));
        ApplyModeButtonLock(SilentTurboModeButton, locked);
    }

    private static void ApplyModeButtonLock(ToggleButton? button, bool locked, string? idleToolTip = null)
    {
        if (button == null)
        {
            return;
        }
        button.IsEnabled = !locked;
        button.Opacity = locked ? 0.45 : 1.0;
        // 解锁时不要清成 null：自定义按钮平时要带"右键直接打开自定义窗口"的提示，
        // 这里清空会把那条提示一起抹掉（这个方法是随判据反复刷新的）。
        button.ToolTip = locked
            ? WpfStrings.L("已关闭：设置里「允许离电使用狂暴/自定义模式」", "Disabled: allow Turbo/Custom on battery is off")
            : idleToolTip;
    }

    /// <summary>
    /// 离电档位收口：设置禁止离电用狂暴/自定义时，电池下不允许停在狂暴/自定义，一律切静音。
    /// <para>⛔ GCU 模式不干预（那边有自己的档位来源），只在 EC 直连时收口；切档不写「电源来源档位记忆」，
    /// 插电后仍能按记忆回到狂暴/自定义。</para>
    /// </summary>
    private async Task EnforceEcBatteryModeLockAsync(string reason)
    {
        try
        {
            if (!PerfBatteryLockActive)
            {
                return;
            }
            if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected)
            {
                Logger.WriteLine("[perf-battery] GCU 模式 ⇒ 不干预离电切档（" + reason + "）");
                return;
            }
            int current = L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryReadVisualMode(out int visual) ? visual : -1;
            if (current != 1 && current != 3)
            {
                return;
            }
            Logger.WriteError("[perf-battery] 离电且设置禁止狂暴/自定义（当前档=" + current + " · " + reason + "）⇒ 切静音");
            ApplyPerfBatteryLock();
            await SwitchModeAsync(2);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[perf-battery] 离电档位收口失败（已吞掉）：" + ex.GetType().Name);
        }
    }

    private int _refreshHighHz;
    private readonly List<ToggleButton> _miniRefreshButtons = new();
    private string _miniRefreshRateSignature = "";

    private void SyncRefreshRateState()
    {
        try
        {
            var snapshot = ReadRefreshRateState();
            RenderRefreshRateState(snapshot.Current, snapshot.Rates);
        }
        catch
        {
        }
    }

    private static (int Current, int[] Rates) ReadRefreshRateState()
    {
        int min = ScreenControl.MIN_RATE > 0 ? ScreenControl.MIN_RATE : 60;
        // 23.5.1 判据：直接查询当前活动显示设备（内屏或外接屏）。
        int current = ScreenNative.GetRefreshRate(null);
        IReadOnlyList<int> rates = ScreenNative.GetAvailableRefreshRates(null, allowCurrentDeviceFallback: true);
        List<int> list = rates.Where(r => r >= min).Distinct().OrderBy(r => r).ToList();
        if (list.Count == 0)
        {
            list.Add(min);
            if (current > min) list.Add(current);
            list = list.Distinct().OrderBy(r => r).ToList();
        }
        return (current, list.ToArray());
    }

    private void RenderRefreshRateState(int current, int[] rates)
    {
        AutoRefreshSwitch.IsChecked = AppConfig.Is("screen_auto");
        int max = rates[^1];
        _refreshHighHz = max;
        string signature = string.Join(",", rates);
        if (!string.Equals(signature, _miniRefreshRateSignature, StringComparison.Ordinal))
        {
            _miniRefreshRateSignature = signature;
            RebuildMiniRefreshButtons(rates);
        }
        SelectMiniRefreshButton(current > 0 ? current : max);
    }

    private void RebuildMiniRefreshButtons(IReadOnlyList<int> rates)
    {
        if (RefreshRatePanel == null)
        {
            return;
        }
        RefreshRatePanel.Children.Clear();
        _miniRefreshButtons.Clear();
        int count = Math.Max(1, rates.Count);
        foreach (int hz in rates)
        {
            ToggleButton button = new()
            {
                Content = hz + "Hz",
                Tag = hz.ToString(),
                Style = (Style)FindResource("RefreshSegment"),
                Margin = new Thickness(count > 1 ? 2 : 0, 0, count > 1 ? 2 : 0, 0)
            };
            button.Click += RefreshRate_Click;
            RefreshRatePanel.Children.Add(button);
            _miniRefreshButtons.Add(button);
        }
    }

    private void SelectMiniRefreshButton(int hz)
    {
        ToggleButton? selected = null;
        foreach (ToggleButton button in _miniRefreshButtons)
        {
            int rate = int.TryParse(button.Tag as string, out int parsed) ? parsed : -1;
            bool on = rate > 0 && Math.Abs(rate - hz) <= 2;
            button.IsChecked = on;
            if (on) selected = button;
        }
        HighlightMiniRefresh();
        if (selected != null)
        {
            HighlightSegment(selected);
        }
    }

    private void HighlightMiniRefresh()
    {
        ToggleButton? selected = _miniRefreshButtons.FirstOrDefault(b => b.IsChecked == true);
        if (selected != null)
        {
            HighlightSegment(selected);
        }
    }

    private void UpdateGpuButtons(int mode, bool pending)
    {
        ToggleButton[] buttons = { GpuEcoButton, GpuHybridButton, GpuDirectButton };
        for (int i = 0; i < buttons.Length; i++)
        {
            buttons[i].IsChecked = i == mode;
        }
        if (mode >= 0 && mode < buttons.Length)
        {
            HighlightSegment(buttons[mode], pending ? Color.FromRgb(250, 204, 21) : null);
            if (pending)
            {
                buttons[mode].Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x2C, 0x00));
            }
        }
        else if (buttons[0].Parent is Panel panel)
        {
            ClearSegmentBorders(panel);
        }
        GpuPendingText.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool _igpuSavingBusy;
    private ToggleButton? SilentTurboModeButton;
    private Grid? IgpuSavingPreviewRow;
    private TextBlock? _igpuSavingLabel;
    private ToggleButton? IgpuSavingOffPreview;
    private ToggleButton? IgpuSavingOnPreview;
    private ToggleButton? IgpuSavingAutoPreview;
    private TextBlock? IgpuSavingPreviewStatus;

    private async void IgpuSavingPreview_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton button && button.Tag is string mode)
        {
            await SwitchIgpuSavingAsync(mode);
        }
    }

    private void BuildIgpuSavingRow()
    {
        if (IgpuSavingHost == null || IgpuSavingPreviewRow != null)
        {
            return;
        }
        Grid row = new() { Margin = new Thickness(0, 4, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock label = new()
        {
            Text = WpfStrings.OriginalStyleWindow_Text_14,
            Style = (Style)FindResource("RowLabel"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0)
        };
        _igpuSavingLabel = label;
        row.Children.Add(label);
        StackPanel buttons = new() { Orientation = Orientation.Horizontal };
        Grid.SetColumn(buttons, 1);
        ToggleButton CreateButton(string content, string tag, string? width = "76")
        {
            ToggleButton button = new()
            {
                Content = content,
                Tag = tag,
                Style = (Style)FindResource("GpuSegment"),
                Width = 76,
                Margin = new Thickness(0, 0, 6, 0)
            };
            button.Click += IgpuSavingPreview_Click;
            buttons.Children.Add(button);
            return button;
        }
        IgpuSavingOffPreview = CreateButton(WpfStrings.OriginalStyleWindow_Content_5, "OFF");
        IgpuSavingOnPreview = CreateButton(WpfStrings.IgpuSavingOnPreview_Content, "ON");
        IgpuSavingAutoPreview = CreateButton(WpfStrings.OriginalStyleWindow_Content_6, "AUTO");
        IgpuSavingAutoPreview.IsChecked = true;
        IgpuSavingAutoPreview.Margin = new Thickness(0);
        row.Children.Add(buttons);
        IgpuSavingPreviewStatus = new TextBlock
        {
            Text = WpfStrings.IgpuSavingPreviewStatus_Text,
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(IgpuSavingPreviewStatus, 2);
        row.Children.Add(IgpuSavingPreviewStatus);
        IgpuSavingPreviewRow = row;
        IgpuSavingHost.Children.Clear();
        IgpuSavingHost.Children.Add(row);
    }

    private void VisualiseIgpuSaving()
    {
        var hardware = _backendProbe?.Hw;
        if (hardware == null)
        {
            return;
        }
        ApplyIgpuVisual(new IgpuVisualSnapshot(
            _backendProbe?.CurrentGpuMode ?? hardware.GpuMode,
            L_Mechrevo.WpfP0.Services.WpfBackend.SupportsGpuHotSwap,
            _backendProbe?.HasPendingGpuRestart == true,
            MechrevoLite.AppConfig.Get("acpi_igpu_auto", 0) != 0 ? 3 : L_Mechrevo.WpfP0.Services.WpfBackend.IgpuOnlySaveMode,
            L_Mechrevo.WpfP0.Services.WpfBackend.IgpuSwitchSupported));
    }

    /// <summary>核显省电行：只用快照渲染，硬件读取一律在后台完成。</summary>
    private void ApplyIgpuVisual(IgpuVisualSnapshot snapshot)
    {
        bool igpuSavingVisible = (snapshot.HotSwap
            && snapshot.GpuMode == 1
            && !snapshot.PendingRestart) || UiQaShowAll.Enabled;
        if (igpuSavingVisible && IgpuSavingPreviewRow == null)
        {
            BuildIgpuSavingRow();
        }
        if (IgpuSavingPreviewRow == null)
        {
            return;
        }
        IgpuSavingPreviewRow.Visibility = igpuSavingVisible ? Visibility.Visible : Visibility.Collapsed;
        if (_igpuSavingLabel != null)
        {
            _igpuSavingLabel.Text = snapshot.SwitchSupported
                ? "核显省电（热切）" : "静默独显";
        }
        int mode = snapshot.SaveMode;
        if (IgpuSavingOffPreview != null) IgpuSavingOffPreview.IsChecked = mode == 1;
        if (IgpuSavingOnPreview != null) IgpuSavingOnPreview.IsChecked = mode == 0;
        if (IgpuSavingAutoPreview != null) IgpuSavingAutoPreview.IsChecked = mode == 3;
        if (IgpuSavingPreviewStatus != null)
        {
            IgpuSavingPreviewStatus.Text = _igpuSavingBusy
                ? WpfStrings.SwitchingEllipsis
                : mode switch { 0 => WpfStrings.IgpuSavingCurrentOn, 1 => WpfStrings.IgpuSavingCurrentOff, 3 => WpfStrings.IgpuSavingCurrentAuto, _ => WpfStrings.IgpuSavingCurrentUnknown };
        }
    }

    /// <summary>
    /// 心跳里按 4 秒节流触发：显卡模式/核显省电状态的读取（ACPI/WMI，单次 0.2~0.3 秒）放后台线程，
    /// 读完再回界面渲染——原来放在界面线程上，每 4 秒就会卡一次。
    /// </summary>
    private void QueueIgpuVisualRefresh()
    {
        if (Interlocked.Exchange(ref _igpuVisualRefreshBusy, 1) != 0)
        {
            return;
        }
        Task.Run(() =>
        {
            IgpuVisualSnapshot? snapshot = null;
            try
            {
                var probe = _backendProbe;
                var hardware = probe?.Hw;
                if (hardware != null)
                {
                    snapshot = new IgpuVisualSnapshot(
                        probe?.CurrentGpuMode ?? hardware.GpuMode,
                        L_Mechrevo.WpfP0.Services.WpfBackend.SupportsGpuHotSwap,
                        probe?.HasPendingGpuRestart == true,
                        // 本地静默通道按设备实际状态显示，不看保存的记忆。
                        MechrevoLite.AppConfig.Get("acpi_igpu_auto", 0) != 0
                            ? 3
                            : (L_Mechrevo.WpfP0.Services.WpfBackend.IgpuLocalSilenceAvailable
                                ? (L_Mechrevo.WpfP0.Services.WpfBackend.IgpuSilenceActive ? 0 : 1)
                                : L_Mechrevo.WpfP0.Services.WpfBackend.IgpuOnlySaveMode),
                        L_Mechrevo.WpfP0.Services.WpfBackend.IgpuSwitchSupported);
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _igpuVisualRefreshBusy, 0);
            }
            if (snapshot is { } value)
            {
                Dispatcher.BeginInvoke(new Action(() => ApplyIgpuVisual(value)));
            }
        });
    }

    private static Task<IReadOnlyList<DgpuApplication>?> ReadActiveDgpuApplicationsAsync() =>
        Task.Run<IReadOnlyList<DgpuApplication>?>(() =>
            NvidiaGpuControl.TryGetActiveDgpuApplications(out var applications) ? applications : null);

    private async Task<bool> TryForceIgpuSavingAsync(string mode, bool occupancyAlreadyConfirmed)
    {
        var service = L_Mechrevo.WpfP0.Services.WpfBackend.Service;
        if (service == null)
        {
            return false;
        }
        var applications = await ReadActiveDgpuApplicationsAsync();
        if (applications == null)
        {
            MessageBox.Show(WpfStrings.IgpuListReadFailed, WpfStrings.OriginalStyleWindow_Text_14,
                MessageBoxButton.OK, MessageBoxImage.Exclamation);
            return false;
        }
        IReadOnlyList<DgpuApplication> closable = DgpuApplicationSafety.FilterClosable(
            applications, Environment.ProcessId, System.Diagnostics.Process.GetCurrentProcess().SessionId);
        DisplayRouteSnapshot display = await WmiDisplayRouteProbe.ProbeAsync();
        GpuScenarioVerdict verdict = GpuScenarioGuard.Evaluate(display, occupancySnapshotAvailable: true,
            occupied: closable.Count > 0, forceConfirmed: false, userOverrideDgpuOwnsDisplay: false);
        if (verdict.Refused)
        {
            string reason = verdict.RefusalReason switch
            {
                "dgpu-owns-only-active-display" => WpfStrings.IgpuBlockOnlyDgpu,
                "occupancy-snapshot-unavailable" => WpfStrings.IgpuBlockSnapshotUnavailable,
                "display-route-unavailable" => WpfStrings.IgpuBlockRouteUnavailable,
                _ => WpfStrings.IgpuBlockSafetyFailed
            };
            MessageBox.Show(reason, WpfStrings.MainWindow_xaml_Text_14, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        if (!verdict.NeedsForceConfirmation || closable.Count == 0)
        {
            return false;
        }
        if (!occupancyAlreadyConfirmed)
        {
            string names = string.Join("\n", closable.Select(static app => app.ProcessName));
            string body = verdict.DgpuOwnsOnlyActiveDisplay
                ? WpfStrings.IgpuWarningDgpuOnlyPrefix + names
                : WpfStrings.IgpuWarningOccupiedPrefix + names;
            if (MessageBox.Show(body, WpfStrings.MainWindow_xaml_Text_14, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            {
                return false;
            }
        }
        bool displayOverride = false;
        if (verdict.DgpuOwnsOnlyActiveDisplay)
        {
            if (MessageBox.Show(WpfStrings.IgpuForceConfirm, WpfStrings.OriginalStyleWindow_Text_14,
                MessageBoxButton.YesNo, MessageBoxImage.Stop) != MessageBoxResult.Yes)
            {
                return false;
            }
            displayOverride = true;
        }
        GpuScenarioVerdict confirmedVerdict = GpuScenarioGuard.Evaluate(display,
            occupancySnapshotAvailable: true, occupied: true, forceConfirmed: true,
            userOverrideDgpuOwnsDisplay: displayOverride);
        if (confirmedVerdict.Refused || !confirmedVerdict.ForceAllowed)
        {
            return false;
        }
        GpuForceKillPlan plan = DgpuForceKillPlanBuilder.TryPlan(closable, Environment.ProcessId,
            System.Diagnostics.Process.GetCurrentProcess().SessionId, forceConfirmed: true, ReadProcessImagePath);
        if (plan.Refused || plan.SafeToKill.Count == 0)
        {
            MessageBox.Show(WpfStrings.IgpuNoSafeProcesses, WpfStrings.OriginalStyleWindow_Text_14,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        string safeNames = string.Join("\n", plan.SafeToKill.Select(static app => app.ProcessName));
        if (MessageBox.Show(WpfStrings.IgpuKillListPrefix + safeNames + WpfStrings.ContinuePromptSuffix, WpfStrings.OriginalStyleWindow_Text_14,
            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return false;
        }
        (bool clean, string message) = await ElevatedProcessKiller.KillWithElevationAsync(plan.SafeToKill);
        if (!clean)
        {
            MessageBox.Show(WpfStrings.IgpuKillFailedPrefix + message, WpfStrings.OriginalStyleWindow_Text_14, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        return await service.SetIGpuOnlySaveMode(mode);
    }

    private static string? ReadProcessImagePath(DgpuApplication application)
    {
        try
        {
            using System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(application.ProcessId);
            return process.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    private async Task SwitchAcpiIgpuSavingAsync(string mode)
    {
        if (_igpuSavingBusy)
        {
            return;
        }
        bool autoMode = string.Equals(mode, "AUTO", StringComparison.OrdinalIgnoreCase);
        bool on;
        if (string.Equals(mode, "ON", StringComparison.OrdinalIgnoreCase)) on = true;
        else if (string.Equals(mode, "OFF", StringComparison.OrdinalIgnoreCase)) on = false;
        else if (autoMode)
        {
            // 与自动切换一致：电池供电且没有外接显示器时切核显；插电或接显示器时恢复独显。
            bool acOnline = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
                == System.Windows.Forms.PowerLineStatus.Online;
            bool externalMonitor = System.Windows.Forms.Screen.AllScreens.Length > 1;
            on = !acOnline && !externalMonitor;
        }
        else
        {
            StatusText.Text = "EC 模式只支持开/关/自动";
            return;
        }
        _igpuSavingBusy = true;
        VisualiseIgpuSaving();
        try
        {
            var applications = on ? await ReadActiveDgpuApplicationsAsync() : null;
            if (applications != null)
            {
                var closable = MechrevoLite.Gpu.DgpuApplicationSafety.FilterClosable(
                    applications, Environment.ProcessId, System.Diagnostics.Process.GetCurrentProcess().SessionId);
                if (closable.Count > 0)
                {
                    string names = string.Join("\n", closable.Select(static app => app.ProcessName));
                    IgpuSilenceChoiceWindow choiceWindow = new(names) { Owner = this };
                    choiceWindow.ShowDialog();
                    if (choiceWindow.Result == IgpuSilenceChoice.Cancel)
                    {
                        StatusText.Text = "已取消：未开启核显省电";
                        return;
                    }
                    if (choiceWindow.Result == IgpuSilenceChoice.KillOccupants)
                    {
                        L_Mechrevo.WpfP0.Services.WpfBackend.IgpuKillClosableOccupants(out _);
                        await Task.Delay(500);
                    }
                }
            }
            string detail = "";
            bool rolledBack = false;
            bool ok = await Task.Run(() =>
                L_Mechrevo.WpfP0.Services.WpfBackend.IgpuTrySetOnly(on, stopDisplayContainer: true, out detail, out rolledBack));
            if (ok)
            {
                L_Mechrevo.WpfP0.Services.WpfBackend.SetAcpiIgpuOnlyState(on);
                MechrevoLite.AppConfig.Set("acpi_igpu_auto", autoMode ? 1 : 0);
                MechrevoLite.AppConfig.Flush();
                StatusText.Text = autoMode ? "核显省电自动模式已启用" : (on ? "核显省电已开启" : "独显已恢复");
            }
            else if (on)
            {
                // 开启失败：硬件层已尽力回滚；回滚没确认就明确提示重启。
                StatusText.Text = rolledBack
                    ? "核显省电开启失败，已保底回滚独显：" + detail
                    : "核显省电开启失败，独显可能未恢复，请重启电脑：" + detail;
            }
            else
            {
                // 关（恢复独显）失败：再补一次保底拉回，不把机器留在禁用状态。
                string rescueDetail = "";
                bool rescued = await Task.Run(() =>
                {
                    bool okRescue = L_Mechrevo.WpfP0.Services.WpfBackend.IgpuRescueDgpu(out string d);
                    rescueDetail = d;
                    return okRescue;
                });
                if (rescued)
                {
                    L_Mechrevo.WpfP0.Services.WpfBackend.SetAcpiIgpuOnlyState(false);
                    MechrevoLite.AppConfig.Set("acpi_igpu_auto", 0);
                    MechrevoLite.AppConfig.Flush();
                }
                StatusText.Text = rescued
                    ? "独显已恢复（保底拉回）：" + rescueDetail
                    : "独显恢复失败：" + detail + " · " + rescueDetail + " · 请重启电脑恢复";
            }
            VisualiseIgpuSaving();
        }
        finally
        {
            _igpuSavingBusy = false;
        }
    }

    private async Task SwitchIgpuSavingAsync(string mode)
    {
        if (_igpuSavingBusy)
        {
            return;
        }
        var service = _backendProbe?.Service;
        var hardware = _backendProbe?.Hw;
        int currentGpuModeForSaving = _backendProbe?.CurrentGpuMode ?? hardware?.GpuMode ?? -1;
        if (currentGpuModeForSaving != 1)
        {
            StatusText.Text = WpfStrings.L("核显省电仅混合模式可用", "iGPU saving is only available in hybrid mode");
            return;
        }
        if (hardware != null
            && L_Mechrevo.WpfP0.Services.WpfBackend.IgpuLocalSilenceAvailable
            && (!L_Mechrevo.WpfP0.Services.WpfBackend.SupportsGpuHotSwap
                // EC 模式可在 GCU 未连接时走本地静音/GPU 切换。
                || service == null
                || (IsEcModeActive && !hardware.IsGcuConnected)
                || L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration != MechrevoLite.Gpu.DgpuGenerationKind.Gen50))
        {
            await SwitchAcpiIgpuSavingAsync(mode);
            return;
        }
        if (service == null || hardware == null || !L_Mechrevo.WpfP0.Services.WpfBackend.MachineConnected || !L_Mechrevo.WpfP0.Services.WpfBackend.SupportsGpuHotSwap)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_31;
            return;
        }
        int target = mode switch { "ON" => 0, "OFF" => 1, "AUTO" => 3, _ => -1 };
        if (target < 0)
        {
            return;
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.IgpuOnlySaveMode == target)
        {
            VisualiseIgpuSaving();
            return;
        }
        _igpuSavingBusy = true;
        VisualiseIgpuSaving();
        int previous = L_Mechrevo.WpfP0.Services.WpfBackend.IgpuOnlySaveMode;
        bool occupancyConfirmed = false;
        try
        {
            var applications = await ReadActiveDgpuApplicationsAsync();
            if (applications != null)
            {
                IReadOnlyList<DgpuApplication> closable = DgpuApplicationSafety.FilterClosable(
                    applications, Environment.ProcessId, System.Diagnostics.Process.GetCurrentProcess().SessionId);
                if (closable.Count > 0)
                {
                    string names = string.Join("\n", closable.Select(static app => app.ProcessName));
                    if (MessageBox.Show(WpfStrings.IgpuOccupiedPrefix + names +
                        WpfStrings.IgpuConfirmContinueSuffix,
                        WpfStrings.OriginalStyleWindow_Text_14, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    {
                        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_32;
                        return;
                    }
                    occupancyConfirmed = true;
                }
            }
            bool ok = await service.SetIGpuOnlySaveMode(mode);
            await service.RecheckIgpuOnlySaveModeAsync();
            VisualiseIgpuSaving();
            if (ok)
            {
                StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_33 + IgpuSavingPreviewStatus.Text;
                return;
            }
            bool forced = await TryForceIgpuSavingAsync(mode, occupancyConfirmed);
            if (forced)
            {
                await service.RecheckIgpuOnlySaveModeAsync();
                VisualiseIgpuSaving();
                StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_34;
                return;
            }
            if (previous != -1)
            {
                string previousMode = previous switch { 0 => "ON", 1 => "OFF", 3 => "AUTO", _ => "OFF" };
                await service.SetIGpuOnlySaveMode(previousMode);
                await service.RecheckIgpuOnlySaveModeAsync();
                VisualiseIgpuSaving();
            }
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_35;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_36 + ex.Message;
            VisualiseIgpuSaving();
        }
        finally
        {
            _igpuSavingBusy = false;
            VisualiseIgpuSaving();
        }
    }

    private async void GpuMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button || button.Tag is not string text || _backendProbe == null)
        {
            return;
        }
        int mode = int.Parse(text);
        bool gcuEcGpuExperiment = IsEcLocalRoute
            && _backendProbe.Hw != null
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily;
        bool localColdGpu = !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected
            && L_Mechrevo.WpfP0.Services.WpfBackend.UefiMuxVariablePresent;
        if (!gcuEcGpuExperiment && !localColdGpu
            && !(_services?.Gpu.CanSwitch(mode) ?? _backendProbe.CanSwitchGpuMode(mode)))
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_37;
            RefreshFromBackend();
            return;
        }
        string modeName = button.Content?.ToString() ?? (WpfStrings.ModeNamePrefix + mode);
        // 当前已经是目标显卡模式：不再弹「切换并重启」确认框，直接回显当前态。
        int currentGpuMode = _services?.Gpu.CurrentMode ?? _backendProbe.CurrentGpuMode;
        if (currentGpuMode == mode)
        {
            if (_services != null) { _services.Gpu.ClearRestartPending(); } else { _backendProbe.ClearGpuRestartPending(); }
            StatusText.Text = WpfStrings.CurrentPrefix + modeName;
            RefreshFromBackend();
            return;
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsUmi || gcuEcGpuExperiment || localColdGpu)
        {
            await SwitchUmiGpuColdAsync(mode, button);
            return;
        }
        if (_backendProbe.IsBaolongda)
        {
            if (mode == 0)
            {
                StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_38;
                RefreshFromBackend();
                return;
            }
            if ((_services?.Gpu.CurrentMode ?? _backendProbe.CurrentGpuMode) == mode)
            {
                if (_services != null) { _services.Gpu.ClearRestartPending(); } else { _backendProbe.ClearGpuRestartPending(); }
                RefreshFromBackend();
                return;
            }
            bool confirmed;
            bool bdOk = _services != null
                ? _services.Gpu.SwitchOnBaolongda(mode, out confirmed).Ok
                : _backendProbe.SwitchGpuModeBaolongda(mode, out confirmed);
            if (bdOk)
            {
                if (_services != null) { _services.Gpu.MarkRestartPending(mode); } else { _backendProbe.MarkGpuRestartPending(mode); }
                StatusText.Text = confirmed ? WpfStrings.GpuTargetModeRestart : WpfStrings.GpuSwitchUnconfirmed;
            }
            else
            {
                StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_39;
            }
            RefreshFromBackend();
            return;
        }
        if (!_backendProbe.IsBaolongda)
        {
            // 对话框打开期间冻结 GPU 按钮刷新，否则 2s 后端 tick 会把刚点的按钮弹回当前模式。
            _gpuPromptOpen = true;
            foreach (ToggleButton item in new[] { GpuEcoButton, GpuHybridButton, GpuDirectButton })
            {
                item.IsChecked = ReferenceEquals(item, button);
            }
            HighlightSegment(button);
            GpuRestartPromptWindow prompt = new GpuRestartPromptWindow(modeName) { Owner = this };
            try
            {
                prompt.ShowDialog();
            }
            finally
            {
                _gpuPromptOpen = false;
            }
            if (prompt.Result == GpuPromptResult.Cancel)
            {
                RefreshFromBackend();
                return;
            }
            if (prompt.Result == GpuPromptResult.SwitchAndRestart)
            {
                bool restartOk = _services != null
                    ? (await DashboardCommands.RequestGpuRestartAsync(mode)).Ok
                    : await _backendProbe.RequestGpuModeRestartAsync(mode);
                if (restartOk)
                {
                    if (_services != null) { _services.Gpu.MarkRestartPending(mode); } else { _backendProbe.MarkGpuRestartPending(mode); }
                    StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_40;
                    // 立刻显示黄色待重启态；后续后端刷新会按 pending 保持。
                    UpdateGpuButtons(mode, pending: true);
                }
                else
                {
                    StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_41;
                }
                RefreshFromBackend();
                return;
            }
        }
        foreach (ToggleButton item in new[] { GpuEcoButton, GpuHybridButton, GpuDirectButton })
        {
            item.IsChecked = ReferenceEquals(item, button);
        }
        HighlightSegment(button);
        bool ok = _services != null
            ? (await DashboardCommands.SetGpuModeAsync(mode)).Ok
            : await _backendProbe.SwitchGpuModeAsync(mode);
        if (_services != null) { await _services.Gpu.RefreshAsync(); } else { await _backendProbe.RefreshGpuModeAsync(); }
        int current = _backendProbe.CurrentGpuMode;
        // 切到核显(0)/独显直连(2) 都需要重启；回读可能已经是目标值，不能拿它当判据。
        if (ok && mode != 1)
        {
            if (_services != null) { _services.Gpu.MarkRestartPending(mode); } else { _backendProbe.MarkGpuRestartPending(mode); }
            UpdateGpuButtons(mode, pending: true);
        }
        else if (ok)
        {
            if (_services != null) { _services.Gpu.ClearRestartPending(); } else { _backendProbe.ClearGpuRestartPending(); }
        }
        StatusText.Text = ok ? WpfStrings.GpuModeSentRestart : WpfStrings.GpuModeFailed;
        RefreshFromBackend();
    }

    private async Task SwitchUmiGpuColdAsync(int mode, ToggleButton button)
    {
        if (_backendProbe == null || mode < 0 || mode > 2)
        {
            return;
        }
        if (mode == 0 && L_Mechrevo.WpfP0.Services.WpfBackend.CanOfferIgpuOnlyIfKnown != true)
        {
            StatusText.Text = "本机不支持纯核显模式";
            RefreshFromBackend();
            return;
        }
        string modeName = button.Content?.ToString() ?? (WpfStrings.ModeNamePrefix + mode);
        _gpuPromptOpen = true;
        foreach (ToggleButton item in new[] { GpuEcoButton, GpuHybridButton, GpuDirectButton })
        {
            item.IsChecked = ReferenceEquals(item, button);
        }
        HighlightSegment(button);
        GpuRestartPromptWindow prompt = new GpuRestartPromptWindow(modeName) { Owner = this };
        try
        {
            prompt.ShowDialog();
        }
        finally
        {
            _gpuPromptOpen = false;
        }
        if (prompt.Result == GpuPromptResult.Cancel)
        {
            RefreshFromBackend();
            return;
        }
        bool ok = L_Mechrevo.WpfP0.Services.WpfBackend.UefiWriteColdMode(mode, out string detail);
        Logger.WriteLine("[gpu-mux] 冷切换模式=" + mode + " " + (ok ? "OK" : "FAIL") + "：" + detail);
        if (!ok)
        {
            StatusText.Text = WpfStrings.L("UEFI 显卡模式写入失败：", "Failed to write UEFI GPU mode: ") + detail;
            RefreshFromBackend();
            return;
        }
        if (_services != null) { _services.Gpu.MarkRestartPending(mode); } else { _backendProbe.MarkGpuRestartPending(mode); }
        UpdateGpuButtons(mode, pending: true);
        if (prompt.Result == GpuPromptResult.SwitchAndRestart)
        {
            StatusText.Text = WpfStrings.L("已写入 NVRAM，即将重启切换显卡模式", "NVRAM written; restarting to switch GPU mode");
            try
            {
                Process.Start(new ProcessStartInfo("shutdown.exe", "/r /f /t 5")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                });
            }
            catch (Exception ex)
            {
                StatusText.Text = WpfStrings.L("NVRAM 已写入，但重启失败：", "NVRAM written, but restart failed: ") + ex.Message;
            }
        }
        else
        {
            StatusText.Text = WpfStrings.L("已写入 NVRAM，重启后切换显卡模式：", "NVRAM written; GPU mode will switch after restart: ") + detail;
        }
        RefreshFromBackend();
    }

    private async void BatteryMode_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button || button.Tag is not string text || _backendProbe == null)
        {
            return;
        }
        foreach (object child in ((Panel)button.Parent).Children)
        {
            if (child is ToggleButton other)
            {
                other.IsChecked = ReferenceEquals(other, button);
            }
        }
        HighlightSegment(button);
        int mode = int.Parse(text);
        LockBatteryMode(mode, "按钮");
        int percentForMode = mode switch { 0 => 100, 1 => 80, 2 => 60, _ => 80 };

        // 宝龙达三档：直接写充电上下限，并把文本框同步到实际阈值。
        // GCU 保持原来的固件三档逻辑（不在这里改阈值）。
        var modeHw = _backendProbe.Hw;
        bool modeBaolongda = modeHw?.UsesBaolongda == true;
        bool modeGcu = !modeBaolongda
            && modeHw?.IsGcuConnected == true
            && !IsXingyaoPlatform;
        bool modeLocalEc = !modeBaolongda
            && modeHw?.IsGcuConnected != true
            && modeHw?.IsNucUmiFamily != true
            && !IsXingyaoPlatform;
        // 步进三档方案：三档直接写 EC（只有这一条路，没有滑块也没有固件档位通道）。
        if (ChargeLimitUsesSteppedLevels)
        {
            bool steppedOk = MechrevoLite.Battery.BatteryControl.CaptureChargeLimitGesture()
                && MechrevoLite.Battery.BatteryControl.ApplyChargeLimitFromUserGesture(percentForMode);
            if (steppedOk)
            {
                WpfBackend.ClearActiveCustomPower();
                ApplyBatteryModeHighlight(mode);
                StatusText.Text = mode switch
                {
                    1 => "平衡模式：充电 80%",
                    2 => "健康模式：充电 60%",
                    _ => "长效模式：不限制充电"
                };
            }
            else
            {
                StatusText.Text = WpfStrings.BatteryModeFailed;
                RefreshFromBackend();
            }
            return;
        }
        if (modeBaolongda && _services != null)
        {
            bool enable = mode != 0;
            int low = mode switch { 1 => 75, 2 => 55, _ => 0 };
            int high = mode switch { 1 => 80, 2 => 60, _ => 100 };
            SetBatteryLimitTexts(low, high, enabled: enable);
            ServiceResult result = await Task.Run(() => enable
                ? DashboardCommands.EnableChargeLimitRaw(low, high)
                : DashboardCommands.DisableChargeLimitRaw());
            if (result.Ok)
            {
                if (enable)
                {
                    WpfBackend.SaveBatteryLimitRestore(true, low, high);
                }
                else
                {
                    WpfBackend.SaveBatteryLimitRestore(false, 0, 0);
                }
                ApplyBatteryModeHighlight(mode);
                StatusText.Text = mode switch
                {
                    1 => "平衡模式：充电 80%",
                    2 => "工作站模式：充电 60%",
                    _ => "长效模式：不限制充电"
                };
            }
            else
            {
                StatusText.Text = WpfStrings.BatteryModeFailed + " " + result.Detail;
                RefreshFromBackend();
            }
            return;
        }

        // 星耀三档：直接写 PMC2 的 T1/T2，并同步星耀自己的文本框。
        if (IsXingyaoPlatform)
        {
            bool enable = mode != 0;
            int low = mode switch { 1 => 75, 2 => 55, _ => 0 };
            int high = mode switch { 1 => 80, 2 => 60, _ => 100 };
            (bool xyOk, string xyDetail) = await Task.Run(() =>
            {
                bool applied = enable
                    ? L_Mechrevo.WpfP0.Services.WpfBackend.XingyaoApplyChargeLimit(true, low, high, out string d)
                    : L_Mechrevo.WpfP0.Services.WpfBackend.XingyaoRestoreChargeLimit(out d);
                return (applied, d);
            });
            if (xyOk)
            {
                _xingyaoChargeLoaded = true;
                _syncingBatteryLimit = true;
                try
                {
                    XingyaoChargeEnable.IsChecked = enable;
                    XingyaoChargeLowBox.Text = low.ToString();
                    XingyaoChargeHighBox.Text = high.ToString();
                }
                finally
                {
                    _syncingBatteryLimit = false;
                }
                XingyaoChargeStatus.Text = xyDetail;
                ApplyBatteryModeHighlight(mode);
                StatusText.Text = mode switch
                {
                    1 => "平衡模式：充电 80%",
                    2 => "工作站模式：充电 60%",
                    _ => "长效模式：不限制充电"
                };
            }
            else
            {
                XingyaoChargeStatus.Text = xyDetail;
                StatusText.Text = WpfStrings.BatteryModeFailed + " " + xyDetail;
                RefreshFromBackend();
            }
            Logger.WriteError("[xingyao-pmc2] " + xyDetail);
            return;
        }

        // 路径只由「无极限充」开关决定：
        //   ON  → 三档作为 EC 上限，走 EC 直写；
        //   OFF → 走原来的传统/GCU 路（GCU BatteryProtection / NUC 本地 / 其它后端）。
        if (ChargeSliderToggle.IsChecked == true)
        {
            bool sliderOk;
            if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily)
            {
                sliderOk = L_Mechrevo.WpfP0.Services.WpfBackend.NucSetBatteryPercent(percentForMode, out string nucDetail);
                Logger.WriteLine("[nuc-battery] 三档→EC 0x07B9 " + (sliderOk ? "OK" : "FAIL") + "：" + nucDetail);
            }
            else
            {
                sliderOk = MechrevoLite.Battery.BatteryControl.CaptureChargeLimitGesture()
                    && MechrevoLite.Battery.BatteryControl.ApplyChargeLimitFromUserGesture(percentForMode);
            }
            if (sliderOk)
            {
                _syncingBatteryLimit = true;
                BatteryLimitSlider.Value = Math.Clamp(percentForMode, 40, 100);
                _syncingBatteryLimit = false;
                if (modeGcu)
                {
                    // GCU 原逻辑不变，只把用户选中的三档记忆下来；
                    // 否则 SelectedModePercent 仍回退到旧的 80，长效档会被高亮成平衡。
                    MechrevoLite.Battery.BatteryControl.SetSelectedModePercent(percentForMode);
                }
                ApplyBatteryModeHighlight(mode);
                StatusText.Text = WpfStrings.BatteryModeSent;
            }
            else
            {
                StatusText.Text = WpfStrings.BatteryModeFailed;
                RefreshFromBackend();
            }
            Logger.WriteLine($"[charge-route] 无极限充=ON ⇒ mode={mode} 走 EC 路 ok={sliderOk}");
            return;
        }
        // GCU 路固定走 GCU 的 BatteryProtection（旧 LM 默认三档行为），
        // 不因 _services 存在就改走 DashboardCommands/EC 侧。
        bool modeEcThree = (modeGcu || modeLocalEc || IsEcLocalRoute)
            && !modeBaolongda
            && modeHw?.IsNucUmiFamily != true
            && !IsXingyaoPlatform
            && !L_Mechrevo.WpfP0.Services.WpfBackend.EcChargeLegacyBlocked;
        if (modeEcThree)
        {
            (bool gcuOk, string gcuDetail) = await Task.Run(() =>
            {
                bool applied = L_Mechrevo.WpfP0.Services.WpfBackend.EcSetChargeLimitOverride(percentForMode, out string detail);
                return (applied, detail);
            });
            if (gcuOk)
            {
                MechrevoLite.Battery.BatteryControl.SetSelectedModePercent(percentForMode);
                ApplyBatteryModeHighlight(mode);
                // 后端会按自己的档位再写回 EC：先让后端认这个档，再盯一段时间，被写回就重写。
                int reassertMode = L_Mechrevo.WpfP0.Services.WpfBackend.EcChargeModeBits(percentForMode);
            L_Mechrevo.WpfP0.Services.WpfBackend.BatteryAlignResult align =
                await L_Mechrevo.WpfP0.Services.WpfBackend.AlignBackendBatteryProtectionAsync(mode);
                L_Mechrevo.WpfP0.Services.WpfBackend.StartChargeModeWatch(reassertMode);
                string baseText = mode switch
                {
                    1 => "平衡模式：充电 80%",
                    2 => "工作站模式：充电 60%",
                    _ => "长效模式：不限制充电"
                };
            // 本机没有 GCU 通道时不是失败（档位已由 EC 写入），只有 GCU 在却发布失败才提示。
            StatusText.Text = align == L_Mechrevo.WpfP0.Services.WpfBackend.BatteryAlignResult.Failed
                ? baseText + "（后端未确认该档）" : baseText;
            }
            else
            {
                StatusText.Text = WpfStrings.BatteryModeFailed + " " + gcuDetail;
                RefreshFromBackend();
            }
            Logger.WriteError("[battery-gcu] mode=" + mode + " " + gcuDetail);
            return;
        }
        bool ok = modeGcu
            ? await _backendProbe.SetBatteryModeAsync(mode)
            : _services != null
                ? (await DashboardCommands.SetBatteryModeAsync(mode)).Ok
                : await _backendProbe.SetBatteryModeAsync(mode);
        if (ok && modeGcu)
        {
            MechrevoLite.Battery.BatteryControl.SetSelectedModePercent(percentForMode);
        }
        StatusText.Text = ok ? WpfStrings.BatteryModeSent : WpfStrings.BatteryModeFailed;
        Logger.WriteLine($"[charge-route] 无极限充=OFF ⇒ mode={mode} 走传统/GCU 路 ok={ok}");
        if (!ok)
        {
            RefreshFromBackend();
        }
    }

    private void RefreshRate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton button || button.Tag is not string text || _backendProbe == null)
        {
            return;
        }
        int requested = int.Parse(text);
        SelectMiniRefreshButton(requested);
        HighlightSegment(button);
        WideSetRefresh(requested);
    }

    private async void AutoRefresh_Click(object sender, RoutedEventArgs e)
    {
        bool on = AutoRefreshSwitch.IsChecked == true;
        bool ok;
        if (_services != null)
        {
            ok = (await DashboardCommands.SetAutoRefreshAsync(on)).Ok;
        }
        else
        {
            try
            {
                MechrevoLite.Display.ScreenControl.SetAutoRefresh(on ? 1 : 0);
                ok = MechrevoLite.Display.ScreenControl.AutoScreen();
            }
            catch (Exception ex)
            {
                ok = false;
                Logger.WriteLine("[auto-refresh] Windows 路径失败：" + ex.Message);
            }
        }
        AppConfig.Set("screen_auto", on ? 1 : 0);
        AppConfig.Flush();
        SyncRefreshRateState();
        StatusText.Text = ok ? WpfStrings.DisplayAutoRefreshSent : WpfStrings.DisplayAutoRefreshFailed;
    }

    private async void QuickTile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tile || tile.Tag is not string key || _backendProbe == null)
        {
            return;
        }
        bool ok = await DashboardCommands.SetQuickAsync(key, tile.IsChecked == true);
        if (key == "micmute" && _backendProbe != null)
        {
            tile.IsChecked = _backendProbe.QuickState(key);
        }
        string quickLabel = QuickSwitchService.DisplayLabel(key);
        StatusText.Text = ok ? WpfStrings.QuickSentPrefix + quickLabel : WpfStrings.QuickFailedPrefix + quickLabel;
    }

    private void OnRadioStateChanged(MechrevoLite.Helpers.RadioSwitchKind kind, bool on)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                string key = kind == MechrevoLite.Helpers.RadioSwitchKind.Wifi ? "wifi" : "bt";
                // 首次快照只用于基线，避免 LM 启动时弹“Wi-Fi/蓝牙已开”的 OSD。
                if (!_radioOsdPrimed.Add(kind))
                {
                    OsdService.ShowQuickSwitch(key, on);
                }
                if (_backendProbe != null)
                {
                    UpdateQuickTileStates();
                    if (MoreGroupsPanel != null)
                    {
                        foreach (CheckBox box in EnumerateCheckBoxes(MoreGroupsPanel))
                        {
                            if (box.Tag is string switchKey)
                            {
                                box.IsChecked = _backendProbe.QuickState(switchKey);
                            }
                        }
                        UpdateMoreSwitchCount();
                    }
                }
                _wideWindow?.RefreshFromOwner();
            }
            catch
            {
            }
        }));
    }

    private void OnLockKeyChanged(string key, bool on)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                if (_backendProbe == null)
                {
                    return;
                }
                UpdateQuickTileStates();
                if (MoreGroupsPanel != null)
                {
                    foreach (CheckBox box in EnumerateCheckBoxes(MoreGroupsPanel))
                    {
                        if (box.Tag is string switchKey)
                        {
                            box.IsChecked = _backendProbe.QuickState(switchKey);
                        }
                    }
                    UpdateMoreSwitchCount();
                }
                _wideWindow?.RefreshFromOwner();
            }
            catch
            {
            }
        }));
    }

    private void UpdateQuickTileStates(IReadOnlyDictionary<string, bool>? sampled = null)
    {
        BackendProbe? probe = _backendProbe;
        if (probe == null || QuickTileGrid == null)
        {
            return;
        }
        foreach (object child in QuickTileGrid.Children)
        {
            if (child is ToggleButton tile && tile.Tag is string key)
            {
                if (sampled == null) UpdateQuickTile(tile, key, probe);
                else if (sampled.TryGetValue(key, out bool on)) tile.IsChecked = on;
            }
        }
    }

    private static void UpdateQuickTile(ToggleButton tile, string key, BackendProbe probe)
    {
        tile.IsChecked = probe.QuickState(key);
    }

    private void CustomTile_Click(object sender, RoutedEventArgs e)
    {
        List<string> currentOrder = new List<string>();
        foreach (object child in QuickTileGrid.Children)
        {
            if (child is ToggleButton tile && tile.Tag is string currentKey)
            {
                currentOrder.Add(currentKey);
            }
        }
        List<QuickChoice> choices = new List<QuickChoice>();
        foreach ((string key, string label, string glyph) in QuickTileCatalog)
        {
            if (_backendProbe != null && !_backendProbe.SupportsQuick(key))
            {
                continue;
            }
            choices.Add(new QuickChoice(key, QuickSwitchService.Label(key, label), glyph, HasQuickTile(key)));
        }
        choices = choices
            .OrderBy(c => currentOrder.IndexOf(c.Key) is int i && i >= 0 ? i : int.MaxValue)
            .ToList();
        if (choices.Count == 0)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_43;
            return;
        }
        QuickTilePickerWindow picker = new QuickTilePickerWindow(choices, 5)
        {
            Owner = this
        };
        if (picker.ShowDialog() == true)
        {
            RebuildQuickTiles(picker.SelectedChoices);
        }
    }

    private bool HasQuickTile(string key)
    {
        foreach (object child in QuickTileGrid.Children)
        {
            if (child is ToggleButton tile && tile.Tag is string existing
                && string.Equals(existing, key, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private void RebuildQuickTiles(IReadOnlyList<QuickChoice> selected, bool persist = true)
    {
        for (int i = QuickTileGrid.Children.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(QuickTileGrid.Children[i], CustomTile))
            {
                QuickTileGrid.Children.RemoveAt(i);
            }
        }
        foreach (QuickChoice choice in selected)
        {
            ToggleButton tile = new ToggleButton
            {
                Style = (Style)FindResource("Tile"),
                Tag = choice.Key,
                ToolTip = QuickSwitchService.Tooltip(choice.Key),
                IsChecked = _backendProbe?.QuickState(choice.Key) == true
            };
            tile.Click += QuickTile_Click;
            StackPanel content = new StackPanel();
            FrameworkElement icon = CreateQuickTileIcon(choice.Key, choice.Glyph);
            TextBlock label = new TextBlock
            {
                Text = choice.Label,
                FontSize = selected.Count >= 5 || choice.Label.Length > 4 ? 10 : 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                ToolTip = choice.Label,
                Margin = new Thickness(0, 2, 0, 0)
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            content.Children.Add(icon);
            content.Children.Add(label);
            tile.Content = content;
            int customIndex = QuickTileGrid.Children.IndexOf(CustomTile);
            QuickTileGrid.Children.Insert(customIndex, tile);
        }
        QuickTileGrid.Columns = Math.Max(1, QuickTileGrid.Children.Count);
        UpdateQuickTileStates();
        if (persist)
        {
            SaveQuickTileKeys(selected.Select(static c => c.Key).ToList());
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_44;
        }
    }

    private static FrameworkElement CreateQuickTileIcon(string key, string glyph)
    {
        return QuickIconFactory.Create(key, glyph);
    }

    private const string MoreOpenConfigKey = "group_quick_open";

    private void RefreshSegmentHighlights()
    {
        foreach (object child in ModeGrid.Children)
        {
            if (child is ToggleButton mode && mode.IsChecked == true)
            {
                UpdateModeBorders(mode);
                break;
            }
        }
        HighlightChecked(GpuEcoButton, GpuHybridButton, GpuDirectButton);
        HighlightMiniRefresh();
        HighlightChecked(BatteryLongButton, BatteryBalancedButton, BatteryWorkButton);
    }

    private static void HighlightChecked(params ToggleButton[] buttons)
    {
        if (buttons.Length > 0 && buttons[0].Parent is Panel panel)
        {
            ClearSegmentBorders(panel);
        }
        foreach (ToggleButton button in buttons)
        {
            if (button.IsChecked == true)
            {
                HighlightSegment(button);
                break;
            }
        }
    }

    private void ApplyMoreSectionState()
    {
        bool expanded = AppConfig.Is(MoreOpenConfigKey);
        MoreGroupsPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        MoreArrow.Text = expanded ? "▾" : "▸";
    }

    private const string LightingOpenConfigKey = "group_lighting_open";
    private const string LiquidOpenConfigKey = "group_lc_open";

    private void ApplySectionCollapseStates()
    {
        bool lighting = !AppConfig.Exists(LightingOpenConfigKey) || AppConfig.Is(LightingOpenConfigKey);
        bool liquid = !AppConfig.Exists(LiquidOpenConfigKey) || AppConfig.Is(LiquidOpenConfigKey);
        SetSectionExpanded(LightingBody, LightingArrow, lighting);
        SetSectionExpanded(LiquidBody, LiquidArrow, liquid);
    }

    private static void SetSectionExpanded(StackPanel body, TextBlock arrow, bool expanded)
    {
        body.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        arrow.Text = expanded ? "▾" : "▸";
    }

    private void ToggleSection(StackPanel body, TextBlock arrow, string key)
    {
        bool expanded = body.Visibility != Visibility.Visible;
        SetSectionExpanded(body, arrow, expanded);
        AppConfig.Set(key, expanded ? 1 : 0);
        AppConfig.Flush();
    }

    private void LightingHeader_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) != null)
        {
            return;
        }
        ToggleSection(LightingBody, LightingArrow, LightingOpenConfigKey);
    }

    private void LiquidHeader_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) != null)
        {
            return;
        }
        bool wasCollapsed = LiquidBody.Visibility != Visibility.Visible;
        ToggleSection(LiquidBody, LiquidArrow, LiquidOpenConfigKey);
        if (wasCollapsed)
        {
            _ = Dispatcher.BeginInvoke(new Action(RefreshLiquidCoolingUi), DispatcherPriority.Background);
        }
    }

    private void MoreHeader_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        bool expanded = MoreGroupsPanel.Visibility != Visibility.Visible;
        MoreGroupsPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        MoreArrow.Text = expanded ? "▾" : "▸";
        AppConfig.Set(MoreOpenConfigKey, expanded ? 1 : 0);
    }

    private void ApplySavedQuickTiles()
    {
        string? raw = AppConfig.GetString(QuickTilesConfigKey);
        List<string> keys;
        if (raw == null)
        {
            keys = DefaultQuickTileKeys.ToList();
        }
        else if (raw.Trim() == QuickTilesEmptySentinel)
        {
            keys = new List<string>();
        }
        else
        {
            keys = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }
        // 迷你窗至少保留“禁用 Win 键”磁贴；旧配置里没有时补到末尾。
        if (!keys.Any(k => string.Equals(k, "winkey", StringComparison.OrdinalIgnoreCase)))
        {
            keys.Add("winkey");
        }
        List<QuickChoice> selected = new List<QuickChoice>();
        foreach (string key in keys)
        {
            if (selected.Count >= 6)
            {
                break;
            }
            foreach ((string catalogKey, string label, string glyph) in QuickTileCatalog)
            {
                if (string.Equals(catalogKey, key, StringComparison.OrdinalIgnoreCase))
                {
                    selected.Add(new QuickChoice(catalogKey, QuickSwitchService.Label(catalogKey, label), glyph, true));
                    break;
                }
            }
        }
        RebuildQuickTiles(selected, persist: false);
    }

    private static void SaveQuickTileKeys(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0)
        {
            AppConfig.Set(QuickTilesConfigKey, QuickTilesEmptySentinel);
        }
        else
        {
            AppConfig.Set(QuickTilesConfigKey, string.Join(",", keys));
        }
    }

    private void SaveCurrentQuickTileOrder()
    {
        List<string> keys = new List<string>();
        foreach (object child in QuickTileGrid.Children)
        {
            if (child is ToggleButton tile && tile.Tag is string key)
            {
                keys.Add(key);
            }
        }
        SaveQuickTileKeys(keys);
    }

    private static (string Title, (string Key, string Label)[] Items)[] MoreSwitchGroups()
    {
        (string Title, (string Key, string Label)[] Items)[] groups =
        {
            (WpfStrings.QuickGroupInput, new (string, string)[]
            {
                ("touchpad", QuickSwitchService.Label("touchpad", "触摸板")), ("wifi", "WiFi"), ("bt", QuickSwitchService.Label("bt", "蓝牙")), ("webcam", QuickSwitchService.Label("webcam", "摄像头")),
                ("micmute", QuickSwitchService.Label("micmute", "麦克风")), ("numpad", QuickSwitchService.Label("numpad", "小键盘锁")), ("touchpadtoggle", QuickSwitchService.Label("touchpadtoggle", "触摸板切换键"))
            }),
            (WpfStrings.QuickGroupKeyboard, new (string, string)[]
            {
                ("winkey", QuickSwitchService.Label("winkey", "禁用Win键")), ("fnkey", QuickSwitchService.Label("fnkey", "Fn键锁")), ("capslock", QuickSwitchService.Label("capslock", "大小写锁定")),
                ("osd", QuickSwitchService.Label("osd", "OSD提示")), ("gcuosd", QuickSwitchService.Label("gcuosd", "GCU-OSD")),
                ("copilot", QuickSwitchService.Label("copilot", "Copilot键锁"))
            }),
            (WpfStrings.QuickGroupPower, new (string, string)[]
            {
                ("usb", QuickSwitchService.Label("usb", "关机USB供电")), ("acrecovery", QuickSwitchService.Label("acrecovery", "来电自启")), ("highperf", QuickSwitchService.Label("highperf", "高性能电源")),
                ("apuboost", QuickSwitchService.Label("apuboost", WpfStrings.QuickApuBoost)), ("fanboost", QuickSwitchService.Label("fanboost", "风扇强冷")), ("deepsleep", QuickSwitchService.Label("deepsleep", "深度睡眠")),
                ("gamewhitelist", QuickSwitchService.Label("gamewhitelist", "游戏白名单")), ("cpuadvperf", QuickSwitchService.Label("cpuadvperf", "解锁BIOS菜单")),
                ("transparency", QuickSwitchService.Label("transparency", "系统透明效果")),
                ("darktheme", QuickSwitchService.Label("darktheme", "系统深色主题")), ("monitoroff", QuickSwitchService.Label("monitoroff", "息屏（不睡眠）")),
                ("winupdate", QuickSwitchService.Label("winupdate", "禁用Win更新"))
            }),
            (WpfStrings.QuickGroupSleep, new (string, string)[]
            {
                ("sleepnetoff", QuickSwitchService.Label("sleepnetoff", "待机断开网络")), ("sleepaway", QuickSwitchService.Label("sleepaway", "封杀离开模式")),
                ("sleepsysreq", QuickSwitchService.Label("sleepsysreq", "忽略系统策略")), ("sleeprtcwake", QuickSwitchService.Label("sleeprtcwake", "禁用RTC唤醒")),
                ("sleepdeep", QuickSwitchService.Label("sleepdeep", "ACPI深度睡眠")), ("sleephibernate", QuickSwitchService.Label("sleephibernate", "30分钟转休眠"))
            })
        };
        return groups;
    }

    private sealed record QuickRefreshSnapshot(Dictionary<string, bool> States, HashSet<string> Supported,
        bool GcuOsdSupported, bool CopilotSupported);

    private static QuickRefreshSnapshot ReadQuickRefresh(BackendProbe probe, AppServices? services,
        string[] tiles, string[] visibleMore, bool hasGcuOsd, bool hasCopilot)
    {
        using var phase = UiTrace.Phase("mini-quick");
        bool Supports(string key) => services?.QuickSwitches.Supports(key) ?? probe.SupportsQuick(key);
        bool gcuOsd = Supports("gcuosd");
        bool copilot = Supports("copilot");
        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (visibleMore.Length == 0 || (gcuOsd && !hasGcuOsd) || (copilot && !hasCopilot))
        {
            foreach (var (_, items) in MoreSwitchGroups())
            {
                foreach (var (key, _) in items)
                {
                    if (Supports(key)) supported.Add(key);
                }
            }
        }
        var states = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (string key in tiles.Concat(visibleMore).Concat(supported).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            states[key] = probe.QuickState(key);
        }
        return new QuickRefreshSnapshot(states, supported, gcuOsd, copilot);
    }

    private void BuildMoreSwitches(QuickRefreshSnapshot? sampled = null)
    {
        if (MoreGroupsPanel == null || _backendProbe == null)
        {
            return;
        }
        // 迷你窗「更多开关」只在首次构建；GCU 能力若晚到（后端刚连上），
        // 原来的 Children.Count>0 提前返回会让 GCU-OSD 永久缺失。
        bool gcuOsdSupported = sampled?.GcuOsdSupported ?? (_services?.QuickSwitches.Supports("gcuosd") == true);
        bool copilotSupported = sampled?.CopilotSupported ?? (_services?.QuickSwitches.Supports("copilot") == true);
        if (MoreGroupsPanel.Children.Count > 0
            && (!gcuOsdSupported || _moreSwitchesHasGcuOsd)
            && (!copilotSupported || _moreSwitchesHasCopilot))
        {
            return;
        }
        if (MoreGroupsPanel.Children.Count > 0)
        {
            MoreGroupsPanel.Children.Clear();
        }
        foreach ((string title, (string Key, string Label)[] items) in MoreSwitchGroups())
        {
            List<CheckBox> visible = new List<CheckBox>();
            foreach ((string key, string label) in items)
            {
                bool supported = sampled != null
                    ? sampled.Supported.Contains(key)
                    : (_services?.QuickSwitches.Supports(key) ?? _backendProbe.SupportsQuick(key));
                if (!supported)
                {
                    continue;
                }
                if (string.Equals(key, "gcuosd", StringComparison.OrdinalIgnoreCase))
                {
                    _moreSwitchesHasGcuOsd = true;
                }
                if (string.Equals(key, "copilot", StringComparison.OrdinalIgnoreCase))
                {
                    _moreSwitchesHasCopilot = true;
                }
                visible.Add(new CheckBox
                {
                    Content = QuickSwitchService.Label(key, label),
                    Style = (Style)FindResource("RowSwitch"),
                    Tag = key,
                    ToolTip = QuickSwitchService.Tooltip(key),
                    IsChecked = sampled == null ? _backendProbe.QuickState(key)
                        : sampled.States.TryGetValue(key, out bool on) && on,
                    Margin = new Thickness(0, 1, 4, 1),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            if (visible.Count == 0)
            {
                continue;
            }
            if (title == WpfStrings.QuickGroupSleep)
            {
                Grid headerRow = new Grid { Margin = new Thickness(0, 8, 0, 2) };
                headerRow.Children.Add(new TextBlock { Text = QuickSwitchService.GroupTitle(title), Style = (Style)FindResource("MutedText"), FontSize = 10 });
                StackPanel scope = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
                bool scopeAc = AppConfig.Get("sleep_scope_ac", 1) != 0;
                ToggleButton ac = new ToggleButton { Content = "插电", Style = (Style)FindResource("SmallSegment"), IsChecked = scopeAc, Tag = "ac", Margin = new Thickness(0, 0, 4, 0), Height = 24, FontSize = 11 };
                ToggleButton dc = new ToggleButton { Content = "离电", Style = (Style)FindResource("SmallSegment"), IsChecked = !scopeAc, Tag = "dc", Height = 24, FontSize = 11 };
                ac.Click += SleepScope_Click;
                dc.Click += SleepScope_Click;
                scope.Children.Add(ac);
                scope.Children.Add(dc);
                headerRow.Children.Add(scope);
                MoreGroupsPanel.Children.Add(headerRow);
            }
            else
            {
                MoreGroupsPanel.Children.Add(new TextBlock
                {
                    Text = QuickSwitchService.GroupTitle(title),
                    Style = (Style)FindResource("MutedText"),
                    FontSize = 10,
                    Margin = new Thickness(0, 8, 0, 2)
                });
            }
            UniformGrid grid = new UniformGrid { Columns = 3, Margin = new Thickness(0) };
            foreach (CheckBox box in visible)
            {
                box.Click += MoreSwitch_Click;
                grid.Children.Add(box);
            }
            MoreGroupsPanel.Children.Add(grid);
        }
        UpdateMoreSwitchCount();
    }

    private void SleepScope_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton selected || selected.Parent is not StackPanel parent)
        {
            return;
        }
        foreach (object child in parent.Children)
        {
            if (child is ToggleButton button)
            {
                button.IsChecked = ReferenceEquals(button, selected);
            }
        }
        bool ac = string.Equals(selected.Tag as string, "ac", StringComparison.OrdinalIgnoreCase);
        AppConfig.Set("sleep_scope_ac", ac ? 1 : 0);
        AppConfig.Flush();
        // ⭐ 插电/离电是两套独立的电源设置（PowerReadACValueIndex / PowerReadDCValueIndex），
        //   切范围后必须让快捷开关缓存立刻失效，否则这里会读到「上一套」的缓存值（插电的值显示在离电上）。
        _backendProbe?.InvalidateQuickState();
        Logger.WriteLine("[sleep-scope] 范围=" + (ac ? "插电" : "离电") + " ⇒ 立即重读 6 项睡眠开关状态");
        if (MoreGroupsPanel != null)
        {
            foreach (CheckBox box in EnumerateCheckBoxes(MoreGroupsPanel))
            {
                if (box.Tag is string key && key.StartsWith("sleep", StringComparison.OrdinalIgnoreCase) && _backendProbe != null)
                {
                    box.IsChecked = _backendProbe.QuickState(key);
                }
            }
        }
        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_45 + selected.Content;
    }

    private async void MoreSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox box && box.Tag is string key && _backendProbe != null)
        {
            bool ok = await DashboardCommands.SetQuickAsync(key, box.IsChecked == true);
            if (!ok)
            {
                box.IsChecked = !(box.IsChecked == true);
            }
            string quickLabel = QuickSwitchService.DisplayLabel(key);
            StatusText.Text = ok ? WpfStrings.SwitchedPrefix + quickLabel : WpfStrings.SwitchFailedPrefix + quickLabel;
            UpdateMoreSwitchCount();
        }
    }

    private void UpdateMoreSwitchCount()
    {
        if (MoreSwitchCount == null || MoreGroupsPanel == null)
        {
            return;
        }
        int on = 0;
        int total = 0;
        foreach (object child in EnumerateCheckBoxes(MoreGroupsPanel))
        {
            if (child is CheckBox box)
            {
                total++;
                if (box.IsChecked == true)
                {
                    on++;
                }
            }
        }
        MoreSwitchCount.Text = string.Format(WpfStrings.QuickMoreSummaryFormat, on, total);
    }

    private static IEnumerable<CheckBox> EnumerateCheckBoxes(DependencyObject root)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is CheckBox box)
            {
                yield return box;
            }
            foreach (CheckBox nested in EnumerateCheckBoxes(child))
            {
                yield return nested;
            }
        }
    }

    private static string FormatPowerSource(bool acOnline)
    {
        if (!acOnline)
        {
            return WpfStrings.OverlayBatteryPower;
        }
        try
        {
            if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda)
            {
                // 宝龙达没有适配器功率表，保持原版「外接电源」，不显示“未识别”。
                return WpfStrings.OverlayExternalPower;
            }
            string? headline = L_Mechrevo.WpfP0.Services.WpfBackend.ResolvePowerSourceHeadline(acOnline);
            if (headline != null)
            {
                return headline;
            }
        }
        catch
        {
        }
        return WpfStrings.OverlayExternalPower;
    }

    internal void WideRefreshTrayMenu()
    {
        try
        {
            _trayIcon?.RefreshMenu();
        }
        catch
        {
        }
    }

    internal void SyncGcuLanguage(string? language) => WpfBackend.SyncGcuLanguage(_backendProbe, language);

    internal bool WideTraySensorEnabled => MechrevoLite.AppConfig.Get("tray_sensor_tooltip", 0) == 1;

    internal void WideSetTraySensorEnabled(bool enabled)
    {
        MechrevoLite.AppConfig.Set("tray_sensor_tooltip", enabled ? 1 : 0);
        MechrevoLite.AppConfig.Flush();
        if (!enabled)
        {
            _trayIcon?.SetTooltip("L-Mechrevo");
        }
        bool consumer = HasVisibleSensorConsumer();
        ApplySensorDemandState(consumer);
        if (consumer)
        {
            RefreshFromBackend();
        }
    }

    private bool HasVisibleSensorConsumer()
    {
        if (IsVisible && WindowState != WindowState.Minimized)
        {
            return true;
        }
        if (_wideWindow?.IsVisible == true && _wideWindow.WindowState != WindowState.Minimized)
        {
            return true;
        }
        if (_overlayWindow?.IsVisible == true)
        {
            return true;
        }
        // 设置/自定义/曲线等任何可见窗口也算消费者；OSD 瞬时窗口不单独常驻。
        try
        {
            foreach (Window window in Application.Current.Windows)
            {
                if (!ReferenceEquals(window, this)
                    && !ReferenceEquals(window, _wideWindow)
                    && !ReferenceEquals(window, _overlayWindow)
                    && window.IsVisible
                    && window.WindowState != WindowState.Minimized)
                {
                    return true;
                }
            }
        }
        catch
        {
        }
        return WideTraySensorEnabled;
    }

    private void ApplySensorDemandState(bool consumer)
    {
        if (Interlocked.Exchange(ref _sensorDemandBusy, 1) != 0)
        {
            return;
        }
        try
        {
            if (!consumer)
            {
                if (!_sensorDemandSuspended)
                {
                    _sensorDemandSuspended = true;
                    MechrevoLite.HardwareControl.DisableLocalMonitoring();
                    Logger.WriteLine("[sensor-demand] 无可见 UI/托盘传感器/悬浮窗 ⇒ 停止本地传感器采样");
                }
                return;
            }
            if (_sensorDemandSuspended)
            {
                _sensorDemandSuspended = false;
                Logger.WriteLine("[sensor-demand] 有可见消费者 ⇒ 重新启用本地传感器采样");
                _ = Task.Run(() =>
                {
                    try
                    {
                        MechrevoLite.HardwareControl.EnableLocalMonitoring();
                    }
                    catch (Exception ex)
                    {
                        Logger.WriteLine("[sensor-demand] 重新启用失败：" + ex.Message);
                    }
                });
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[sensor-demand] 状态切换失败：" + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _sensorDemandBusy, 0);
        }
    }

    private void UpdateBackendTimerInterval()
    {
        TimeSpan interval = _overlayWindow?.IsVisible == true
            ? TimeSpan.FromSeconds(1)
            : TimeSpan.FromSeconds(2);
        if (_backendTimer.Interval != interval)
        {
            _backendTimer.Interval = interval;
        }
    }

    private bool _backendRefreshInFlight;
    private long _backendRefreshRevision;
    private bool _backendRefreshRequested;

    private void InvalidateBackendRefresh() => Interlocked.Increment(ref _backendRefreshRevision);

    private void RefreshFromBackend()
    {
        InvalidateBackendRefresh();
        if (_backendRefreshInFlight)
        {
            _backendRefreshRequested = true;
            return;
        }
        _ = RefreshFromBackendAsync();
    }

    private async Task RefreshFromBackendAsync()
    {
        if (_backendRefreshInFlight || _appClosing || WindowInteractionState.Active
            || _backendProbe is not { } probe)
        {
            return;
        }
        var link = probe.ReadRefreshLink();
        if (link.Identity == null) return;
        _backendRefreshInFlight = true;
        try
        {
            BackendRoute route = _backendRoute;
            long connectionGeneration = link.Generation;
            long revision = Volatile.Read(ref _backendRefreshRevision);
            long quickRevision = probe.QuickStateRevision;
            long modeTick = _pendingModeTick;
            long lightingRevision = _lightingUiRevision;
            string? activeMode = MechrevoLite.Mode.ModeSettings.ActiveModeId;
            AppServices? services = _services;
            bool sampleBrightness = BrightnessSlider != null && !BrightnessSlider.IsMouseCaptureWithin;
            bool sampleExternalMode = !_modeSwitchInFlight && _pendingMode < 0;
            bool sampleNucMode = sampleExternalMode && IsNucLike();
            bool sampleEcMode = sampleExternalMode && IsEcModeActive && !link.GcuConnected
                && WpfBackend.SyncEcModeVisual && !WpfBackend.GcuSelfWroteRecently(3000);
            bool sampleEcDisplayMode = route == BackendRoute.Ec && WpfBackend.SyncEcModeVisual;
            string[] tiles = QuickTileGrid.Children.OfType<ToggleButton>().Select(tile => tile.Tag).OfType<string>().ToArray();
            string[] moreKeys = MoreGroupsPanel == null ? Array.Empty<string>()
                : EnumerateCheckBoxes(MoreGroupsPanel).Select(box => box.Tag).OfType<string>().ToArray();
            bool hasGcuOsd = _moreSwitchesHasGcuOsd;
            bool hasCopilot = _moreSwitchesHasCopilot;
            bool traySensors = WideTraySensorEnabled && _trayIcon != null;

            var snapshot = await Task.Run(() => ReadBackendRefresh(probe, services, route,
                sampleBrightness, sampleNucMode, sampleEcMode, sampleEcDisplayMode, activeMode,
                tiles, moreKeys, hasGcuOsd, hasCopilot, traySensors));
            if (_appClosing || WindowInteractionState.Active || !HasVisibleSensorConsumer()
                || !ReferenceEquals(probe, _backendProbe) || link != probe.ReadRefreshLink()
                || route != _backendRoute || revision != Volatile.Read(ref _backendRefreshRevision)
                || quickRevision != probe.QuickStateRevision || modeTick != _pendingModeTick
                || !string.Equals(activeMode, MechrevoLite.Mode.ModeSettings.ActiveModeId, StringComparison.Ordinal)
                || snapshot == null)
            {
                return;
            }
            using (UiTrace.Phase("mini-tick"))
            {
                TimedUiAction("RenderBackendRefresh", () => RenderBackendRefresh(snapshot, lightingRevision));
            }
            if (probe.Connected && link.IsConnected
                && (connectionGeneration != _lastLightingConnectionGeneration || _lastLightingProbe == null
                    || !_lastLightingProbe.TryGetTarget(out var lastProbe) || !ReferenceEquals(lastProbe, probe)))
            {
                _lastLightingConnectionGeneration = connectionGeneration;
                _lastLightingProbe = new WeakReference<BackendProbe>(probe);
                _ = RestoreLightingOnStartupAsync();
                ScheduleLightingReassert();
            }
        }
        catch (Exception ex)
        {
            Logger.WriteErrorIfChanged("mini-refresh", "[mini-refresh] 后端刷新失败：" + ex.GetType().Name + " " + ex.Message);
        }
        finally
        {
            _backendRefreshInFlight = false;
            if (_backendRefreshRequested)
            {
                _backendRefreshRequested = false;
                if (!_appClosing && HasVisibleSensorConsumer()) _ = RefreshFromBackendAsync();
            }
        }
    }

    private sealed record BackendRefreshSnapshot(
        string BackendText, string? TrayText, int? Brightness, bool MiniledSupported, bool OverdriveSupported,
        bool ShowGpu, bool GpuModeSwitchable, bool SilentTurboSupported, string BatteryText, string BatteryHealth,
        int? EcExternalMode, int? NucExternalMode, int RawMode, int? EcDisplayMode,
        bool GpuOcSupported, int DisplayGpu, bool PendingGpuRestart, int ChargeLimit, int BatteryMode, int? FanTier,
        (int Current, int[] Rates)? RefreshRates, QuickRefreshSnapshot Quick, BackendProbe.LightingSwitchSnapshot? Lighting);

    private static BackendRefreshSnapshot? ReadBackendRefresh(BackendProbe probe, AppServices? services, BackendRoute route,
        bool sampleBrightness, bool sampleNucMode, bool sampleEcMode, bool sampleEcDisplayMode, string? activeMode,
        string[] tiles, string[] moreKeys, bool hasGcuOsd, bool hasCopilot, bool traySensors)
    {
        using var phase = UiTrace.Phase("mini-sample");
        if (probe.ReadRefreshLink().Identity == null) return null;
        // 限充效果判定复用心跳，内部限频。
        try { MechrevoLite.Battery.ChargeLimitMonitor.Tick(DateTime.Now); } catch { }
        if (WpfBackend.IsNucUmiBackend(probe))
        {
            using (UiTrace.Phase("mini-tongfang-switch")) { probe.SyncTongfangEcQuickSwitches(); }
        }
        else if (route == BackendRoute.Ec)
        {
            using (UiTrace.Phase("mini-ec-switch")) { probe.SyncEcExperimentalQuickSwitches(); }
        }
        using (UiTrace.Phase("mini-camera")) { probe.SyncCameraQuickState(); }
        int? brightness = null;
        if (sampleBrightness)
        {
            using var brightnessPhase = UiTrace.Phase("mini-brightness");
            try { if (ScreenBrightness.TryGet(out int value)) brightness = value; } catch { }
        }
        int? ecExternalMode = sampleEcMode && WpfBackend.GcuTryReadVisualMode(out int ecVisual) ? ecVisual : null;
        int? nucExternalMode = sampleNucMode && WpfBackend.NucReadMode(out int nucMode) ? nucMode : null;
        int rawMode = ResolveDisplayModeRaw(probe);
        int? ecDisplayMode = sampleEcDisplayMode
            && !(activeMode?.StartsWith("custom", StringComparison.OrdinalIgnoreCase) == true && LocalOnlyCustomMachine)
            && WpfBackend.GcuTryReadVisualMode(out int ecDisplay) ? ecDisplay : null;
        int currentGpu = probe.CurrentGpuMode;
        int pendingGpu = probe.PendingGpuTarget;
        bool pendingGpuRestart = probe.HasPendingGpuRestart && pendingGpu >= 0;
        bool integratedOnly = WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.NoDgpu && !probe.DgpuEverPresent;
        var power = PowerStatusService.Read();
        string health = probe.ReadBatteryHealthText();
        string abnormal = probe.BatteryAbnormal ? " · " + WpfStrings.BatteryAbnormal : "";
        int batteryPercent = WindowsBattery.ReadPercent();
        if (batteryPercent < 0)
        {
            batteryPercent = L_Mechrevo.WpfP0.Services.WpfBackend.BatteryPercent;
        }
        if (batteryPercent < 0)
        {
            batteryPercent = 0;
        }
        string powerState = "";
        try
        {
            System.Windows.Forms.PowerStatus windowsPower = System.Windows.Forms.SystemInformation.PowerStatus;
            bool charging = windowsPower.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging);
            string source = FormatPowerSource(windowsPower.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online);
            decimal? chargeWatts = power.BatteryRateWatts;
            // 充电段只有一段：认得到功率就是「充电中 30.4W」，认不到（宝龙达等没有这条通道）就是「充电中」。
            string chargeWattText = !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
                && chargeWatts is decimal watts
                && watts > 0
                ? " " + watts.ToString("0.#") + "W"
                : "";
            string state = charging
                ? (WpfStrings.BatteryCharging + chargeWattText)
                : (windowsPower.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online
                    ? (batteryPercent >= 95 ? WpfStrings.BatteryFull : WpfStrings.BatteryNotCharging)
                    : (WpfStrings.BatteryDischarging + chargeWattText));
            powerState = " · " + source + " · " + state;
        }
        catch
        {
        }
        string batteryText = WpfStrings.OriginalStyleWindow_xaml_Text_46 + batteryPercent + "%" + powerState
            + (string.IsNullOrWhiteSpace(health) ? "" : " · " + health) + abnormal;
        QuickRefreshSnapshot quick = ReadQuickRefresh(probe, services, tiles, moreKeys, hasGcuOsd, hasCopilot);
        (int Current, int[] Rates)? refreshRates = null;
        try { refreshRates = ReadRefreshRateState(); } catch { }
        return new BackendRefreshSnapshot(probe.Snapshot(), traySensors ? probe.ReadTraySensorTooltip(services, power) : null,
            brightness, ReadMiniledSupport(probe, services), ReadOverdriveSupport(probe, services),
            !integratedOnly || WpfBackend.GpuTelemetryCapability,
            !integratedOnly && (WpfBackend.SupportsGpuHotSwap || probe.CanOfferGpuModeSwitch), ShouldShowSilentTurbo(probe.Capabilities), batteryText, health,
            ecExternalMode, nucExternalMode, rawMode, ecDisplayMode, probe.GpuOcSupported,
            pendingGpuRestart ? pendingGpu : currentGpu, pendingGpuRestart,
            MechrevoLite.Battery.BatteryControl.ResolveDisplayLimitPercent(), probe.BatteryMode,
            probe.FanTierSupported && (ecDisplayMode ?? rawMode) is 0 or 2 or 3 or 4 ? probe.ReadFanTierExact() : null,
            refreshRates, quick,
            probe.ReadLightingSwitches(services, allowOfflineEcLogo: route == BackendRoute.Ec));
    }

    private void RenderBackendRefresh(BackendRefreshSnapshot snapshot, long lightingRevision)
    {
        SyncEcOnlyExternalMode(snapshot.EcExternalMode);
        if (snapshot.Brightness is int brightness) RenderBrightness(brightness);
        RefreshMiniledSwitch(snapshot.MiniledSupported, snapshot.OverdriveSupported);
        SetTextIfChanged(BackendLine, snapshot.BackendText);
        _trayIcon?.SetTooltip(WideTraySensorEnabled ? snapshot.TrayText ?? "L-Mechrevo" : "L-Mechrevo");
        HookHardwareState();
        EnsurePerformanceKeyService();
        GpuStat.Visibility = snapshot.ShowGpu ? Visibility.Visible : Visibility.Collapsed;
        // 状态行的文本必须每次心跳都刷（之前这两行被改漏了，界面就一直停在默认的 "CPU —"/"GPU —"）。
        RefreshMiniSensorLines();
        using (UiTrace.Phase("mini-igpu"))
        {
            // 显卡模式/核显省电状态的读取走 ACPI/WMI，单次 0.2~0.3 秒：
            // ① 核显机型（没有显卡模式可切）根本不读 —— 那行本来就不会显示，读了纯属白花时间；
            // ② 能切的机器也不必频繁读：模式只会因为用户/其它程序切档而变化，按 30 秒兜底轮询，
            //    真正的切换动作发生在 LM 自己手里，那些路径会直接调 VisualiseIgpuSaving() 立即刷新。
            bool gpuModeSwitchable = snapshot.GpuModeSwitchable;
            if ((gpuModeSwitchable || UiQaShowAll.Enabled)
                && Environment.TickCount64 - _lastIgpuVisualMs >= 30000)
            {
                _lastIgpuVisualMs = Environment.TickCount64;
                QueueIgpuVisualRefresh();
            }
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.rgb != null)
        {
            string? selectedHidTag = (KeyboardEffectCombo.SelectedItem as ComboBoxItem)?.Tag as string;
            if (IsHidKeyboard())
            {
                string expectedHidTag = "hid:" + L_Mechrevo.WpfP0.Services.WpfBackend.rgb.KbHidMode;
                if (!string.Equals(selectedHidTag, expectedHidTag, StringComparison.Ordinal))
                {
                    FillKeyboardEffects();
                }
            }
            else if (selectedHidTag?.StartsWith("hid:", StringComparison.Ordinal) == true)
            {
                FillKeyboardEffects();
            }
        }
        SetTextIfChanged(BatteryInfo, snapshot.BatteryText);
        BatteryInfo.ToolTip = snapshot.BatteryHealth;
        SyncNucExternalMode(snapshot.NucExternalMode);
        int mode = snapshot.EcDisplayMode ?? MaskStaleCustomLatch(snapshot.RawMode);
        bool ecVisualTrusted = WpfBackend.SyncEcModeVisual;
        GpuOverclockSwitch.Visibility = mode == 1 && snapshot.GpuOcSupported ? Visibility.Visible : Visibility.Collapsed;
        GpuOverclockSwitch.IsChecked = WpfBackend.GpuOverclockEnabled || WpfBackend.GpuOverclockIntentOn;
        if (!_gpuPromptOpen)
        {
            UpdateGpuButtons(snapshot.DisplayGpu, snapshot.PendingGpuRestart);
        }
        bool skipModeUi = _modeSwitchInFlight || _customUiOpening;
        if (_backendRoute == BackendRoute.Ec && ecVisualTrusted && mode != 3)
        {
            // EC 已回到内置档时，清掉残留的自定义待切换态，避免界面钉在自定义 15 秒。
            // ⛔ 回读不可信的机型不清：否则刚点的档位会被当轮刷新覆盖掉高亮。
            _pendingMode = -1;
        }
        bool silentTurboSupported = snapshot.SilentTurboSupported;
        // 50 系双狂暴的按钮高亮以本机最后一次成功下发的子模式为准；
        // GCU 的 SilentPerformanceModeSwitch 回读存在滞后，直接读会让静音按钮跳回高能。
        bool silentTurboActive = mode == 1 && silentTurboSupported && ReadRememberedTurboSubMode();
        CurrentModeText.Text = WpfStrings.CurrentPrefix + (mode switch
        {
            2 => WpfStrings.ModeSilent,
            1 => silentTurboActive
                ? WpfStrings.SilentTurbo
                : silentTurboSupported ? WpfStrings.TurboHighEnergy : WpfStrings.ModeTurbo,
            0 => WpfStrings.ModeBalanced,
            NucExtremeVisualMode => WpfStrings.NucExtremeTurbo,
            3 or 4 => WpfStrings.ModeCustom,
            _ => "—"
        });
        if (!_modeSwitchInFlight && _pendingMode >= 0)
        {
            if (mode == _pendingMode || Environment.TickCount64 - _pendingModeTick > 15000)
            {
                _pendingMode = -1;
            }
            else
            {
                skipModeUi = true;
            }
        }
        if (!skipModeUi)
        {
            SilentModeButton.IsChecked = mode == 2;
            BalancedModeButton.IsChecked = mode == 0;
            if (SilentTurboModeButton != null) SilentTurboModeButton.IsChecked = silentTurboActive;
            TurboModeButton.IsChecked = mode == 1 && !silentTurboActive;
            ExtremeModeButton.IsChecked = mode == NucExtremeVisualMode;
            CustomModeButton.IsChecked = mode is 3 or 4;
            RefreshModeHighlights();
            // 档位按钮状态刚更新完，这里立刻重算风扇速度行的显隐，避免等下一轮刷新。
            RefreshFanSpeedRow(snapshot.FanTier);
        }
        if (lightingRevision == _lightingUiRevision) RenderLightingSwitches(snapshot.Lighting);
        if (snapshot.RefreshRates is { } refreshRates) RenderRefreshRateState(refreshRates.Current, refreshRates.Rates);
        RefreshPerfConfigVisibility(mode);
        RefreshPerfConfigSelections();
        // 能力位是异步到达的；每次刷新都重新确认 NUC 第三档可见，避免只显示静音/平衡。
        if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsIntelNuc)
        {
            if (!_modeSwitchInFlight && TurboModeButton.Visibility != Visibility.Visible)
            {
                TurboModeButton.Visibility = Visibility.Visible;
                RefreshPerfConfigVisibility(mode);
            }
            if (ExtremeModeButton.Visibility != Visibility.Visible)
            {
                ExtremeModeButton.Visibility = Visibility.Visible;
            }
            ApplyModeSegmentDensity();
        }
        // 能力位晚到/首次构建时 backend 未就绪会让 MoreGroupsPanel 为空；
        // 这里每次刷新补建一次（已构建时 BuildMoreSwitches 会立即返回）。
        ApplyModeSegmentDensity();
        BuildMoreSwitches(snapshot.Quick);
        UpdateContentWidth();
        if (!skipModeUi)
        {
            _ = SyncGpuDbForModeAsync(mode, "WPF 后端模式同步", periodic: true);
            SyncCustomWindowMode(mode);
        }
        ToggleButton[] batteryButtons = { BatteryLongButton, BatteryBalancedButton, BatteryWorkButton };
        // 开机恢复时 UI 可能还停在 XAML 默认的「长效 100%」；以实际限充值为准。
        // 无极限充开启时仍允许滑块即时反馈，但后台刷新会把显示拉回实际 EC/config 值。
        int resolvedLimit = snapshot.ChargeLimit;
        if (ChargeSliderToggle.IsChecked == true && resolvedLimit > 0)
        {
            if (!BatteryLimitSlider.IsMouseCaptureWithin
                && Math.Abs(BatteryLimitSlider.Value - resolvedLimit) >= 0.5)
            {
                _syncingBatteryLimit = true;
                BatteryLimitSlider.Value = resolvedLimit;
                _syncingBatteryLimit = false;
            }
            // 文本与滑块分开同步：Value 已经是 80 时 ValueChanged 不会再触发。
            if (BatteryLimitSliderText != null)
            {
                string limitText = resolvedLimit + "%";
                if (!string.Equals(BatteryLimitSliderText.Text, limitText, StringComparison.Ordinal))
                {
                    SetTextIfChanged(BatteryLimitSliderText, limitText);
                }
            }
        }
        int batteryMode = (ChargeSliderToggle.IsChecked == true || ChargeLimitUsesSteppedLevels)
            ? ModeForPercentExact(resolvedLimit > 0 ? resolvedLimit : (int)Math.Round(BatteryLimitSlider.Value))
            : snapshot.BatteryMode;
        // 无 GCU 的本地 EC 档位：固件可能在刷新间隙把 0x7A6 清掉，后台刷新
        // 不能再用瞬时回读覆盖用户刚选中的档位，否则按钮会来回弹。
        if (ChargeSliderToggle.IsChecked != true
            && !ChargeLimitUsesSteppedLevels
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily)
        {
            batteryMode = ModeForPercent(MechrevoLite.Battery.BatteryControl.SelectedModePercent());
        }
        // 用户刚点过档位：后端回读（GCU 的 probe.BatteryMode）可能还是一拍之前的旧档，
        // 这段时间内高亮只认用户选的档，避免"工作站 → 平衡 → 工作站"的闪回。
        if (BatteryModeLocked)
        {
            batteryMode = _batteryModeLockedMode;
            LogBatteryHighlight(batteryMode, "刷新·锁定");
        }
        // 宝龙达三档由面板上下限反推：改过阈值就不再算任何一档。
        if (ChargeLimitUsesWmiMailbox)
        {
            batteryMode = BaolongdaPresetMode();
            LogBatteryHighlight(batteryMode, "宝龙达·预设比对");
        }
        for (int i = 0; i < batteryButtons.Length; i++)
        {
            batteryButtons[i].IsChecked = i == batteryMode;
        }
        HighlightChecked(batteryButtons);
        if (ChargeLimitStatus != null && batteryMode >= 0)
        {
            string modeName = batteryMode switch { 0 => "长效模式", 1 => "平衡模式", 2 => "工作站模式", _ => "未知" };
            SetTextIfChanged(ChargeLimitStatus, "电池档位：" + modeName);
        }
        UpdateQuickTileStates(snapshot.Quick.States);
        if (MoreGroupsPanel != null)
        {
            foreach (CheckBox box in EnumerateCheckBoxes(MoreGroupsPanel))
            {
                if (box.Tag is string key && snapshot.Quick.States.TryGetValue(key, out bool on))
                {
                    box.IsChecked = on;
                }
            }
            UpdateMoreSwitchCount();
        }
    }

    /// <summary>CPU / GPU 那行读数：温度 + 风扇转速 + 风扇百分比。</summary>
    /// <summary>
    /// 只在文本真的变化时才写控件：心跳每 2 秒都会走到这些赋值点，
    /// 相同内容反复赋值虽不会触发重绘，但每次都要新建字符串并走一遍依赖属性通路。
    /// </summary>
    /// <summary>小窗那两行传感器读数：独立节奏刷新，只读缓存快照，不跟整页心跳跑。</summary>
    /// <summary>小窗读数的节拍：快照没变就不写控件，另有 3 s 兜底。</summary>
    /// <summary>UI 线程上执行的定时任务计时：超过 300ms 记一条，便于定位卡顿来源。</summary>
    private static void TimedUiAction(string tag, Action action)
    {
        long start = Environment.TickCount64;
        try
        {
            action();
        }
        finally
        {
            long cost = Environment.TickCount64 - start;
            if (cost >= 300)
            {
                Logger.WriteError("[slow-ui] " + tag + " 占用 UI 线程 " + cost + "ms");
            }
        }
    }

    private void PumpMiniSensorLines()
    {
        if (_services == null && _backendProbe == null)
        {
            return;
        }
        try
        {
            L_Mechrevo.WpfP0.Services.SensorSnapshot snapshot = _services?.Sensors.Read()
                ?? L_Mechrevo.WpfP0.Services.SensorSnapshot.Empty;
            long now = Environment.TickCount64;
            if (_lastMiniSnapshot != null && snapshot.Equals(_lastMiniSnapshot)
                && now - _miniLastPushTick < 3000)
            {
                return;
            }
            _lastMiniSnapshot = snapshot;
            _miniLastPushTick = now;
        }
        catch
        {
            return;
        }
        RefreshMiniSensorLines();
    }

    private void RefreshMiniSensorLines()
    {
        if (_services == null && _backendProbe == null)
        {
            return;
        }
        SetTextIfChanged(CpuStat, SensorLine(cpu: true));
        SetTextIfChanged(GpuStat, SensorLine(cpu: false));
    }

    private static void SetTextIfChanged(System.Windows.Controls.TextBlock target, string? text)
    {
        string value = text ?? string.Empty;
        if (!string.Equals(target.Text, value, StringComparison.Ordinal))
        {
            target.Text = value;
        }
    }
    private string SensorLine(bool cpu)
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        L_Mechrevo.WpfP0.Services.SensorSnapshot? snapshot = _services?.Sensors.Read();
        int temp = cpu ? (snapshot?.CpuTempC ?? 0) : (snapshot?.GpuTempC ?? 0);
        if (temp <= 0)
        {
            temp = cpu ? MechrevoLite.HardwareControl.cpuTemp : MechrevoLite.HardwareControl.gpuTemp;
        }
        if (temp <= 0)
        {
            temp = cpu ? L_Mechrevo.WpfP0.Services.WpfBackend.CpuTemp : L_Mechrevo.WpfP0.Services.WpfBackend.GpuTemp;
        }
        int rpm = cpu ? (snapshot?.CpuFanRpm ?? 0) : (snapshot?.GpuFanRpm ?? 0);
        if (rpm <= 0)
        {
            rpm = cpu ? L_Mechrevo.WpfP0.Services.WpfBackend.CpuFanRpm : L_Mechrevo.WpfP0.Services.WpfBackend.GpuFanRpm;
        }
        // 界面心跳只读缓存：转速由后台采样泵回填（EC 直读在界面线程上每次约几十毫秒，
        // 叠在心跳里就是可感知的卡顿）。这里不再直读 EC。
        // 读不到时后端会给 -1：⛔ 不能把它当数值显示（会出现 "-1rpm"），按"未知"显示破折号。
        string duty = FanDutyText(cpu);
        // 温度/转速/占空比都没变 ⇒ 直接返回上一条，不再拼字符串（心跳每 2 秒一次，稳态下这里几乎零分配）。
        if (cpu)
        {
            if (temp == _lastCpuSensorTemp && rpm == _lastCpuSensorRpm
                && string.Equals(duty, _lastCpuSensorDuty, StringComparison.Ordinal))
            {
                return _lastCpuSensorText;
            }
        }
        else if (temp == _lastGpuSensorTemp && rpm == _lastGpuSensorRpm
            && string.Equals(duty, _lastGpuSensorDuty, StringComparison.Ordinal))
        {
            return _lastGpuSensorText;
        }
        string tempText = temp > 0 ? temp + "℃" : "—";
        string rpmText = rpm > 0 ? rpm + "rpm" : (rpm == 0 ? "0rpm" : "—");
        string line = (cpu ? "CPU " : "GPU ") + tempText + "   " + rpmText;
        string text = duty.Length == 0 ? line : line + " " + duty;
        if (cpu)
        {
            _lastCpuSensorTemp = temp;
            _lastCpuSensorRpm = rpm;
            _lastCpuSensorDuty = duty;
            _lastCpuSensorText = text;
        }
        else
        {
            _lastGpuSensorTemp = temp;
            _lastGpuSensorRpm = rpm;
            _lastGpuSensorDuty = duty;
            _lastGpuSensorText = text;
        }
        return text;
    }

    private int _lastCpuSensorTemp = int.MinValue;
    private int _lastCpuSensorRpm = int.MinValue;
    private string _lastCpuSensorDuty = "";
    private string _lastCpuSensorText = "";
    private int _lastGpuSensorTemp = int.MinValue;
    private int _lastGpuSensorRpm = int.MinValue;
    private string _lastGpuSensorDuty = "";
    private string _lastGpuSensorText = "";

    /// <summary>
    /// 风扇百分比（占空比）。读不到风扇信息、或该后端给不出百分比（只报转速）时不显示。
    /// </summary>
    private static string FanDutyText(bool cpu)
    {
        if (!L_Mechrevo.WpfP0.Services.WpfBackend.FanDutyVisible())
        {
            return "";
        }
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        int? duty;
        int rpmFullPercent = hw.FanRpmPercentDisplayMax;
        if (rpmFullPercent > 0)
        {
            // 折算要用转速 ⇒ 转速必须是新读数，否则会拿旧转速算出跳动的百分比。
            if (!hw.IsFanInfoFresh(L_Mechrevo.WpfP0.Services.WpfBackend.FanInfoMaxAgeMs))
            {
                return "";
            }
            int rpm = cpu ? L_Mechrevo.WpfP0.Services.WpfBackend.CpuFanRpm : L_Mechrevo.WpfP0.Services.WpfBackend.GpuFanRpm;
            // 转速 0 = 风扇真的停转（读不到会给 -1，界面按 — 显示）⇒ 占空比显示 0%，
            // 与"占空比 0% 也是有效读数"保持一致；否则静音时整段百分比会消失。
            // 满转按 6000 RPM 折算；转得比满转还高（读表过冲）压回 100%。
            duty = rpm >= 0 ? Math.Min(100, (int)Math.Round(rpm * 100.0 / rpmFullPercent)) : null;
        }
        else
        {
            // 占空比走 EC 只读兜底（读失败会保留上一次有效值），不跟 GCU 的 FanInfo 新鲜度联动：
            // 那一位在一些机型上每秒翻一次 False，界面就会"时不时消失"。
            duty = cpu ? hw.CpuFanDuty : hw.GpuFanDuty;
            if (duty.GetValueOrDefault() <= 0
                && !hw.IsFanInfoFresh(L_Mechrevo.WpfP0.Services.WpfBackend.FanInfoMaxAgeMs))
            {
                return "";
            }
        }
        // 占空比 0% 也是有效读数（风扇停转/低速），⛔ 不再因为"小于 1"而整段隐藏。
        if (!duty.HasValue || duty.GetValueOrDefault() < 0)
        {
            return "";
        }
        return duty.GetValueOrDefault() + "%";
    }

    private static void UpdateModeBorders(ToggleButton selected)
    {
        Brush gray = (Brush)Application.Current.Resources["CardBorderBrush"];
        Brush normalBackground = (Brush)Application.Current.Resources["ControlBrush"];
        FontFamily regular = (FontFamily)Application.Current.Resources["AppFontFamily"];
        FontFamily bold = (FontFamily)Application.Current.Resources["AppFontBoldFamily"];
        foreach (object child in ((Panel)selected.Parent).Children)
        {
            if (child is ToggleButton button)
            {
                button.BorderBrush = gray;
                button.BorderThickness = new Thickness(1);
                button.Background = normalBackground;
                button.FontFamily = regular;
                button.FontWeight = FontWeights.Normal;
            }
        }
        if (selected.Tag is string hex)
        {
            Color color = (Color)ColorConverter.ConvertFromString(hex);
            selected.BorderBrush = new SolidColorBrush(color);
            selected.BorderThickness = new Thickness(3);
            selected.Background = new SolidColorBrush(Color.FromArgb(0x30, color.R, color.G, color.B));
            selected.FontFamily = bold;
            selected.FontWeight = FontWeights.Bold;
        }
    }

    private void BackgroundToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && BackgroundToggle.IsChecked == true && BackgroundImage.Source == null)
        {
            ReloadBackgroundImage();
        }
        UpdateBackgroundVisibility();
        if (IsLoaded)
        {
            AppConfig.Set("ui_bg_enabled", BackgroundToggle.IsChecked == true ? 1 : 0);
            AppConfig.Flush();
        }
    }

    internal void ReloadBackgroundImage()
    {
        try
        {
            string path = AppConfig.GetString("ui_bg_image") ?? "";
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                BitmapImage bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(path, UriKind.Absolute);
                bitmap.EndInit();
                BackgroundImage.Source = bitmap;
            }
            else
            {
                BackgroundImage.Source = new BitmapImage(new Uri("pack://application:,,,/Assets/background.jpg", UriKind.Absolute));
            }
            ApplyBackgroundAppearance();
        }
        catch
        {
            BackgroundImage.Source = null;
        }
    }

    internal void ApplyBackgroundAppearance()
    {
        int opacity = Math.Clamp(AppConfig.Get("ui_bg_opacity", 65), 0, 100);
        int scrim = Math.Clamp(AppConfig.Get("ui_bg_scrim", 50), 0, 100);
        BackgroundImage.Opacity = opacity / 100.0;
        BackgroundScrim.Opacity = scrim / 100.0;
        ApplyBackgroundBlur(BackgroundImage);
    }

    /// <summary>背景图高斯模糊：ui_bg_blur 0–40，0 = 不模糊。</summary>
    internal static void ApplyBackgroundBlur(System.Windows.Controls.Image? image, string configKey = "ui_bg_blur")
    {
        if (image == null)
        {
            return;
        }
        try
        {
            int radius = Math.Clamp(AppConfig.Get(configKey, 12), 0, 40);
            // 固定 overscan：开/关模糊时变换不变，只换 Effect，避免背景缩放造成“动一下”。
            // 必须以中心为原点；旧写法 new ScaleTransform(...,0.5,0.5) 是绝对坐标，会向左上/右下偏。
            image.RenderTransformOrigin = new Point(0.5, 0.5);
            image.RenderTransform = new ScaleTransform(1.08, 1.08);
            if (radius <= 0)
            {
                image.Effect = null;
                return;
            }
            image.Effect = new System.Windows.Media.Effects.BlurEffect
            {
                Radius = radius,
                KernelType = System.Windows.Media.Effects.KernelType.Gaussian,
                RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance
            };
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[ui] 背景模糊应用失败（已忽略）：" + ex.GetType().Name + " " + ex.Message);
            image.Effect = null;
        }
    }

    private void UpdateBackgroundVisibility()
    {
        bool show = BackgroundToggle.IsChecked == true;
        if (show)
        {
            // 迷你窗：背景开关优先于云母；先撤掉本窗口 Mica，再显示背景图。
            WindowBackdrop.Disable(this);
            BackgroundScrim.Fill = _dark
                ? new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0))
                : new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255));
            BackgroundImage.Visibility = Visibility.Visible;
            BackgroundScrim.Visibility = Visibility.Visible;
            return;
        }
        BackgroundImage.Visibility = Visibility.Collapsed;
        BackgroundScrim.Visibility = Visibility.Collapsed;
        // 背景关闭：恢复云母（默认开；用户显式 solid 时 Apply 内部尊重配置）。
        WindowBackdrop.Apply(this);
    }

    internal void ApplyBackdropBackgroundState()
    {
        UpdateBackgroundVisibility();
    }


    private async void BackendStatus_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        try
        {
            // 只有 GCU 控制模式才允许从状态按钮导入 GCU 包；
            // EC 模式下已是本地后端，再导入 GCU 会重新拉起服务、破坏当前路由。
            if (WpfBackend.IsTongfangFamily && !WpfBackend.EcModeActive && GcuPackageImport.ShouldOffer())
            {
                using GcuOwnerWindow owner = new(this);
                // 用户点的就是导入入口，不再重复问「是否导入」。
                await GcuPackageImport.OfferAsync(owner, askConfirm: false);
            }
            if (_backendProbe == null)
            {
                await ConnectBackendAsync();
                return;
            }
            UpdateBackendStatus();
            RefreshFromBackend();
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_48 + ex.Message;
        }
    }

    private sealed class GcuOwnerWindow : System.Windows.Forms.IWin32Window, IDisposable
    {
        private readonly WindowInteropHelper _helper;

        public GcuOwnerWindow(Window window)
        {
            _helper = new WindowInteropHelper(window);
        }

        public nint Handle => _helper.Handle;

        public void Dispose()
        {
        }
    }

    private void OnUpdateAvailabilityChanged(bool available)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => SetUpdateBadge(available)));
            return;
        }
        SetUpdateBadge(available);
    }

    private void SetUpdateBadge(bool available)
    {
        if (DockUpdateDot != null) DockUpdateDot.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void StartSilentUpdateCheckIfAllowed()
    {
        if (_updateCheckStarted
            || !MechrevoLite.Update.UpdateChecker.AutoCheckEnabled
            || L_Mechrevo.WpfP0.Services.UpdatePolicy.TemporarilyHidden)
        {
            return;
        }
        _updateCheckStarted = true;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(8));
            MechrevoLite.Update.UpdateInfo? info = await MechrevoLite.Update.UpdateChecker.CheckSourcesAsync();
            if (info?.UpdateAvailable == true)
            {
                Dispatcher.BeginInvoke(() => ToastService.Show(WpfStrings.UpdateAvailablePrefix + (info.LatestVersion ?? "") + WpfStrings.UpdateAvailableSuffix));
            }
        }
        catch
        {
        }
    }

    private void ShowFirstRunGuidesIfNeeded()
    {
        if (IsStartupLaunch())
        {
            Logger.WriteLine("[startup] startup 参数：跳过首次引导（留待正常启动）");
            return;
        }
        if (_firstRunChecked)
        {
            return;
        }
        _firstRunChecked = true;
        try
        {
            if (AppConfig.Get("onboarding_version", 0) < 1)
            {
                var hw = _backendProbe?.Hw;
                if (!L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda)
                {
                    AppConfig.Set("igpu_only_asked", 1);
                    AppConfig.Flush();
                }
                // P0-4：首次使用引导已迁到 WPF（FirstRunGuideWindow），不再经 OriginalFormHostWindow
                // 托管 WinForms FirstRunGuideForm；步骤/配置键/完成动作与旧窗口逐项一致（见新窗口文件头）。
                FirstRunGuideWindow guide = new(igpuOnlyStepOnly: false)
                {
                    Owner = this
                };
                guide.ShowDialog();
                AppConfig.Set("onboarding_version", 1);
                AppConfig.Flush();
                return;
            }
            if (AppConfig.Get("igpu_only_asked", 0) != 1)
            {
                var hw = _backendProbe?.Hw;
                bool baolongda = L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda;
                bool needAsk = !baolongda && (hw == null || (L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration != MechrevoLite.Gpu.DgpuGenerationKind.Gen30 && !hw.HasReliableIgpuOnlyCapability));
                if (needAsk)
                {
                    AppConfig.Set("igpu_only_asked", 1);
                    AppConfig.Flush();
                    // P0-4：单问模式同样改走 WPF（紧凑窗口、只问核显模式那一题、落盘逻辑不变）。
                    FirstRunGuideWindow guide = new(igpuOnlyStepOnly: true)
                    {
                        Owner = this
                    };
                    guide.ShowDialog();
                }
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_49 + ex.Message;
        }
    }

    private void StartGpuBootChecksOnce()
    {
        if (_gpuBootChecksStarted)
        {
            return;
        }
        _gpuBootChecksStarted = true;
        MechrevoLite.Gpu.GpuRestartVerifier.NotifyOverride = (verdict, text) =>
        {
            void Show()
            {
                if (string.IsNullOrWhiteSpace(text)) return;
                ToastService.Show(text, verdict == MechrevoLite.Gpu.GpuRestartVerdict.NotApplied);
            }
            if (Dispatcher.CheckAccess()) Show();
            else Dispatcher.BeginInvoke(new Action(Show));
        };
        _ = VerifyGpuRestartAfterBootAsync();
        _ = ApplyGpuOcGuardAfterBootAsync();
    }

    private async Task VerifyGpuRestartAfterBootAsync()
    {
        try
        {
            MechrevoLite.Gpu.GpuRestartVerdict verdict =
                await MechrevoLite.Gpu.GpuRestartVerifier.RunAfterBootAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(true);
            if (verdict == MechrevoLite.Gpu.GpuRestartVerdict.NotApplied)
            {
                RefreshFromBackend();
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[gpu-restart] 启动校验失败：" + ex.Message);
        }
    }

    private async Task ApplyGpuOcGuardAfterBootAsync()
    {
        try
        {
            var service = _backendProbe?.Service;
            if (service != null)
            {
                await L_Mechrevo.WpfP0.Services.WpfBackend.ApplyGpuOcGuardAsync().ConfigureAwait(true);
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[gpu-oc] 开机保护失败：" + ex.Message);
        }
    }

    private async Task ConnectBackendAsync()
    {
        if (_connectAttempting)
        {
            return;
        }
        if (_backendProbe != null)
        {
            BackendLine.Text = _backendProbe.Snapshot();
            return;
        }
        _connectAttempting = true;
        // 用户明确选择 EC 时才跳过 GCU 连接，直接启动 EC-only。
        if (!WpfBackend.UiAuditMode && WpfBackend.IsTongfangFamily && IsEcModeActive
            && L_Mechrevo.WpfP0.Services.WpfBackend.GcuDirectMode
            && TryStartExperimentalOfflineBackend("直接 EC 模式"))
        {
            _connectAttempting = false;
            return;
        }
        // UI 探针预览：合成 Hw 已挂在 WpfBackend，不要再连真实后端覆盖能力位。
        if (MechrevoLite.Program.UiAuditMode
            && L_Mechrevo.WpfP0.Services.WpfBackend.Hw is { } previewHw)
        {
            try
            {
                _backendProbe = new BackendProbe(previewHw, null);
                _services = new AppServices(_backendProbe);
                BackendLine.Text = _backendProbe.Snapshot();
                UpdateBackendStatus();
                ApplyCapabilities();
                BackendReady?.Invoke();
                SyncGcuLanguage(MechrevoLite.AppConfig.GetString("language"));
                Logger.WriteLine("[ui-probe] 使用合成 Hw 预览，已跳过真实后端连接");
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[ui-probe] 合成 Hw 预览失败：" + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                _connectAttempting = false;
            }
            return;
        }
        bool tongfangGcuCandidate = WpfBackend.IsTongfangFamily;
        SetBackendStatus(tongfangGcuCandidate ? WpfStrings.BackendGcuConnecting : WpfStrings.BackendNonGcuNotReady, "#F59E0B",
            tongfangGcuCandidate ? WpfStrings.BackendGcuConnectingTip : WpfStrings.L("正在连接机型对应后端", "Connecting to the backend selected for this machine"));
        BackendLine.Text = tongfangGcuCandidate ? WpfStrings.OriginalStyleWindow_xaml_Text_50 : "";
        try
        {
            bool connected = await _backendHost.ConnectAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(true);
            BackendProbe? probe = _backendHost.Probe;
            if (!connected || probe == null)
            {
                string reason = _backendHost.TimedOut
                    ? WpfStrings.UpdateTimeoutStatus
                    : _backendHost.LastError;
                if (!tongfangGcuCandidate || !WpfBackend.DeclaredBackendIsGcu)
                {
                    _backendProbe = null;
                    SetBackendStatus(WpfStrings.BackendNonGcuNotReady, "#F59E0B", WpfStrings.L("已按机型跳过 GCU；当前声明后端尚未连接", "GCU skipped for this machine; declared backend is not connected"));
                    BackendLine.Text = reason;
                    _gcuConnectFailures = 0;
                    if (WpfBackend.HasDeclaredBackend) _backendRetryTimer.Start();
                    else _backendRetryTimer.Stop();
                    return;
                }
                // ⛔ 连不上不走预热豁免：预热窗口只覆盖「GCU 能连上、但功能位/档位表还没报齐」的情况。
                SetBackendStatus(WpfStrings.BackendGcuDisconnected, "#EF4444", WpfStrings.BackendGcuDisconnectedTip);
                BackendLine.Text = reason;
                _backendProbe = null;
                _gcuConnectFailures++;
                Logger.WriteError("[backend] GCU 连接失败 " + _gcuConnectFailures + "/5：" + reason);
                // 连不上先问用户：改用 EC（记住）还是保持 GCU 未连接、本次不再重试。
                if (!_gcuOfflineAsked)
                {
                    _gcuOfflineAsked = true;
                    using GcuOwnerWindow askOwner = new(this);
                    System.Windows.Forms.DialogResult answer = System.Windows.Forms.MessageBox.Show(askOwner,
                        MechrevoLite.Properties.Strings.GcuConnectFailedAsk,
                        MechrevoLite.Properties.Strings.GcuConnectFailedTitle,
                        System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question);
                    if (answer == System.Windows.Forms.DialogResult.Yes)
                    {
                        WpfBackend.EnterEcModeWhenGcuMissing("用户在连接失败提示里选择改用 EC 直控");
                        Logger.WriteLine("[gcu-svc] 连接失败提示：用户选择改用 EC 直控（gcu_ec_direct=1）");
                        if (TryStartExperimentalOfflineBackend(reason))
                        {
                            return;
                        }
                    }
                    else
                    {
                        WpfBackend.SuppressGcuConnectRetry("用户选择保持 GCU 模式");
                        _backendRetryTimer.Stop();
                        Logger.WriteLine("[gcu-svc] 连接失败提示：保持 GCU 模式，本次运行不再重试连接");
                        return;
                    }
                }
                if (_gcuConnectFailures >= 5
                    && (L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive
                        || L_Mechrevo.WpfP0.Services.WpfBackend.IsTongfangFamily)
                    && TryStartExperimentalOfflineBackend(reason))
                {
                    return;
                }
                _backendRetryTimer.Start();
                return;
            }
            _backendProbe = probe;
            _backendRoute = probe.IsGcuConnected ? BackendRoute.Gcu : BackendRoute.Local;
            _gcuConnectFailures = 0;
            UpdateBackendStatus();
            SetTextIfChanged(BackendLine, probe.Snapshot());
            _services = new AppServices(probe);
            try
            {
                if (MechrevoLite.Mode.PerfModeService.Instance == null)
                {
                    MechrevoLite.Mode.PerfModeService.Create(probe.Service!, probe.Hw);
                }
                _ = RestorePerfModeOnStartupAsync();
            }
            catch
            {
            }
            _backendRetryTimer.Stop();
            // 首次后台快照会按已确认档位同步 DB。
            await probe.RefreshGpuModeAsync();
            ApplyCapabilities();
            EnsurePerformanceKeyService();
            BackendReady?.Invoke();
            SyncGcuLanguage(MechrevoLite.AppConfig.GetString("language"));
            StartGpuBootChecksOnce();
            ScheduleCapabilityWarmup();
            ShowFirstRunGuidesIfNeeded();
            _backendTimer.Start();
        }
        finally
        {
            _connectAttempting = false;
        }
    }

    private void UpdateBackendStatus()
    {
        BackendProbe? probe = _backendProbe;
        if (probe == null)
        {
            return;
        }
        if (_backendRoute == BackendRoute.Ec)
        {
            // EC 通道：ACPIDriver 与厂商 EC 窗口任一可用即算就绪（宝龙达模具不依赖 ACPIDriver）。
            if (!L_Mechrevo.WpfP0.Services.WpfBackend.EcChannelAvailable)
            {
                SetBackendStatus(WpfStrings.BackendNonGcuNotReady, "#F59E0B",
                    WpfStrings.L("EC 通道不可用：ACPIDriver（UWACPIDriver）未安装或未加载；安装目录里已带驱动，程序会尝试自动安装，装好后此指示会自动变绿",
                        "EC channel unavailable: ACPIDriver is not installed or loaded; the app will retry installation"));
                return;
            }
            SetBackendStatus(WpfStrings.BackendNonGcuReady, "#4ADE80",
                L_Mechrevo.WpfP0.Services.WpfBackend.VendorEcAvailable
                    ? WpfStrings.L("EC 本地模式已就绪（厂商 EC 通道）", "EC local mode ready (vendor EC)")
                    : WpfStrings.L("EC 本地模式已就绪（无需 GCU）", "EC local mode ready (GCU not required)"));
            return;
        }
        // NUC/UMI 的多数功能走本地 ACPI/EC，不依赖 GCU；GCU 未连接也按“已就绪”显示。
        if (!probe.IsGcuConnected
            && (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily))
        {
            SetBackendStatus(WpfStrings.BackendNonGcuReady, "#4ADE80", WpfStrings.L("NUC/UMI 直接 ACPI/EC 模式已就绪（无需 GCU）", "NUC/UMI direct ACPI/EC mode ready (GCU not required)"));
            return;
        }
        if (!probe.IsGcuConnected
            && probe.Connected
            && IsXingyaoPlatform)
        {
            SetBackendStatus(WpfStrings.BackendNonGcuReady, "#4ADE80",
                WpfStrings.L("星耀 WMAA 本地模式已就绪（无需 GCU）", "Xingyao WMAA local mode ready (GCU not required)"));
            return;
        }
        // 宝龙达（含 T14 模具）走 WMI 信箱：连上才算就绪。没连上就如实显示「未就绪」，
        // ⛔ 不按 EC 通道假装已就绪 —— 两支模具 EC 地址完全不同，写错地址比不显示更糟。
        if (WpfBackend.IsBaolongdaBackend(probe))
        {
            bool mailboxReady = _services?.BackendStatus.Connected ?? probe.Connected;
            SetBackendStatus(
                mailboxReady ? WpfStrings.BackendNonGcuReady : WpfStrings.BackendNonGcuNotReady,
                mailboxReady ? "#4ADE80" : "#F59E0B",
                mailboxReady
                    ? WpfStrings.L("宝龙达 WMI 信箱已连接（MICommonInterface / MiInterface）", "Baolongda WMI mailbox connected (MICommonInterface / MiInterface)")
                    : WpfStrings.L("宝龙达 WMI 信箱未就绪：root\\WMI:MICommonInterface 未注册或 MiInterface 不可用；此时不做任何 EC 写入",
                        "Baolongda WMI mailbox not ready: root\\WMI:MICommonInterface is not registered or MiInterface is unavailable; no EC writes are attempted"));
            return;
        }
        if (_services?.BackendStatus.IsNonGcuBackend ?? probe.IsNonGcuBackend)
        {
            bool ready = _services?.BackendStatus.Connected ?? probe.Connected;
            SetBackendStatus(
                ready ? WpfStrings.BackendNonGcuReady : WpfStrings.BackendNonGcuNotReady,
                ready ? "#4ADE80" : "#F59E0B",
                WpfStrings.BackendNonGcuTip);
            return;
        }
        if (_services?.BackendStatus.IsGcuConnected ?? probe.IsGcuConnected)
        {
            SetBackendStatus(WpfStrings.BackendGcuConnected, "#4ADE80", WpfStrings.BackendGcuConnectedTip);
            return;
        }
        if ((_services?.BackendStatus.IsReconnecting ?? probe.IsReconnecting) || probe.IsSessionAwaitingSubscribe)
        {
            SetBackendStatus(WpfStrings.BackendGcuConnecting, "#F59E0B", WpfStrings.BackendGcuConnectingTip);
            return;
        }
        SetBackendStatus(WpfStrings.BackendGcuDisconnected, "#EF4444", WpfStrings.BackendGcuDisconnectedTip);
    }

    private string _lastStatusText = string.Empty;
    private string _lastStatusHex = string.Empty;
    private string _lastStatusTip = string.Empty;

    private static readonly Dictionary<string, SolidColorBrush> StatusBrushes = new(StringComparer.OrdinalIgnoreCase);

    private void SetBackendStatus(string text, string hex, string tooltip)
    {
        // 心跳每次都调这里；值没变就别再动 UI（否则每 1.4 秒新建画刷 + 触发一次布局）。
        if (string.Equals(_lastStatusText, text, StringComparison.Ordinal)
            && string.Equals(_lastStatusHex, hex, StringComparison.Ordinal)
            && string.Equals(_lastStatusTip, tooltip, StringComparison.Ordinal))
        {
            return;
        }
        _lastStatusText = text;
        _lastStatusHex = hex;
        _lastStatusTip = tooltip;
        BackendStatus.Text = text;
        BackendStatus.Foreground = StatusBrush(hex);
        BackendStatus.ToolTip = tooltip;
    }

    private static SolidColorBrush StatusBrush(string hex)
    {
        lock (StatusBrushes)
        {
            if (StatusBrushes.TryGetValue(hex, out SolidColorBrush? brush))
            {
                return brush;
            }
            brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            StatusBrushes[hex] = brush;
            return brush;
        }
    }

    private void EnsureSilentTurboButton(bool allowed)
    {
        if (allowed && SilentTurboModeButton == null)
        {
            ToggleButton button = new()
            {
                Tag = "#FB7185",
                Style = (Style)FindResource("ModeSegment"),
                Content = WpfStrings.SilentTurbo
            };
            button.Click += ModeButton_Click;
            int index = ModeGrid.Children.IndexOf(TurboModeButton);
            if (index < 0) index = ModeGrid.Children.Count;
            ModeGrid.Children.Insert(index, button);
            SilentTurboModeButton = button;
        }
        if (SilentTurboModeButton == null)
        {
            return;
        }
        if (!allowed)
        {
            ModeGrid.Children.Remove(SilentTurboModeButton);
            SilentTurboModeButton = null;
        }
    }

    private static bool HasOpenComboBox(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ComboBox { IsDropDownOpen: true })
            {
                return true;
            }
            if (HasOpenComboBox(child))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>宽屏内容区的滚轮统一转发给 MainScroll；Sliders/ComboBox 不再吃掉页面滚动。</summary>
    private void MainScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        L_Mechrevo.WpfP0.Services.WindowInteractionState.Note();
        if (e.Handled || MainScroll == null)
        {
            return;
        }
        // 下拉列表的 Popup 不在 MainScroll 的视觉树里，必须全局检查已展开的 ComboBox，
        // 否则鼠标停在列表上滚轮会带着整页滚动，列表看起来错位。
        if (HasOpenComboBox(MainScroll))
        {
            e.Handled = true;
            return;
        }
        DependencyObject? node = e.OriginalSource as DependencyObject;
        ScrollViewer? inner = null;
        while (node != null && !ReferenceEquals(node, MainScroll))
        {
            if (node is ComboBox combo && combo.IsDropDownOpen)
            {
                return;
            }
            if (node is ScrollViewer viewer && !ReferenceEquals(viewer, MainScroll))
            {
                inner = viewer;
                break;
            }
            node = VisualTreeHelper.GetParent(node);
        }
        if (inner != null)
        {
            bool canScrollInner = e.Delta > 0
                ? inner.VerticalOffset > 0
                : inner.VerticalOffset < inner.ScrollableHeight;
            if (canScrollInner)
            {
                return;
            }
        }
        MainScroll.ScrollToVerticalOffset(MainScroll.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    /// <summary>迷你窗高度完全由用户拖动决定；这里只负责记住/恢复，不再按内容自动收放。</summary>
    private void RestoreSavedMiniHeight()
    {
        try
        {
            int saved = AppConfig.Get(MiniHeightConfigKey, 0);
            if (saved <= 0) return;
            _restoringMiniHeight = true;
            double max = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 32);
            Height = Math.Clamp(saved, MinHeight, max);
        }
        catch
        {
        }
        finally
        {
            _restoringMiniHeight = false;
        }
    }

    private void ScheduleMiniHeightSave()
    {
        if (_restoringMiniHeight || _wideMode || !IsLoaded) return;
        _miniHeightSaveTimer.Stop();
        _miniHeightSaveTimer.Start();
    }

    private void SaveMiniHeight()
    {
        if (_restoringMiniHeight || _wideMode || !IsLoaded) return;
        try
        {
            int height = (int)Math.Round(ActualHeight);
            if (height >= MinHeight)
            {
                AppConfig.Set(MiniHeightConfigKey, height);
                AppConfig.Flush();
            }
        }
        catch
        {
        }
    }

    private void SyncMainScrollBar()
    {
        try
        {
            double scrollable = MainScroll.ScrollableHeight;
            bool visible = scrollable > 0.5;
            if (MainScrollBar.Visibility != (visible ? Visibility.Visible : Visibility.Collapsed))
            {
                MainScrollBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            }
            if (!visible) return;
            MainScrollBar.Maximum = scrollable;
            MainScrollBar.ViewportSize = MainScroll.ViewportHeight;
            MainScrollBar.SmallChange = 32;
            MainScrollBar.LargeChange = Math.Max(32, MainScroll.ViewportHeight * 0.8);
            _syncingMainScrollBar = true;
            MainScrollBar.Value = MainScroll.VerticalOffset;
        }
        catch
        {
        }
        finally
        {
            _syncingMainScrollBar = false;
        }
    }

    private void MainScrollBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingMainScrollBar) return;
        try
        {
            MainScroll.ScrollToVerticalOffset(e.NewValue);
        }
        catch
        {
        }
    }

    internal void ReloadCapabilities()
    {
        ApplyCapabilities();
        RefreshFromBackend();
    }

    private void ApplyCapabilities()
    {
        if (_backendProbe?.Capabilities is not MechrevoDeviceCapabilities caps)
        {
            return;
        }
        try
        {
            var hw = _backendProbe?.Hw;
            bool umiGpuMode = L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsUmi;
            bool nucNoGpuSwitch = L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsIntelNuc;
            bool gpuRowHidden = hw?.GpuRowHiddenByGcuReports == true;
        bool gpuHotSwapCap = L_Mechrevo.WpfP0.Services.WpfBackend.FeatureOrHardware("GpuHotSwap", L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("GpuHotSwap"));
        bool directSupported = L_Mechrevo.WpfP0.Services.WpfBackend.FeatureOrHardware("GpuModeSwitch", L_Mechrevo.WpfP0.Services.WpfBackend.SupportsDgpuDirectIfKnown ?? false);
        bool gpuSwitchSupported = L_Mechrevo.WpfP0.Services.WpfBackend.FeatureOrHardware("GpuModeSwitch", hw?.CanOfferGpuModeSwitch ?? (L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("DgpuDirect") || L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("IgpuOnly") || gpuHotSwapCap));
            GpuDirectButton.Visibility = directSupported ? Visibility.Visible : Visibility.Collapsed;
            bool dgpuPresent = hw != null && (L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration != MechrevoLite.Gpu.DgpuGenerationKind.NoDgpu || hw.DgpuEverPresent);
            bool noSwitchButHasDgpu = !gpuSwitchSupported && dgpuPresent;
            // 核显机型（无界/星耀 APU）：没有显卡模式可切，但显卡传感器（温度/占用/副扇转速）就在这一行，
            // 所以这一行照样显示，只把三档切换按钮藏起来（标题退化成「显卡」）。
            bool igpuSensorPresent = L_Mechrevo.WpfP0.Services.WpfBackend.GpuTelemetryCapability;
            bool gpuModeSwitchable = gpuSwitchSupported || directSupported
                || gpuHotSwapCap
                || umiGpuMode || noSwitchButHasDgpu;
            // 本机没有独显（核显机型）：这一段只保留「显卡」标题行与右侧传感器（温度/占用/副扇转速），
            // 三档显卡模式按钮一律不显示 —— 没有可切的目标。
            bool igpuOnlyMachine = hw != null && L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.NoDgpu && !hw.DgpuEverPresent;
            bool gpuModeRowVisible = gpuSwitchSupported && !igpuOnlyMachine;
            _gpuModeRowVisibleCache = gpuModeRowVisible;
            GpuSection.Visibility = (!nucNoGpuSwitch
                && (igpuOnlyMachine || (!gpuRowHidden && (gpuModeSwitchable || igpuSensorPresent || dgpuPresent))))
                ? Visibility.Visible
                : Visibility.Collapsed;
            GpuModeRow.Visibility = gpuModeRowVisible ? Visibility.Visible : Visibility.Collapsed;
            GpuPendingText.Visibility = gpuModeRowVisible ? GpuPendingText.Visibility : Visibility.Collapsed;
            IgpuSavingHost.Visibility = gpuModeRowVisible ? Visibility.Visible : Visibility.Collapsed;
            RefreshFanSpeedRow();
            GpuSectionHeader.Text = gpuModeSwitchable && !igpuOnlyMachine
                ? WpfStrings.OriginalStyleWindow_Text_15
                : WpfStrings.L("显卡", "Graphics");
            bool localIccAvailable = IccHelper.HasFactoryIccFile() || IccHelper.ListCustomIccFiles().Count > 0;
            L_Mechrevo.WpfP0.Services.DisplayPlatformFacts platform = L_Mechrevo.WpfP0.Services.DisplayPlatformFacts.Read();
            bool hasWindowsRefresh = platform.WindowsRefreshAvailable;
            ScreenSection.Visibility = (L_Mechrevo.WpfP0.Services.WpfBackend.SupportsFeature("RefreshRate", hasWindowsRefresh || platform.WmiBrightnessAvailable || _backendProbe?.Hw?.SupportsDisplayRefresh == true) || SupportsOemCalibration || SupportsLcdOverdrive || SupportsMiniled || localIccAvailable) ? Visibility.Visible : Visibility.Collapsed;
            AutoRefreshSwitch.Visibility = platform.AutoRefreshVisible ? Visibility.Visible : Visibility.Collapsed;
            bool hasKeyboard = EcKeyboardActive
? EcKeyboardControllable
: L_Mechrevo.WpfP0.Services.WpfBackend.FeatureState("KeyboardLight") == 1
|| L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily;
// 灯光硬件自主的机型（星耀 KBST）：软件只能设超时，不显示键盘灯开关/效果行。
if (hasKeyboard && L_Mechrevo.WpfP0.Services.WpfBackend.KeyboardLightHardwareAutonomous)
{
hasKeyboard = false;
}
        // 旧判据只算硬件事实，门控与 shadow 统一交给 ResolveLightChannel（同一功能不判两次）
        bool legacyLightbar = (hw?.SupportsLightbar ?? false)
            || _services?.Lighting.LocalLightbarSupported == true
            || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily;
        bool hasLightbar = ResolveLightChannel(LightingTopics.Lightbar, legacyLightbar);
        bool legacyLogo = (hw?.SupportsLogoLight ?? false)
            || _services?.Lighting.LocalLogoSupported == true;
        bool hasLogo = ResolveLightChannel(LightingTopics.Logo, legacyLogo);
            bool hasHinge = _backendProbe?.SupportsHingeLight == true;
            bool hasSync = _backendProbe?.SupportsSyncLight == true;
            bool xingyaoLightIdle = XingyaoQuickApplicable();
            LightingSection.Visibility = (hasKeyboard || hasLightbar || hasLogo || hasHinge || hasSync || xingyaoLightIdle) ? Visibility.Visible : Visibility.Collapsed;
            KeyboardLightRow.Visibility = hasKeyboard ? Visibility.Visible : Visibility.Collapsed;
            LogoLightRow.Visibility = hasLogo ? Visibility.Visible : Visibility.Collapsed;
            LightHingeRow.Visibility = hasHinge ? Visibility.Visible : Visibility.Collapsed;
            LightSyncRow.Visibility = hasSync ? Visibility.Visible : Visibility.Collapsed;
            FillKeyboardEffects();
  FillLightChannelEffects();
  FillLightIdleOptions();
  _services?.Lighting.ApplyHardwareLightIdleTimer();
  _ = SyncLightSwitchesFromHardwareAsync();
  // 机型/后端相关的那几项判据已挪到 FeatureVisibility.CustomMode，这里不再本地重算。
            bool allowPerfOnBattery = AppConfig.Is("perf_allow_on_battery")
                && System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
                    != System.Windows.Forms.PowerLineStatus.Online;
            // 自定义入口的判据在后端（FeatureVisibility.CustomMode），界面只取结论：
            // 换界面时判据还在后端，不会因为重写界面把入口丢掉。
            bool customAllowed = WpfBackend.ShowCustomMode(IsEcModeActive);
            CustomModeButton.Visibility = customAllowed ? Visibility.Visible : Visibility.Collapsed;
            ExtremeModeButton.Visibility = L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsIntelNuc ? Visibility.Visible : Visibility.Collapsed;
            ApplyModeSegmentDensity();
            // 原版只保证静音/平衡；部分 30 系机型没有狂暴档 ⇒ 隐藏狂暴按钮，30 系配置行随之隐藏。
            // 仅 Intel NUC/UMI 控制台在 TurboModeSupport=0 时仍提供三档；
        // LNL 无界/星耀等办公本如果上报不支持狂暴，必须继续隐藏，不能强制显示。
        bool vendorNucModes = L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsIntelNuc
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsWujieSmuApu
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu;
        TurboModeButton.Visibility = (ShouldShowTurboMode(caps) || vendorNucModes || HasNoFirmwareCustomSlot())
            ? Visibility.Visible
            : Visibility.Collapsed;
            // 50 系默认两个狂暴；其它机型默认只显示狂暴。GCU 明确不支持才隐藏。
            bool silentTurboAllowed = ShouldShowSilentTurbo(caps);
            EnsureSilentTurboButton(silentTurboAllowed);
            // 预览用：强制显示五模式，不改变实际档位能力。
            bool forceFiveModes = string.Equals(
                    Environment.GetEnvironmentVariable("LMECHREVO_FORCE_FIVE_MODES"), "1", StringComparison.Ordinal)
                || MechrevoLite.AppConfig.Get("force_five_modes", 0) == 1;
            if (forceFiveModes)
            {
                CustomModeButton.Visibility = Visibility.Visible;
                TurboModeButton.Visibility = Visibility.Visible;
                EnsureSilentTurboButton(true);
                if (SilentTurboModeButton != null)
                {
                    SilentTurboModeButton.Visibility = Visibility.Visible;
                    SilentTurboModeButton.Content = WpfStrings.SilentTurbo;
                }
                if (TurboModeButton.Content is TextBlock turboPreview)
                {
                    turboPreview.Text = WpfStrings.TurboHighEnergy;
                }
            }
            // 50 系的静音狂暴是在这里动态插入的；插入后必须重新按 5 按钮密度排版。
            ApplyModeSegmentDensity();
            if (!forceFiveModes && TurboModeButton.Content is TextBlock turboLabel)
            {
                turboLabel.Text = silentTurboAllowed ? WpfStrings.TurboHighEnergy : WpfStrings.OriginalStyleWindow_Text_22;
            }
            BuildMoreSwitches();
            // 动态插入/显示第 5 个模式按钮后，重新按当前窗口宽度分配各 section，
            // 否则 WrapPanel 子项会按内容宽度撑开，右侧被窗口裁掉。
            UpdateContentWidth();
            BackendProbe probe = _backendProbe;
            FanTile.Visibility = probe.SupportsQuick("fanboost") ? Visibility.Visible : Visibility.Collapsed;
            CameraTile.Visibility = probe.SupportsQuick("webcam") ? Visibility.Visible : Visibility.Collapsed;
            MicTile.Visibility = probe.SupportsQuick("micmute") ? Visibility.Visible : Visibility.Collapsed;
            WinKeyTile.Visibility = probe.SupportsQuick("winkey") ? Visibility.Visible : Visibility.Collapsed;
            ScreenOffTile.Visibility = probe.SupportsQuick("monitoroff") ? Visibility.Visible : Visibility.Collapsed;
            InitScreenColorControls();
            ApplyUiVisibilityFromConfig();
            ApplyBatteryLimitVisibility();
        }
        catch
        {
        }
    }

    /// <summary>灯光通道能力：门控求值 + 影子日志都由服务层负责（界面只问结果）。</summary>

    // ── 星耀 / NUC 专用通道：由服务层的后端桥转发，界面不直连硬件类型 ──

    /// <summary>星耀平台（AMD SMU 系）判定。</summary>
    private static bool IsXingyaoPlatform => L_Mechrevo.WpfP0.Services.WpfBackend.IsXingyaoPlatform;

    /// <summary>星耀性能档是否适用。</summary>
    private static bool XingyaoPerfApplicable() =>
        L_Mechrevo.WpfP0.Services.WpfBackend.XingyaoPerformanceModeApplicable(L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram);

    /// <summary>星耀快捷键是否适用。</summary>
    private static bool XingyaoQuickApplicable() =>
        L_Mechrevo.WpfP0.Services.WpfBackend.XingyaoQuickSwitchApplicable(L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram);

    /// <summary>NUC 极致狂暴的虚拟档位常量。</summary>
    private const int NucExtremeVisualMode = L_Mechrevo.WpfP0.Services.WpfBackend.NucExtremeVisualMode;

    /// <summary>小窗用的灯光通道能力查询（同一套门控与影子日志，调用点标 "mini"）。</summary>
    internal bool ResolveLightChannelForMini(string topic, bool legacySupport) =>
        _services?.Lighting.ResolveChannelSupport(topic, legacySupport, "mini") ?? legacySupport;

    private bool ResolveLightChannel(string topic, bool legacySupport) =>
        _services?.Lighting.ResolveChannelSupport(topic, legacySupport, "wide") ?? legacySupport;

    internal void ApplyUiVisibilityFromConfig()
    {
        if (_backendProbe == null)
        {
            return;
        }
        var hw = _backendProbe.Hw;
        MechrevoDeviceCapabilities? caps = _backendProbe.Capabilities;
        string igpuMode = AppConfig.GetString("igpu_only_ui") ?? "auto";
        bool igpuSupported = L_Mechrevo.WpfP0.Services.WpfBackend.FeatureOrHardware("IgpuOnly", L_Mechrevo.WpfP0.Services.WpfBackend.CanOfferIgpuOnlyIfKnown ?? ((L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("IgpuOnly")) || (hw?.SupportsIgpuOnly ?? false)));
        if (hw?.GpuRowHiddenByGcuReports == true)
        {
            GpuEcoButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            GpuEcoButton.Visibility = ResolveRowVisibility(igpuMode, igpuSupported);
        }
        GpuEcoColumn.Width = GpuEcoButton.Visibility == Visibility.Visible
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        if (GpuEcoButton.Visibility == Visibility.Visible && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsIntelNuc)
        {
            GpuSection.Visibility = Visibility.Visible;
        }
        bool keyboard = EcKeyboardActive
            ? EcKeyboardControllable
            : L_Mechrevo.WpfP0.Services.WpfBackend.FeatureState("KeyboardLight") == 1
                || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily;
        // shadow 的 old 必须是独立算出来的旧判据，不能拿门控结果自证。
        bool legacyKeyboard = (hw?.SupportsKeyboard ?? false) || (EcKeyboardActive && EcKeyboardControllable) || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily;
        keyboard = ResolveLightChannel(LightingTopics.Keyboard, legacyKeyboard);

        bool hasStrip = L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("Lightbar") || (hw?.SupportsLightbar ?? false)
            || _services?.Lighting.LocalLightbarSupported == true;
        bool legacyStrip = hasStrip;
        hasStrip = ResolveLightChannel(LightingTopics.Lightbar, legacyStrip);
        bool hasLogo = L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("LogoLight") || (hw?.SupportsLogoLight ?? false)
            || _services?.Lighting.LocalLogoSupported == true;
        bool legacyLogo = hasLogo;
        hasLogo = ResolveLightChannel(LightingTopics.Logo, legacyLogo);
        bool hasHinge = _backendProbe?.SupportsHingeLight == true;
        bool hasSync = _backendProbe?.SupportsSyncLight == true;
        bool legacyHinge = hasHinge;
        bool legacySync = hasSync;
        hasHinge = ResolveLightChannel(LightingTopics.Hinge, legacyHinge);
        hasSync = ResolveLightChannel(LightingTopics.Sync, legacySync);
        KeyboardLightRow.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
        LightStripRow.Visibility = ResolveRowVisibility(AppConfig.GetString("light_strip_ui") ?? "auto", hasStrip);
        LogoLightRow.Visibility = ResolveRowVisibility(AppConfig.GetString("light_logo_ui") ?? "auto", hasLogo);


        LightHingeRow.Visibility = hasHinge ? Visibility.Visible : Visibility.Collapsed;
        LightSyncRow.Visibility = hasSync ? Visibility.Visible : Visibility.Collapsed;


        InitPerfConfigRow();
        RefreshPerfConfigVisibility(_services?.Performance.CurrentMode ?? _backendProbe?.CurrentMode ?? -1);
        // ⭐⭐ 2026-10-26（task-18）：实验行按**能力位**显隐（Gen30 / 宝龙达 / 无界 / GCU），
        //   不再只看“显卡是不是 Gen30”。不支持 ⇒ 连行都不留（与旧 WinForms ChargeSliderSupported 同源）。
        bool chargeExperimentSupported = WideChargeExperimentSupported;
        ChargeSliderToggle.Visibility = chargeExperimentSupported ? Visibility.Visible : Visibility.Collapsed;
        if (!chargeExperimentSupported)
        {
            BatteryLimitSlider.Visibility = Visibility.Collapsed;
            if (ChargeGatePinToggle != null) ChargeGatePinToggle.Visibility = Visibility.Collapsed;
            BatteryLimitSliderText.Visibility = Visibility.Collapsed;
        }
        bool liquidSupported = L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("LiquidCooling") || (hw?.SupportsLiquidCooling ?? false);
        LiquidSection.Visibility = (AppConfig.Is("force_liquid_cooling_menu") || liquidSupported) ? Visibility.Visible : Visibility.Collapsed;
        RefreshLiquidCoolingUi();
        _wideWindow?.RefreshLiquidCooling();
        bool xingyaoLightIdle = XingyaoQuickApplicable();
        LightingSection.Visibility = (KeyboardLightRow.Visibility == Visibility.Visible
            || LightStripRow.Visibility == Visibility.Visible
            || LogoLightRow.Visibility == Visibility.Visible
            || LightHingeRow.Visibility == Visibility.Visible
            || LightSyncRow.Visibility == Visibility.Visible
            || xingyaoLightIdle) ? Visibility.Visible : Visibility.Collapsed;
        try
        {
            WideUiVisibilityChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[wide-ui] 通知宽屏刷新可见性失败（已吞掉）：" + ex.Message);
        }
    }

    private static Visibility ResolveRowVisibility(string mode, bool supported)
    {
        if (string.Equals(mode, "show", StringComparison.OrdinalIgnoreCase))
        {
            return Visibility.Visible;
        }
        if (string.Equals(mode, "hide", StringComparison.OrdinalIgnoreCase))
        {
            return Visibility.Collapsed;
        }
        return supported ? Visibility.Visible : Visibility.Collapsed;
    }

    private WaterCoolerRoutingService? EnsureWaterCoolerRouting()
    {
        if (_waterCoolerRouting != null)
        {
            return _waterCoolerRouting;
        }
        if (_backendProbe == null)
        {
            return null;
        }
        try
        {
            _waterCoolerRouting = new WaterCoolerRoutingService(_backendProbe.Hw, _backendProbe.Service);
            _waterCoolerRouting.RouteChanged += () =>
            {
                try
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        RefreshLiquidCoolingUi();
                        _wideWindow?.RefreshLiquidCooling();
                    }));
                }
                catch
                {
                }
            };
            _ = _waterCoolerRouting.InitializeAsync();
            return _waterCoolerRouting;
        }
        catch
        {
            return null;
        }
    }

    internal bool WideLiquidVisible =>
        MechrevoLite.AppConfig.Is("force_liquid_cooling_menu")
        || EnsureWaterCoolerRouting()?.Route != LiquidCoolingControlRoute.None
        || _backendProbe?.Hw?.SupportsLiquidCooling == true
        || L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("LiquidCooling");

    internal bool WideLiquidSupported =>
        MechrevoLite.AppConfig.Is("force_liquid_cooling_menu")
        || EnsureWaterCoolerRouting()?.Route is LiquidCoolingControlRoute.Gcu or LiquidCoolingControlRoute.DirectBle;

    internal bool WideLiquidConnected
    {
        get
        {
            WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
            if (routing == null)
            {
                return false;
            }
            return routing.IsGcuRoute ? _backendProbe?.Hw?.LcReportedConnected == true : routing.IsBleConnected;
        }
    }

    internal int WideLiquidPump => EnsureWaterCoolerRouting()?.PumpProfile ?? -1;

    internal bool WideLiquidUsesBlePumpProfiles => EnsureWaterCoolerRouting()?.IsBleRoute == true;

    internal int WideLiquidFan => EnsureWaterCoolerRouting()?.FanProfile ?? -1;

    internal string WideLiquidStatus => EnsureWaterCoolerRouting()?.StatusText ?? WpfStrings.OriginalStyleWindow_xaml_Content_3;

    internal async Task<bool> WideSetLiquidPumpAsync(int profile)
    {
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        if (routing == null || !routing.IsGcuRoute && !routing.IsBleRoute)
        {
            return false;
        }
        bool ok = await routing.SetPumpAsync(profile);
        if (ok)
        {
            RefreshLiquidCoolingUi();
            RefreshFromBackend();
        }
        return ok;
    }

    internal async Task<bool> WideSetLiquidFanAsync(int profile)
    {
        bool ok = await DashboardCommands.SetLiquidFanAsync(profile);
        if (ok)
        {
            RefreshLiquidCoolingUi();
            RefreshFromBackend();
        }
        return ok;
    }

    internal async Task<bool> WideRefreshLiquidAsync()
    {
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        if (routing == null)
        {
            return false;
        }
        try
        {
            bool ok = await routing.RefreshAsync();
            RefreshLiquidCoolingUi();
            RefreshFromBackend();
            return ok;
        }
        catch
        {
            return false;
        }
    }

    internal Task<bool> WideLiquidStatusActionAsync()
    {
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        if (routing?.IsBleRoute == true)
        {
            routing.Disconnect();
            RefreshLiquidCoolingUi();
            return Task.FromResult(true);
        }
        if (routing?.IsObservedBle == true)
        {
            return ReconnectBleLiquidAsync(routing);
        }
        return WideRefreshLiquidAsync();
    }

    private async Task<bool> ReconnectBleLiquidAsync(WaterCoolerRoutingService routing)
    {
        bool ok = await routing.ReconnectAsync();
        RefreshLiquidCoolingUi();
        return ok;
    }

    internal WaterCoolerRoutingService? WideLiquidRouting => EnsureWaterCoolerRouting();

    internal bool WideLiquidCurveSupported =>
        MechrevoLite.AppConfig.Is("force_liquid_cooling_menu")
        || EnsureWaterCoolerRouting()?.IsBleRoute == true;

    internal IReadOnlyList<WaterCoolerCurvePoint> WideLiquidCurvePoints =>
        EnsureWaterCoolerRouting()?.CurvePoints ?? WaterCoolerCurve.DefaultPoints;

    internal bool WideLiquidCurveEnabled => EnsureWaterCoolerRouting()?.CurveEnabled == true;

    internal void WideOpenLiquidCurve()
    {
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        if (routing == null || !routing.IsBleRoute)
        {
            return;
        }
        new WaterCoolerCurveWindow(routing) { Owner = this }.ShowDialog();
        RefreshLiquidCoolingUi();
        _wideWindow?.RefreshLiquidCooling();
    }

    internal async Task<bool> WideSetLiquidCurveAsync(IReadOnlyList<WaterCoolerCurvePoint> points, int pumpStart = 55, int pumpTurbo = 90)
    {
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        if (routing == null)
        {
            return false;
        }
        bool ok = await routing.SetCurveAsync(points, pumpStart, pumpTurbo);
        if (ok)
        {
            RefreshLiquidCoolingUi();
            _wideWindow?.RefreshLiquidCooling();
        }
        return ok;
    }

    internal bool WideLiquidLightSupported =>
        MechrevoLite.AppConfig.Is("force_liquid_cooling_menu")
        || EnsureWaterCoolerRouting()?.SupportsLight == true;

    internal System.Drawing.Color WideLiquidLightColor => EnsureWaterCoolerRouting()?.LightColor ?? LiquidCoolingLightService.SavedColor;

    internal string WideLiquidLightProfile => EnsureWaterCoolerRouting()?.LightProfile ?? LiquidCoolingLightService.SavedProfile;

    internal IReadOnlyList<LiquidLightOption> WideLiquidLightOptions =>
        EnsureWaterCoolerRouting()?.LightOptions ?? LiquidCoolingLightService.Options(_backendProbe?.Hw);

    internal async Task<bool> WideApplyLiquidLightAsync(string profile, System.Drawing.Color color)
    {
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        if (routing == null || !routing.SupportsLight)
        {
            return false;
        }
        bool ok = await routing.ApplyLightAsync(profile, color);
        if (ok)
        {
            RefreshLiquidCoolingUi();
            RefreshFromBackend();
        }
        return ok;
    }

    private void RefreshLiquidCoolingUi()
    {
        EnsureLiquidLightRow();
        if (LiquidBody.Visibility != Visibility.Visible)
        {
            // 折叠状态只保留区域的显隐，不刷新隐藏的下拉/灯光控件。
            bool forceCollapsed = MechrevoLite.AppConfig.Is("force_liquid_cooling_menu");
            LiquidSection.Visibility = (forceCollapsed || _backendProbe?.Hw?.SupportsLiquidCooling == true
                || L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("LiquidCooling")
                || EnsureWaterCoolerRouting()?.Route != LiquidCoolingControlRoute.None)
                ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        try
        {
            WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
            bool force = MechrevoLite.AppConfig.Is("force_liquid_cooling_menu");
            bool visible = force
                || routing?.Route != LiquidCoolingControlRoute.None
                || _backendProbe?.Hw?.SupportsLiquidCooling == true
                || L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("LiquidCooling");
            LiquidSection.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible)
            {
                return;
            }
            bool gcuSupported = routing?.IsGcuRoute == true
                || (routing == null && _backendProbe?.Hw?.SupportsLiquidCooling == true);
            bool bleSupported = routing?.IsBleRoute == true;
            // 强制水冷菜单同时放开控件，仅供本机查看；未连接时点击下发仍会按路由失败。
            if (!force && !gcuSupported && !bleSupported)
            {
                LiquidStatusButton.Content = WpfStrings.OriginalStyleWindow_xaml_Content_3;
                LiquidPumpCombo.IsEnabled = false;
                LiquidFanCombo.IsEnabled = false;
                LiquidCurveButton.Visibility = Visibility.Visible;
            LiquidPairButton.Visibility = Visibility.Visible;
                LiquidPairButton.Visibility = Visibility.Visible;
                RefreshLiquidLightUi();
                return;
            }
            LiquidStatusButton.Content = WideLiquidConnected ? "已连接" : "未连接";
            bool curveEnabled = routing?.CurveEnabled == true;
            LiquidPumpCombo.IsEnabled = !curveEnabled;
            LiquidFanCombo.IsEnabled = true;
            LiquidCurveButton.Visibility = Visibility.Visible;
            _syncingLiquid = true;
            SyncLiquidPumpChoices(LiquidPumpCombo, bleSupported, curveEnabled);
            SelectComboByTag(LiquidPumpCombo, curveEnabled ? -1 : (routing?.PumpProfile ?? _backendProbe?.Hw?.LcPumpControl ?? -1));
            if (curveEnabled)
            {
                SelectComboByString(LiquidFanCombo, "curve");
            }
            else
            {
                SelectComboByTag(LiquidFanCombo, routing?.FanProfile ?? _backendProbe?.Hw?.LcFanControl ?? -1);
            }
            _syncingLiquid = false;
            RefreshLiquidLightUi();
        }
        catch
        {
        }
    }

    private void EnsureLiquidLightRow()
    {
        if (_liquidLightRow != null)
        {
            return;
        }
        Grid row = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock
        {
            Text = WpfStrings.TitleText_Text_2,
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        _liquidLightCombo = new ComboBox
        {
            Style = (Style)FindResource("RoundCombo"),
            Margin = new Thickness(0, 0, 12, 0)
        };
        _liquidLightCombo.SelectionChanged += async (_, _) => await LiquidLight_SelectionChangedAsync();
        Grid.SetColumn(_liquidLightCombo, 1);
        row.Children.Add(_liquidLightCombo);
        _liquidLightColorButton = new Button
        {
            Content = WpfStrings.MultiColorLabel_Text,
            Style = (Style)FindResource("MiniButton"),
            MinWidth = 52,
            Margin = new Thickness(0, 0, 8, 0)
        };
        _liquidLightColorButton.Click += async (_, _) => await LiquidColor_ClickAsync();
        Grid.SetColumn(_liquidLightColorButton, 2);
        row.Children.Add(_liquidLightColorButton);
        _liquidLightStatus = new TextBlock
        {
            Style = (Style)FindResource("MutedText"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(_liquidLightStatus, 3);
        row.Children.Add(_liquidLightStatus);
        // 水冷灯光行必须放在 LiquidBody 内部：
        // 放到 LiquidSection.Children 会在水冷折叠后留在标题下面，
        // 表现为“水冷控制叠在一起 / 灯光行悬空”。
        LiquidBody.Children.Add(row);
        _liquidLightRow = row;
    }

    private void RefreshLiquidLightUi()
    {
        if (_liquidLightRow == null)
        {
            return;
        }
        bool supported = WideLiquidLightSupported;
        // 水冷区可见时，灯光行也要可见；没有水冷/没有灯光能力时置灰并说明，
        // 不再整行隐藏（本机原话：看不到水冷灯光控制 UI）。
        _liquidLightRow.Visibility = LiquidSection.Visibility == Visibility.Visible
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!supported)
        {
            if (_liquidLightCombo != null)
            {
                _liquidLightCombo.Items.Clear();
                _liquidLightCombo.Items.Add(new ComboBoxItem { Content = "未连接/不支持", Tag = "" });
                _liquidLightCombo.SelectedIndex = 0;
                _liquidLightCombo.IsEnabled = false;
            }
            if (_liquidLightColorButton != null)
            {
                _liquidLightColorButton.IsEnabled = false;
            }
            if (_liquidLightStatus != null)
            {
                _liquidLightStatus.Text = "水冷未连接";
            }
            return;
        }
        IReadOnlyList<LiquidLightOption> options = WideLiquidLightOptions;
        string saved = WideLiquidLightProfile;
        int selected = 0;
        _syncingLiquidLight = true;
        try
        {
            if (_liquidLightCombo != null)
            {
                _liquidLightCombo.Items.Clear();
                for (int i = 0; i < options.Count; i++)
                {
                    LiquidLightOption option = options[i];
                    _liquidLightCombo.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Profile });
                    if (string.Equals(option.Profile, saved, StringComparison.Ordinal))
                    {
                        selected = i;
                    }
                }
                _liquidLightCombo.SelectedIndex = selected;
                _liquidLightCombo.IsEnabled = true;
            }
            if (_liquidLightColorButton != null)
            {
                _liquidLightColorButton.Background = new SolidColorBrush(ToMediaColor(WideLiquidLightColor));
                _liquidLightColorButton.IsEnabled = true;
            }
            if (_liquidLightStatus != null)
            {
                _liquidLightStatus.Text = string.IsNullOrWhiteSpace(saved) ? "" : WpfStrings.SavedPrefix + saved;
            }
        }
        finally
        {
            _syncingLiquidLight = false;
        }
    }

    private async Task LiquidLight_SelectionChangedAsync()
    {
        if (_syncingLiquidLight || _liquidLightCombo?.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        string profile = item.Tag as string ?? "";
        if (profile.Length == 0)
        {
            return;
        }
        bool ok = await WideApplyLiquidLightAsync(profile, WideLiquidLightColor);
        if (_liquidLightStatus != null)
        {
            _liquidLightStatus.Text = ok ? WpfStrings.LightLiquidSent : WpfStrings.LightLiquidFailed;
        }
    }

    private async Task LiquidColor_ClickAsync()
    {
        ColorPickerWindow picker = new(WideLiquidLightColor);
        if (picker.ShowDialog() != true || picker.Result is not System.Drawing.Color color)
        {
            return;
        }
        EnsureWaterCoolerRouting()?.SaveLightColor(color);
        string profile = WideLiquidLightProfile;
        if (!LiquidCoolingLightService.IsCustom(profile))
        {
            profile = "custom_static";
        }
        bool ok = await WideApplyLiquidLightAsync(profile, color);
        if (_liquidLightStatus != null)
        {
            _liquidLightStatus.Text = ok ? WpfStrings.LiquidColorSent : WpfStrings.LiquidColorFailed;
        }
    }

    private static System.Windows.Media.Color ToMediaColor(System.Drawing.Color color) =>
        System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B);

    private static void SelectComboByString(ComboBox combo, string value)
    {
        if (combo == null)
        {
            return;
        }
        foreach (object item in combo.Items)
        {
            if (item is ComboBoxItem comboItem
                && string.Equals(comboItem.Tag as string, value, StringComparison.OrdinalIgnoreCase))
            {
                int index = combo.Items.IndexOf(comboItem);
                if (combo.SelectedIndex != index)
                {
                    combo.SelectedIndex = index;
                }
                return;
            }
        }
    }

    internal static void SyncLiquidPumpChoices(ComboBox combo, bool directBle, bool curveEnabled)
    {
        foreach (ComboBoxItem item in combo.Items.OfType<ComboBoxItem>())
        {
            switch (item.Tag as string)
            {
                case "-1":
                    item.Content = curveEnabled ? WpfStrings.L("曲线控制", "Curve controlled") : WpfStrings.AutoOption;
                    break;
                case "0":
                    item.Content = directBle ? WpfStrings.L("巡航", "Cruise") : "45%";
                    break;
                case "1":
                    item.Visibility = directBle ? Visibility.Collapsed : Visibility.Visible;
                    item.IsEnabled = !directBle;
                    break;
                case "2":
                    item.Content = directBle ? WpfStrings.L("极速", "Turbo") : "90%";
                    break;
            }
        }
    }

    private static void SelectComboByTag(ComboBox combo, int value)
    {
        if (combo == null)
        {
            return;
        }
        foreach (object item in combo.Items)
        {
            if (item is ComboBoxItem comboItem
                && int.TryParse(comboItem.Tag as string, out int tag)
                && tag == value)
            {
                int index = combo.Items.IndexOf(comboItem);
                if (combo.SelectedIndex != index)
                {
                    combo.SelectedIndex = index;
                }
                return;
            }
        }
    }

    private async void LiquidStatus_Click(object sender, RoutedEventArgs e)
    {
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        if (routing?.IsBleRoute == true)
        {
            routing.Disconnect();
            RefreshLiquidCoolingUi();
            StatusText.Text = WpfStrings.LiquidBleDisconnected;
            return;
        }
        if (routing?.IsObservedBle == true)
        {
            LiquidStatusButton.IsEnabled = false;
            try
            {
                bool ok = await routing.ReconnectAsync();
                RefreshLiquidCoolingUi();
                StatusText.Text = ok ? WpfStrings.LiquidConnected : WpfStrings.LiquidDisconnected;
            }
            finally
            {
                LiquidStatusButton.IsEnabled = true;
            }
            return;
        }
        if (_backendProbe?.Service == null)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_51;
            return;
        }
        try
        {
            LiquidStatusButton.IsEnabled = false;
            await _backendProbe.Service.RefreshLiquidCoolingStatus();
            RefreshLiquidCoolingUi();
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_52;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_53 + ex.Message;
        }
        finally
        {
            LiquidStatusButton.IsEnabled = true;
        }
    }

    private async void LiquidPump_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLiquid || LiquidPumpCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        if (routing == null || (!routing.IsGcuRoute && !routing.IsBleRoute))
        {
            return;
        }
        int profile = int.TryParse(item.Tag as string, out int parsed) ? parsed : -1;
        bool ok = await routing.SetPumpAsync(profile);
        StatusText.Text = ok ? WpfStrings.LiquidPumpSent : WpfStrings.LiquidPumpFailed;
    }

    private async void LiquidFan_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLiquid || LiquidFanCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        string tag = item.Tag as string ?? "";
        if (string.Equals(tag, "curve", StringComparison.OrdinalIgnoreCase))
        {
            LiquidCurve_Click(sender, e);
            return;
        }
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        if (routing == null || (!routing.IsGcuRoute && !routing.IsBleRoute))
        {
            return;
        }
        int profile = int.TryParse(tag, out int parsed) ? parsed : -1;
        bool ok = await routing.SetFanAsync(profile);
        StatusText.Text = ok ? WpfStrings.LiquidFanSent : WpfStrings.LiquidFanFailed;
    }

    private void LiquidCurve_Click(object sender, RoutedEventArgs e)
    {
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        new WaterCoolerCurveWindow(routing) { Owner = this }.ShowDialog();
        RefreshLiquidCoolingUi();
    }

    private void LiquidPair_Click(object sender, RoutedEventArgs e)
    {
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        new WaterCoolerPairingWindow(routing) { Owner = this }.ShowDialog();
        RefreshLiquidCoolingUi();
    }

    internal void WideOpenLiquidPairing()
    {
        WaterCoolerRoutingService? routing = EnsureWaterCoolerRouting();
        new WaterCoolerPairingWindow(routing) { Owner = this }.ShowDialog();
        RefreshLiquidCoolingUi();
        _wideWindow?.RefreshLiquidCooling();
    }



    private void InitPerfConfigRow()
    {
        if (_perfConfigBuilt)
        {
            return;
        }
        _perfConfigBuilt = true;
        int count = Math.Max(1, MechrevoLite.Mode.ModeSettings.ProfileCount);
        ComboBox[] combos = { PerfConfigSilentCombo, PerfConfigBalancedCombo, PerfConfigTurboCombo };
        _syncingPerfConfig = true;
        foreach (ComboBox combo in combos)
        {
            combo.Items.Clear();
            for (int i = 0; i < count; i++)
            {
                combo.Items.Add(new ComboBoxItem { Content = WpfStrings.OriginalStyleWindow_xaml_Content_3 + (i + 1), Tag = i.ToString() });
            }
        }
        _syncingPerfConfig = false;
    }

    private void RefreshPerfConfigVisibility(int currentMode)
    {
        var hw = _backendProbe?.Hw;
        // 只看「GCU 本身是 30 系」：显卡是 30 系但 GCU 不是 30 系时不显示模式×配置。
        bool gcu30 = L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected && L_Mechrevo.WpfP0.Services.WpfBackend.IsGcu30Variant;
        bool profileConfig = gcu30
                && !(L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily);
        bool show = profileConfig && currentMode >= 0 && currentMode <= 2;
        // 30 系配置下拉必须和对应性能模式按钮一起显隐；部分 30 系只有静音/平衡两档。
        PerfConfigSilentGroup.Visibility = SilentModeButton.Visibility;
        PerfConfigBalancedGroup.Visibility = BalancedModeButton.Visibility;
        PerfConfigTurboGroup.Visibility = TurboModeButton.Visibility;
        bool anyModeVisible = PerfConfigSilentGroup.Visibility == Visibility.Visible
            || PerfConfigBalancedGroup.Visibility == Visibility.Visible
            || PerfConfigTurboGroup.Visibility == Visibility.Visible;
        PerfConfigRow.Visibility = (show && anyModeVisible) ? Visibility.Visible : Visibility.Collapsed;
        PerfConfigPanel.Visibility = (show && anyModeVisible) ? Visibility.Visible : Visibility.Collapsed;
        PerfConfigEditButton.Visibility = (show && anyModeVisible) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshPerfConfigSelections()
    {
        try
        {
            // 显式绑定三个视觉模式，⛔ 不再依赖 ComboBox.Tag 反查；
            // 避免切模式/切配置时把另一个模式的配置号读到当前下拉。
            (ComboBox Combo, int VisualMode)[] combos =
            {
                (PerfConfigSilentCombo, 2),
                (PerfConfigBalancedCombo, 0),
                (PerfConfigTurboCombo, 1)
            };
            _syncingPerfConfig = true;
            foreach ((ComboBox combo, int visualMode) in combos)
            {
                combo.SelectedIndex = Math.Clamp(
                    MechrevoLite.Mode.ModeSettings.GetProfile(visualMode),
                    0,
                    Math.Max(0, combo.Items.Count - 1));
            }
            _syncingPerfConfig = false;
        }
        catch
        {
            _syncingPerfConfig = false;
        }
    }

    private async void PerfConfig_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingPerfConfig || sender is not ComboBox combo || combo.Tag is not string tag
            || !int.TryParse(tag, out int visualMode) || combo.SelectedIndex < 0)
        {
            return;
        }
        MechrevoLite.Mode.ModeSettings.SetProfile(visualMode, combo.SelectedIndex);
        // 先立即回填三行，保证当前下拉/其它模式下拉不读旧值。
        RefreshPerfConfigSelections();
        if (_backendProbe != null && _backendProbe.Service?.CurrentMode == visualMode)
        {
            // 走统一切档入口：会标记 pending、等 backend 确认，finally 再刷新 UI。
            await SwitchModeAsync(visualMode);
        }
        RefreshPerfConfigSelections();
        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_54 + combo.SelectedIndex + WpfStrings.ModeSeparatorSuffix + visualMode + WpfStrings.ClosingParen;
    }

    private void PerfConfigEdit_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_backendProbe == null)
            {
                StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_55;
                return;
            }
            L_Mechrevo.WpfP0.Services.WpfBackend.Attach(_backendProbe.Hw, _backendProbe.Service);
            int visualMode = _backendProbe.Service?.CurrentMode ?? 0;
            int profileIndex = MechrevoLite.Mode.ModeSettings.GetProfile(visualMode);
            if (_customModeWindow == null || !_customModeWindow.IsVisible)
            {
                _customModeWindow = new CustomModeWindow { Owner = this };
            }
            _customModeWindow.SetDark(_dark);
            _customModeWindow.BindFirmwareProfile(visualMode, profileIndex);
            _customModeWindow.Show();
            _customModeWindow.Activate();
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_56 + ex.Message;
        }
    }

    private async void CustomModeButton_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        await OpenCustomModeFormAsync(switchMode: false);
    }

    private string ResolveCustomModeId()
    {
        // 记住上次在这个窗口里看的自定义配置：先看已存的 id 还是不是有效自定义档，
        // 否则会一直回到第一个自定义档。
        static bool IsLiveCustom(string? id) => id != null
            && MechrevoLite.Mode.ModeSettings.Modes.Any(m => m.IsCustom && string.Equals(m.Id, id, StringComparison.Ordinal));
        string? lastSeen = MechrevoLite.AppConfig.GetString("customwin_last_mode");
        if (IsEcLocalRoute)
        {
            if (IsLiveCustom(lastSeen))
            {
                return lastSeen!;
            }
            string? ecActive = MechrevoLite.Mode.ModeSettings.ActiveModeId;
            if (ecActive?.StartsWith("custom", StringComparison.OrdinalIgnoreCase) == true)
            {
                return ecActive;
            }
            MechrevoLite.Mode.PerfModeDefinition? custom = MechrevoLite.Mode.ModeSettings.Modes
                .FirstOrDefault(m => m.IsCustom);
            return custom?.Id ?? "custom1";
        }
        MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
        if (perf != null)
        {
            string active = perf.DisplayedModeId;
            foreach (MechrevoLite.Mode.PerfModeDefinition mode in perf.Modes)
            {
                if (mode.IsCustom && string.Equals(mode.Id, active, StringComparison.Ordinal))
                {
                    return mode.Id;
                }
            }
            if (IsLiveCustom(lastSeen))
            {
                return lastSeen!;
            }
            foreach (MechrevoLite.Mode.PerfModeDefinition mode in perf.Modes)
            {
                if (mode.IsCustom)
                {
                    return mode.Id;
                }
            }
        }
        return MechrevoLite.Mode.ModeSettings.ActiveModeId;
    }

    private async Task OpenCustomModeFormAsync(bool switchMode)
    {
        try
        {
            if (_backendProbe == null)
            {
                StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_57;
                return;
            }
            L_Mechrevo.WpfP0.Services.WpfBackend.Attach(_backendProbe.Hw, _backendProbe.Service);
            string customId = ResolveCustomModeId();
            if (_customModeWindow == null)
            {
                _customModeWindow = new CustomModeWindow(customId) { Owner = this };
                _customModeWindow.SetDark(_dark);
                _customModeWindow.Closed += (_, _) => _customModeWindow = null;
            }
            if (!_customModeWindow.IsVisible)
            {
                _customModeWindow.Show();
            }
            _customModeWindow.Activate();
            _customModeWindow.RefreshDeviceLimits();
            _customWindowModeId = customId;
            if (switchMode)
            {
                if (!await _customModeWindow.SelectModeAsync(customId))
                {
                    // EC 路由没有 PerfModeService，SelectModeAsync 会返回 false；
                    // 不能回退到 ActiveModeId（此时还停在静音/平衡），否则自定义窗口绑到内置档。
                    _customModeWindow.BindMode(_backendRoute == BackendRoute.Ec
                        ? customId
                        : MechrevoLite.Mode.PerfModeService.Instance?.DisplayedModeId ?? MechrevoLite.Mode.ModeSettings.ActiveModeId);
                }
            }
            else
            {
                _customModeWindow.BindMode(customId);
            }
        }
        catch (Exception ex)
        {
            Logger.WriteError("[custom-open] 打开自定义模式失败：" + ex);
            StatusText.Text = WpfStrings.MainWindow_xaml_Text_20 + ex.Message;
        }
    }

    /// <summary>当前模式 id（与模式按钮高亮同源）。</summary>
    private string? CurrentModeId()
    {
        if (TurboModeButton.IsChecked == true) return "turbo";
        if (SilentModeButton.IsChecked == true) return "silent";
        if (BalancedModeButton.IsChecked == true) return "balanced";
        if (CustomModeButton.IsChecked == true) return "custom";
        return null;
    }

    /// <summary>风扇速度行：显隐与档位都由后端判定，界面只做勾选与转发。</summary>
    private readonly SemaphoreSlim _fanTierGate = new(1, 1);
    private long _fanTierRequest;
    private bool _fanTierBusy;

    private void RefreshFanSpeedRow(int? sampledTier = null)
    {
        string? modeId = CurrentModeId();
        BackendProbe? probe = _backendProbe;
        bool show = probe?.FanTierSupported == true && modeId != null && modeId != "turbo";
        FanSpeedRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || probe == null || modeId == null)
        {
            if (_fanTierModeApplied != null)
            {
                Interlocked.Increment(ref _fanTierRequest);
                _fanTierBusy = false;
            }
            _fanTierModeApplied = null;
            return;
        }
        if (!string.Equals(_fanTierModeApplied, modeId, StringComparison.Ordinal))
        {
            _fanTierModeApplied = modeId;
            _ = ApplyFanTierAsync(probe, modeId, null);
        }
        else if (!_fanTierBusy && sampledTier is int tier)
        {
            RenderFanTier(tier >= 0 ? tier : probe.FanTierRemembered(modeId));
        }
    }

    private void RenderFanTier(int tier)
    {
        FanSlowButton.IsChecked = tier == 0;
        FanMidButton.IsChecked = tier == 1;
        FanFastButton.IsChecked = tier == 2;
    }

    private async Task ApplyFanTierAsync(BackendProbe probe, string modeId, int? requestedTier)
    {
        var link = probe.ReadRefreshLink();
        if (link.Identity == null) return;
        long request = Interlocked.Increment(ref _fanTierRequest);
        long modeTick = _pendingModeTick;
        bool Current() => !_appClosing && ReferenceEquals(probe, _backendProbe)
            && link == probe.ReadRefreshLink() && modeTick == Volatile.Read(ref _pendingModeTick)
            && request == Volatile.Read(ref _fanTierRequest);
        _fanTierBusy = true;
        try
        {
            await _fanTierGate.WaitAsync();
            try
            {
                if (!Current()) return;
                InvalidateBackendRefresh();
                var result = await Task.Run(() =>
                {
                    if (!Current()) return (Applied: false, Tier: -1);
                    bool applied = probe.ApplyFanTier(requestedTier ?? probe.FanTierRemembered(modeId), modeId);
                    return (Applied: applied, Tier: probe.FanTierCurrent(modeId));
                });
                if (!Current()) return;
                RenderFanTier(result.Tier);
                if (requestedTier is int tier)
                {
                    StatusText.Text = result.Applied ? "风扇档位已切换：" + WpfBackend.FanTierName(tier) : "风扇档位写入失败";
                }
            }
            finally
            {
                _fanTierGate.Release();
            }
        }
        catch (Exception ex)
        {
            Logger.WriteErrorIfChanged("fan-tier", "[fan-tier] 档位写入失败：" + ex.Message);
        }
        finally
        {
            if (request == _fanTierRequest) _fanTierBusy = false;
        }
    }

    private async void FanSpeed_Click(object sender, RoutedEventArgs e)
    {
        if (_backendProbe is not { } probe || CurrentModeId() is not string modeId) return;
        int tier = ReferenceEquals(sender, FanSlowButton) ? 0
            : ReferenceEquals(sender, FanMidButton) ? 1
            : ReferenceEquals(sender, FanFastButton) ? 2
            : -1;
        if (tier >= 0) await ApplyFanTierAsync(probe, modeId, tier);
    }

    private async void GpuOverclock_Click(object sender, RoutedEventArgs e)
    {
        if (_backendProbe == null)
        {
            return;
        }
        bool on = GpuOverclockSwitch.IsChecked == true;
        StatusText.Text = on ? WpfStrings.GpuOverclockOnPending : WpfStrings.GpuOverclockOffPending;
        bool ok = await ApplyGpuOverclockSettingAsync(on);
        StatusText.Text = ok ? WpfStrings.GpuOverclockPrefix + (on ? WpfStrings.IgpuSavingOnPreview_Content : WpfStrings.OriginalStyleWindow_Content_5) : WpfStrings.GpuOverclockFailed;
    }

    /// <summary>迷你窗/宽屏共用：50 GCU 显卡超频下发。</summary>
    internal async Task<bool> WideSetGpuOverclockAsync(bool on)
    {
        if (_backendProbe == null)
        {
            return false;
        }
        return await ApplyGpuOverclockSettingAsync(on);
    }

    private async Task<bool> ApplyGpuOverclockSettingAsync(bool on)
    {
        if (_backendProbe == null)
        {
            return false;
        }
        int modeBefore = _backendProbe.CurrentMode;
        bool ok = await _backendProbe.ApplyGpuOverclockAsync(on);
        // 镜像只记"实际生效"：点开失败时不能显示已开（否则界面和硬件各说一套）。
        L_Mechrevo.WpfP0.Services.WpfBackend.GpuOverclockEnabled = ok && on;
        // 部分 50 GCU 在只写 OC 字段后会把 operating mode 落回平衡；超频开关本身不应切模式，
        // 原来在狂暴档时把档位恢复回去（不改变 OC 字段）。
        if (ok && modeBefore == 1)
        {
            int actual = await _backendProbe.RefreshCurrentModeAsync();
            if (actual >= 0 && actual != 1)
            {
                await SwitchModeAsync(1);
            }
        }
        // 记忆归硬件层（MechrevoService 写 gpu_oc），界面只下发意图。
        return ok;
    }

    internal bool WideGpuOverclockVisible
    {
        get
        {
            try
            {
                var hw = _backendProbe?.Hw;
                // 与迷你窗 GpuOverclockSwitch 同一条件：只在狂暴档且后端支持超频时显示；
                // 不额外按 DgpuGeneration 硬屏蔽（50 系 GCU 支持时即可用）。
                return hw != null
                    && L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration != MechrevoLite.Gpu.DgpuGenerationKind.NoDgpu
                    && _backendProbe?.GpuOcSupported == true
                    && WideCurrentMode == 1;
            }
            catch
            {
                return false;
            }
        }
    }

    internal bool WideGpuOverclockEnabled
    {
        get
        {
            try
            {
                return L_Mechrevo.WpfP0.Services.WpfBackend.GpuOverclockEnabled || L_Mechrevo.WpfP0.Services.WpfBackend.GpuOverclockIntentOn;
            }
            catch
            {
                return false;
            }
        }
    }

    internal void ReloadCalibrationUi() => InitScreenColorControls();

    private void InitScreenColorControls()
    {
        BackendProbe? probe = _backendProbe;
        bool localIccReady = IccHelper.HasFactoryIccFile()
            || IccHelper.ListCustomIccFiles().Count > 0;
        if (probe == null && !localIccReady)
        {
            return;
        }
        _syncingCalibration = true;
        try
        {
            IccHelper.EnsureFactoryIccBound();
            int level = probe?.ColorCalibrationLevel ?? IccHelper.HighestStandardLevel();
            int selected = AppConfig.Exists("calib_mode") ? AppConfig.Get("calib_mode") : 1;
            CalibrationCombo.Items.Clear();
            CalibrationCombo.Items.Add(new ComboBoxItem { Content = WpfStrings.OriginalStyleWindow_xaml_Content_4, Tag = 1 });
            if (level >= 2)
            {
                CalibrationCombo.Items.Add(new ComboBoxItem { Content = "sRGB", Tag = 2 });
            }
            if (level >= 3)
            {
                CalibrationCombo.Items.Add(new ComboBoxItem { Content = "P3", Tag = 3 });
            }
            if (level >= 4)
            {
                CalibrationCombo.Items.Add(new ComboBoxItem { Content = "AdobeRGB", Tag = 4 });
            }
            List<string> localIcc = IccHelper.ListCustomIccFiles()
                .Where(file => !IccHelper.IsFactoryIcc(file))
                .ToList();
            bool customOn = AppConfig.Is("calib_custom_on");
            // 自愈：配置还停在“自定义校色”，但 ICC 已被删掉/不存在 ⇒ 直接切回默认。
            if ((selected == 999 || customOn) && localIcc.Count == 0)
            {
                Logger.WriteError("[calib] 自定义 ICC 已不存在 ⇒ 自动切回默认校色");
                AppConfig.Set("calib_mode", 0);
                AppConfig.Set("calib_enabled", 0);
                AppConfig.Set("calib_custom_on", 0);
                AppConfig.Remove("calib_custom_icc");
                AppConfig.Flush();
                selected = 0;
            }
            // 只有「自定义校色开着」或「当前档位就是自定义」时，才把自定义文件列进下拉；
            // 关掉自定义后列表必须立刻回到原生档位，不能还留着一个已失效的选项。
            // 文件本身仍留在 customICC 里，重新打开开关就回来。
            bool customAvailable = localIcc.Count > 0 && (customOn || selected == 999);
            if (customAvailable)
            {
                foreach (string profile in localIcc)
                {
                    CalibrationCombo.Items.Add(new ComboBoxItem { Content = profile, Tag = 999 });
                }
            }            int index = 0;
            string savedIcc = AppConfig.GetString("calib_custom_icc") ?? "";
            for (int i = 0; i < CalibrationCombo.Items.Count; i++)
            {
                if (CalibrationCombo.Items[i] is ComboBoxItem item && (int)item.Tag == selected)
                {
                    if (selected != 999)
                    {
                        index = i;
                        break;
                    }
                    string content = item.Content?.ToString() ?? "";
                    if (string.Equals(content, savedIcc, StringComparison.OrdinalIgnoreCase))
                    {
                        index = i;
                        break;
                    }
                    {
                        index = i;
                        break;
                    }
                }
            }
            CalibrationCombo.SelectedIndex = index;
            Logger.WriteErrorIfChanged("calib-dropdown", "[calib] 下拉档位=" + CalibrationCombo.Items.Count + " · 自定义文件=" + localIcc.Count + " · 选中=" + ((CalibrationCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "") + " · 后端=" + (L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected ? "GCU" : "EC 本地"));
            bool calibrationOn = AppConfig.Exists("calib_enabled") && AppConfig.Is("calib_enabled");
            if (calibrationOn
                && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected
                && !IccHelper.HasFactoryIccFile()
                && IccHelper.ListCustomIccFiles().Count == 0)
            {
                // ICC 目录为空/文件丢失时，不能沿用旧的已校色状态。
                calibrationOn = false;
                AppConfig.Set("calib_enabled", 0);
                AppConfig.Flush();
                StatusText.Text = WpfStrings.L("未找到官方校色文件，请重新开启校色以从云端获取。",
                    "No factory ICC found; turn calibration on again to fetch it.");
            }
            CalibrationSwitch.IsChecked = calibrationOn;
            CalibrationCombo.IsEnabled = calibrationOn;
            CalibrationSettingsButton.IsEnabled = true;
            CalibrationSwitch.IsEnabled = SupportsOemCalibration
                || IccHelper.HasFactoryIccFile()
                || IccHelper.ListCustomIccFiles().Count > 0;
        }
        finally
        {
            _syncingCalibration = false;
        }

        _syncingDisplayEffect = true;
        try
        {
            DisplayEffectCombo.Items.Clear();
            string[] modes = { "VibrantMode", "InternetMode", "VideoMode", "LowBlueMode", "CinemaMode", "PhotoMode" };
            string[] labels = { WpfStrings.DisplayVibrant, WpfStrings.DisplayInternet, WpfStrings.DisplayVideo, WpfStrings.DisplayLowBlue, WpfStrings.DisplayCinema, WpfStrings.DisplayPhoto };
            for (int i = 0; i < modes.Length; i++)
            {
                DisplayEffectCombo.Items.Add(new ComboBoxItem { Content = labels[i], Tag = modes[i] });
            }
            string selectedMode = AppConfig.GetString("display_effect_mode") ?? "";
            int index = 0;
            for (int i = 0; i < DisplayEffectCombo.Items.Count; i++)
            {
                if (DisplayEffectCombo.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, selectedMode, StringComparison.OrdinalIgnoreCase))
                {
                    index = i;
                    break;
                }
            }
            DisplayEffectCombo.SelectedIndex = index;
            bool effectOn = AppConfig.Is("display_effect");
            DisplayEffectSwitch.IsChecked = effectOn;
            DisplayEffectCombo.IsEnabled = effectOn;
            DisplayEffectEditButton.IsEnabled = effectOn;
        }
        finally
        {
            _syncingDisplayEffect = false;
        }
        RefreshMiniledSwitch();
    }

    private int SelectedCalibrationMode()
    {
        return CalibrationCombo.SelectedItem is ComboBoxItem item && item.Tag is int mode ? mode : 1;
    }

    private string SelectedDisplayEffectMode()
    {
        return DisplayEffectCombo.SelectedItem is ComboBoxItem item ? item.Tag as string ?? "" : "";
    }

    /// <summary>当前档位没有对应 ICC 时先等云端下载；已有文件直接匹配，不重复联网。</summary>
    private async Task<bool> EnsureCloudIccForModeAsync(int mode)
    {
        if (mode == 999 || L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected)
        {
            return true;
        }
        bool need = !IccHelper.HasFactoryIccFile()
            || (mode > 1 && IccHelper.FindStandardIcc(mode) == null);
        if (!need)
        {
            return true;
        }
        StatusText.Text = WpfStrings.L("正在从云端获取官方校色文件…", "Fetching factory ICC from cloud…");
        using CancellationTokenSource fetchCts = new(TimeSpan.FromSeconds(20));
        MechrevoLite.Display.CloudIccFetcher.Result fetched =
            await MechrevoLite.Display.CloudIccFetcher.FetchAsync(fetchCts.Token).ConfigureAwait(true);
        if (!fetched.Ok || string.IsNullOrWhiteSpace(fetched.FileName))
        {
            StatusText.Text = string.IsNullOrWhiteSpace(fetched.Detail)
                ? WpfStrings.DisplayIccMissing : fetched.Detail;
            return false;
        }
        string fetchedPath = System.IO.Path.Combine(IccHelper.OfficialIccDir, fetched.FileName);
        if (!System.IO.File.Exists(fetchedPath))
        {
            StatusText.Text = "云端返回 ICC，但文件未落地：" + fetched.FileName;
            return false;
        }
        AppConfig.Set("calib_factory_icc", fetched.FileName);
        AppConfig.Set("calib_factory_files",
            string.Join("|", fetched.FileNames ?? new[] { fetched.FileName }));
        AppConfig.Set("calib_icc_origin", "cloud");
        AppConfig.Set("calib_custom_on", 0);
        AppConfig.Flush();
        IccHelper.EnsureFactoryIccBound();
        if (mode > 1 && IccHelper.FindStandardIcc(mode) == null)
        {
            StatusText.Text = "云端校色包不包含当前档位对应的 ICC 文件。";
            return false;
        }
        // 不在获取成功时重建界面：此时 calib_enabled 还是旧值，会把用户刚打开的开关刷回关闭。
        return true;
    }

    private bool _localCalibrationBusy;

    internal async Task<bool> SetLocalCalibrationEnabledAsync(bool enabled)
    {
        CalibrationSwitch.IsChecked = enabled;
        return await ApplyLocalCalibrationAsync();
    }

    private async Task<bool> ApplyLocalCalibrationAsync()
    {
        if (_localCalibrationBusy)
        {
            return false;
        }
        _localCalibrationBusy = true;
        bool on = CalibrationSwitch.IsChecked == true;
        int mode = SelectedCalibrationMode();
        CalibrationSwitch.IsEnabled = false;
        bool ok;
        try
        {
            if (!on)
            {
                await Task.Run(IccHelper.ClearAllIcc);
                ok = true;
            }
            else
            {
                string path = "";
                if (mode == 999)
                {
                    string name = AppConfig.GetString("calib_custom_icc") ?? "";
                    path = string.IsNullOrWhiteSpace(name) ? "" : System.IO.Path.Combine(IccHelper.CustomIccDir, name);
                }
                else
                {
                    string selected = mode <= 1
                        ? IccHelper.ResolveDefaultIccFile()
                        : (IccHelper.FindStandardIcc(mode) ?? "");
                    path = string.IsNullOrWhiteSpace(selected)
                        ? ""
                        : System.IO.Path.Combine(IccHelper.OfficialIccDir, selected);
                }
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    ok = await Task.Run(() => IccHelper.ApplyIcc(path));
                }
                else if (mode <= 1)
                {
                    await Task.Run(IccHelper.ClearAllIcc);
                    ok = true;
                }
                else
                {
                    ok = false;
                }
            }
            if (ok)
            {
                AppConfig.Set("calib_mode", mode);
                AppConfig.Set("calib_enabled", on ? 1 : 0);
                if (mode != 999)
                {
                    AppConfig.Set("calib_custom_on", 0);
                    AppConfig.Remove("calib_custom_icc");
                }
                AppConfig.Flush();
                StatusText.Text = on ? WpfStrings.DisplayCalibrationOn : WpfStrings.DisplayCalibrationOff;
            }
            else
            {
                _syncingCalibration = true;
                CalibrationSwitch.IsChecked = !on;
                _syncingCalibration = false;
                StatusText.Text = mode == 999 ? WpfStrings.DisplayIccMissing : WpfStrings.DisplayCalibrationFailed;
            }
        }
        catch (Exception ex)
        {
            ok = false;
            StatusText.Text = WpfStrings.DisplayCalibrationFailed + " " + ex.GetType().Name;
        }
        finally
        {
            _localCalibrationBusy = false;
            CalibrationCombo.IsEnabled = CalibrationSwitch.IsChecked == true;
            CalibrationSettingsButton.IsEnabled = true;
            CalibrationSwitch.IsEnabled = true;
        }
        return ok;
    }

    private async void CalibrationSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingCalibration)
        {
            return;
        }
        if (_backendProbe == null)
        {
            await ApplyLocalCalibrationAsync();
            return;
        }
        bool on = CalibrationSwitch.IsChecked == true;
        int mode = SelectedCalibrationMode();
        CalibrationSwitch.IsEnabled = false;
        if (on && !await EnsureCloudIccForModeAsync(mode))
        {
            _syncingCalibration = true;
            CalibrationSwitch.IsChecked = false;
            _syncingCalibration = false;
            CalibrationSwitch.IsEnabled = true;
            return;
        }
        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_58;
        bool ecLocalMode = L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive
            || !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected;
        bool gcuCalibrationPath = !ecLocalMode
            && mode != 999
            && L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected
            && _backendProbe.Service != null;
        var gcuIccSnapshot = on && gcuCalibrationPath
            ? await MechrevoLite.Display.GcuIccProfileAssociator.CaptureAsync("ui-calib-on").ConfigureAwait(true)
            : null;
        bool ok;
        if (!on && (L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive || !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected))
        {
            // EC 关闭校色必须真正解除本地 ICC；不能走 SetColorCalibrationAsync(0)，
            // 那里默认档会重新应用默认 ICC。
            await Task.Run(IccHelper.ClearAllIcc);
            ok = true;
        }
        else if (on && mode != 999 && (L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive || !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected))
        {
            // EC 默认档：走与自定义完全相同的 IccHelper.ApplyIcc 关联路径。
            string selected = mode <= 1
                ? IccHelper.ResolveDefaultIccFile()
                : (IccHelper.FindStandardIcc(mode) ?? "");
            string selectedPath = string.IsNullOrWhiteSpace(selected)
                ? ""
                : System.IO.Path.Combine(IccHelper.OfficialIccDir, selected);
            if (!string.IsNullOrWhiteSpace(selectedPath) && File.Exists(selectedPath))
            {
                ok = await Task.Run(() => IccHelper.ApplyIcc(selectedPath));
            }
            else if (mode <= 1)
            {
                await Task.Run(IccHelper.ClearAllIcc);
                ok = true;
            }
            else
            {
                ok = false;
            }
        }
        else if (on && mode == 999)
        {
            AppConfig.Set("calib_custom_on", 1);
            string iccName = AppConfig.GetString("calib_custom_icc") ?? "";
            string iccPath = string.IsNullOrWhiteSpace(iccName) ? "" : System.IO.Path.Combine(IccHelper.CustomIccDir, iccName);
            if (!string.IsNullOrWhiteSpace(iccPath) && File.Exists(iccPath))
            {
                ok = await Task.Run(() => IccHelper.ApplyIcc(iccPath));
            }
            else
            {
                // ICC 不在了：不报失败，自动切回默认校色。
                mode = 0;
                AppConfig.Set("calib_mode", 0);
                AppConfig.Set("calib_custom_on", 0);
                AppConfig.Remove("calib_custom_icc");
                AppConfig.Flush();
                ok = await _backendProbe.SetColorCalibrationAsync(0);
            }
        }
        else if (!on && AppConfig.Get("calib_mode") == 999)
        {
            await Task.Run(IccHelper.ClearAllIcc);
            ok = true;
        }
        else
        {
            ok = await _backendProbe.SetColorCalibrationAsync(on ? mode : 0);
        }
        if (ok)
        {
            if (on && gcuCalibrationPath && gcuIccSnapshot != null)
            {
                MechrevoLite.Display.GcuIccProfileAssociator.ApplyAfterCalibrationOnDetached(gcuIccSnapshot, "ui-calib-on");
            }
            AppConfig.Set("calib_mode", mode);
            AppConfig.Set("calib_enabled", on ? 1 : 0);
            if (mode != 999)
            {
                AppConfig.Set("calib_custom_on", 0);
                AppConfig.Remove("calib_custom_icc");
            }
            AppConfig.Flush();
            StatusText.Text = on ? WpfStrings.DisplayCalibrationOn : WpfStrings.DisplayCalibrationOff;
        }
        else
        {
            _syncingCalibration = true;
            CalibrationSwitch.IsChecked = !on;
            _syncingCalibration = false;
            StatusText.Text = mode == 999 ? WpfStrings.DisplayIccMissing : WpfStrings.DisplayCalibrationFailed;
        }
        CalibrationCombo.IsEnabled = CalibrationSwitch.IsChecked == true;
        CalibrationSettingsButton.IsEnabled = true;
        CalibrationSwitch.IsEnabled = true;
    }

    private async void CalibrationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCalibration || CalibrationSwitch.IsChecked != true)
        {
            return;
        }
        if (_backendProbe == null)
        {
            await ApplyLocalCalibrationAsync();
            return;
        }
        int mode = SelectedCalibrationMode();
        bool ok;
        if (mode != 999 && !await EnsureCloudIccForModeAsync(mode))
        {
            return;
        }
        bool ecLocalMode = L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive
            || !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected;
        if (mode != 999 && ecLocalMode)
        {
            string file = mode <= 1
                ? IccHelper.ResolveDefaultIccFile()
                : (IccHelper.FindStandardIcc(mode) ?? "");
            string path = string.IsNullOrWhiteSpace(file)
                ? ""
                : System.IO.Path.Combine(IccHelper.OfficialIccDir, file);
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                ok = await Task.Run(() => IccHelper.ApplyIcc(path));
            }
            else if (mode <= 1)
            {
                await Task.Run(IccHelper.ClearAllIcc);
                ok = true;
            }
            else
            {
                ok = false;
            }
        }
        else if (mode == 999)
        {
            List<string> localIcc = IccHelper.ListCustomIccFiles()
                .Where(file => !IccHelper.IsFactoryIcc(file))
                .ToList();
            string? selectedText = (CalibrationCombo.SelectedItem as ComboBoxItem)?.Content?.ToString();
            string? selectedFile = !string.IsNullOrWhiteSpace(selectedText)
                && localIcc.Contains(selectedText, StringComparer.OrdinalIgnoreCase)
                ? selectedText
                : (localIcc.Count == 1 ? localIcc[0] : null);
            if (!string.IsNullOrWhiteSpace(selectedFile))
            {
                AppConfig.Set("calib_custom_icc", selectedFile);
                AppConfig.Set("calib_custom_on", 1);
            }
            AppConfig.Flush();
            string iccName = AppConfig.GetString("calib_custom_icc") ?? "";
            string iccPath = string.IsNullOrWhiteSpace(iccName) ? "" : System.IO.Path.Combine(IccHelper.CustomIccDir, iccName);
            ok = !string.IsNullOrWhiteSpace(iccPath) && File.Exists(iccPath)
                && await Task.Run(() => IccHelper.ApplyIcc(iccPath));
        }
        else
        {
            if (AppConfig.Get("calib_mode") == 999)
            {
                await Task.Run(IccHelper.ClearAllIcc);
            }
            ok = await _backendProbe.SetColorCalibrationAsync(mode);
        }
        if (ok)
        {
            AppConfig.Set("calib_mode", mode);
            AppConfig.Set("calib_enabled", 1);
            if (mode != 999)
            {
                // 切到默认/sRGB/P3/AdobeRGB 时必须退出自定义绑定，否则下次刷新又回到旧自定义 ICC。
                AppConfig.Set("calib_custom_on", 0);
                AppConfig.Remove("calib_custom_icc");
            }
            AppConfig.Flush();
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_59 + (CalibrationCombo.SelectedItem as ComboBoxItem)?.Content;
        }
        else
        {
            StatusText.Text = mode == 999 ? WpfStrings.DisplayIccMissing : WpfStrings.DisplayCalibrationModeFailed;
            InitScreenColorControls();
        }
    }

    private void CalibrationSettings_Click(object sender, RoutedEventArgs e)
    {
        CalibrationSettingsWindow dialog = new CalibrationSettingsWindow { Owner = this };
        dialog.ShowDialog();
        InitScreenColorControls();
    }

    private async void DisplayEffectSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingDisplayEffect || _backendProbe == null)
        {
            return;
        }
        bool on = DisplayEffectSwitch.IsChecked == true;
        DisplayEffectSwitch.IsEnabled = false;
        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_60;
        bool ok;
        string okText;
        if (_services != null)
        {
            ServiceResult result = await _services.Display.ApplyDisplayEffectAsync(on, SelectedDisplayEffectMode());
            ok = result.Ok;
            okText = result.Detail;
        }
        else
        {
            ok = await _backendProbe.ApplyDisplayEffectAsync(on, SelectedDisplayEffectMode());
            okText = on ? WpfStrings.DisplayColorEnhancementOn : WpfStrings.DisplayColorEnhancementOff;
            if (ok)
            {
                AppConfig.Set("display_effect", on ? 1 : 0);
                AppConfig.Flush();
            }
        }
        if (ok)
        {
            StatusText.Text = okText;
        }
        else
        {
            _syncingDisplayEffect = true;
            DisplayEffectSwitch.IsChecked = !on;
            _syncingDisplayEffect = false;
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_61;
        }
        DisplayEffectCombo.IsEnabled = DisplayEffectSwitch.IsChecked == true;
        DisplayEffectEditButton.IsEnabled = DisplayEffectSwitch.IsChecked == true;
        DisplayEffectSwitch.IsEnabled = true;
    }

    private async void DisplayEffectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingDisplayEffect || _backendProbe == null)
        {
            return;
        }
        await ApplySelectedDisplayEffectModeAsync();
    }

    private async Task ApplySelectedDisplayEffectModeAsync()
    {
        if (_backendProbe == null)
        {
            return;
        }
        string mode = SelectedDisplayEffectMode();
        if (_services != null)
        {
            // 开关状态由界面决定：未开启只记住档位，不打扰硬件。
            bool applyNow = DisplayEffectSwitch.IsChecked == true;
            ServiceResult result = await _services.Display.SetDisplayEffectModeAsync(mode, applyNow);
            if (!applyNow)
            {
                return;
            }
            StatusText.Text = result.Ok
                ? WpfStrings.OriginalStyleWindow_xaml_Text_62 + (DisplayEffectCombo.SelectedItem as ComboBoxItem)?.Content
                : WpfStrings.OriginalStyleWindow_xaml_Text_63;
            return;
        }
        // 用户的档位选择必须先记忆：即使当前后端档位表缺失/下发失败，
        // 下一次刷新也不能把下拉重置回“多彩”。
        if (!string.IsNullOrWhiteSpace(mode))
        {
            AppConfig.Set("display_effect_mode", mode);
            AppConfig.Flush();
        }
        if (DisplayEffectSwitch.IsChecked != true)
        {
            return;
        }
        bool ok = await _backendProbe.ApplyDisplayEffectProfileAsync(mode);
        if (ok)
        {
            await _backendProbe.RequestDisplayEffectStatusAsync();
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_62 + (DisplayEffectCombo.SelectedItem as ComboBoxItem)?.Content;
        }
        else
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_63;
        }
    }

    private void DisplayEffectEdit_Click(object sender, RoutedEventArgs e)
    {
        BackendProbe? probe = _backendProbe;
        if (probe?.Service == null)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_64;
            return;
        }
        DisplayEffectEditorWindow dialog = new DisplayEffectEditorWindow(SelectedDisplayEffectMode()) { Owner = this };
        dialog.ShowDialog();
        _ = probe.RequestDisplayEffectStatusAsync();
        InitScreenColorControls();
    }

    private static (string Effect, string Name)[] CurrentLogoEffectsForBackend()
    {
        // 形态判定（字母形/图标形）在 LightingCatalog 里统一做，这里不再按 GPU 代际判断。
        return EffectsForCurrentBackend(LightingCatalog.CurrentLogoEffects());
    }

    private static (string Effect, string Name)[] EffectsForCurrentBackend((string Effect, string Name)[] effects)
    {
        if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda)
        {
            return new[]
            {
                ("Single", MechrevoLite.Properties.Strings.EffectSingle),
                ("Rainbow", MechrevoLite.Properties.Strings.EffectRainbow)
            };
        }
        return effects;
    }

    private static (string Effect, string Name)[] KeyboardEffectsForCurrent()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.Hw;
        if (EcKeyboardActive)
        {
            return EcKeyboardEffects();
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda)
        {
            return EffectsForCurrentBackend(Array.Empty<(string, string)>());
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsWujieSmuApu)
        {
            return new[] { ("Single", MechrevoLite.Properties.Strings.EffectSingle) };
        }
        return LightingFacts.VisibleFirmwareKeyboardEffects(hw?.Capabilities.KeyboardType ?? 0).ToArray();
    }

    /// <summary>EC 模式的固件键盘灯效：单区 4 项；白光只有电源/亮度；其它类型无本地灯效。</summary>
    private static (string Effect, string Name)[] EcKeyboardEffects()
    {
        if (EcKeyboardSingleZone)
        {
            return LightingFacts.SingleZoneFirmwareKeyboardEffects.ToArray();
        }
        if (EcKeyboardWhite)
        {
            return new[] { ("Single", WpfStrings.LightSingleWhiteBacklight) };
        }
        return Array.Empty<(string, string)>();
    }

    private void FillEffects(ComboBox combo, (string Effect, string Name)[] effects, string topic)
    {
        combo.Items.Clear();
        string selected = _services?.Lighting.LoadChannelEffect(topic, effects[0].Effect) ?? effects[0].Effect;
        int selectedIndex = 0;
        bool effectFound = false;
        for (int i = 0; i < effects.Length; i++)
        {
            combo.Items.Add(new ComboBoxItem { Content = effects[i].Name, Tag = effects[i].Effect });
            if (string.Equals(effects[i].Effect, selected, StringComparison.Ordinal))
            {
                selectedIndex = i;
                effectFound = true;
            }
        }
        if (!effectFound && L_Mechrevo.WpfP0.Services.WpfBackend.Hw != null && !L_Mechrevo.WpfP0.Services.WpfBackend.Hw.UsesBaolongda
            && L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen40)
        {
            try
            {
                SaveChannelEffect(topic, effects[0].Effect);
            }
            catch
            {
            }
        }
        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = selectedIndex;
        }
    }

    private bool LoadChannelPower(string topic, string defaultEffect)
    {
        try
        {
            return _services?.Lighting.LoadChannelPower(topic).PowerOn ?? false;
        }
        catch
        {
            return false;
        }
    }

    private static (string Effect, string Name)[] CurrentLightbarEffectsForBackend()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.Hw;
        if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsIntelNuc)
        {
            // NUC 灯带只有单色/彩虹两档，其余名称下发无效。
            return new[]
            {
                ("Single", MechrevoLite.Properties.Strings.EffectSingle),
                ("Rainbow", MechrevoLite.Properties.Strings.EffectRainbow)
            };
        }
        return LightingCatalog.LightbarEffects;
    }

    private void FillLightChannelEffects()
    {
        _syncingLighting = true;
        try
        {
            FillEffects(LightStripEffectCombo, EffectsForCurrentBackend(CurrentLightbarEffectsForBackend()), "HidLightbar/Ctrl");
            FillEffects(LogoEffectCombo, CurrentLogoEffectsForBackend(), "HidLightbar_Logo/Ctrl");
            FillEffects(LightHingeEffectCombo, EffectsForCurrentBackend(LightingCatalog.HingeEffects), "HidLightbar_Hinge/Ctrl");
            FillEffects(LightSyncEffectCombo, EffectsForCurrentBackend(LightingCatalog.SyncEffects), "HidLightbar_Sync/Ctrl");
            ApplyLightChannelBackendVisibility();
        }
        finally
        {
            _syncingLighting = false;
        }
    }

    /// <summary>EC 模式：键盘灯开关按 EC 实际状态回填（HID 由单键帧流自己维护）。</summary>
    // ── EC 键盘通道：状态与下发都问服务层（⛔ 界面层不引用 EC 键盘驱动类型） ──

    private static bool EcKeyboardActive => EcKeyboardFacts.Active;

    private static bool EcKeyboardHid => EcKeyboardFacts.Hid;

    private static bool EcKeyboardWhite => WpfBackend.IsEcWhiteKeyboard;

    private static bool EcKeyboardSingleZone => EcKeyboardFacts.SingleZone;

    private static bool EcKeyboardControllable => EcKeyboardFacts.Controllable;

    private static string EcKeyboardKind => EcKeyboardFacts.Kind;

    private void EnsureEcKeyboardReady() => _services?.Lighting.EnsureEcKeyboardReady();

    private bool ApplyEcKeyboard(string effect, bool on, int? light = null) =>
        _services?.Lighting.ApplyEcKeyboard(effect, on, light) == true;

    private bool ApplyEcWhiteKeyboard(int level) => _services?.Lighting.ApplyEcWhiteKeyboard(level) == true;

    private bool ApplyEcHotkeyBrightness(int level) => _services?.Lighting.ApplyEcHotkeyBrightness(level) == true;

    private void SyncEcKeyboardSwitch()
    {
        // 开关状态由服务层按后端决定（EC 单区/白光回读寄存器；HID 单键用电源镜像/显式开关），
        // ⛔ 这里不判断硬件类型：没有可读来源时服务层返回 null，开关保持原样。
        if (_services?.Lighting.ResolveKeyboardSwitchState() is not bool on)
        {
            return;
        }
        _syncingLighting = true;
        try
        {
            KeyboardLightSwitch.IsChecked = on;
        }
        finally
        {
            _syncingLighting = false;
        }
    }

    private static bool IsHidKeyboard()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        // 判据在服务层（Services/KeyboardChannelPolicy）：窗口只转发，⛔ 不判断硬件类型。
        return KeyboardChannelPolicy.IsHidKeyboard(L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram);
    }


    private void ApplyLightChannelBackendVisibility()
    {
        bool baolongda = L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda;
        Visibility visibility = baolongda ? Visibility.Collapsed : Visibility.Visible;
        LightStripEffectCombo.Visibility = visibility;
        LightStripEditButton.Visibility = visibility;
        LogoEffectCombo.Visibility = visibility;
        LogoLightEditButton.Visibility = visibility;
        LightHingeEffectCombo.Visibility = visibility;
        LightHingeEditButton.Visibility = visibility;
        LightSyncEffectCombo.Visibility = visibility;
        LightSyncEditButton.Visibility = visibility;
    }


    private void FillKeyboardEffects()
    {
        _syncingLighting = true;
        try
        {
            KeyboardEffectCombo.Items.Clear();
            var hw = L_Mechrevo.WpfP0.Services.WpfBackend.Hw;
            if (IsHidKeyboard())
            {
                L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerKeyRgbConfig();
                (int Mode, string Name)[] hidEffects = LightingCatalog.VisibleHidEffects(
                    hw?.Capabilities.KeyboardType ?? 0);
                int selectedMode = L_Mechrevo.WpfP0.Services.WpfBackend.rgb?.KbHidMode ?? (hidEffects.Length > 0 ? hidEffects[0].Mode : 1);
                int hidIndex = 0;
                for (int i = 0; i < hidEffects.Length; i++)
                {
                    KeyboardEffectCombo.Items.Add(new ComboBoxItem
                    {
                        Content = hidEffects[i].Name,
                        Tag = "hid:" + hidEffects[i].Mode
                    });
                    if (hidEffects[i].Mode == selectedMode)
                    {
                        hidIndex = i;
                    }
                }
                if (KeyboardEffectCombo.Items.Count > 0)
                {
                    KeyboardEffectCombo.SelectedIndex = hidIndex;
                }
                return;
            }
            (string Effect, string Name)[] effects = KeyboardEffectsForCurrent();
            string keyboardDefaultEffect = effects.Length > 0 ? effects[0].Effect : "Single";
            string selected = _services?.Lighting.LoadChannelEffect("Keyboard/Ctrl", keyboardDefaultEffect) ?? keyboardDefaultEffect;
            int selectedIndex = 0;
            for (int i = 0; i < effects.Length; i++)
            {
                KeyboardEffectCombo.Items.Add(new ComboBoxItem { Content = effects[i].Name, Tag = effects[i].Effect });
                if (string.Equals(effects[i].Effect, selected, StringComparison.Ordinal))
                {
                    selectedIndex = i;
                }
            }
            if (KeyboardEffectCombo.Items.Count > 0)
            {
                KeyboardEffectCombo.SelectedIndex = selectedIndex;
            }
        }
        finally
        {
            _syncingLighting = false;
        }
    }

    private bool _lightingUiRefreshInFlight;
    private long _lightingUiRevision;

    private async Task SyncLightSwitchesFromHardwareAsync()
    {
        ++_lightingUiRevision;
        if (_lightingUiRefreshInFlight) return;
        _lightingUiRefreshInFlight = true;
        try
        {
            long revision;
            do
            {
                revision = _lightingUiRevision;
                if (_appClosing || _backendProbe is not { } probe) return;
                var link = probe.ReadRefreshLink();
                BackendRoute route = _backendRoute;
                if (!link.IsConnected && route != BackendRoute.Ec) return;
                AppServices? services = _services;
                long userRevision = Volatile.Read(ref _backendRefreshRevision);
                var lights = await Task.Run(() => probe.ReadLightingSwitches(services, allowOfflineEcLogo: route == BackendRoute.Ec));
                if (!_appClosing && route == _backendRoute && ReferenceEquals(probe, _backendProbe) && link == probe.ReadRefreshLink()
                    && revision == _lightingUiRevision
                    && userRevision == Volatile.Read(ref _backendRefreshRevision))
                {
                    RenderLightingSwitches(lights);
                }
            } while (revision != _lightingUiRevision);
        }
        catch (Exception ex)
        {
            Logger.WriteErrorIfChanged("light-ui-refresh", "[light] 状态刷新失败：" + ex.Message);
        }
        finally
        {
            _lightingUiRefreshInFlight = false;
        }
    }

    private void RenderLightingSwitches(BackendProbe.LightingSwitchSnapshot? snapshot)
    {
        if (snapshot == null) return;
        bool suspended = WpfBackend.IsLightingTemporarilySuspended;
        _syncingLighting = true;
        try
        {
            if (snapshot.HardwareKeyboardPower is bool hardwareKeyboardPower)
            {
                if (_pendingKeyboardPower is bool pendingPower)
                {
                    // 只有硬件回读真正追上用户请求才清 pending。
                    if (hardwareKeyboardPower != pendingPower)
                    {
                        // 保持按钮为用户刚点的状态，等硬件回读追上；不再被旧硬件值弹回。
                        KeyboardLightSwitch.IsChecked = WpfBackend.LightSwitchOn(pendingPower, suspended);
                    }
                    else
                    {
                        _pendingKeyboardPower = null;
                        KeyboardLightSwitch.IsChecked = WpfBackend.LightSwitchOn(hardwareKeyboardPower, suspended);
                    }
                }
                else
                {
                    bool keyboardOn = snapshot.EcKeyboardPower ?? (snapshot.IsBaolongda
                        ? hardwareKeyboardPower
                        : MechrevoLite.KeyboardLightingDecision.ShouldWrite(true, hardwareKeyboardPower));
                    KeyboardLightSwitch.IsChecked = WpfBackend.LightSwitchOn(keyboardOn, suspended);
                }
            }
            SetSwitchFromQuick(snapshot.Lightbar, LightStripSwitch, suspended, 0);
            SetSwitchFromQuick(snapshot.Logo, LogoLightSwitch, suspended, 1);
            SetSwitchFromQuick(snapshot.Hinge, LightHingeSwitch, suspended, 2);
            SetSwitchFromQuick(snapshot.Sync, LightSyncSwitch, suspended, 3);
        }
        finally
        {
            _syncingLighting = false;
        }
    }

    private void SetSwitchFromQuick(bool? sampledPower, CheckBox target, bool suspended, int index)
    {
        if (sampledPower is not bool power)
        {
            return;
        }
        if (_pendingChannelPower[index] is bool pending)
        {
            // 用原始状态确认电源操作，临时熄灯只影响显示。
            if (power != pending)
            {
                target.IsChecked = WpfBackend.LightSwitchOn(pending, suspended);
                return;
            }
            _pendingChannelPower[index] = null;
        }
        target.IsChecked = WpfBackend.LightSwitchOn(power, suspended);
    }

    private void InitLightingControls()
    {
        if (string.Equals(Environment.GetEnvironmentVariable("LMECHREVO_DISABLE_KB_LIGHT"), "1", StringComparison.Ordinal))
        {
            return;
        }
        LightOffOnBatteryCheck.IsChecked = AppConfig.Is("lighting_off_on_battery");
        FillKeyboardEffects();
        FillLightChannelEffects();
        try
        {
            KeyboardLightSwitch.IsChecked = _backendProbe?.Hw?.KeyboardPower == true;
        }
        catch
        {
            KeyboardLightSwitch.IsChecked = false;
        }
        LightStripSwitch.IsChecked = LoadChannelPower("HidLightbar/Ctrl", LightingCatalog.LightbarEffects[0].Effect);
        LogoLightSwitch.IsChecked = WpfBackend.LightSwitchOn(
            WpfBackend.LoadLightChannelSettings(LightingTopics.Logo, "Single").PowerOn,
            WpfBackend.IsLightingTemporarilySuspended);
        LightHingeSwitch.IsChecked = LoadChannelPower("HidLightbar_Hinge/Ctrl", LightingCatalog.HingeEffects[0].Effect);
        LightSyncSwitch.IsChecked = LoadChannelPower("HidLightbar_Sync/Ctrl", LightingCatalog.SyncEffects[0].Effect);
        FillLightIdleOptions();
    }

    private void FillLightIdleOptions()
    {
        _syncingLighting = true;
        try
        {
            LightIdleCombo.Items.Clear();
            bool xingyao = XingyaoQuickApplicable();
            int current = _services?.Lighting.LightIdleSeconds ?? AppConfig.Get("lighting_idle_seconds", 0);
            foreach ((string Label, int Seconds) option in LightingCatalog.KeyboardAutoOffOptions)
            {
                // 星耀 WMAA：常亮 = [3,12,1,0]、10 秒 = [3,12,0,0]（实测）；15/30/60 秒走试写 + GKBT 读回校验。
                if (xingyao && !IsXingyaoKeyboardTimeoutOption(option.Seconds))
                {
                    continue;
                }
                LightIdleCombo.Items.Add(new ComboBoxItem { Content = option.Label, Tag = option.Seconds.ToString() });
            }
            LightIdleCombo.SelectedIndex = 0;
            foreach (object item in LightIdleCombo.Items)
            {
                if (item is ComboBoxItem comboItem && int.TryParse(comboItem.Tag as string, out int value) && value == current)
                {
                    LightIdleCombo.SelectedItem = comboItem;
                    break;
                }
            }
        }
        finally
        {
            _syncingLighting = false;
        }
    }

    // 星耀：常亮 / 10 秒已实测；15 / 30 / 60 秒走试写 + 读回校验；其余档位不提供。
private static bool IsXingyaoKeyboardTimeoutOption(int seconds)
{
return seconds == 0 || seconds == 10 || seconds == 15 || seconds == 30 || seconds == 60;
}
private void LightIdleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLighting)
        {
            return;
        }
        if (LightIdleCombo.SelectedItem is not ComboBoxItem item || !int.TryParse(item.Tag as string, out int seconds))
        {
            return;
        }
        if (XingyaoQuickApplicable())
        {
            bool alwaysOn = seconds <= 0;
if (!L_Mechrevo.WpfP0.Services.WpfBackend.XingyaoSetKeyboardSleepSeconds(seconds, out string xyDetail))
{
// 未验证成功就不落盘：下拉退回到当前生效值，如实提示。
int effective = AppConfig.Get("lighting_idle_seconds", 0);
_syncingLighting = true;
try
{
foreach (object option in LightIdleCombo.Items)
{
if (option is ComboBoxItem candidate && int.TryParse(candidate.Tag as string, out int candidateSeconds) && candidateSeconds == effective)
{
LightIdleCombo.SelectedItem = candidate;
break;
}
}
}
finally
{
_syncingLighting = false;
}
StatusText.Text = "星耀键盘超时设置未成功：" + xyDetail;
return;
}
AppConfig.Set("lighting_idle_seconds", seconds);
AppConfig.Flush();
StatusText.Text = alwaysOn
? "键盘灯：常亮（星耀 WMAA）"
: ("键盘灯：" + seconds + " 秒后关闭（星耀 WMAA）");
Logger.WriteError("[xingyao-quick] " + xyDetail);
return;
        }
        // 统一：所有后端都写同一个键，关灯由窗口空闲计时器对所有通道执行。
        WideSetLightIdleSeconds(seconds);
        StatusText.Text = seconds <= 0
            ? WpfStrings.LightAutoOffOff
            : WpfStrings.LightAutoOffPrefix + (seconds >= 60 ? (seconds / 60) + WpfStrings.UnitMinutesSuffix : seconds + WpfStrings.UnitSecondsSuffix);
    }
    private void LightOffOnBattery_Click(object sender, RoutedEventArgs e)
    {
        bool on = LightOffOnBatteryCheck.IsChecked == true;
        AppConfig.Set("lighting_off_on_battery", on ? 1 : 0);
        AppConfig.Flush();
        StatusText.Text = on ? WpfStrings.LightOffOnBatteryOn : WpfStrings.LightOffOnBatteryOff;
    }

    private void KeyboardLightEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_backendProbe == null)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_65;
            return;
        }
        L_Mechrevo.WpfP0.Services.WpfBackend.Attach(_backendProbe.Hw, _backendProbe.Service);
        var hw = _backendProbe.Hw;
        if (EcKeyboardActive && !EcKeyboardHid)
        {
            if (!EcKeyboardControllable)
            {
                StatusText.Text = WpfStrings.L("EC 模式暂不支持本机键盘灯（", "EC mode: keyboard light not supported (")
                    + EcKeyboardKind + ")";
                return;
            }
            try
            {
                SyncEcKeyboardSwitch();
                var editor = new LightEditorWindow(LightingTopics.Keyboard, WpfStrings.HidKeyboardWindow_Text_9, EcKeyboardEffects(),
                    whiteBacklightOnly: EcKeyboardWhite,
                    applyIntent: (applyTopic, applyEffect, applyLight, applySpeed, applyColor, applyOn) =>
                        WideApplyLightAsync(applyTopic, applyEffect, applyLight, applySpeed, applyColor, applyOn))
                { Owner = this };
                editor.ObservePowerFrom(this);
                editor.ShowDialog();
            }
            catch (Exception ex)
            {
                Logger.WriteError("[gcu-ec-kbd] 打开键盘灯编辑器失败：" + ex.Message);
            }
            SyncEcKeyboardSwitch();
            return;
        }
        bool firmwareKeyboard = hw != null && !IsHidKeyboard();
        if (firmwareKeyboard)
        {
            OpenLightEditor("Keyboard/Ctrl", WpfStrings.HidKeyboardWindow_Text_9, EffectsForCurrentBackend(KeyboardEffectsForCurrent()));
            return;
        }
        var rgb = L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerKeyRgb();
        if (rgb == null)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_66;
            return;
        }
        var perKeyView = L_Mechrevo.WpfP0.Services.PerKeyRgbView.Attach();
            if (perKeyView != null)
            {
                var editor = new HidKeyboardWindow(perKeyView) { Owner = this };
                editor.ObservePowerFrom(this);
                editor.ShowDialog();
            }
        FillKeyboardEffects();
    }

    private void LogoLightEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_backendProbe == null)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_67;
            return;
        }
        L_Mechrevo.WpfP0.Services.WpfBackend.Attach(_backendProbe.Hw, _backendProbe.Service);
        OpenLightEditor("HidLightbar_Logo/Ctrl", WpfStrings.LightTitleLogo, CurrentLogoEffectsForBackend());
    }

    private bool _lightingIdleChecking;

    private async Task CheckLightingIdleAsync()
    {
        if (_lightingIdleChecking || _appClosing || _backendRoute == BackendRoute.None
            || _backendProbe is not { Connected: true } probe)
        {
            return;
        }
        _lightingIdleChecking = true;
        try
        {
            BackendRoute route = _backendRoute;
            var link = probe.ReadRefreshLink();
            if (link.Identity == null) return;
            bool ready = link.GcuConnected ? probe.Service != null : link.IsConnected;
            if (!ready && WpfBackend.rgb?.IsConnected == true && IsHidKeyboard())
            {
                ready = true;
            }
            if (!ready && route == BackendRoute.Ec)
            {
                ready = await Task.Run(() => WpfBackend.AcpiDriverAvailable);
            }
            if (!ready || _appClosing || !ReferenceEquals(probe, _backendProbe)
                || route != _backendRoute || link != probe.ReadRefreshLink())
            {
                return;
            }
            TimedUiAction("CheckLightingIdle", CheckLightingIdle);
        }
        catch (Exception ex)
        {
            Logger.WriteErrorIfChanged("light-idle-check", "[light-idle] 空闲检查失败：" + ex.Message);
        }
        finally
        {
            _lightingIdleChecking = false;
        }
    }

    private void CheckLightingIdle()
    {
        _ = ReconcileLightingPowerAsync();
        // 统一配置：宝龙达/同方/EC/NUC 都走同一把开关与同一个计时器，关了就是全通道都不关灯。
        int timeoutSeconds = _services?.Lighting.LightIdleSeconds ?? AppConfig.Get("lighting_idle_seconds", 0);
        // GCU 固件也有一套关灯计时（Setting/Control 的 Mins 字段，按秒收值），但它只在灯效归固件时才成立：
        // HID/单键机器的灯是 LM 逐帧推送驱动的，固件的空闲判据被这些写操作一直刷新，永远到不了点。
        // 所以固件那套只做档位对齐兜底，真正的计时关灯一律由下面的软件计时执行。
        if (timeoutSeconds > 0
            && L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected
            && !WpfBackend.EcModeActive)
        {
            ReconcileGcuLightIdleTimer(timeoutSeconds);
        }
        // 亚分钟选项由 LM 软件计时；1s tick 保证“20秒”实际落在 20~21s，而不是 2s tick 拖到 22s+。
        TimeSpan desiredTick = timeoutSeconds > 0 && timeoutSeconds < 60
            ? TimeSpan.FromSeconds(1)
            : TimeSpan.FromSeconds(2);
        if (_lightingIdleTimer.Interval != desiredTick)
        {
            _lightingIdleTimer.Interval = desiredTick;
        }
        if (timeoutSeconds <= 0)
        {
            if (_lightingIdleSuspended)
            {
                _lightingIdleSuspended = false;
                L_Mechrevo.WpfP0.Services.WpfBackend.LightingIdleSuspended = false;
                // 关闭自动关灯时，把刚才因空闲熄灭的灯按快照恢复回来。
                _ = RestoreAllLightsAsync();
            }
            _ = MaybeKeepAliveKeyboardLightAsync();
            return;
        }
        double idleSeconds = NativeMethods.GetIdleTime().TotalSeconds;
        if (!_lightingIdleSuspended && idleSeconds >= timeoutSeconds)
        {
            _lightingIdleSuspended = true;
            L_Mechrevo.WpfP0.Services.WpfBackend.LightingIdleSuspended = true;
            _lightingIdleSwitchSnapshot = new[]
            {
                KeyboardLightSwitch.IsChecked == true,
                LightStripSwitch.IsChecked == true,
                LogoLightSwitch.IsChecked == true,
                LightHingeSwitch.IsChecked == true,
                LightSyncSwitch.IsChecked == true
            };
            Logger.WriteError($"[light] 空闲关灯：已空闲 {idleSeconds:0} 秒 ≥ {timeoutSeconds} 秒 ⇒ 关闭全部灯光（键盘/灯带/Logo/铰链/同步）");
            _ = TurnOffAllLightsAsync();
            return;
        }
        if (_lightingIdleSuspended && idleSeconds < Math.Max(5, timeoutSeconds / 2))
        {
            _lightingIdleSuspended = false;
            L_Mechrevo.WpfP0.Services.WpfBackend.LightingIdleSuspended = false;
            Logger.WriteError($"[light] 空闲关灯：检测到新输入（空闲 {idleSeconds:0} 秒）⇒ 恢复全部灯光");
            _ = RestoreAllLightsAsync();
        }
    }

    private long _gcuIdleTimerCheckedTick;
    private bool _gcuIdleTimerPushedThisRun;
    private int _gcuIdleTimerPushCount;
    private int _gcuIdleTimerLastUiSeconds = -1;
    private const int GcuIdleTimerPushLimit = 3;

    /// <summary>
    /// GCU 模式下的自动关灯档位对齐：固件重启后它自己的计时器可能和界面对不上，
    /// 这里比对读回来的值，不一致就补发一次（限频 10 秒，每次运行最多补发 3 次）。
    /// </summary>
    private void ReconcileGcuLightIdleTimer(int timeoutSeconds)
    {
        long now = Environment.TickCount64;
        if (now - _gcuIdleTimerCheckedTick < 10000)
        {
            return;
        }
        _gcuIdleTimerCheckedTick = now;
        if (_gcuIdleTimerLastUiSeconds != timeoutSeconds)
        {
            // 用户改了档位：重新给满补发次数。
            _gcuIdleTimerLastUiSeconds = timeoutSeconds;
            _gcuIdleTimerPushCount = 0;
            _gcuIdleTimerPushedThisRun = false;
        }
        // 通道断着就别补发：每次发布要等到 5 秒超时才失败，界面会一顿一顿的。
        if (_backendProbe is not { Hw.IsGcuConnected: true, Service: not null })
        {
            return;
        }
        int backendRaw = _backendProbe?.Hw?.CloseTimerMinutes ?? -1;
        bool unknown = backendRaw < 0;
        if (!unknown && SameLightIdleValue(backendRaw, timeoutSeconds))
        {
            _gcuIdleTimerPushedThisRun = true;
            return;
        }
        if (_gcuIdleTimerPushedThisRun && unknown)
        {
            // 本次已经发过、又读不到回值：不再反复发，等固件报上来。
            return;
        }
        if (_gcuIdleTimerPushCount >= GcuIdleTimerPushLimit)
        {
            Logger.WriteLine(
                "[light-idle] 本次运行已补发 " + _gcuIdleTimerPushCount + " 次仍未对齐（后端 "
                + (unknown ? "未知" : backendRaw.ToString()) + " · 界面 " + timeoutSeconds + " 秒）⇒ 不再补发");
            return;
        }
        _gcuIdleTimerPushCount++;
        Logger.WriteLine("[light-idle] GCU 计时器与界面不一致（后端 "
            + (unknown ? "未知" : backendRaw.ToString()) + " · 界面 " + timeoutSeconds + " 秒）⇒ 第 "
            + _gcuIdleTimerPushCount + " 次补发档位");
        _services?.Lighting.ApplyHardwareLightIdleTimer();
        _gcuIdleTimerPushedThisRun = true;
    }

    /// <summary>后端该字段与界面档位同口径（都是秒），直接比；0 = 关闭。</summary>
    private static bool SameLightIdleValue(int backendRaw, int timeoutSeconds)
    {
        return backendRaw >= 0 && backendRaw == Math.Max(0, timeoutSeconds);
    }

    private int _lightingKeepAliveTicks;
    private bool? _lightingKeepAliveLastOn;
    private bool _lightingKeepAliveHidLogged;

    /// <summary>
    /// 自动关灯=关闭时的保活：只读检查可读通道，发现“原本是开、现在灭了”就重新点亮。
    /// <para>只处理能回读的通道（EC 单区/白光键盘）；HID 单键键盘没有回读，无法判断，⛔ 不盲写。</para>
    /// </summary>
    private bool _lightingKeepAliveReading;

    private async Task MaybeKeepAliveKeyboardLightAsync()
    {
        // 2s tick × 8 ≈ 16s 检查一次，避免频繁读写 EC。
        if (_lightingKeepAliveReading || ++_lightingKeepAliveTicks < 8)
        {
            return;
        }
        _lightingKeepAliveTicks = 0;
        if (_backendProbe is not { } probe || _lightingIdleSuspended || _services?.Lighting is not { } lighting)
        {
            return;
        }
        // 亮度键由固件自管（声明 hotkey=0）时，用户按快捷键关灯就是用户意图，
        // 保活不能把它拉回来，否则表现是“关灯后 5~16 秒自己又亮了”。
        if (WpfBackend.EcKbdHotkeyByFirmware)
        {
            _lightingKeepAliveLastOn = null;
            return;
        }
        if (KeyboardLightSwitch.IsChecked != true)
        {
            _lightingKeepAliveLastOn = null;
            return;
        }
        var link = probe.ReadRefreshLink();
        long revision = Volatile.Read(ref _backendRefreshRevision);
        _lightingKeepAliveReading = true;
        bool? sampled;
        try
        {
            sampled = await Task.Run<bool?>(() => lighting.TryReadKeyboardPowerReadback(out bool power) ? power : null);
        }
        catch (Exception ex)
        {
            Logger.WriteErrorIfChanged("light-keepalive", "[light] 保活回读失败：" + ex.Message);
            return;
        }
        finally
        {
            _lightingKeepAliveReading = false;
        }
        if (sampled is not bool on || _appClosing || _lightingIdleSuspended || _lightingPowerSuspended
            || KeyboardLightSwitch.IsChecked != true || !ReferenceEquals(probe, _backendProbe)
            || link != probe.ReadRefreshLink() || revision != Volatile.Read(ref _backendRefreshRevision))
        {
            return;
        }
        bool? lastOn = _lightingKeepAliveLastOn;
        _lightingKeepAliveLastOn = on;
        if (on || lastOn != true)
        {
            // 只处理“上次读到是开、这次读到是关”的跳变，避免和用户手动关灯/固件默认状态打架。
            return;
        }
        Logger.WriteError("[light] 保活：键盘灯被外部关闭（自动关灯=关闭）⇒ 重新点亮");
        await ApplyKeyboardLightAsync(showStatus: false);
    }

    private void HookHardwareState()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        if (ReferenceEquals(_stateHookedHw, hw))
        {
            return;
        }
        if (_stateHookedHw != null)
        {
            WpfBackend.UnhookHwStateChanged(_stateHookedHw, OnHardwareLightingStateChanged, OnHardwareModeChanged);
        }
        _stateHookedHw = hw;
        if (hw != null)
        {
            L_Mechrevo.WpfP0.Services.WpfBackend.HookHwStateChanged(OnHardwareLightingStateChanged, OnHardwareModeChanged);
        }
    }

    private void OnHardwareLightingStateChanged(string topic)
    {
        if (string.IsNullOrEmpty(topic)
            || (!topic.Contains("Keyboard", StringComparison.OrdinalIgnoreCase)
                && !topic.Contains("Lightbar", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }
        // ⛔ 不能在每次 GCU 灯光状态回包时重放保存的灯效：
        //    应用灯效 → GCU 回包 → 5s 后再次重放 ⇒ 无限循环（NUC 上表现为每 6s 一次的
        //    灯带电源写入 + HID 状态栏反复出现，并会覆盖用户刚调的彩虹亮度/颜色）。
        //    这里只把开关状态同步到界面；真正的恢复只在连接/启动/定时重试时做。
        Dispatcher.BeginInvoke(new Action(() => _ = SyncLightSwitchesFromHardwareAsync()));
    }

    /// <summary>
    /// GCU 自己处理性能键后会上报 OperatingMode；这里只跟随上报值出 OSD，
    /// 不主动下发任何模式。比轮询快，也能正确区分自定义档。
    /// </summary>
    private void OnHardwareModeChanged(int operatingMode)
    {
        _ = Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                await Task.Delay(120);
                BackendProbe? probe = _backendProbe;
                var hw = probe?.Hw;
                if (probe == null || hw == null
                    || !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected
                    || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
                    || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily)
                {
                    return;
                }
                if (_modeSwitchInFlight || _pendingMode >= 0)
                {
                    return;
                }
                if (Environment.TickCount64 - _lastSwitchModeOsdTick < 1800
                    || Environment.TickCount64 - _lastPerfKeyOsdTick < 600)
                {
                    return;
                }
                int mode = ResolveDisplayMode(probe);
                if (mode < 0)
                {
                    return;
                }
                _lastPerfKeyOsdTick = Environment.TickCount64;
                _lastObservedGcuMode = mode;
                OsdService.Show(string.Empty, WpfStrings.OsdPerformance, ModeOsdName(mode));
                Logger.WriteError("[perfkey] GCU ModeChanged=" + operatingMode + " ⇒ OSD=" + mode);
                RefreshFromBackend();
            }
            catch
            {
            }
        }));
    }

    /// <summary>
    /// 近期修复：首次装 GCU / 后端预热期能力位可能晚到，启动后分阶梯重新评估一次。
    /// 只刷新只读能力与 UI，不重复连接、不写硬件。
    /// </summary>
    private void ScheduleCapabilityWarmup()
    {
        int generation = ++_capabilityWarmupGeneration;
        // 预热窗口内 GCU 首次装载可能要好几分钟才把能力位报齐，
        // 因此窗口内把重读的尾巴拉长，避免"首次装 GCU 少了一批功能"一直不回来。
        int[] delays = L_Mechrevo.WpfP0.Services.WpfBackend.GcuWarmupActive
            ? new[] { 5, 15, 30, 60, 120, 300 }
            : new[] { 5, 15, 30, 60 };
        _ = Task.Run(async () =>
        {
            foreach (int delaySeconds in delays)
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (generation != _capabilityWarmupGeneration || _backendProbe == null)
                    {
                        return;
                    }
                    try
                    {
                        // 0.293.5.1 GcuWarmupReload：预热期重读一次 ItemSupport/能力快照，
                        // 不能只重画 UI，否则首次装 GCU 漏报的能力位不会回来。
                        _backendProbe?.Hw?.ReloadCapabilities();
                        ApplyCapabilities();
                        BackendReady?.Invoke();
                    }
                    catch
                    {
                    }
                }));
            }
        });
    }

    private void ScheduleLightingReassert()
    {
        int generation = ++_lightingReassertGeneration;
        _ = Task.Run(async () =>
        {
            foreach (int delaySeconds in new[] { 20, 45 })
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
                Dispatcher.BeginInvoke(new Action(async () =>
                {
                    if (generation == _lightingReassertGeneration)
                    {
                        await RestoreLightingOnStartupAsync();
                    }
                }));
            }
        });
    }

    private async Task RestoreLightingOnStartupAsync()
    {
        _ = MaybeAutoWelcomeAsync(wake: false);
        if (_backendProbe == null
            || _services?.Lighting.HasUserLightingIntent != true
            || L_Mechrevo.WpfP0.Services.WpfBackend.IsLightingTemporarilySuspended
            || _lightingPowerSuspended
            || _lightingIdleSuspended)
        {
            return;
        }
        // 官方服务在线的机型，开机先等服务把灯控初始化完，别抢在前面接管；本地 EC / HID 通道不需要等。
        if (!IsEcModeActive && _backendProbe?.Service != null)
        {
            const long gcuStartupDelayMs = 8000;
            long elapsed = Environment.TickCount64 - _bootTick;
            if (elapsed < gcuStartupDelayMs)
            {
                if (!_gcuStartupDeferred)
                {
                    _gcuStartupDeferred = true;
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay((int)(gcuStartupDelayMs - elapsed));
                        Dispatcher.BeginInvoke(new Action(() => _ = RestoreLightingOnStartupAsync()));
                    });
                }
                return;
            }
        }
        // 节流判断放在延后之前会吞掉延后的那次：延后前不刷新时间戳，真正执行时才记。
        long now = Environment.TickCount64;
        if (now - _lastLightingRestoreTick < 5000)
        {
            return;
        }
        _lastLightingRestoreTick = now;
        _gcuStartupDeferred = false;
        bool onBattery = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
            != System.Windows.Forms.PowerLineStatus.Online;
        if (AppConfig.Is("lighting_off_on_battery") && onBattery)
        {
            Logger.WriteError("[light] 离电自动关灯已启用 ⇒ 本次不恢复灯效（可在设置里关闭该项）");
            return;
        }
        try
        {
            (bool savedKeyboardOn, bool savedKeyboardExplicit) = _services?.Lighting.LoadChannelPower("Keyboard/Ctrl") ?? (false, false);
            if (savedKeyboardExplicit && !IsNucLike())
            {
                _syncingLighting = true;
                KeyboardLightSwitch.IsChecked = savedKeyboardOn;
                _syncingLighting = false;
                if (savedKeyboardOn)
                {
                    await ApplyKeyboardLightAsync(showStatus: false);
                }
                else if (IsHidKeyboard())
                {
                    var rgb = L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerKeyRgb();
                    if (rgb != null && rgb.IsConnected)
                    {
                        await Task.Run(rgb.StopCurrentEffect);
                        rgb.KbPowerSyncFromHardware(false);
                    }
                }
                else
                {
                    await SetKeyboardPowerServiceAsync(false);
                }
            }
            await RestoreSavedChannelAsync("HidLightbar/Ctrl", LightStripSwitch);
            if (!IsSamePhysicalLightbar())
            {
                await RestoreSavedChannelAsync("HidLightbar_Logo/Ctrl", LogoLightSwitch);
            }
            await RestoreSavedChannelAsync("HidLightbar_Hinge/Ctrl", LightHingeSwitch);
            await RestoreSavedChannelAsync("HidLightbar_Sync/Ctrl", LightSyncSwitch);
            TryResumeBaolongdaRainbow("启动/恢复");
            // 开机恢复灯光期间不同步亮度 OSD；完成后重置基线并静默几秒。
            _lastKeyboardPowerForOsd = _backendProbe?.Hw?.KeyboardPower;
            _lastKeyboardBrightnessOsd = _backendProbe?.Hw?.KeyboardBrightness ?? -2;
            _keyboardOsdSilentUntil = Environment.TickCount64 + 5000;
            // 启动/唤醒后显式同步一次固件自动关灯计时器；HID 键盘固件默认可能是 5 分钟，
            // 若配置为 0 却不补发，会周期性熄灯再被帧流点亮，表现成“每 5 分钟闪一下”。
            _services?.Lighting.ApplyHardwareLightIdleTimer();
        }
        catch
        {
        }
    }

    /// <summary>0.293.5.1：宝龙达软件彩虹只在硬件亮着且保存效果=彩虹时恢复刷色，不重新点亮。</summary>
    private void TryResumeBaolongdaRainbow(string reason)
    {
        var hw = _backendProbe?.Hw;
        if (hw == null || !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda || hw.IsKeyboardRainbowRunning) return;
        if (_services?.Lighting.ChannelEffectIs("Keyboard/Ctrl", "Rainbow") != true) return;
        var rgb = L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerKeyRgb();
        if (rgb != null && rgb.KbPowerExplicitOff) return;
        if (!hw.TryReadKeyboardLightingViaBackend(out bool hardwareOn, out int _, out int brightness, out string _) || !hardwareOn) return;
        if (brightness <= 0 && L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen30)
        {
            L_Mechrevo.WpfP0.Services.WpfBackend.ReadEcKeyboardBrightness(out brightness);
        }
        if (brightness <= 0) return;
        int max = Math.Max(1, L_Mechrevo.WpfP0.Services.WpfBackend.KeyboardBrightnessMax());
        hw.StartKeyboardRainbow((byte)Math.Clamp(brightness, 1, max), CancellationToken.None);
        Logger.WriteError("[light] 宝龙达启动：" + reason + " 软件彩虹恢复（硬件亮着 · 亮度=" + brightness + "）");
    }

    private async Task RestoreSavedChannelAsync(string topic, CheckBox powerSwitch)
    {
        if (_backendProbe == null)
        {
            return;
        }
        string defaultEffect = topic switch
        {
            "HidLightbar/Ctrl" => CurrentLightbarEffectsForBackend()[0].Effect,
            "HidLightbar_Logo/Ctrl" => CurrentLogoEffectsForBackend()[0].Effect,
            "HidLightbar_Hinge/Ctrl" => LightingCatalog.HingeEffects[0].Effect,
            _ => LightingCatalog.SyncEffects[0].Effect
        };
        (bool savedPowerOn, bool savedPowerExplicit) = _services?.Lighting.LoadChannelPower(topic) ?? (false, false);
        // 开关先跟存档对齐：没有显式记录时也不能把界面留在上一次的旧状态，否则会出现"界面关着、灯亮着"。
        _syncingLighting = true;
        powerSwitch.IsChecked = savedPowerOn;
        _syncingLighting = false;
        if (!savedPowerExplicit)
        {
            Logger.WriteLine("[light] " + topic + "：没有保存过开关状态 ⇒ 只同步界面，不下发固件");
            return;
        }
        // Logo 与灯带是同一物理通道时只同步开关、不单独下发：
        // 开关不同步会出现"界面关着、灯却亮着"（唤醒后最容易遇到）。
        if (topic == "HidLightbar_Logo/Ctrl" && IsSamePhysicalLightbar())
        {
            Logger.WriteLine("[light] Logo 与灯带同物理通道 ⇒ 只同步开关=" + (savedPowerOn ? "开" : "关"));
            return;
        }
        if (!savedPowerOn)
        {
            await SetLightPowerServiceAsync(topic, false);
            return;
        }
        await SetLightPowerServiceAsync(topic, true);
        string savedEffect = _services?.Lighting.LoadChannelEffect(topic, defaultEffect) ?? defaultEffect;
        switch (topic)
        {
            case "HidLightbar/Ctrl":
                await SetLightbarEffectServiceAsync(savedEffect);
                break;
            case "HidLightbar_Logo/Ctrl":
                await SetLogoEffectServiceAsync(savedEffect);
                break;
            case "HidLightbar_Hinge/Ctrl":
                await SetHingeEffectServiceAsync(savedEffect);
                break;
            default:
                await SetSyncEffectServiceAsync(savedEffect);
                break;
        }
    }

    private static bool IsSamePhysicalLightbar()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        try
        {
            if (hw == null || !L_Mechrevo.WpfP0.Services.WpfBackend.LightbarDedupEnabled)
            {
                return false;
            }
            if (hw.SupportsLogoLight || hw.LightbarMbLogoSupport == true)
            {
                return false;
            }
            string? lightbar = hw.LightbarStatusFingerprint("HidLightbar/Status");
            string? logo = hw.LightbarStatusFingerprint("HidLightbar_Logo/Status");
            return lightbar != null && logo != null
                && string.Equals(lightbar, logo, StringComparison.Ordinal)
                && !string.Equals(lightbar, "type=-|powerStatus=-|power=-|light=-|brightNess=-", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private async Task RestoreAllLightsAsync()
    {
        Logger.WriteError("[light] 恢复全部灯效（来源见上一条日志；HID 软件效果需重启帧流）");
        if (_lightingIdleSwitchSnapshot is { Length: 5 } snapshot)
        {
            _syncingLighting = true;
            KeyboardLightSwitch.IsChecked = snapshot[0];
            LightStripSwitch.IsChecked = snapshot[1];
            LogoLightSwitch.IsChecked = snapshot[2];
            LightHingeSwitch.IsChecked = snapshot[3];
            LightSyncSwitch.IsChecked = snapshot[4];
            _syncingLighting = false;
            _lightingIdleSwitchSnapshot = null;
        }
        await ApplyKeyboardLightAsync(showStatus: false);
        if (!IsSamePhysicalLightbar())
        {
            await ApplyLogoLightAsync(restoreEffect: true);
        }
        await ApplyLightStripLightAsync(restoreEffect: true);
        await ApplyHingeLightAsync(restoreEffect: true);
        await ApplySyncLightAsync(restoreEffect: true);
    }

    private async Task ReconcileLightingPowerAsync()
    {
        if (_lightingPowerBusy || _backendProbe == null)
        {
            return;
        }
        _lightingPowerBusy = true;
        try
        {
            bool onBattery = System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
                != System.Windows.Forms.PowerLineStatus.Online;
            bool shouldSuspend = AppConfig.Is("lighting_off_on_battery") && onBattery;
            if (shouldSuspend == _lightingPowerSuspended)
            {
                return;
            }
            _lightingPowerSuspended = shouldSuspend;
            if (shouldSuspend)
            {
                await TurnOffAllLightsAsync();
            }
            else
            {
                await ApplyKeyboardLightAsync(showStatus: false);
                if (IsHidKeyboard())
                {
                    // 离电关灯把 HID 帧流停了，插回电源只补电源不会重新点灯 ⇒ 按当前效果重发一次。
                    await ResendHidKeyboardEffectAsync();
                }
                await ApplyLogoLightAsync();
                await ApplyLightStripLightAsync();
                await ApplyHingeLightAsync();
                await ApplySyncLightAsync();
            }
        }
        catch
        {
        }
        finally
        {
            _lightingPowerBusy = false;
        }
    }

    /// <summary>离电关灯后插回电源：HID 帧流已停，只补电源不会重新点灯，按当前效果重发一次。</summary>
    private async Task ResendHidKeyboardEffectAsync()
    {
        if (KeyboardLightSwitch.IsChecked != true)
        {
            return;
        }
        var rgb = L_Mechrevo.WpfP0.Services.WpfBackend.rgb;
        if (rgb == null)
        {
            return;
        }
        int mode = rgb.KbHidMode;
        if (mode <= 0
            && (KeyboardEffectCombo.SelectedItem as ComboBoxItem)?.Tag is string tag
            && tag.StartsWith("hid:", StringComparison.Ordinal)
            && int.TryParse(tag.AsSpan(4), out int parsed))
        {
            mode = parsed;
        }
        if (mode <= 0)
        {
            return;
        }
        Logger.WriteLine("[light] 插电恢复：重发 HID 键盘效果 mode=" + mode);
        await ApplyHidKeyboardAsync(mode, true, showStatus: false);
    }

    private async Task MaybeAutoWelcomeAsync(bool wake)
    {
        if (_welcomeEffectBusy || _backendProbe == null) return;
        if (!MechrevoLite.AppConfig.Is("welcome_auto")) return;
        if (wake ? _welcomeSentForWake : _welcomeSentForBoot) return;
        if (wake) _welcomeSentForWake = true;
        else _welcomeSentForBoot = true;
        // 等启动/唤醒的灯光恢复和 HID 帧流稳定后再演迎宾。
        await Task.Delay(3000);
        if (_backendProbe == null || _welcomeEffectBusy) return;
        await TriggerWelcomeEffectAsync(wake ? "睡眠唤醒" : "启动完成");
    }

    /// <summary>全矩阵迎宾：灯带/LOGO/铰链 + 键盘（GCU/EC/HID），约 3 秒后恢复用户灯效。</summary>
    internal async Task TriggerWelcomeEffectAsync(string reason)
    {
        if (_welcomeEffectBusy || _backendProbe == null)
        {
            return;
        }
        _welcomeEffectBusy = true;
        try
        {
            // 灯带 / LOGO / 铰链
            await TriggerWelcomeChannelAsync("HidLightbar/Ctrl");
            await TriggerWelcomeChannelAsync("HidLightbar_Logo/Ctrl");
            await TriggerWelcomeChannelAsync("HidLightbar_Hinge/Ctrl");

            // 键盘：固件迎宾只有 ITE HID 键盘支持，EC 单分区/白光通道不参与。
            if (IsHidKeyboard())
            {
                await SetKeyboardEffectServiceAsync("Rainbow");
            }

            await Task.Delay(3000);

            // 恢复用户保存的灯效与电源状态
            await ApplyKeyboardLightAsync(showStatus: false);
            await ApplyLogoLightAsync(restoreEffect: true);
            await ApplyHingeLightAsync(restoreEffect: true);
            await ApplySyncLightAsync(restoreEffect: true);
            await ApplyLightStripLightAsync(restoreEffect: true);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[welcome] " + reason + " 失败：" + ex.Message);
        }
        finally
        {
            _welcomeEffectBusy = false;
        }
    }

    private async Task TriggerWelcomeChannelAsync(string topic)
    {
        try
        {
            if (_backendProbe == null) return;
            bool supported = topic switch
            {
                "HidLightbar/Ctrl" => _backendProbe.SupportsLightbar,
                "HidLightbar_Logo/Ctrl" => _backendProbe.Hw?.SupportsLogoLight == true
                    || _services?.Lighting.LocalLogoSupported == true,
                "HidLightbar_Hinge/Ctrl" => _backendProbe.SupportsHingeLight,
                _ => false
            };
            if (string.Equals(topic, "HidLightbar_Logo/Ctrl", StringComparison.Ordinal))
            {
                _services?.Lighting.LogChannelShadow(LightingTopics.Logo, supported, "wide-welcome", "dispatch");
            }
            if (!supported) return;

            if (_backendProbe.Service == null && IsEcModeActive)
            {
                string welcomeEffect = topic switch
                {
                    "HidLightbar/Ctrl" => "Rainbow",
                    "HidLightbar_Logo/Ctrl" => "ColorMarquee",
                    "HidLightbar_Hinge/Ctrl" => "Rainbow",
                    _ => ""
                };
                bool ok = welcomeEffect.Length > 0
                    && _services?.Lighting.TryApplyLocalLightChannel(topic, welcomeEffect, true, 4, 2,
                        unchecked((int)0xFFFFFFFF), out string detail) == true;
                if (ok)
                {
                    Logger.WriteLine("[welcome] " + topic + " 本地迎宾已下发");
                    return;
                }
            }

            bool remote = topic switch
            {
                "HidLightbar/Ctrl" => await SetLightbarEffectServiceAsync("Rainbow"),
                "HidLightbar_Logo/Ctrl" => await SetLogoEffectServiceAsync("ColorMarquee"),
                "HidLightbar_Hinge/Ctrl" => await SetHingeEffectServiceAsync("Rainbow"),
                _ => false
            };
            if (remote)
            {
                Logger.WriteLine("[welcome] " + topic + " 后端迎宾已下发");
            }
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[welcome] " + topic + " 失败：" + ex.Message);
        }
    }

    private async Task TurnOffAllLightsAsync()
    {
        if (_backendProbe == null)
        {
            return;
        }
        if (IsHidKeyboard() && L_Mechrevo.WpfP0.Services.WpfBackend.rgb != null)
        {
            var rgb = WpfBackend.rgb;
            if (rgb == null) return;
            rgb.KbPowerSyncFromHardware(false);
            await Task.Run(rgb.StopCurrentEffect);
        }
        else
        {
            await SetKeyboardPowerServiceAsync(false);
        }
        await SetLightPowerServiceAsync("HidLightbar/Ctrl", false);
        await SetLightPowerServiceAsync("HidLightbar_Logo/Ctrl", false);
        await SetLightPowerServiceAsync("HidLightbar_Hinge/Ctrl", false);
        await SetLightPowerServiceAsync("HidLightbar_Sync/Ctrl", false);
    }

    private async Task<bool> ApplyLightStripLightAsync(bool restoreEffect = false)
    {
        if (_backendProbe == null)
        {
            return false;
        }
        bool on = LightStripSwitch.IsChecked == true;
        string effect = (LightStripEffectCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Single";
        bool ok;
        if (on)
        {
            ok = await SetLightPowerServiceAsync("HidLightbar/Ctrl", true);
            if (ok && restoreEffect)
            {
                ok = await SetLightbarEffectServiceAsync(effect);
            }
        }
        else
        {
            ok = await SetLightPowerServiceAsync("HidLightbar/Ctrl", false);
        }
        // 服务通道不可用（EC 模式）时兜底走本地灯带通道，开关才不会回弹。
        if (!ok)
        {
            ok = TryApplyLocalLight("HidLightbar/Ctrl", on ? effect : "Off", on);
        }
        return ok;
    }

    private async Task<bool> ApplyHingeLightAsync(bool restoreEffect = false)
    {
        if (_backendProbe == null)
        {
            return false;
        }
        bool on = LightHingeSwitch.IsChecked == true;
        string effect = (LightHingeEffectCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Single";
        bool ok;
        if (on)
        {
            ok = await SetLightPowerServiceAsync("HidLightbar_Hinge/Ctrl", true);
            if (ok && restoreEffect)
            {
                ok = await SetHingeEffectServiceAsync(effect);
            }
        }
        else
        {
            ok = await SetLightPowerServiceAsync("HidLightbar_Hinge/Ctrl", false);
        }
        return ok;
    }

    private async Task<bool> ApplySyncLightAsync(bool restoreEffect = false)
    {
        if (_backendProbe == null)
        {
            return false;
        }
        bool on = LightSyncSwitch.IsChecked == true;
        string effect = (LightSyncEffectCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Single";
        bool ok;
        if (on)
        {
            ok = await SetLightPowerServiceAsync("HidLightbar_Sync/Ctrl", true);
            if (ok && restoreEffect)
            {
                ok = await SetSyncEffectServiceAsync(effect);
            }
        }
        else
        {
            ok = await SetLightPowerServiceAsync("HidLightbar_Sync/Ctrl", false);
        }
        return ok;
    }

    private async void LightStripSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingLighting || _backendProbe == null)
        {
            return;
        }
        bool requested = LightStripSwitch.IsChecked == true;
        InvalidateBackendRefresh();
        _pendingChannelPower[0] = requested;
        _pendingChannelTick[0] = Environment.TickCount64;
        LightStripSwitch.IsEnabled = false;
        bool ok;
        try
        {
            ok = await ApplyLightStripLightAsync();
        }
        finally
        {
            LightStripSwitch.IsEnabled = true;
        }
        if (!ok)
        {
            _pendingChannelPower[0] = null;
            _syncingLighting = true;
            LightStripSwitch.IsChecked = !requested;
            _syncingLighting = false;
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_68;
            return;
        }
        SaveChannelPowerIntent("HidLightbar/Ctrl", requested, "用户点击「灯光」开关");
        OsdService.Show(LightChannelGlyph("HidLightbar/Ctrl"), LightChannelTitle("HidLightbar/Ctrl"), requested ? WpfStrings.StateOn : WpfStrings.StateOff);
        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_69;
    }

    private async void LightStripEffectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLighting)
        {
            return;
        }
        if (LightStripEffectCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        string effect = item.Tag as string ?? "Single";
        if (_backendProbe == null || LightStripSwitch.IsChecked != true)
        {
            SaveChannelEffect("HidLightbar/Ctrl", effect);
            return;
        }
        bool ok = await SetLightbarEffectServiceAsync(effect);
        if (ok)
        {
            SaveChannelEffect("HidLightbar/Ctrl", effect);
        }
        StatusText.Text = ok ? WpfStrings.LightLightbarSentPrefix + effect : WpfStrings.LightLightbarFailed;
    }

    private void LightStripEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_backendProbe == null)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_70;
            return;
        }
        L_Mechrevo.WpfP0.Services.WpfBackend.Attach(_backendProbe.Hw, _backendProbe.Service);
        OpenLightEditor("HidLightbar/Ctrl", WpfStrings.LightTitleLightbar, EffectsForCurrentBackend(CurrentLightbarEffectsForBackend()));
    }


    private async void LightHingeSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingLighting || _backendProbe == null)
        {
            return;
        }
        bool requested = LightHingeSwitch.IsChecked == true;
        InvalidateBackendRefresh();
        _pendingChannelPower[2] = requested;
        _pendingChannelTick[2] = Environment.TickCount64;
        LightHingeSwitch.IsEnabled = false;
        bool ok;
        try
        {
            ok = await ApplyHingeLightAsync();
        }
        finally
        {
            LightHingeSwitch.IsEnabled = true;
        }
        if (!ok)
        {
            _pendingChannelPower[2] = null;
            _syncingLighting = true;
            LightHingeSwitch.IsChecked = !requested;
            _syncingLighting = false;
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_72;
            return;
        }
        SaveChannelPowerIntent("HidLightbar_Hinge/Ctrl", requested, "用户点击「灯光」开关");
        OsdService.Show(LightChannelGlyph("HidLightbar_Hinge/Ctrl"), LightChannelTitle("HidLightbar_Hinge/Ctrl"), requested ? WpfStrings.StateOn : WpfStrings.StateOff);
        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_73;
    }

    private async void LightHingeEffectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLighting)
        {
            return;
        }
        if (LightHingeEffectCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        string effect = item.Tag as string ?? "Single";
        if (_backendProbe == null || LightHingeSwitch.IsChecked != true)
        {
            SaveChannelEffect("HidLightbar_Hinge/Ctrl", effect);
            return;
        }
        bool ok = await SetHingeEffectServiceAsync(effect);
        if (ok)
        {
            SaveChannelEffect("HidLightbar_Hinge/Ctrl", effect);
        }
        StatusText.Text = ok ? WpfStrings.LightHingeSent : WpfStrings.LightHingeFailed;
    }

    private void LightHingeEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_backendProbe == null)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_74;
            return;
        }
        L_Mechrevo.WpfP0.Services.WpfBackend.Attach(_backendProbe.Hw, _backendProbe.Service);
        OpenLightEditor("HidLightbar_Hinge/Ctrl", WpfStrings.LightTitleHinge, EffectsForCurrentBackend(LightingCatalog.HingeEffects));
    }

    private async void LightSyncSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingLighting || _backendProbe == null)
        {
            return;
        }
        bool requested = LightSyncSwitch.IsChecked == true;
        InvalidateBackendRefresh();
        _pendingChannelPower[3] = requested;
        _pendingChannelTick[3] = Environment.TickCount64;
        LightSyncSwitch.IsEnabled = false;
        bool ok;
        try
        {
            ok = await ApplySyncLightAsync();
        }
        finally
        {
            LightSyncSwitch.IsEnabled = true;
        }
        if (!ok)
        {
            _pendingChannelPower[3] = null;
            _syncingLighting = true;
            LightSyncSwitch.IsChecked = !requested;
            _syncingLighting = false;
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_75;
            return;
        }
        SaveChannelPowerIntent("HidLightbar_Sync/Ctrl", requested, "用户点击「灯光」开关");
        OsdService.Show(LightChannelGlyph("HidLightbar_Sync/Ctrl"), LightChannelTitle("HidLightbar_Sync/Ctrl"), requested ? WpfStrings.StateOn : WpfStrings.StateOff);
        StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_76;
    }

    private async void LightSyncEffectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLighting)
        {
            return;
        }
        if (LightSyncEffectCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        string effect = item.Tag as string ?? "Single";
        if (_backendProbe == null || LightSyncSwitch.IsChecked != true)
        {
            SaveChannelEffect("HidLightbar_Sync/Ctrl", effect);
            return;
        }
        bool ok = await SetSyncEffectServiceAsync(effect);
        if (ok)
        {
            SaveChannelEffect("HidLightbar_Sync/Ctrl", effect);
        }
        StatusText.Text = ok ? WpfStrings.LightSyncSent : WpfStrings.LightSyncFailed;
    }

    private void LightSyncEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_backendProbe == null)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_77;
            return;
        }
        L_Mechrevo.WpfP0.Services.WpfBackend.Attach(_backendProbe.Hw, _backendProbe.Service);
        OpenLightEditor("HidLightbar_Sync/Ctrl", WpfStrings.LightTitleSync, EffectsForCurrentBackend(LightingCatalog.SyncEffects));
    }

    private async void KeyboardLightSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingLighting)
        {
            return;
        }
        bool requested = KeyboardLightSwitch.IsChecked == true;
        // 开关自身会弹“开/关”；清掉亮度基线，避免轮询再把 0→上次档位报成亮度 OSD。
        _lastKeyboardBrightnessOsd = -2;
        _lastKeyboardPowerForOsd = null;
        _keyboardOsdSilentUntil = Environment.TickCount64 + 2000;
        InvalidateBackendRefresh();
        _pendingKeyboardPower = requested;
        _pendingKeyboardPowerTick = Environment.TickCount64;
        // 与 0.293.5.1 同判据：不管最终走 HID 还是 GCU 固件键盘，先落下用户意图位。
        // 固件键盘的电源状态包可能滞后/无回读，同步时 KeyboardLightingDecision 需要这份意图，
        // 否则“命令已下发但回读仍为 false”会把开关压回去。
        var intentRgb = L_Mechrevo.WpfP0.Services.WpfBackend.rgb;
        if (intentRgb != null)
        {
            try { intentRgb.KbPowerOn = requested; } catch { }
        }
        // 必须在 await 之前锁住 UI：GCU 状态包常在命令回写过程中到达，
        // 旧代码等下发完才加锁，锁之前已经被 SyncLightSwitchesFromHardware 压回去了。
        _keyboardLightUiLockUntil = Environment.TickCount64 + 5000;
        KeyboardLightSwitch.IsEnabled = false;
        bool ok;
        try
        {
            ok = await ApplyKeyboardLightAsync(powerOnly: true);
        }
        finally
        {
            KeyboardLightSwitch.IsEnabled = true;
        }
        if (!ok)
        {
            _pendingKeyboardPower = null;
            // 与 0.293.5.1 一致：下发失败时用户意图也回滚，否则下一拍同步又会被旧意图点亮。
            var rollbackRgb = L_Mechrevo.WpfP0.Services.WpfBackend.rgb;
            if (rollbackRgb != null)
            {
                try { rollbackRgb.KbPowerOn = !requested; } catch { }
            }
            _syncingLighting = true;
            KeyboardLightSwitch.IsChecked = !requested;
            _syncingLighting = false;
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_78;
            return;
        }
        _keyboardLightUiLockUntil = Environment.TickCount64 + 2500;
        SaveChannelPowerIntent("Keyboard/Ctrl", requested, "用户点击键盘灯光开关");
        OsdService.Show(LightChannelGlyph("Keyboard/Ctrl"), LightChannelTitle("Keyboard/Ctrl"),
            requested ? WpfStrings.StateOn : WpfStrings.StateOff);
    }

    private void SaveChannelEffect(string topic, string effect)
    {
        // ⭐ 2026-11-19（本机：灯带/Logo 没有记忆）：记忆**不能**依赖服务实例是否就绪 ——
        //   旧写法是 _services?.（可空链），服务没就绪就悄悄不落盘，磁盘上连一个 .cfg 都没有。
        try
        {
            if (_services?.Lighting is { } lighting)
            {
                lighting.SaveChannelEffect(topic, effect);
                return;
            }
            L_Mechrevo.WpfP0.Services.WpfBackend.SaveLightChannelSettings(
                topic,
                L_Mechrevo.WpfP0.Services.WpfBackend.LoadLightChannelSettings(topic, effect) with { Effect = effect });
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[light-cfg] 记忆灯效失败（" + topic + "）：" + ex.GetType().Name);
        }
    }

    /// <summary>灯光开关记忆：同样不依赖服务实例是否就绪（⛔ 不要再用 MachineConnected 挡落盘）。</summary>
    private void SaveChannelPowerIntent(string topic, bool on, string trigger)
    {
        try
        {
            if (_services?.Lighting is { } lighting)
            {
                lighting.SaveChannelPower(topic, on, trigger);
                return;
            }
            L_Mechrevo.WpfP0.Services.WpfBackend.SaveLightChannelPower(topic, on, trigger);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[light-cfg] 记忆灯光开关失败（" + topic + "）：" + ex.GetType().Name);
        }
    }

    private async void KeyboardEffectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingLighting || KeyboardEffectCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        string effect = item.Tag as string ?? "Single";
        if (effect.StartsWith("hid:", StringComparison.Ordinal))
        {
            int hidMode = int.TryParse(effect.AsSpan(4), out int parsedHidMode) ? parsedHidMode : 1;
            if (KeyboardLightSwitch.IsChecked != true)
            {
                if (L_Mechrevo.WpfP0.Services.WpfBackend.rgb != null)
                {
                    L_Mechrevo.WpfP0.Services.WpfBackend.rgb.KbHidMode = hidMode;
                    L_Mechrevo.WpfP0.Services.WpfBackend.rgb.QueueSaveConfig();
                }
                return;
            }
            await ApplyKeyboardLightAsync();
            return;
        }
        if (KeyboardLightSwitch.IsChecked != true)
        {
            // 与 0.293.5.1 一致：灯关着时只记住用户选的效果，不自动把灯点亮；
            // 等用户下次打开开关再下发该效果。
            SaveChannelEffect("Keyboard/Ctrl", effect);
            return;
        }
        await ApplyKeyboardLightAsync();
    }

    private async Task<bool> ApplyHidKeyboardAsync(int mode, bool on, bool allowRetry = true, bool showStatus = true)
    {
        await _hidApplyLock.WaitAsync();
        try
        {
            int generation = ++_hidApplyGeneration;
            bool ok = await ApplyHidKeyboardCoreAsync(mode, on, showStatus);
            if (!ok && on && allowRetry)
            {
                ScheduleHidRetry(mode, generation);
            }
            return ok;
        }
        finally
        {
            _hidApplyLock.Release();
        }
    }

    private void ScheduleHidRetry(int mode, int generation)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var rgb = L_Mechrevo.WpfP0.Services.WpfBackend.rgb;
                if (rgb == null || rgb.IsConnected
                    || rgb.ControllerAvailability == L_Mechrevo.WpfP0.Services.WpfBackend.FeatureUnsupported)
                {
                    return;
                }
                await Task.Delay(1500);
                if (generation != _hidApplyGeneration || rgb.IsConnected
                    || rgb.ControllerAvailability == L_Mechrevo.WpfP0.Services.WpfBackend.FeatureUnsupported)
                {
                    return;
                }
                if (rgb.ControllerAvailability == L_Mechrevo.WpfP0.Services.WpfBackend.FeatureUnknown)
                {
                    await rgb.EnsureHidReadyAsync();
                }
                if (!rgb.IsConnected && !rgb.Connect())
                {
                    return;
                }
                if (generation != _hidApplyGeneration)
                {
                    return;
                }
                rgb.ReInitCustomMode();
                rgb.RestartMode(mode);
                L_Mechrevo.WpfP0.Services.WpfBackend.MarkKeyboardCustomStatusBaseline();
                rgb.SaveConfig();
            }
            catch
            {
            }
        });
    }

    private async Task<bool> ApplyHidKeyboardCoreAsync(int mode, bool on, bool showStatus = true)
    {
        var rgb = L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerKeyRgb();
        if (rgb == null)
        {
            if (showStatus) StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_79;
            return false;
        }
        try
        {
            rgb.KbPowerOn = on;
            if (!on)
            {
                bool offReady = rgb.IsConnected || await rgb.EnsureHidReadyAsync() || rgb.Connect();
                if (!offReady)
                {
                    rgb.KbPowerOn = true;
                    if (L_Mechrevo.WpfP0.Services.StartupPopupGate.SuppressAutomaticPopup)
                    {
                        Logger.WriteLine("[startup] HID 关灯暂不可用，静默重试：" + rgb.LastError);
                    }
                    else
                    {
                        if (showStatus) StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_80 + rgb.LastError;
                    }
                    return false;
                }
                await Task.Run(rgb.StopCurrentEffect);
                // 0.293.5.1：HID 关灯后同时走固件键盘电源关（NUC/UMI 自带通道，不走 GCU）。
                var offHw = _backendProbe?.Hw;
                if (_backendProbe?.Service != null && offHw is { IsConnected: true }
                    && offHw.IsNucUmiFamily != true)
                {
                    await SetKeyboardPowerServiceAsync(false).ConfigureAwait(true);
                }
                rgb.SaveConfig();
                if (showStatus) StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_81;
                return true;
            }
            bool ready = rgb.IsConnected || await rgb.EnsureHidReadyAsync() || rgb.Connect();
            if (!ready)
            {
                if (!L_Mechrevo.WpfP0.Services.StartupPopupGate.SuppressAutomaticPopup)
                {
                    rgb.KbPowerOn = !on;
                    if (showStatus) StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_82 + rgb.LastError;
                }
                else
                {
                    // 静默启动期间 HID 设备可能还没枚举完成：不弹错误、不回滚用户配置，
                    // 由 ApplyHidKeyboardAsync 的 ScheduleHidRetry 后台重试。
                    Logger.WriteLine("[startup] HID 暂不可用，静默重试：" + rgb.LastError);
                }
                return false;
            }
            // 0.293.5.1：HID 帧流前，如果固件键盘电源还是关的，先补一次电源；
            // 否则部分机型 HID 帧在线但背光仍不亮（NUC/UMI 不走这条 GCU 分流）。
            var onHw = _backendProbe?.Hw;
            if (_backendProbe?.Service != null && onHw is { IsConnected: true, KeyboardPower: false }
                && onHw.IsNucUmiFamily != true)
            {
                await SetKeyboardPowerServiceAsync(true).ConfigureAwait(true);
            }
            rgb.Brightness = Math.Clamp(rgb.Brightness, 1, 100);
            L_Mechrevo.WpfP0.Services.WpfBackend.NotifyLightingUserIntent();
            rgb.ReInitCustomMode();
            L_Mechrevo.WpfP0.Services.WpfBackend.MarkKeyboardCustomStatusBaseline();
            rgb.KbHidMode = mode;
            rgb.RestartMode(mode);
            rgb.ApplyBrightnessToDevice();
            rgb.SaveConfig();
            // 记住用户选的效果号：开机重放靠这条还原，否则只能回退到设备当前模式/单色常亮。
            try
            {
                var savedChannel = L_Mechrevo.WpfP0.Services.WpfBackend
                    .LoadLightChannelSettings("Keyboard/Ctrl", "hid:" + mode) with
                {
                    Effect = "hid:" + mode,
                    BrightnessPct = rgb.Brightness,
                    Light = L_Mechrevo.WpfP0.Services.WpfBackend.MapPercentToLevel(rgb.Brightness)
                };
                L_Mechrevo.WpfP0.Services.WpfBackend.SaveLightChannelSettings("Keyboard/Ctrl", savedChannel);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[light-cfg] 单键 RGB 效果存档失败：" + ex.GetType().Name);
            }
            if (showStatus) StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_83 + mode;
            return true;
        }
        catch (Exception ex)
        {
            rgb.KbPowerOn = !on;
            if (showStatus) StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_84 + ex.Message;
            return false;
        }
    }

    private async Task<bool> ApplyKeyboardLightAsync(bool powerOnly = false, bool showStatus = true)
    {
        await _keyboardLightApplyLock.WaitAsync();
        try
        {
            return await ApplyKeyboardLightCoreAsync(powerOnly, showStatus);
        }
        finally
        {
            _keyboardLightApplyLock.Release();
        }
    }

    private void EnsureKeyboardBrightnessOnPowerOn()
    {
        if (_backendProbe?.Hw == null || IsHidKeyboard())
        {
            return;
        }
        try
        {
            string currentEffect = (KeyboardEffectCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "Single";
            _services?.Lighting.EnsureChannelVisible("Keyboard/Ctrl", currentEffect);
        }
        catch
        {
        }
    }

    private async Task<bool> ApplyKeyboardLightCoreAsync(bool powerOnly = false, bool showStatus = true)
    {
        if (_backendProbe == null || KeyboardEffectCombo.SelectedItem is not ComboBoxItem item)
        {
            return false;
        }
        bool on = KeyboardLightSwitch.IsChecked == true;
        string effect = item.Tag as string ?? "Single";
	// HID 单键键盘：下拉里没有 hid: 前缀（旧存档的效果名）时也按 HID 帧流走，
	// 否则会落到 GCU 的 Keyboard/Ctrl —— EC 模式下 MQTT 未连接，开关点了没反应。
	if (IsHidKeyboard())
	{
		int hidFallback = effect.StartsWith("hid:", StringComparison.Ordinal)
			? (int.TryParse(effect.AsSpan(4), out int parsedFallback) ? parsedFallback : 1)
			: Math.Clamp(L_Mechrevo.WpfP0.Services.WpfBackend.rgb?.KbHidMode ?? 1, 1, 9);
		return await ApplyHidKeyboardAsync(hidFallback, on, showStatus: showStatus);
	}

        if (effect.StartsWith("hid:", StringComparison.Ordinal))
        {
            int hidMode = int.TryParse(effect.AsSpan(4), out int parsedHidMode) ? parsedHidMode : 1;
            return await ApplyHidKeyboardAsync(hidMode, on, showStatus: showStatus);
        }
        if (EcKeyboardActive)
        {
            // EC 模式：没有 GCU 的 KeyboardPower 回读，开/关和灯效都直接按保存的设置写 EC。
            if (on)
            {
                EnsureKeyboardBrightnessOnPowerOn();
            }
            bool ecOk = ApplyEcKeyboard(effect, on);
            if (ecOk && on && !powerOnly)
            {
                SaveChannelEffect("Keyboard/Ctrl", effect);
            }
            if (showStatus)
            {
                StatusText.Text = ecOk
                    ? (on ? WpfStrings.LightKeyboardOn : WpfStrings.OriginalStyleWindow_xaml_Text_81)
                    : WpfStrings.LightKeyboardFailed;
            }
            return ecOk;
        }
        if (!on)
        {
            bool offOk = await SetKeyboardPowerServiceAsync(false);
            if (showStatus) StatusText.Text = offOk ? WpfStrings.OriginalStyleWindow_xaml_Text_81 : WpfStrings.LightKeyboardFailed;
            return offOk;
        }
        EnsureKeyboardBrightnessOnPowerOn();
        if (_backendProbe.Hw?.KeyboardPower != true)
        {
            bool powerOk = await SetKeyboardPowerServiceAsync(true);
            if (!powerOk)
            {
                if (showStatus) StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_85;
                return false;
            }
        }
        if (powerOnly)
        {
            // 按 0.293.5.1：开关只补电源/亮度，不重发 SetEffectALL。
            // 重发效果帧会被部分 GCU 固件当成新灯效并复位 KeyboardPower。
            var keyboardService = _backendProbe.Service;
            if (keyboardService != null)
            {
                int brightness = Math.Clamp(_backendProbe.Hw?.KeyboardBrightness ?? 100, 1, 100);
                int hardwareLevel = Math.Clamp((brightness + 12) / 25, 1, 4);
                // 必须等亮度/效果命令完成再返回：如果这里 fire-and-forget，
                // 用户紧接着关灯时，延迟的 SetLightingLevel(light=1) 会在关灯之后
                // 把键盘重新点亮（“灭了又亮”）。ApplyKeyboardLightAsync 已有锁，
                // 等它完成即可保证关灯命令后发、最终生效。
                await keyboardService.SetKeyboardBrightnessPreservingEffect(hardwareLevel).ConfigureAwait(true);
            }
            if (showStatus) StatusText.Text = WpfStrings.LightKeyboardOn;
            return true;
        }
        bool ok = await SetKeyboardEffectServiceAsync(effect);
        if (ok)
        {
            SaveChannelEffect("Keyboard/Ctrl", effect);
        }
        if (showStatus) StatusText.Text = ok ? WpfStrings.LightKeyboardSentPrefix + effect : WpfStrings.LightKeyboardFailed;
        return ok;
    }

    private async void LogoLightSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingLighting)
        {
            return;
        }
        bool requested = LogoLightSwitch.IsChecked == true;
        InvalidateBackendRefresh();
        _pendingChannelPower[1] = requested;
        _pendingChannelTick[1] = Environment.TickCount64;
        LogoLightSwitch.IsEnabled = false;
        bool ok;
        try
        {
            ok = await ApplyLogoLightAsync();
        }
        finally
        {
            LogoLightSwitch.IsEnabled = true;
        }
        if (!ok)
        {
            _pendingChannelPower[1] = null;
            _syncingLighting = true;
            LogoLightSwitch.IsChecked = !requested;
            _syncingLighting = false;
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_86;
            return;
        }
        SaveChannelPowerIntent("HidLightbar_Logo/Ctrl", requested, "用户点击「灯光」开关");
        OsdService.Show(LightChannelGlyph("HidLightbar_Logo/Ctrl"), LightChannelTitle("HidLightbar_Logo/Ctrl"), requested ? WpfStrings.StateOn : WpfStrings.StateOff);
    }

    private async void LogoEffectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!LogoLightAvailable())
        {
            return;
        }

        if (_syncingLighting || LogoEffectCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        string effect = item.Tag as string ?? "Single";
        if (LogoLightSwitch.IsChecked != true)
        {
            SaveChannelEffect("HidLightbar_Logo/Ctrl", effect);
            return;
        }
        if (_backendProbe == null)
        {
            SaveChannelEffect("HidLightbar_Logo/Ctrl", effect);
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_87;
            return;
        }
        bool logoOk = await SetLogoEffectServiceAsync(effect);
        if (logoOk)
        {
            SaveChannelEffect("HidLightbar_Logo/Ctrl", effect);
        }
        StatusText.Text = logoOk ? WpfStrings.LightLogoSentPrefix + effect : WpfStrings.LightLogoFailed;
    }

    private async Task<bool> ApplyLogoLightAsync(bool restoreEffect = false)
    {
        if (!LogoLightAvailable())
        {
            return false;
        }

        if (_backendProbe == null || LogoEffectCombo.SelectedItem is not ComboBoxItem item)
        {
            return false;
        }
        bool on = LogoLightSwitch.IsChecked == true;
        string effect = item.Tag as string ?? "Single";
        bool ok;
        if (on)
        {
            ok = await SetLightPowerServiceAsync("HidLightbar_Logo/Ctrl", true);
            if (ok && restoreEffect)
            {
                ok = await SetLogoEffectServiceAsync(effect);
            }
        }
        else
        {
            ok = await SetLightPowerServiceAsync("HidLightbar_Logo/Ctrl", false);
        }

	// GCU 不在线（EC 模式）时 MQTT 必然失败 ⇒ 改走本地 Logo 通道，开关才不会回弹。
	if (!ok)
	{
		ok = TryApplyLocalLight("HidLightbar_Logo/Ctrl", on ? effect : "Off", on);
	}
        StatusText.Text = ok ? (on ? WpfStrings.LightLogoSentPrefix + effect : WpfStrings.LightLogoOff) : WpfStrings.LightLogoFailed;
        return ok;
    }

    /// <summary>Logo 灯能不能下发：声明表/能力位把通道判成 None 时一律不发（这类机型没有 Logo 灯）。</summary>
    private bool LogoLightAvailable()
    {
        bool available = WpfBackend.LogoLightAvailable(_backendProbe);
        if (!available)
        {
            Logger.WriteErrorIfChanged("logo-unavailable", "[logo] 本机没有 Logo 灯通道（声明表/能力位=None）⇒ 跳过下发，不提示失败");
        }
        return available;
    }

    internal bool SupportsLcdOverdrive => ReadOverdriveSupport(_backendProbe, _services);

    private static bool ReadOverdriveSupport(BackendProbe? probe, AppServices? services)
    {
        // 本地 ACPI 探测成功即显示，不受后端声明压制。
        if (probe?.Hw != null && L_Mechrevo.WpfP0.Services.WpfBackend.QueryLcdOverdriveSupport())
        {
            return true;
        }
        // 本地明确读不到通道（读成功但支持位为空）⇒ 以本地为准，不让能力表硬撑显示。
        if (L_Mechrevo.WpfP0.Services.WpfBackend.LcdOverdriveChannelState == false)
        {
            return false;
        }
        bool legacy = probe?.SupportsLcdOverdrive == true;
        return services?.Display.ResolveLcdOverdriveSupport(legacy) ?? legacy;
    }

    internal bool LcdOverdrive => L_Mechrevo.WpfP0.Services.WpfBackend.LcdOverdriveOn;

    internal async Task<bool> SetLcdOverdriveAsync(bool on)
    {
        InvalidateBackendRefresh();
        if (_services != null)
        {
            return (await _services.Display.SetLcdOverdriveAsync(on)).Ok;
        }
        return _backendProbe != null && await _backendProbe.SetLcdOverdriveAsync(on);
    }

    internal bool IsDark => _dark;

    internal bool BackendConnected => _backendProbe?.Connected == true;

    internal bool IsBackgroundEnabled => BackgroundToggle.IsChecked == true;

    private void ScheduleStatusReset()
    {
        if (!IsLoaded || StatusText == null)
        {
            return;
        }
        _statusResetTimer.Stop();
        if (string.Equals(StatusText.Text, _statusResetText, StringComparison.Ordinal))
        {
            return;
        }
        _statusResetTimer.Start();
    }

    internal void ApplyThemeFromSettings(bool dark)
    {
        _dark = dark;
        AppTheme.Apply(_dark);
        ApplyDarkTitleBar(_dark);
        ApplyDockOpacity();
        ApplyButtonOpacity();
        _trayIcon?.SetTheme(_dark);
        ThemeButton.Content = _dark ? WpfStrings.LightTheme : WpfStrings.DarkTheme;
        AppConfig.Set("ui_dark_theme", _dark ? 1 : 0);
        AppConfig.Flush();
        UpdateBackgroundVisibility();
        RefreshSegmentHighlights();
        StatusText.Text = AppVersion.Display + " / WPF P0 · " + (_dark ? WpfStrings.DarkTheme : WpfStrings.LightTheme);
        _wideWindow?.ApplyThemeFromOwner(_dark);
    }

    internal void SetBackgroundFromSettings(bool on)
    {
        BackgroundToggle.IsChecked = on;
        AppConfig.Set("ui_bg_enabled", on ? 1 : 0);
        AppConfig.Flush();
        if (on)
        {
            ReloadBackgroundImage();
        }
        UpdateBackgroundVisibility();
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e)
    {
        _dark = !_dark;
        AppTheme.Apply(_dark);
        ApplyDarkTitleBar(_dark);
        ApplyDockOpacity();
        ApplyButtonOpacity();
        _trayIcon?.SetTheme(_dark);
        ThemeButton.Content = _dark ? WpfStrings.LightTheme : WpfStrings.DarkTheme;
        AppConfig.Set("ui_dark_theme", _dark ? 1 : 0);
        // 手动点深色/浅色开关即退出“跟随系统”，否则下次启动会被系统主题覆盖。
        AppConfig.Set("ui_theme_follow_system", 0);
        AppConfig.Flush();
        UpdateBackgroundVisibility();
        RefreshSegmentHighlights();
        StatusText.Text = AppVersion.Display + " / WPF P0 · " + (_dark ? WpfStrings.DarkTheme : WpfStrings.LightTheme);
        _wideWindow?.ApplyThemeFromOwner(_dark);
    }

    private void WideButton_Click(object sender, RoutedEventArgs e) => ShowWideWindow();

    /// <summary>宽屏切迷你后延迟释放宽屏窗口；TTL 内切回直接复用隐藏窗口。</summary>
    internal void ScheduleWideWindowRelease()
    {
        int seconds = AppConfig.Get("wide_window_cache_seconds", 120);
        string? env = Environment.GetEnvironmentVariable("LMECHREVO_WIDE_WINDOW_CACHE_SECONDS");
        if (int.TryParse(env, out int overrideSeconds))
        {
            seconds = overrideSeconds;
        }
        seconds = Math.Clamp(seconds, 5, 1800);
        _wideWindowCacheTimer.Stop();
        _wideWindowCacheTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1000, seconds * 1000L));
        _wideWindowCacheTimer.Tick -= WideWindowCacheTimer_Tick;
        _wideWindowCacheTimer.Tick += WideWindowCacheTimer_Tick;
        _wideWindowCacheTimer.Start();
        Logger.WriteLine("[wide-mem] 宽屏窗口已隐藏，将在 " + seconds + "s 后释放渲染");
    }

    private void WideWindowCacheTimer_Tick(object? sender, EventArgs e)
    {
        _wideWindowCacheTimer.Stop();
        MainWindow? window = _wideWindow;
        if (window == null || window.IsVisible)
        {
            return;
        }
        Logger.WriteLine("[wide-mem] 宽屏窗口缓存到期，释放窗口渲染");
        _wideWindow = null;
        try
        {
            window.Close();
        }
        catch
        {
        }
    }

    /// <summary>迷你窗切宽屏后延迟释放迷你窗视觉树渲染；TTL 内切回复用原 Content。</summary>
    internal void ScheduleMiniRenderRelease()
    {
        int seconds = AppConfig.Get("mini_window_render_cache_seconds", 120);
        string? env = Environment.GetEnvironmentVariable("LMECHREVO_MINI_RENDER_CACHE_SECONDS");
        if (int.TryParse(env, out int overrideSeconds))
        {
            seconds = overrideSeconds;
        }
        seconds = Math.Clamp(seconds, 5, 1800);
        _miniRenderCacheTimer.Stop();
        _miniRenderCacheTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1000, seconds * 1000L));
        _miniRenderCacheTimer.Tick -= MiniRenderCacheTimer_Tick;
        _miniRenderCacheTimer.Tick += MiniRenderCacheTimer_Tick;
        _miniRenderCacheTimer.Start();
        Logger.WriteLine("[wide-mem] 迷你窗已隐藏，将在 " + seconds + "s 后释放渲染");
    }

    private void MiniRenderCacheTimer_Tick(object? sender, EventArgs e)
    {
        _miniRenderCacheTimer.Stop();
        if (IsVisible || Content == null)
        {
            return;
        }
        Logger.WriteLine("[wide-mem] 迷你窗缓存到期，释放视觉树渲染");
        _miniCachedContent = Content;
        Content = null;
    }

    private void RestoreMiniRendering()
    {
        _miniRenderCacheTimer.Stop();
        if (_miniCachedContent == null)
        {
            return;
        }
        Content = _miniCachedContent;
        _miniCachedContent = null;
    }

    internal void ShowWideWindow()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(ShowWideWindow));
            return;
        }
        if (_wideOpening)
        {
            return;
        }
        if (_wideWindow?.IsVisible == true)
        {
            _wideWindow.Activate();
            return;
        }
        _wideOpening = true;
        try
        {
            _wideWindowCacheTimer.Stop();
            if (_wideWindow == null)
            {
                MainWindow window = new(this, _backendProbe);
                window.Closed += (_, _) => _wideWindow = null;
                _wideWindow = window;
            }
            AppConfig.Set("last_window_mode", "wide");
            AppConfig.Flush();
            Opacity = 0;
            ShowInTaskbar = false;
            Hide();
            ScheduleMiniRenderRelease();
            if (_wideWindow.WindowState == WindowState.Minimized)
            {
                _wideWindow.WindowState = WindowState.Normal;
            }
            _wideWindow.Show();
            _wideWindow.Activate();
            _wideWindow.RefreshFromOwner();
        }
        finally
        {
            _wideOpening = false;
        }
    }

    internal void RefreshWideBackground()
    {
        _wideWindow?.ReloadWideBackground();
    }

    internal AppServices? Services => _services;

    internal void PositionCompactBottomRight()
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        Rect area = SystemParameters.WorkArea;
        double compactWidth = double.IsNaN(Width) ? ActualWidth : Width;
        double compactHeight = double.IsNaN(Height) ? ActualHeight : Height;
        Left = area.Right - compactWidth - 16;
        Top = area.Bottom - compactHeight - 16;
    }

    internal void ShowCompactWindow()
    {
        RestoreMiniRendering();
        Opacity = 1;
        ShowInTaskbar = true;
        PositionCompactBottomRight();
        Show();
        Activate();
    }

    private async void DockButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button button || button.Tag is not string name)
        {
            return;
        }
        switch (name)
        {
            case "设置":
                new SettingsWindow(this).ShowDialog();
                return;

            case "检查更新":
                _ = CheckForUpdatesAsync();
                return;

            case "悬浮窗":
                ToggleTrayOverlay();
                StatusText.Text = _overlayWindow?.IsVisible == true ? WpfStrings.OverlayOpened : WpfStrings.OverlayClosed;
                return;

            case "赞助":
                new SponsorWindow { Owner = this }.ShowDialog();
                return;

            case "诊断":
                await ExportDiagnosticPackAsync();
                return;

            case "退出":
                Close();
                Application.Current.Shutdown();
                return;
        }
    }

    private OverlaySnapshot GetOverlaySnapshot()
    {
        try
        {
            // 保留既有采样触发（2 s 遥测/悬浮窗节奏不变）；⛔ 不在此处直接读静态传感器字段
            L_Mechrevo.WpfP0.Services.PowerStatusService.ReadOverlay();
        }
        catch
        {
        }
        // ⭐ P0-3：温度/占用/频率/风扇/功耗统一由共享 ISensorService 快照提供；
        //   VRAM/RAM（SensorSnapshot 暂无字段）仍从后端对象取，未连接回退 -1 ✅
        SensorSnapshot snapshot = _services?.Sensors.Read() ?? SensorSnapshot.Empty;
        var hw = _backendProbe?.Hw;
        int battery = L_Mechrevo.WpfP0.Services.WpfBackend.BatteryPercent;
        try
        {
            double pct = L_Mechrevo.WpfP0.Services.PowerStatusService.Read().Percent;
            if (battery < 0 && pct >= 0)
            {
                battery = (int)Math.Round(pct);
            }
        }
        catch
        {
        }
        bool acOnline = false;
        bool charging = false;
        try
        {
            System.Windows.Forms.PowerStatus power = System.Windows.Forms.SystemInformation.PowerStatus;
            acOnline = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            charging = power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging);
        }
        catch
        {
        }
        int ramUsage = L_Mechrevo.WpfP0.Services.WpfBackend.RamUsage;
        double ramUsedGb = L_Mechrevo.WpfP0.Services.WpfBackend.RamUsedGb;
        if (ramUsage <= 0 || ramUsedGb <= 0)
        {
            // WUJIE 的 GCU 不上报 SystemMemoryInfo；悬浮窗不能因此显示「—」。
            if (MechrevoLite.HardwareControl.TryGetLocalRam(out int localRamUsage, out int localRamUsedMb))
            {
                ramUsage = localRamUsage;
                ramUsedGb = localRamUsedMb / 1024.0;
            }
        }
        // NoDgpu 时 L_Mechrevo.WpfP0.Services.WpfBackend.VramUsedMb 是 GCU 的 GpuMem（WUJIE 上会变成系统内存占用），
        // 不能拿来当显存；无独显只认本地 LHM 共享显存。
        int vramUsedMb = MechrevoLite.HardwareControl.vramUsedMb
            ?? ((hw != null && L_Mechrevo.WpfP0.Services.WpfBackend.DgpuGeneration != MechrevoLite.Gpu.DgpuGenerationKind.NoDgpu && L_Mechrevo.WpfP0.Services.WpfBackend.VramUsedMb > 0)
                ? L_Mechrevo.WpfP0.Services.WpfBackend.VramUsedMb : -1);
        return new OverlaySnapshot(
            // 悬浮窗必须和主界面同一判据：快照没有值时回退到本地优先源
            // （Wujie/星耀 APU 的 L_Mechrevo.WpfP0.Services.WpfBackend.CpuTemp 是 ACPI 热区，可能比真实 Tctl 高 20℃+）。
            snapshot.CpuTempC > 0 ? snapshot.CpuTempC : (MechrevoLite.HardwareControl.cpuTemp > 0
                ? MechrevoLite.HardwareControl.cpuTemp : (L_Mechrevo.WpfP0.Services.WpfBackend.CpuTemp)),
            snapshot.CpuUsagePercent,
            snapshot.CpuFrequencyMhz,
            snapshot.GpuTempC > 0 ? snapshot.GpuTempC : (MechrevoLite.HardwareControl.gpuTemp > 0
                ? MechrevoLite.HardwareControl.gpuTemp : (L_Mechrevo.WpfP0.Services.WpfBackend.GpuTemp)),
            snapshot.GpuUsagePercent,
            snapshot.GpuCoreFrequencyMhz,
            vramUsedMb,
            MechrevoLite.HardwareControl.vramUsage ?? -1,
            snapshot.CpuFanRpm > 0 ? snapshot.CpuFanRpm : (L_Mechrevo.WpfP0.Services.WpfBackend.CpuFanRpm),
            snapshot.GpuFanRpm > 0 ? snapshot.GpuFanRpm : (L_Mechrevo.WpfP0.Services.WpfBackend.GpuFanRpm),
            snapshot.CpuFanDutyPercent,
            snapshot.GpuFanDutyPercent,
            ramUsage,
            ramUsedGb,
            battery,
            acOnline,
            charging,
            (float)(snapshot.CpuPowerWatts ?? 0),
            (float)(snapshot.GpuPowerWatts ?? 0),
            L_Mechrevo.WpfP0.Services.PowerStatusService.Read().BatteryRateWatts);
    }

    internal Task<string?> ExportDiagnosticPackForFeedbackAsync()
    {
        return ExportDiagnosticPackAsync(showOpenPrompt: true);
    }

    internal Task<string?> ExportDiagnosticPackForUploadAsync()
    {
        return ExportDiagnosticPackAsync(showOpenPrompt: false);
    }

    private async Task<string?> ExportDiagnosticPackAsync(bool showOpenPrompt = true)
    {
        Microsoft.Win32.SaveFileDialog dialog = new()
        {
            Title = WpfStrings.OriginalStyleWindow_xaml_Title,
            Filter = WpfStrings.ZipFileFilter,
            DefaultExt = "zip",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = DiagnosticPackExporter.BuildFileName(L_Mechrevo.WpfP0.Services.WpfBackend.ReleaseVersion, DateTime.Now)
        };
        if (dialog.ShowDialog(this) != true)
        {
            return null;
        }
        StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_5;
        try
        {
            DiagnosticPackInputs inputs = DiagnosticPackCapture.Capture();
            DiagnosticPackResult result = await DiagnosticPackRunner.ExportAsync(dialog.FileName, inputs);
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_88 + System.IO.Path.GetFileName(result.ZipPath);
            if (showOpenPrompt && MessageBox.Show(this,
                    WpfStrings.L("诊断包已导出，是否打开所在文件夹？", "Diagnostic package exported. Open containing folder?"),
                    "L-Mechrevo", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + result.ZipPath + "\"")
                {
                    UseShellExecute = true
                });
                }
                catch
                {
                }
            }
            return result.ZipPath;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.OriginalStyleWindow_xaml_Text_89 + ex.Message;
            return null;
        }
    }

    private void ApplyRoundedCorners()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int preference = 2;
            DwmSetWindowAttribute(hwnd, 33, ref preference, sizeof(int));
        }
        catch
        {
        }
    }

    private static bool ResolveStartupDarkTheme()
    {
        try
        {
            if (AppConfig.Is("ui_theme_follow_system"))
            {
                using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                object? value = key?.GetValue("AppsUseLightTheme");
                return value is int number ? number == 0 : true;
            }
            return AppConfig.Get("ui_dark_theme", 1) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static void ApplySavedAccent()
    {
        try
        {
            string? text = AppConfig.GetString("ui_accent_color");
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }
            Color color = (Color)ColorConverter.ConvertFromString(text);
            Application.Current.Resources["AccentColor"] = color;
            Application.Current.Resources["AccentBrush"] = new SolidColorBrush(color);
        }
        catch
        {
        }
    }

    private static void MigrateButtonOpacityDefault()
    {
        if (AppConfig.Is("ui_button_opacity_v2"))
        {
            return;
        }
        int previous = AppConfig.Get("ui_button_opacity", 100);
        if (previous >= 100)
        {
            AppConfig.Set("ui_button_opacity", 60);
            AppConfig.Set("ui_button_opacity_v2", 1);
            AppConfig.Flush();
        }
    }

    internal void ApplyButtonOpacity()
    {
        int opacity = Math.Clamp(AppConfig.Get("ui_button_opacity", 60), 0, 100);
        byte alpha = (byte)(opacity * 255 / 100);
        Color normal = _dark
            ? Color.FromArgb(alpha, 0x2A, 0x30, 0x38)
            : Color.FromArgb(alpha, 0xE8, 0xEC, 0xF2);
        Color hover = _dark
            ? Color.FromArgb(alpha, 0x36, 0x3D, 0x47)
            : Color.FromArgb(alpha, 0xDD, 0xE2, 0xEA);
        Application.Current.Resources["ControlBrush"] = new SolidColorBrush(normal);
        Application.Current.Resources["ControlHoverBrush"] = new SolidColorBrush(hover);
    }

    internal void ApplyDockOpacity()
    {
        int opacity = Math.Clamp(AppConfig.Get("ui_dock_opacity", 70), 0, 100);
        byte alpha = (byte)(opacity * 255 / 100);
        Color baseColor = _dark ? Color.FromRgb(0x16, 0x1A, 0x20) : Colors.White;
        Application.Current.Resources["DockBrush"] =
            new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
    }

    private void ApplyDarkTitleBar(bool dark)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int flag = dark ? 1 : 0;
            int result = DwmSetWindowAttribute(hwnd, 20, ref flag, sizeof(int));
            if (result != 0)
            {
                DwmSetWindowAttribute(hwnd, 19, ref flag, sizeof(int));
            }
        }
        catch
        {
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
