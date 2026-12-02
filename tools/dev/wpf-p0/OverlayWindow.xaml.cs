using System;
using System.Windows;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using L_Mechrevo.WpfP0.Resources;
using System.Windows.Threading;
using L_Mechrevo.WpfP0.Services;

namespace L_Mechrevo.WpfP0;

public readonly record struct OverlaySnapshot(
    int CpuTemp,
    int CpuUsage,
    int CpuFrequency,
    int GpuTemp,
    int GpuUsage,
    int GpuCoreFreq,
    int GpuVramUsedMb,
    int GpuVramUsage,
    int CpuFanRpm,
    int GpuFanRpm,
    int CpuFanDuty,
    int GpuFanDuty,
    int RamUsage,
    double RamUsedGb,
    int BatteryPercent,
    bool AcOnline,
    bool Charging,
    float CpuPower,
    float GpuPower,
    decimal? BatteryRateWatts);

public partial class OverlayWindow : Window
{
    private readonly Func<OverlaySnapshot> _provider;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _displayMode = 1;
    private Point _pressPoint;
    private bool _pressed;
    private bool _dragging;
    private bool _acOnline;
    private int _batteryPercent = -1;
    private bool _locked;
    private bool _gpuTelemetry = true;

    // 显示项目位：每行 7 项（温度/频率/转速/占空比/功耗/占用/内存），另加电池行。
    internal const int ItemCpuTemp = 1;
    internal const int ItemCpuFreq = 2;
    internal const int ItemCpuRpm = 4;
    internal const int ItemCpuDuty = 8;
    internal const int ItemCpuPower = 16;
    internal const int ItemCpuUsage = 32;
    internal const int ItemCpuMemory = 64;
    internal const int ItemGpuTemp = 128;
    internal const int ItemGpuFreq = 256;
    internal const int ItemGpuRpm = 512;
    internal const int ItemGpuDuty = 1024;
    internal const int ItemGpuPower = 2048;
    internal const int ItemGpuUsage = 4096;
    internal const int ItemGpuMemory = 8192;
    internal const int ItemBattery = 16384;

    internal const int ItemsAll = 32767;

    /// <summary>新版标记位：写配置时或上它，读到带标记的值就说明已是新版掩码。</summary>
    internal const int ItemsMarker = 0x10000;

    /// <summary>整行项目的合集：一行里一个都不选就把这一行（含标签）整行收起。</summary>
    internal const int ItemsCpuRow = ItemCpuTemp | ItemCpuFreq | ItemCpuRpm | ItemCpuDuty
        | ItemCpuPower | ItemCpuUsage | ItemCpuMemory;

    internal const int ItemsGpuRow = ItemGpuTemp | ItemGpuFreq | ItemGpuRpm | ItemGpuDuty
        | ItemGpuPower | ItemGpuUsage | ItemGpuMemory;

    /// <summary>基础四项：温度、频率、风扇转速、风扇占空比（每行都算）。</summary>
    internal const int ItemsBasic = ItemCpuTemp | ItemCpuFreq | ItemCpuRpm | ItemCpuDuty
        | ItemGpuTemp | ItemGpuFreq | ItemGpuRpm | ItemGpuDuty;

    /// <summary>简约档：基础四项（温度/频率/风扇转速/占空比）。不含电池行——三档预设都不动电池开关。</summary>
    internal const int ItemsSimple = ItemsBasic;

    /// <summary>标准档：简约档 + 功耗 + 占用。</summary>
    internal const int ItemsStandard = ItemsSimple | ItemCpuPower | ItemCpuUsage
        | ItemGpuPower | ItemGpuUsage;

    /// <summary>详细档：标准档再加内存/显存。</summary>
    internal const int ItemsFull = ItemsStandard | ItemCpuMemory | ItemGpuMemory;

    private int _items = ItemsStandard;

    /// <summary>显示项目变化（点悬浮窗切档位、或设置里改勾选），参数是位掩码；设置界面靠它同步勾选。</summary>
    internal static event Action<int>? ItemMaskChanged;

    internal static int PresetFor(int mode) => mode >= 2 ? ItemsFull : mode >= 1 ? ItemsStandard : ItemsSimple;

    /// <summary>
    /// 旧版掩码（每行 3 项：功耗=1 占用=2 内存=4 / GPU 为 8·16·32，电池=64）换算成本版 15 位。
    /// 旧版里温度/频率/风扇转速占空比是恒显示的，换算时一并打开。
    /// </summary>
    internal static int LegacyToItems(int legacy)
    {
        // 旧版里温度/频率/风扇转速占空比恒显示，换算时一并打开。
        int mask = ItemsBasic;
        if ((legacy & 1) != 0) mask |= ItemCpuPower;
        if ((legacy & 2) != 0) mask |= ItemCpuUsage;
        if ((legacy & 4) != 0) mask |= ItemCpuMemory;
        if ((legacy & 8) != 0) mask |= ItemGpuPower;
        if ((legacy & 16) != 0) mask |= ItemGpuUsage;
        if ((legacy & 32) != 0) mask |= ItemGpuMemory;
        if ((legacy & 64) != 0) mask |= ItemBattery;
        return mask;
    }

    /// <summary>档位只按非电池项比较，电池开关不参与档位判定。</summary>
    internal static int NearestPreset(int mask)
    {
        int body = mask & ~ItemBattery;
        return body == ItemsFull ? 2 : body == ItemsStandard ? 1 : 0;
    }

    public OverlayWindow(Func<OverlaySnapshot> provider)
    {
        InitializeComponent();
        _provider = provider;
        _locked = ReadSavedLocked();
        try
        {
            _displayMode = Math.Clamp(MechrevoLite.AppConfig.Get("overlay_wpf_mode", 1), 0, 2);
            _items = ResolveSavedItems(_displayMode);
            ApplyOverlayBackground(Math.Clamp(MechrevoLite.AppConfig.Get("overlay_opacity", 72), 30, 100));
            // 默认 2 秒（与 Core 采样泵、设置界面的默认值一致）。
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(MechrevoLite.AppConfig.Get("overlay_interval_ms", 2000), 500, 10000));
        }
        catch
        {
            _displayMode = 1;
            _items = ItemsStandard;
        }
        ApplyDisplayMode();
        SourceInitialized += (_, _) =>
        {
            ApplyLockState();
            try
            {
                if (PresentationSource.FromVisual(this) is HwndSource src)
                {
                    src.AddHook(OverlayWndProc);
                }
            }
            catch
            {
            }
        };
        Loaded += (_, _) =>
        {
            RestorePosition();
            if (double.IsNaN(Left) || double.IsNaN(Top) || Left <= 0 || Top <= 0)
            {
                ResetPosition();
            }
            ApplyLockState();
            Refresh();
            _timer.Tick += (_, _) => Refresh();
            if (IsVisible)
            {
                _timer.Start();
            }
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                ApplyLockState();
                Refresh();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
                _pressed = false;
                _dragging = false;
                try
                {
                    ReleaseMouseCapture();
                }
                catch
                {
                }
            }
        };
        Closed += (_, _) => _timer.Stop();
    }

    private void Refresh()
    {
        try
        {
            OverlaySnapshot s = _provider();
            _acOnline = s.AcOnline;
            _batteryPercent = s.BatteryPercent;
            var hw = L_Mechrevo.WpfP0.Services.WpfBackend.Hw;
            // 无界 APU 没有独显（NoDgpu），但仍有 AMD 核显温度/频率/功耗，GPU 行必须显示。
            _gpuTelemetry = L_Mechrevo.WpfP0.Services.WpfBackend.GpuTelemetryCapability;
            ApplyRowVisibility();
            GpuTempText.Text = FormatTemp(s.GpuTemp);
            GpuFreqText.Text = FormatFreq(s.GpuCoreFreq);
            GpuRpmText.Text = FormatRpm(s.GpuFanRpm);
            GpuDutyText.Text = FormatDuty(s.GpuFanDuty);
            GpuPowerText.Text = FormatPower(s.GpuPower);
            GpuUsageText.Text = FormatPercent(s.GpuUsage);
            GpuUsageBar.Value = Math.Clamp(s.GpuUsage, 0, 100);
            GpuMemoryText.Text = s.GpuVramUsedMb > 0 ? (s.GpuVramUsedMb / 1024.0).ToString("0.0") + "GB" : "—";
            GpuMemoryBar.Value = Math.Clamp(s.GpuVramUsage, 0, 100);

            CpuTempText.Text = FormatTemp(s.CpuTemp);
            CpuFreqText.Text = FormatFreq(s.CpuFrequency);
            CpuRpmText.Text = FormatRpm(s.CpuFanRpm);
            CpuDutyText.Text = FormatDuty(s.CpuFanDuty);
            CpuPowerText.Text = FormatPower(s.CpuPower);
            CpuUsageText.Text = FormatPercent(s.CpuUsage);
            CpuUsageBar.Value = Math.Clamp(s.CpuUsage, 0, 100);
            CpuMemoryText.Text = s.RamUsage >= 0
                ? (s.RamUsedGb > 0 ? s.RamUsedGb.ToString("0.0") + "GB" : s.RamUsage + "%")
                : "—";
            CpuMemoryBar.Value = Math.Clamp(s.RamUsage, 0, 100);

            string source = FormatPowerSource(s.AcOnline);
            string state = s.Charging ? WpfStrings.OverlayCharging : (s.AcOnline ? (s.BatteryPercent >= 95 ? WpfStrings.OverlayBatteryFull : WpfStrings.OverlayNotCharging) : WpfStrings.OverlayDischarging);
            BatteryText.Text = s.BatteryPercent >= 0 ? WpfStrings.OverlayBatteryLabel + s.BatteryPercent + "%" : WpfStrings.OverlayBatteryDash;
            string detail = s.BatteryPercent >= 0 ? source + " · " + state : "";
            if (s.BatteryPercent >= 0
                && L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda != true
                && s.Charging
                && s.BatteryRateWatts is decimal chargeWatts
                && chargeWatts > 0)
            {
                detail += " · 充电 " + chargeWatts.ToString("0.#") + "W";
            }
            BatteryDetailText.Text = detail;
            UpdateBatteryVisibility();
        }
        catch
        {
        }
    }

    private static string FormatTemp(int temp) => temp > 0 ? temp + "°" : "—";

    private static string FormatFreq(int mhz) => mhz > 0 ? (mhz / 1000.0).ToString("0.0") + "G" : "—";

    private static string FormatRpm(int rpm) => rpm > 0 ? rpm + "R" : "—R";

    private static string FormatDuty(int duty) => duty >= 0 ? duty + "%" : "—%";

    private static string FormatPower(float watts) => watts > 0 ? watts.ToString("0.0") + "W" : "—";

    private static string FormatPercent(int value) => value >= 0 ? value + "%" : "—";

    private void UpdateBatteryVisibility()
    {
        // 先看用户有没有关掉电池行；开着时再有电量就显示（插电时同样显示"电量 + 电源供电 · 状态"），
        // 只有读不到电量且插电时才收起，避免整行只剩一个「—」。
        bool enabled = (_items & ItemBattery) != 0;
        bool showBattery = enabled && (_batteryPercent >= 0 || !_acOnline);
        BatteryPanel.Visibility = showBattery ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool HasItem(int bit) => (_items & bit) != 0;

    /// <summary>行是否显示：该行有任意一项被选中，且（GPU 行还要求）本机有 GPU 遥测。</summary>
    private void ApplyRowVisibility()
    {
        GpuRow.Visibility = Vis((_items & ItemsGpuRow) != 0 && _gpuTelemetry);
        CpuRow.Visibility = Vis((_items & ItemsCpuRow) != 0);
    }

    private static Visibility Vis(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// 读显示项目掩码。只用一个配置键：新版把版本标记写在掩码高位（<see cref="ItemsMarker"/>），
    /// 没有标记的值就是旧版掩码，换算后原地写回，不留第二份存储。
    /// </summary>
    internal static int ResolveSavedItems(int mode)
    {
        int raw = MechrevoLite.AppConfig.Get("overlay_items", -1);
        if (raw < 0)
        {
            return PresetFor(mode);
        }
        if ((raw & ItemsMarker) != 0)
        {
            return raw & ItemsAll;
        }
        int migrated = LegacyToItems(raw);
        try
        {
            MechrevoLite.AppConfig.Set("overlay_items", migrated | ItemsMarker);
        }
        catch
        {
        }
        return migrated;
    }

    private void SaveItems()
    {
        try
        {
            MechrevoLite.AppConfig.Set("overlay_items", _items | ItemsMarker);
            MechrevoLite.AppConfig.Set("overlay_wpf_mode", _displayMode);
        }
        catch
        {
        }
    }

    /// <summary>设置界面改了显示项目：立即套用，并把档位同步到最接近的预设。</summary>
    internal void ApplyItemMask(int mask)
    {
        _items = mask & ItemsAll;
        _displayMode = NearestPreset(_items);
        SaveItems();
        ApplyDisplayMode();
        ItemMaskChanged?.Invoke(_items);
    }

    private static string CloseParen() => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", System.StringComparison.OrdinalIgnoreCase) ? "）" : ")";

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
                return WpfStrings.OverlayAcPower;
            }
            PowerStatusSnapshot power = L_Mechrevo.WpfP0.Services.PowerStatusService.Read();
            (int kind, bool hasSample, int watts, int biosRaw) =
                L_Mechrevo.WpfP0.Services.WpfBackend.DescribePowerInput(acOnline);
            // task-38: 文案在 WPF 侧拼装，Core 只给类别与瓦数，不依赖它的语言。
            if (hasSample)
            {
                string text;
                if (kind == L_Mechrevo.WpfP0.Services.WpfBackend.PowerInputKindBarrel)
                {
                    text = string.Format(WpfStrings.OverlayBarrelWattsFormat, watts);
                }
                else if (kind == L_Mechrevo.WpfP0.Services.WpfBackend.PowerInputKindTypeC
                    || kind == L_Mechrevo.WpfP0.Services.WpfBackend.PowerInputKindBarrelAndTypeC)
                {
                    text = WpfStrings.OverlayUsbCPower;
                }
                else if (kind == L_Mechrevo.WpfP0.Services.WpfBackend.PowerInputKindExternalUnknown)
                {
                    text = WpfStrings.OverlayExternalPower;
                }
                else
                {
                    text = WpfStrings.OverlayAcPower;
                }
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
            else if (kind == L_Mechrevo.WpfP0.Services.WpfBackend.PowerInputKindBarrel)
            {
                return WpfStrings.OverlayBarrelPower;
            }
            int raw = biosRaw;
            if (raw >= 0)
            {
                return WpfStrings.OverlayAcPowerEcHex + raw.ToString("X2") + CloseParen();
            }
            decimal? rate = power.BatteryRateWatts;
            if (rate.HasValue)
            {
                return WpfStrings.OverlayAcPowerEcWatt + rate.Value.ToString("0.0") + "W" + CloseParen();
            }
        }
        catch
        {
        }
        return WpfStrings.OverlayAcPower;
    }

    private void ApplyOverlayBackground(double opacity)
    {
        Opacity = 1.0;
        try
        {
            Color color = Color.FromRgb(0x0B, 0x0D, 0x10);
            color.A = (byte)Math.Round(Math.Clamp(opacity, 0, 100) * 255.0 / 100.0);
            OverlayCard.Background = new SolidColorBrush(color);
        }
        catch
        {
        }
    }

    internal void ApplyAppearance(double opacity, int mode, int intervalMs, bool resetPosition)
    {
        ApplyOverlayBackground(Math.Clamp(opacity, 30, 100));
        _displayMode = Math.Clamp(mode, 0, 2);
        // 这里不动 _items：档位只由「单击悬浮窗」或设置里的勾选决定，
        // 改透明度/间隔不该把用户自定义的勾选冲回预设。
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(intervalMs, 500, 10000));
        ApplyDisplayMode();
        if (resetPosition)
        {
            ResetPosition();
            SavePosition();
        }
        try
        {
            MechrevoLite.AppConfig.Set("overlay_opacity", (int)Math.Round(opacity));
            MechrevoLite.AppConfig.Set("overlay_interval_ms", intervalMs);
            MechrevoLite.AppConfig.Set("overlay_wpf_mode", _displayMode);
            MechrevoLite.AppConfig.Set("overlay_items", _items | ItemsMarker);
        }
        catch
        {
        }
    }

    internal int DisplayMode => _displayMode;

    private void ResetPosition()
    {
        Rect area = SystemParameters.WorkArea;
        Left = Math.Max(area.Left + 12, area.Right - Width - 24);
        Top = area.Top + 24;
    }

    private void RestorePosition()
    {
        try
        {
            if (MechrevoLite.AppConfig.Exists("overlay_wpf_left") && MechrevoLite.AppConfig.Exists("overlay_wpf_top"))
            {
                Left = MechrevoLite.AppConfig.Get("overlay_wpf_left", (int)Math.Round(Left));
                Top = MechrevoLite.AppConfig.Get("overlay_wpf_top", (int)Math.Round(Top));
            }
        }
        catch
        {
        }
    }

    private void SavePosition()
    {
        try
        {
            MechrevoLite.AppConfig.Set("overlay_wpf_left", (int)Math.Round(Left));
            MechrevoLite.AppConfig.Set("overlay_wpf_top", (int)Math.Round(Top));
        }
        catch
        {
        }
    }

    private void ApplyDisplayMode()
    {
        // 逐项独立控制：GPU 行 / CPU 行各 7 项（温度·频率·转速·占空比·功耗·占用·内存），另加电池行。
        GpuTempText.Visibility = Vis(HasItem(ItemGpuTemp));
        GpuFreqText.Visibility = Vis(HasItem(ItemGpuFreq));
        GpuRpmText.Visibility = Vis(HasItem(ItemGpuRpm));
        GpuDutyText.Visibility = Vis(HasItem(ItemGpuDuty));
        GpuPowerText.Visibility = Vis(HasItem(ItemGpuPower));
        GpuUsageText.Visibility = Vis(HasItem(ItemGpuUsage));
        GpuUsageBar.Visibility = Vis(HasItem(ItemGpuUsage));
        GpuMemoryText.Visibility = Vis(HasItem(ItemGpuMemory));
        GpuMemoryBar.Visibility = Vis(HasItem(ItemGpuMemory));

        CpuTempText.Visibility = Vis(HasItem(ItemCpuTemp));
        CpuFreqText.Visibility = Vis(HasItem(ItemCpuFreq));
        CpuRpmText.Visibility = Vis(HasItem(ItemCpuRpm));
        CpuDutyText.Visibility = Vis(HasItem(ItemCpuDuty));
        CpuPowerText.Visibility = Vis(HasItem(ItemCpuPower));
        CpuUsageText.Visibility = Vis(HasItem(ItemCpuUsage));
        CpuUsageBar.Visibility = Vis(HasItem(ItemCpuUsage));
        CpuMemoryText.Visibility = Vis(HasItem(ItemCpuMemory));
        CpuMemoryBar.Visibility = Vis(HasItem(ItemCpuMemory));
        ApplyRowVisibility();
        UpdateBatteryVisibility();
    }

    /// <summary>单击悬浮窗：在「简约 → 标准 → 详细」之间循环，并把结果广播给设置界面。</summary>
    private void CycleDisplayMode()
    {
        _displayMode = (_displayMode + 1) % 3;
        // 换档只改「行内项目」，电池开关保持用户自己的选择。
        _items = PresetFor(_displayMode) | (_items & ItemBattery);
        SaveItems();
        ApplyDisplayMode();
        ItemMaskChanged?.Invoke(_items);
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_locked || LockButton.IsMouseOver || e.ButtonState != MouseButtonState.Pressed)
        {
            return;
        }
        _pressed = true;
        _dragging = false;
        _pressPoint = e.GetPosition(this);
        CaptureMouse();
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (_locked || !_pressed || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        Point now = e.GetPosition(this);
        if (Math.Abs(now.X - _pressPoint.X) > 5 || Math.Abs(now.Y - _pressPoint.Y) > 5)
        {
            _dragging = true;
            _pressed = false;
            ReleaseMouseCapture();
            try
            {
                DragMove();
                SavePosition();
            }
            catch
            {
            }
        }
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_locked || !_pressed)
        {
            return;
        }
        _pressed = false;
        ReleaseMouseCapture();
        Point now = e.GetPosition(this);
        if (!_dragging && Math.Abs(now.X - _pressPoint.X) <= 5 && Math.Abs(now.Y - _pressPoint.Y) <= 5)
        {
            CycleDisplayMode();
        }
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_locked || LockButton.IsMouseOver)
        {
            return;
        }
        Hide();
    }

    // ── 锁定 + 鼠标穿透 ──────────────────────────────────────────────
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    internal static bool ReadSavedLocked()
    {
        try
        {
            return MechrevoLite.AppConfig.Is("overlay_locked");
        }
        catch
        {
            return false;
        }
    }

    internal bool IsLocked => _locked;

    internal void SetLocked(bool locked)
    {
        bool wasLocked = _locked;
        _locked = locked;
        try
        {
            MechrevoLite.AppConfig.Set("overlay_locked", locked ? 1 : 0);
            MechrevoLite.AppConfig.Flush();
        }
        catch
        {
        }
        ApplyLockState();
        if (locked && !wasLocked)
        {
            try
            {
                OsdService.Show("\uE72E", "悬浮窗已锁定", "可在托盘菜单或设置中解锁");
            }
            catch
            {
            }
        }
    }

    private const int WmNcHitTest = 0x0084;
    private const int HtTransparent = -1;

    private IntPtr OverlayWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 锁定态必须真正鼠标穿透：只靠 WS_EX_TRANSPARENT 在部分 WPF 分层窗上
        // 双击消息仍会被悬浮窗吃掉。这里直接对 WM_NCHITTEST 返回 HTTRANSPARENT，
        // 保证单击/右键/双击都落到下面的 Explorer。
        if (msg == WmNcHitTest && _locked)
        {
            handled = true;
            return new IntPtr(HtTransparent);
        }
        return IntPtr.Zero;
    }

    private void ApplyLockState()
    {
        try
        {
            OverlayRoot.IsHitTestVisible = !_locked;
            LockButton.Visibility = _locked ? Visibility.Collapsed : (IsMouseOver ? Visibility.Visible : Visibility.Collapsed);
            nint handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }
            long current = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
            // 悬浮窗永远不抢前台；未锁定时只去掉鼠标穿透，保留 NOACTIVATE。
            long target = _locked
                ? (current | WsExTransparent | WsExLayered | WsExNoActivate)
                : ((current | WsExNoActivate) & ~WsExTransparent);
            if (target != current)
            {
                SetWindowLongPtr(handle, GwlExStyle, (nint)target);
                SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoSize | SwpNoMove | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
        }
        catch
        {
        }
    }

    private void OverlayRoot_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!_locked)
        {
            LockButton.Visibility = Visibility.Visible;
        }
    }

    private void OverlayRoot_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!_locked && !LockButton.IsMouseOver)
        {
            LockButton.Visibility = Visibility.Collapsed;
        }
    }

    private void LockButton_Click(object sender, RoutedEventArgs e)
    {
        SetLocked(true);
    }
}
