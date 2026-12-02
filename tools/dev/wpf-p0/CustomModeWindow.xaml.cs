using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

using MechrevoLite;
using L_Mechrevo.WpfP0.Services;

using L_Mechrevo.WpfP0.Resources;
namespace L_Mechrevo.WpfP0;

public partial class CustomModeWindow : Window
{
    private readonly List<MechrevoLite.Mode.PerfModeDefinition> _modes = new();
    private bool _suppressPlanApply;
    private bool _firmwareMode;
    private int _modeComboSyncDepth;
    private long _modeSwitchSeq;
    private string? _requestedModeId;
    private CancellationTokenSource? _modeActivationDebounceCts;
    private bool _loadingUi;
    private bool _dirty;
    private bool _syncingPowerWalls;
    private bool _syncingPl4Unit;
    private bool _pl4DefaultRestoring;
    private int _pl4Unit = 1;
    private readonly DispatcherTimer _powerWallTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _powerWallBusy;
    private static string UnsetMark => WpfStrings.CustomUnsetMark;
    private static string PowerWallUnsetHint => WpfStrings.CustomPowerWallUnsetHint;
    private int _firmwareVisualMode;
    private int _firmwareProfileIndex;
    private MechrevoLite.Mode.PerfModeDefinition? _current;
    private MechrevoLite.Mode.PerfModeSettings _settings = MechrevoLite.Mode.PerfModeSettings.Default;
    private string _cleanUiSignature = "";

    public CustomModeWindow(string? initialModeId = null)
    {
        InitializeComponent();
        WireNumericBoxes();
        // 后端判定这台机没有可写风扇曲线时不显示入口。
        if (!L_Mechrevo.WpfP0.Services.WpfBackend.FanCurveSupported())
        {
            FanCurveButton.Visibility = Visibility.Collapsed;
        }
        L_Mechrevo.WpfP0.Services.WindowWorkAreaPolicy.ClampOnLoaded(this);
        AddHandler(Slider.ValueChangedEvent,
            new RoutedPropertyChangedEventHandler<double>((_, _) => MarkDirty()), true);
        AddHandler(CheckBox.CheckedEvent,
            new RoutedEventHandler((_, _) => MarkDirty()), true);
        AddHandler(CheckBox.UncheckedEvent,
            new RoutedEventHandler((_, _) => MarkDirty()), true);
        AddHandler(ComboBox.SelectionChangedEvent,
            new SelectionChangedEventHandler((_, e) =>
            {
                // ModeCombo 的选择项也属于 ModeCombo.Items；ComboBox 路由事件的
                // OriginalSource 可能是 ComboBoxItem，不能再只判断 ComboBox。
                if (e.AddedItems.OfType<object>().Any(item => ModeCombo.Items.Contains(item)))
                {
                    return;
                }
                MarkDirty();
            }), true);
        _powerWallTimer.Tick += async (_, _) => await UpdatePowerWallStatusAsync();
        Loaded += (_, _) => _powerWallTimer.Start();
        Closed += (_, _) => _powerWallTimer.Stop();
        ApplyDeviceRanges();
        ApplyCpuPowerLabels();
        LoadModes(initialModeId);
    }

    private void WireNumericBoxes()
    {
        Wire(Pl1Text, Pl1Slider);
        Wire(Pl2Text, Pl2Slider, NormalizeAfterPl2Edit);
        Wire(Pl4Text, Pl4Slider, NormalizeAfterPl4Edit);
        Wire(TccText, TccSlider);
        Wire(StapmTimeText, StapmTimeSlider);
        Wire(SmuSlowLimitText, SmuSlowLimitSlider);
        Wire(SmuSlowTimeText, SmuSlowTimeSlider);
        Wire(SmuFastTimeText, SmuFastTimeSlider);
        Wire(DbText, DbSlider);
        Wire(GpuTgpText, GpuTgpSlider);
        Wire(GpuPowerLimitText, GpuPowerLimitSlider);
        Wire(CoreOffsetText, CoreOffsetSlider);
        Wire(MemoryOffsetText, MemoryOffsetSlider);
        Wire(FanDelayText, FanDelaySlider);
    }

    private void Wire(TextBox box, Slider slider, Action? afterCommit = null)
    {
        box.LostFocus += (_, _) =>
        {
            CommitNumeric(box, slider);
            afterCommit?.Invoke();
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                CommitNumeric(box, slider);
                afterCommit?.Invoke();
                e.Handled = true;
            }
        };
    }

    /// <summary>文本框填入 fPPT 后：按 sPPT + 20 的下限再校正一次。</summary>
    private void NormalizeAfterPl4Edit()
    {
        if (_loadingUi || Pl2Slider == null || Pl4Slider == null)
        {
            return;
        }
        _syncingPowerWalls = true;
        try
        {
            int floor = ApplyPl4Floor();
            if ((int)Math.Round(Pl4Slider.Value) < floor)
            {
                Pl4Slider.Value = floor;
            }
            if (Pl4Text != null) Pl4Text.Text = ((int)Math.Round(Pl4Slider.Value)).ToString();
        }
        finally
        {
            _syncingPowerWalls = false;
        }
    }

    /// <summary>文本框填入 sPPT 后：PL1 高于 sPPT 就压到与 sPPT 相同，并把 fPPT 抬到下限以上。</summary>
    private void NormalizeAfterPl2Edit()
    {
        if (_loadingUi || Pl1Slider == null || Pl2Slider == null || Pl4Slider == null)
        {
            return;
        }
        _syncingPowerWalls = true;
        try
        {
            int pl2 = (int)Math.Round(Pl2Slider.Value);
            if ((int)Math.Round(Pl1Slider.Value) > pl2)
            {
                Pl1Slider.Value = pl2;
            }
            int floor = ApplyPl4Floor();
            if ((int)Math.Round(Pl4Slider.Value) < floor)
            {
                Pl4Slider.Value = floor;
            }
            if (Pl1Text != null) Pl1Text.Text = ((int)Math.Round(Pl1Slider.Value)).ToString();
            if (Pl4Text != null) Pl4Text.Text = ((int)Math.Round(Pl4Slider.Value)).ToString();
        }
        finally
        {
            _syncingPowerWalls = false;
        }
    }

    private static void CommitNumeric(TextBox box, Slider slider)
    {
        if (int.TryParse(box.Text, out int value))
        {
            value = Math.Clamp(value, (int)slider.Minimum, (int)slider.Maximum);
            slider.Value = value;
        }
        box.Text = ((int)Math.Round(slider.Value)).ToString();
    }

    /// <summary>自定义档的功耗行是否走 SMU 直写（判定与 RefreshPlLabels 里那处同判据）。</summary>
    private static bool CpuPowerUsesSmu()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        if (hw == null)
        {
            return false;
        }
        return MechrevoLite.Mode.PerfModeCapabilities.UsesSmuForCustomPower(
            L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda,
            hw.IsBaolongda30Series,
            L_Mechrevo.WpfP0.Services.WpfBackend.SmuReady(),
            L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu);
    }

    private void ApplyCpuPowerLabels()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        bool amd = L_Mechrevo.WpfP0.Services.WpfBackend.IsAmdCpu() || L_Mechrevo.WpfP0.Services.WpfBackend.UsesAmdPowerFields() == true;
        if (amd)
        {
            // SMU 自定义功耗判据下：PL1 写 stapm，PL2 实际写 fast（fPPT），慢速另有独立一行（sPPT 慢速限制）
            // ⇒ 名字必须分开，否则同一页会出现两行都像"慢速"（无界14Pro 实测反馈）。
            bool smu = CpuPowerUsesSmu();
            Pl1Label.Text = "SPL";
            Pl2Label.Text = smu ? "fPPT" : "sPPT";
            Pl4Label.Text = "fPPT";
        }
        else
        {
            Pl1Label.Text = WpfStrings.Pl1Label_Text;
            Pl2Label.Text = WpfStrings.Pl2Label_Text;
            // Intel 平台上这个限值叫 PL4；AMD 才叫 fPPT（见上方 amd 分支）。
            Pl4Label.Text = "PL4";
        }
    }

    internal void RefreshDeviceLimits()
    {
        ApplyDeviceRanges();
        ApplyCpuPowerLabels();
        if (L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram is { } hw)
        {
            ApplyHardwareControlLimits();
        }
        if (_current != null)
        {
            LoadSettingsToUi(_settings);
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.LocalPowerConfig())
        {
            DbSwitch.IsEnabled = true;
            GpuOcSwitch.IsEnabled = true;
            GpuTgpSlider.IsEnabled = true;
            if (DbSwitch.IsChecked == true)
            {
                DbSlider.IsEnabled = true;
                DbSlider.IsHitTestVisible = true;
                DbSlider.Opacity = 1.0;
            }
        }
    }

    private void ApplyDeviceRanges()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        if (hw == null)
        {
            return;
        }
        SetRange(Pl1Slider, L_Mechrevo.WpfP0.Services.WpfBackend.Pl1Minimum, L_Mechrevo.WpfP0.Services.WpfBackend.Pl1Maximum);
        SetRange(Pl2Slider, L_Mechrevo.WpfP0.Services.WpfBackend.Pl2Minimum, L_Mechrevo.WpfP0.Services.WpfBackend.Pl2Maximum);
        SetRange(Pl4Slider, L_Mechrevo.WpfP0.Services.WpfBackend.Pl4Minimum, L_Mechrevo.WpfP0.Services.WpfBackend.Pl4Maximum);
            Logger.WriteErrorIfChanged("pl4-range", "[pl4] 自定义窗口范围核对 → " + hw.Pl4Diagnostic() + " · 滑块=" + Pl4Slider.Minimum + "…" + Pl4Slider.Maximum);
        SetRange(TccSlider, L_Mechrevo.WpfP0.Services.WpfBackend.TccMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.TccMaximum);
        SetRange(GpuTgpSlider, L_Mechrevo.WpfP0.Services.WpfBackend.GpuTgpMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.GpuTgpMaximum);
        SetRange(DbSlider, L_Mechrevo.WpfP0.Services.WpfBackend.GpuDbMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.GpuDbMaximum);
        SetRange(CoreOffsetSlider, L_Mechrevo.WpfP0.Services.WpfBackend.GpuCoreOffsetUserMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.GpuCoreOffsetUserMaximum);
        SetRange(MemoryOffsetSlider, L_Mechrevo.WpfP0.Services.WpfBackend.GpuMemoryOffsetUserMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.GpuMemoryOffsetUserMaximum);
    }

    private static void SetRange(Slider slider, int minimum, int maximum)
    {
        if (slider == null || minimum < 0 || maximum <= minimum)
        {
            return;
        }
        slider.Minimum = minimum;
        slider.Maximum = maximum;
        slider.Value = Math.Clamp(slider.Value, minimum, maximum);
    }

    internal void PrepareInline()
    {
        if (ContentScroll.Parent is not Grid grid || ContentScroll.Content is not UIElement inner)
        {
            return;
        }
        grid.Children.Remove(ContentScroll);
        if (inner is FrameworkElement element)
        {
            Grid.SetRow(element, 1);
        }
        grid.Children.Add(inner);
    }

    public void SetDark(bool dark)
    {
    }

    private void LoadModes(string? selectedId)
    {
        _modeComboSyncDepth++;
        try
        {
        _firmwareMode = false;
        ModeCombo.IsEnabled = true;
        NewButton.Visibility = Visibility.Visible;
        RenameButton.Visibility = Visibility.Visible;
        DeleteButton.Visibility = Visibility.Visible;
        ApplyButton.Visibility = Visibility.Visible;
        NewButton.IsEnabled = true;
        RenameButton.IsEnabled = true;
        DeleteButton.IsEnabled = true;
        ApplyButton.IsEnabled = true;
        _modes.Clear();
        _modes.AddRange(MechrevoLite.Mode.ModeSettings.Modes);
        string target = selectedId
            ?? MechrevoLite.AppConfig.GetString("customwin_last_mode")
            ?? MechrevoLite.Mode.PerfModeService.Instance?.DisplayedModeId
            ?? MechrevoLite.Mode.ModeSettings.ActiveModeId;
        MechrevoLite.Mode.PerfModeDefinition? targetMode = _modes.FirstOrDefault(m => string.Equals(m.Id, target, StringComparison.Ordinal));
        if (targetMode == null)
        {
            targetMode = _modes.FirstOrDefault(m => m.IsCustom) ?? _modes.FirstOrDefault();
        }
        if (targetMode == null)
        {
            return;
        }
        target = targetMode.Id;
        bool customOnly = targetMode.IsCustom;
        ModeCombo.Items.Clear();
        foreach (MechrevoLite.Mode.PerfModeDefinition mode in _modes)
        {
            if (customOnly)
            {
                if (!mode.IsCustom)
                {
                    continue;
                }
            }
            else if (mode.IsCustom)
            {
                continue;
            }
            else if (!string.Equals(mode.Id, target, StringComparison.Ordinal)
                && !PerfModeCapabilities.IsOffered(mode, L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram))
            {
                continue;
            }
            ModeCombo.Items.Add(new ComboBoxItem
            {
                Content = ModeName(mode),
                Tag = mode.Id
            });
        }
        for (int i = 0; i < ModeCombo.Items.Count; i++)
        {
            if (ModeCombo.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, target, StringComparison.Ordinal))
            {
                ModeCombo.SelectedIndex = i;
                ApplyMode(target);
                return;
            }
        }
    
        }
        finally
        {
            _modeComboSyncDepth--;
        }
}

    private void ContentScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || ContentScroll == null)
        {
            return;
        }
        // 鼠标在 Slider / ComboBox 上时，子控件会把滚轮吃掉；这里统一转发给内部滚动区。
        // 已经滚到边界时不要标记 Handled，让外层宽屏页面继续滚动。
        bool canScroll = e.Delta > 0
            ? ContentScroll.VerticalOffset > 0
            : ContentScroll.VerticalOffset < ContentScroll.ScrollableHeight;
        if (!canScroll)
        {
            return;
        }
        ContentScroll.ScrollToVerticalOffset(ContentScroll.VerticalOffset - e.Delta);
        e.Handled = true;
    }

    private string BuildUiSignature()
    {
        static int S(Slider slider) => (int)Math.Round(slider.Value);
        static string C(ComboBox combo) => combo.SelectedItem is ComboBoxItem item ? item.Tag as string ?? "" : "";
        return string.Join("|",
            S(Pl1Slider), S(Pl2Slider), S(Pl4Slider), S(TccSlider), S(DbSlider), S(GpuTgpSlider),
            S(FanDelaySlider), S(CoreOffsetSlider), S(MemoryOffsetSlider), S(StapmTimeSlider),
            S(SmuSlowLimitSlider), S(SmuSlowTimeSlider), S(SmuFastTimeSlider), S(GpuPowerLimitSlider),
            TccSwitch.IsChecked == true, DbSwitch.IsChecked == true,
            FanSensitivitySwitch.IsChecked == true, GpuOcSwitch.IsChecked == true,
            C(PowerModeCombo), C(PowerPlanCombo), C(CpuBoostCombo), C(RefreshCombo),
            ProcFreqAcBox?.Text.Trim() ?? "", ProcFreqDcBox?.Text.Trim() ?? "");
    }

    private void MarkDirty()
    {
        // 2 秒功耗墙刷新会程序化写 PL4 滑块；那不算用户修改，否则迷你窗会误报“未应用”。
        if (_loadingUi || _firmwareMode || _syncingPowerWalls || _syncingPl4Unit
            || _modeComboSyncDepth > 0 || _current == null)
        {
            return;
        }
        if (_dirty)
        {
            // 已经是脏状态：仍要刷新"哪些项没应用"，否则改第二项时提示还停在第一次。
            StatusText.Text = DirtySummaryText();
            return;
        }
        _dirty = true;
        ApplyButton.Content = WpfStrings.CustomModeWindow_xaml_Content;
        StatusText.Text = DirtySummaryText();
    }

    /// <summary>与各项控件一一对应的用户可读名称（顺序必须与 BuildUiSignature 一致）。</summary>
    private static readonly string[] SignatureLabels =
    {
        "CPU 功耗 SPL", "CPU 功耗 sPPT", "CPU 功耗 fPPT", "CPU 温度墙", "GPU 动态加速",
        "GPU 功耗上限", "风扇灵敏度", "GPU 核心偏移", "GPU 显存偏移", "STAPM 时间",
        "SMU 慢速功率", "SMU 慢速时间", "SMU 快速时间", "GPU 功耗限制", "CPU 温度墙开关",
        "GPU 动态加速开关", "风扇灵敏度开关", "GPU 超频开关", "Windows 电源模式", "电源计划",
        "CPU 睿频模式", "风扇档", "屏幕刷新率", "处理器最大频率（插电）", "处理器最大频率（离电）"
    };

    /// <summary>列出与"已应用配置"不一致的项；没有可比的快照时退回通用文案。</summary>
    private string DirtySummaryText()
    {
        string generic = WpfStrings.CustomModeWindow_xaml_Text;
        if (string.IsNullOrEmpty(_cleanUiSignature))
        {
            return generic;
        }
        string[] now = BuildUiSignature().Split('|');
        string[] clean = _cleanUiSignature.Split('|');
        List<string> changed = new List<string>();
        for (int i = 0; i < now.Length && i < clean.Length; i++)
        {
            if (!string.Equals(now[i], clean[i], StringComparison.Ordinal) && i < SignatureLabels.Length)
            {
                changed.Add(SignatureLabels[i]);
            }
        }
        return changed.Count == 0 ? generic : "有未应用修改：" + string.Join("、", changed);
    }

    /// <summary>
    /// 功耗墙状态每 2 秒刷新一次；采样可能走 LHM/ACPI，放到后台线程，
    /// 避免某个传感器驱动阻塞 UI 线程导致自定义窗口「未响应」。
    /// </summary>
    private async Task UpdatePowerWallStatusAsync()
    {
        if (_powerWallBusy)
        {
            return;
        }
        _powerWallBusy = true;
        try
        {
            string text = await Task.Run(() =>
            {
                L_Mechrevo.WpfP0.Services.PowerStatusService.SampleLocalPower();
                return L_Mechrevo.WpfP0.Services.PowerStatusService.ReadPowerWallText();
            });
            if (!IsLoaded)
            {
                return;
            }
            PowerWallStatusText.Text = text;
            PowerWallStatusText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        }
        catch
        {
            if (IsLoaded)
            {
                PowerWallStatusText.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _powerWallBusy = false;
        }
    }

    private void UpdateRouteHint(MechrevoLite.Mode.PerfModeDefinition mode)
    {
        try
        {
            var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
            if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda == true || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu == true)
            {
                RouteHintText.Text = MechrevoLite.Properties.Strings.PerfModeHintLocalApply;
                return;
            }
            int? slot = MechrevoLite.Mode.PerfModeService.Instance?.SlotOf(mode.Id);
            if (!mode.IsCustom)
            {
                RouteHintText.Text = mode.IsEmulatedBuiltIn
                    ? string.Format(MechrevoLite.Properties.Strings.PerfModeHintEmulated, slot.HasValue ? (slot.Value + 1).ToString() : "?")
                    : MechrevoLite.Properties.Strings.PerfModeHintVendor;
            }
            else
            {
                RouteHintText.Text = slot.HasValue
                    ? string.Format(MechrevoLite.Properties.Strings.PerfModeHintCustom, slot.Value + 1)
                    : MechrevoLite.Properties.Strings.PerfModeHintCustomUnassigned;
            }
        }
        catch
        {
            RouteHintText.Text = "";
        }
    }

    private static string ModeName(MechrevoLite.Mode.PerfModeDefinition mode)
    {
        return MechrevoLite.Mode.PerfModeText.Name(mode);
    }

    /// <summary>宽屏内嵌：操作按钮移到顶部；右侧已有风扇曲线卡，隐藏该按钮。</summary>
    internal void PrepareWideInline()
    {
        FanCurveButton.Visibility = Visibility.Collapsed;
        if (ActionPanel.Parent is Panel parent)
        {
            parent.Children.Remove(ActionPanel);
        }
        ActionPanel.Margin = new Thickness(0, 6, 0, 12);
        foreach (object child in ActionPanel.Children)
        {
            if (child is Button button)
            {
                button.Height = 30;
                button.MinWidth = 78;
                button.Padding = new Thickness(12, 3, 12, 3);
                button.FontSize = 11;
                button.Margin = new Thickness(0, 0, 6, 0);
            }
        }
        HeaderPanel.Children.Add(ActionPanel);
    }

    public void BindMode(string id)
    {
        // 已加载过列表时只切当前配置，不再清空/重建下拉框；重建会让快速切换看起来回弹。
        // 但列表里找不到该 id（例如宽屏页先建成了内置档列表）时必须重建，否则会停在“平衡”等旧项。
        bool inCombo = ModeCombo.Items.OfType<ComboBoxItem>()
            .Any(item => item.Tag is string tag && string.Equals(tag, id, StringComparison.Ordinal));
        if (!_firmwareMode
            && inCombo
            && _modes.Any(m => string.Equals(m.Id, id, StringComparison.Ordinal)))
        {
            ApplyMode(id);
            return;
        }
        LoadModes(id);
    }

    public async Task<bool> SelectModeAsync(string id)
    {
        // 切换已存在的配置时不要重建 ModeCombo 列表，否则会先清空/重填，
        // 用户看到的就是“选中后回弹”。直接加载该配置并立即刷新界面。
        if (_modes.Any(m => string.Equals(m.Id, id, StringComparison.Ordinal)))
        {
            ApplyMode(id);
        }
        else
        {
            BindMode(id);
        }
        MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
        if (perf == null)
        {
            return false;
        }
        try
        {
            var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
            if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily == true)
            {
                // 本地 ACPI/EC 自定义档：不走 GCU 固件槽，交给 PerfModeService 单点写活动档并广播。
                perf.NotifyExternalSwitch(id);
                return true;
            }
            MechrevoLite.Mode.PerfApplyOutcome? outcome = await perf.ActivateAsync(id, "wpf-editor", forceParameters: true);
            // 固件档位没切成功但本机已把该配置标为活动 ⇒ 也算切换完成（参数已下发）。
            if (outcome?.ModeSwitched == true)
            {
                return true;
            }
            bool active = string.Equals(MechrevoLite.Mode.ModeSettings.ActiveModeId, id, StringComparison.Ordinal);
            if (!active)
            {
                Logger.WriteLine("[perfmode] 配置切换未完成：id=" + id + " ModeSwitched=" + (outcome?.ModeSwitched));
            }
            return active;
        }
        catch
        {
            return false;
        }
    }

    private void ModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_firmwareMode || _modeComboSyncDepth > 0)
        {
            return;
        }
        if (ModeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string id)
        {
            return;
        }
        if (_current != null && string.Equals(_current.Id, id, StringComparison.Ordinal))
        {
            return;
        }
        if (!ConfirmDiscardUnsavedForModeSwitch())
        {
            RevertModeComboSelection();
            return;
        }
        long seq = ++_modeSwitchSeq;
        _requestedModeId = id;
        // 先同步加载新配置，完全不等旧的后端激活；旧请求由 PerfModeService 的
        // _activationCts 取消，这里只保证界面立即显示最后一次选择。
        _modeComboSyncDepth++;
        try
        {
            ApplyMode(id);
        }
        finally
        {
            _modeComboSyncDepth--;
        }
        _ = DebounceActivateAsync(id, seq);
    }

    private async Task DebounceActivateAsync(string id, long seq)
    {
        _modeActivationDebounceCts?.Cancel();
        CancellationTokenSource cts = new();
        _modeActivationDebounceCts = cts;
        StatusText.Text = WpfStrings.L("正在自动切换配置…", "Auto-switching configuration...");
        try
        {
            // 快速连续切换时只让最后一次进入后端激活，避免中间档位反复切固件槽/超时。
            await Task.Delay(400, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cts.IsCancellationRequested || seq != _modeSwitchSeq)
        {
            return;
        }
        await ActivateAndRefreshAsync(id, seq);
    }

    private async Task ActivateAndRefreshAsync(string id, long seq)
    {
        bool switched = false;
        try
        {
            switched = await SelectModeAsync(id).ConfigureAwait(true);
        }
        catch
        {
        }
        if (seq != _modeSwitchSeq)
        {
            return;
        }
        string latest = _requestedModeId ?? id;
        if (_modes.Any(m => string.Equals(m.Id, latest, StringComparison.Ordinal)))
        {
            ApplyMode(latest);
        }
        SyncModeComboToCurrent();
        QueueModeComboSync();
        if (_current != null)
        {
            // 配置本身已经加载（ApplyMode 已执行）⇒ 不再提示"切换未完成"，避免误导；
            // 固件档位是否切换只在日志里体现。
            StatusText.Text = WpfStrings.L("已加载配置：", "Configuration loaded: ") + ModeName(_current)
                + (switched ? "" : WpfStrings.L("（本机接管，未改固件档位）", " (local takeover; firmware slot unchanged)"));
        }
    }

    private bool ConfirmDiscardUnsavedForModeSwitch()
    {
        bool fanDirty = FanCurveWindow.HasAnyUnsavedChanges();
        if (_dirty && !string.IsNullOrEmpty(_cleanUiSignature)
            && string.Equals(BuildUiSignature(), _cleanUiSignature, StringComparison.Ordinal))
        {
            _dirty = false;
        }
        if (!_dirty && !fanDirty)
        {
            return true;
        }
        Logger.WriteError("[custom-dirty] 切换配置提示未应用：_dirty=" + _dirty + " fanDirty=" + fanDirty);
        MessageBoxResult result = ShowDialogMessage(
            WpfStrings.L(
                "当前配置有未应用的修改（含风扇曲线），切换配置会丢弃这些修改。继续？",
                "The current configuration has unsaved changes (including fan curves). Switching will discard them. Continue?"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes)
        {
            return false;
        }
        FanCurveWindow.DiscardAllUnsavedChanges();
        _dirty = false;
        return true;
    }

    private void RevertModeComboSelection()
    {
        if (_current == null)
        {
            return;
        }
        for (int i = 0; i < ModeCombo.Items.Count; i++)
        {
            if (ModeCombo.Items[i] is ComboBoxItem item
                && item.Tag is string id
                && string.Equals(id, _current.Id, StringComparison.Ordinal))
            {
                _modeComboSyncDepth++;
                try
                {
                    ModeCombo.SelectedIndex = i;
                }
                finally
                {
                    _modeComboSyncDepth--;
                }
                return;
            }
        }
    }

    private void QueueModeComboSync()
    {
        // ComboBox 在 SelectionChanged 返回后还会提交一次选中项；这里延后到本次事件结束再对齐，
        // 否则快速切换时会出现“当前模式 2、下拉框仍显示 1”。
        Dispatcher.BeginInvoke(new Action(SyncModeComboToCurrent), DispatcherPriority.Background);
    }

    private void SyncModeComboToCurrent()
    {
        if (_current == null)
        {
            return;
        }
        for (int i = 0; i < ModeCombo.Items.Count; i++)
        {
            if (ModeCombo.Items[i] is ComboBoxItem item
                && item.Tag is string id
                && string.Equals(id, _current.Id, StringComparison.Ordinal))
            {
                if (ModeCombo.SelectedIndex != i)
                {
                    _modeComboSyncDepth++;
                    try
                    {
                        ModeCombo.SelectedIndex = i;
                    }
                    finally
                    {
                        _modeComboSyncDepth--;
                    }
                }
                return;
            }
        }
    }

    public void BindFirmwareProfile(int visualMode, int profileIndex)
    {
        try
        {
            _firmwareMode = true;
            _firmwareVisualMode = visualMode;
            _firmwareProfileIndex = Math.Clamp(profileIndex, 0, MechrevoLite.Mode.VendorModeDefaults.MaxProfileCount - 1);
            MechrevoLite.Mode.PerfModeKind kind = visualMode switch
            {
                2 => MechrevoLite.Mode.PerfModeKind.Silent,
                1 => MechrevoLite.Mode.PerfModeKind.Turbo,
                _ => MechrevoLite.Mode.PerfModeKind.Balanced
            };
            string storeId = "fw" + visualMode + "p" + _firmwareProfileIndex;
            MechrevoLite.Mode.PerfModeSettings stored = MechrevoLite.Mode.ModeSettings.Load(storeId);
            bool fanAllZero = (stored.CpuFanDuty == null || stored.CpuFanDuty.All(v => v == 0))
                && (stored.GpuFanDuty == null || stored.GpuFanDuty.All(v => v == 0));
            if (stored.IsUntouched || fanAllZero)
            {
                // 旧版配置编辑器可能把 fwXpY 的风扇曲线写成全 0；
                // 首次打开必须回退到厂商默认曲线，不能让用户看到 0% 再手动“恢复默认”。
                stored = MechrevoLite.Mode.VendorModeDefaults.ComposeProfile(kind, L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram, _firmwareProfileIndex);
            }
            MechrevoLite.Mode.PerfModeDefinition mode = new(
                MechrevoLite.Mode.PerfModeDefinition.BuiltInId(kind), kind, null, stored);
            _modes.Clear();
            _modes.Add(mode);
            _current = mode;
            _settings = stored;
            ModeCombo.Items.Clear();
            ModeCombo.Items.Add(new ComboBoxItem
            {
                Content = ModeName(mode) + string.Format(WpfStrings.CustomConfigSuffixFormat, _firmwareProfileIndex + 1),
                Tag = mode.Id
            });
            ModeCombo.SelectedIndex = 0;
            ModeCombo.IsEnabled = false;
            // 固件配置编辑只针对当前模式的某一个配置，模式管理按钮不适用 ⇒ 直接隐藏，避免“看得见点不了”。
            NewButton.Visibility = Visibility.Collapsed;
            RenameButton.Visibility = Visibility.Collapsed;
            DeleteButton.Visibility = Visibility.Collapsed;
            ApplyButton.Visibility = Visibility.Visible;
            ApplyButton.IsEnabled = true;
            LoadSettingsToUi(stored);
            Title = WpfStrings.CustomModeWindow_xaml_Title + ModeName(mode) + string.Format(WpfStrings.CustomConfigSuffixFormat, _firmwareProfileIndex + 1);
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_3;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_4 + ex.Message;
        }
    }

    /// <summary>当前自定义配置切换后通知外部（宽屏内联曲线窗口需要跟着换成该配置的曲线）。</summary>
    internal event Action<string>? ActiveConfigChanged;

    private void ApplyMode(string id)
    {
        ActiveConfigChanged?.Invoke(id);
        if (_firmwareMode)
        {
            return;
        }
        MechrevoLite.Mode.PerfModeDefinition? mode = _modes.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));
        if (mode == null)
        {
            return;
        }
        _current = mode;
        _settings = MechrevoLite.Mode.ModeSettings.Load(id);
        LoadSettingsToUi(_settings);
        _dirty = false;
        ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
        Title = WpfStrings.CustomModeWindow_xaml_Title + ModeName(mode);
        StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_5 + ModeName(mode);
        UpdateRouteHint(mode);
        SyncModeComboToCurrent();
        QueueModeComboSync();
        // 记住这个窗口里最后看的配置：关掉再打开要停在同一个（原来是回到第一个自定义档）。
        MechrevoLite.AppConfig.Set("customwin_last_mode", id);
        MechrevoLite.AppConfig.Flush();
    }

    private void LoadSettingsToUi(MechrevoLite.Mode.PerfModeSettings s)
    {
        _loadingUi = true;
        try
        {
        SetSlider(Pl1Slider, Pl1Text, s.Pl1 ?? 65);
        SetSlider(Pl2Slider, Pl2Text, s.Pl2 ?? 65);
        SetSlider(Pl4Slider, Pl4Text, s.Pl4 ?? 100);
        ApplyPl4Floor();
        if (Pl4Text != null) Pl4Text.Text = ((int)Math.Round(Pl4Slider.Value)).ToString();
        TccSwitch.IsChecked = s.TccOn == true;
        SetSlider(TccSlider, TccText, s.TccTarget ?? 95);
        DbSwitch.IsChecked = s.GpuDynamicBoostOn == true;
        SetSlider(DbSlider, DbText, s.GpuDynamicBoost ?? 25);
        SetSlider(GpuTgpSlider, GpuTgpText, s.GpuTgp ?? 100);
        FanSensitivitySwitch.IsChecked = s.FanSwitchSpeedOn == true;
        GpuOcSwitch.IsChecked = s.GpuOverclockOn == true;
        SetSlider(FanDelaySlider, FanDelayText, s.FanSwitchSpeedMs ?? 300);
        SetSlider(CoreOffsetSlider, CoreOffsetText, s.GpuCoreOffset ?? 0);
        SetSlider(MemoryOffsetSlider, MemoryOffsetText, s.GpuMemoryOffset ?? 0);
        UpdateGpuOcWarnings();
        // 开关状态先应用，再按新状态刷新滑块可用性；否则切换配置时 GPU OC 滑块会停在旧状态。
        DbSlider.IsEnabled = DbSwitch.IsChecked == true;
        ApplyTccEnabledState();
        FanSensitivitySwitch_Changed(FanSensitivitySwitch, new RoutedEventArgs());
        CoreOffsetSlider.IsEnabled = GpuOcSwitch.IsChecked == true;
        MemoryOffsetSlider.IsEnabled = GpuOcSwitch.IsChecked == true;
        SelectComboInt(PowerModeCombo, s.WindowsPowerMode);
        if (ProcFreqAcBox != null)
        {
            ProcFreqAcBox.Text = s.ProcessorMaxFreqAc?.ToString() ?? "";
        }
        if (ProcFreqDcBox != null)
        {
            ProcFreqDcBox.Text = s.ProcessorMaxFreqDc?.ToString() ?? "";
        }
        SelectComboInt(CpuBoostCombo, s.CpuBoost);
        RefreshOptions(s.RefreshHz);
        LoadPowerPlans(s.PowerPlanGuid);
        SetSlider(StapmTimeSlider, StapmTimeText, s.StapmTimeSeconds ?? 28);
        SetSlider(SmuSlowLimitSlider, SmuSlowLimitText, s.SmuSlowLimit ?? 65);
        SetSlider(SmuSlowTimeSlider, SmuSlowTimeText, s.SmuSlowTimeSeconds ?? 28);
        SetSlider(SmuFastTimeSlider, SmuFastTimeText, s.SmuFastTimeSeconds ?? 5);
        if (!_firmwareMode && _current?.IsCustom != true && L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram is { } liveHw)
        {
            LoadLiveHardware();
        }
        RefreshGpuPowerLimit(s.GpuPowerLimitW);
        if (L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram != null)
        {
            ApplyHardwareControlLimits();
            bool smuPower = MechrevoLite.Mode.PerfModeCapabilities.UsesSmuForCustomPower(
                L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda,
                L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda30,
                L_Mechrevo.WpfP0.Services.WpfBackend.SmuReady(),
                L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu);
            StapmTimeRow.Visibility = (smuPower && PawnIO.CpuInfo.IsAMD) ? Visibility.Visible : Visibility.Collapsed;
            SmuSlowLimitRow.Visibility = (smuPower && PawnIO.CpuInfo.IsAMD) ? Visibility.Visible : Visibility.Collapsed;
            SmuSlowTimeRow.Visibility = smuPower ? Visibility.Visible : Visibility.Collapsed;
            SmuFastTimeRow.Visibility = (smuPower && PawnIO.CpuInfo.IsAMD) ? Visibility.Visible : Visibility.Collapsed;
        }
        bool nucDirectRows = L_Mechrevo.WpfP0.Services.WpfBackend.NucGpuModeSupported(L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram);
        bool intelMsrRows = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram != null
            && L_Mechrevo.WpfP0.Services.WpfBackend.IsIntelCpu()
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily;
        _ = nucDirectRows;
        _ = intelMsrRows;
        // 只有自定义档才允许改参数：其它模式（静音/平衡/狂暴/固件档）把参数区置灰，
        // 不再出现"看着能点、点了没反应"。固件配置编辑器（_firmwareMode）不受影响。
        bool parameterEditable = _firmwareMode || _current?.IsCustom == true;
        bool locked = !parameterEditable;
        CpuPowerCard.IsEnabled = parameterEditable;
        TempGpuCard.IsEnabled = parameterEditable;
        FanCard.IsEnabled = parameterEditable;
        // ⭐ 2026-11-19（本机）：系统分类（电源模式 / 电源计划 / CPU Boost / 刷新率）走 Windows 侧、
        //   不走固件 ⇒ 非自定义档也保持可编辑，⛔ 不再跟着参数区一起置灰。
        SystemCard.IsEnabled = true;
        CpuPowerCard.Opacity = locked ? 0.45 : 1.0;
        TempGpuCard.Opacity = locked ? 0.45 : 1.0;
        FanCard.Opacity = locked ? 0.45 : 1.0;
        SystemCard.Opacity = 1.0;
        // 参数区锁定时仍允许「应用」：Apply_Click 只提交系统项（见那里的 parameterEditable 分段）。
        ApplyButton.IsEnabled = true;
        var hwForRows = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        // 显卡行的显示判据在后端（FeatureVisibility），界面只取结论。
        bool apuOrNoDgpu = !WpfBackend.ShowDgpuRows;
        // Intel 星耀只开放 PL1/PL2：fPPT、温度/GPU、风扇/超频都不显示。
        bool intelXingyaoMsr = hwForRows != null
            && L_Mechrevo.WpfP0.Services.WpfBackend.IsIntelCpu()
            && L_Mechrevo.WpfP0.Services.WpfBackend.IsXingyaoPlatform
            && !hwForRows.IsNucUmiFamily;
        bool wujieApu = hwForRows?.WujieSmuApu == true;
        bool smuCustomApu = hwForRows?.SmuCustomApu == true;
        bool smuPowerRows = hwForRows != null && MechrevoLite.Mode.PerfModeCapabilities.UsesSmuForCustomPower(
            hwForRows.UsesBaolongda,
            hwForRows.IsBaolongda30Series,
            L_Mechrevo.WpfP0.Services.WpfBackend.SmuReady(),
            smuCustomApu);
        bool gcuTongfangMachine = IsGcuTongfangMachine();
        bool gcuTongfangIntel = IsGcuTongfangIntel();
        // fPPT（PL4）行同样由后端判：只看本机有没有可写的 PL4 通道，不看有没有独显。
        Pl4Row.Visibility = WpfBackend.ShowPl4Row
            ? Visibility.Visible : Visibility.Collapsed;
        DbRow.Visibility = (apuOrNoDgpu || intelXingyaoMsr) ? Visibility.Collapsed : Visibility.Visible;
        // 没有独显（无界办公本等）不显示 GPU 超频/动态加速卡片。
        TempGpuCard.Visibility = (apuOrNoDgpu || intelXingyaoMsr)
            ? Visibility.Collapsed : Visibility.Visible;
        // PL4 判据属于同方模具的 EC 通道，EC 模式也要能显示；不再要求 GCU 服务在位。
        bool tongfangMoldIntel = hwForRows != null
            && !hwForRows.UsesBaolongda
            && !hwForRows.IsNucUmiFamily
            && L_Mechrevo.WpfP0.Services.WpfBackend.IsIntelCpu()
            && (hwForRows.IsTongfangFamily
                || L_Mechrevo.WpfP0.Services.WpfBackend.TongfangFamily());
        // PL4 判据只属于同方模具 Intel 机型：星耀 / 无界不显示。
        bool pl4UnitAvailable = tongfangMoldIntel
            && !L_Mechrevo.WpfP0.Services.WpfBackend.IsXingyaoPlatform
            && hwForRows?.WujieSmuApu != true;
        Pl4UnitRow.Visibility = pl4UnitAvailable ? Visibility.Visible : Visibility.Collapsed;
        _syncingPl4Unit = true;
        try
        {
            bool open = MechrevoLite.AppConfig.Exists("pl4_edit_open")
                && MechrevoLite.AppConfig.Is("pl4_edit_open");
            Pl4EditSwitch.IsChecked = open;
            Pl4UnitControls.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TryRead(out bool pl4Double, out byte pl4Raw))
            {
                _pl4Unit = pl4Double ? 2 : 1;
                // 内层开关始终按 EC 实际读取值显示（外层未打开时只读显示，不允许拨动）。
                Pl4UnitSwitch.IsChecked = pl4Double;
                Pl4UnitSwitch.IsEnabled = open;
                // 记录来源，便于排障时不猜：EC 读到什么就显示什么。
                Logger.WriteErrorIfChanged("pl4-unit-init", "[pl4-unit] 初始 EC 读数=0x" + pl4Raw.ToString("X2") + " ⇒ 双倍EC值=" + pl4Double + " · 外层开关=" + open);
                Pl4UnitStatus.Text = Pl4StatusText(pl4Double, pl4Raw);
                if (open)
                {
                    // 实验开关打开才按 EC 判据覆盖；关闭时不动判据门控。
                    WpfBackend.SetPl4UnitDouble(pl4Double);
                    RecordPl4Default(pl4Double);
                    UpdatePl4SavedHint();
                    // 记录过的判据与 EC 不一致时对齐一次（一致则不写）。
                    if (Pl4UnitAutoApply.ApplyIfNeeded("打开自定义"))
                    {
                        if (L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TryRead(out bool nowDouble, out byte nowRaw))
                        {
                            _pl4Unit = nowDouble ? 2 : 1;
                            Pl4UnitSwitch.IsChecked = nowDouble;
                            Pl4UnitStatus.Text = Pl4StatusText(nowDouble, nowRaw);
                        }
                    }
                    RefreshPl4Readback("");
                }
            }
            else
            {
                Pl4UnitSwitch.IsChecked = false;
                Pl4UnitSwitch.IsEnabled = false;
                Pl4UnitStatus.Text = "本机 EC 地址 0x0727 读取失败（判据按后端回报显示）";
                if (open)
                {
                    // 读不到就回落后端判据，不要沿用旧判据。
                    L_Mechrevo.WpfP0.Services.WpfBackend.ClearPl4UnitOverride();
                }
            }
        }
        finally
        {
            _syncingPl4Unit = false;
        }
        UpdatePl4SavedHint();
        // 30 系 NUC/UMI 是固定基础 TGP，只能调 Dynamic Boost；基础 TGP 行直接隐藏。
        bool fixedBaseTgp = hwForRows != null
            && (hwForRows.IsNucUmiFamily)
            && hwForRows.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen30;
        bool tgpAdjustable = hwForRows != null
            && (hwForRows.GpuTgpAdjustable || hwForRows.IsNucUmiFamily);
        GpuTgpRow.Visibility = (apuOrNoDgpu || fixedBaseTgp || intelXingyaoMsr || !tgpAdjustable)
            ? Visibility.Collapsed : Visibility.Visible;
        FanCard.Visibility = WpfBackend.ShowFanCard
            ? Visibility.Visible : Visibility.Collapsed;
        StapmTimeRow.Visibility = (smuPowerRows && !wujieApu && PawnIO.CpuInfo.IsAMD) ? Visibility.Visible : Visibility.Collapsed;
        SmuSlowLimitRow.Visibility = (smuPowerRows && !wujieApu && PawnIO.CpuInfo.IsAMD) ? Visibility.Visible : Visibility.Collapsed;
        SmuSlowTimeRow.Visibility = smuPowerRows && !wujieApu ? Visibility.Visible : Visibility.Collapsed;
        SmuFastTimeRow.Visibility = Visibility.Collapsed;
        // PL4 行的显示已由 FeatureVisibility.Pl4Row 一次判完，这里不再补判。
        DbSlider.IsEnabled = DbSwitch.IsChecked == true;
        DbSlider.IsHitTestVisible = DbSlider.IsEnabled;
        DbSlider.Opacity = DbSlider.IsEnabled ? 1.0 : 0.45;
        _cleanUiSignature = BuildUiSignature();
    
        }
        finally
        {
            _loadingUi = false;
        }
}

    private void LoadLiveHardware()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        if (hw == null)
        {
            return;
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.Pl1 > 0) SetSlider(Pl1Slider, Pl1Text, L_Mechrevo.WpfP0.Services.WpfBackend.Pl1);
        if (L_Mechrevo.WpfP0.Services.WpfBackend.Pl2 > 0) SetSlider(Pl2Slider, Pl2Text, L_Mechrevo.WpfP0.Services.WpfBackend.Pl2);
        if (L_Mechrevo.WpfP0.Services.WpfBackend.Pl4 > 0) SetSlider(Pl4Slider, Pl4Text, L_Mechrevo.WpfP0.Services.WpfBackend.Pl4);
        if (L_Mechrevo.WpfP0.Services.WpfBackend.TccTarget > 0) SetSlider(TccSlider, TccText, L_Mechrevo.WpfP0.Services.WpfBackend.TccTarget);
        TccSwitch.IsChecked = L_Mechrevo.WpfP0.Services.WpfBackend.TccSwitch;
        if (L_Mechrevo.WpfP0.Services.WpfBackend.GpuTgp > 0) SetSlider(GpuTgpSlider, GpuTgpText, L_Mechrevo.WpfP0.Services.WpfBackend.GpuTgp);
        if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda && NvmlHelper.TryGetPowerLimitBounds(out _, out _, out int nvmlCurrent) && nvmlCurrent > 0)
        {
            SetSlider(GpuPowerLimitSlider, GpuPowerLimitText, nvmlCurrent);
        }
        DbSwitch.IsChecked = L_Mechrevo.WpfP0.Services.WpfBackend.GpuDbSwitch;
        if (L_Mechrevo.WpfP0.Services.WpfBackend.GpuDb > 0) SetSlider(DbSlider, DbText, L_Mechrevo.WpfP0.Services.WpfBackend.GpuDb);
        FanSensitivitySwitch.IsChecked = L_Mechrevo.WpfP0.Services.WpfBackend.FanSwitchSpeedEnabled;
        if (L_Mechrevo.WpfP0.Services.WpfBackend.FanSwitchSpeed > 0) SetSlider(FanDelaySlider, FanDelayText, L_Mechrevo.WpfP0.Services.WpfBackend.FanSwitchSpeed);
        GpuOcSwitch.IsChecked = L_Mechrevo.WpfP0.Services.WpfBackend.HwGpuOverclockEnabled;
        SetSlider(CoreOffsetSlider, CoreOffsetText, L_Mechrevo.WpfP0.Services.WpfBackend.EffectiveGpuCoreClockOffset);
        SetSlider(MemoryOffsetSlider, MemoryOffsetText, L_Mechrevo.WpfP0.Services.WpfBackend.EffectiveGpuMemoryClockOffset);
        DbSlider.IsEnabled = DbSwitch.IsChecked == true;
        ApplyTccEnabledState();
        FanSensitivitySwitch_Changed(FanSensitivitySwitch, new RoutedEventArgs());
        CoreOffsetSlider.IsEnabled = GpuOcSwitch.IsChecked == true;
        MemoryOffsetSlider.IsEnabled = GpuOcSwitch.IsChecked == true;
    }

    private void LoadPowerPlans(string? selectedGuid)
    {
        _suppressPlanApply = true;
        try
        {
            PowerPlanCombo.Items.Clear();
            PowerPlanCombo.Items.Add(new ComboBoxItem { Content = WpfStrings.CustomModeWindow_Content_4, Tag = "" });
            foreach ((string guid, string name) in L_Mechrevo.WpfP0.Services.WpfBackend.WinPowerPlanPlans())
            {
                PowerPlanCombo.Items.Add(new ComboBoxItem { Content = name, Tag = guid });
            }
            int index = 0;
            if (!string.IsNullOrWhiteSpace(selectedGuid))
            {
                for (int i = 1; i < PowerPlanCombo.Items.Count; i++)
                {
                    if (PowerPlanCombo.Items[i] is ComboBoxItem item && string.Equals(item.Tag as string, selectedGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        index = i;
                        break;
                    }
                }
            }
            PowerPlanCombo.SelectedIndex = index;
        }
        finally
        {
            _suppressPlanApply = false;
        }
    }

    private void PowerPlan_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPlanApply || _current == null)
        {
            return;
        }
        if (PowerPlanCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        if (item.Tag is not string guid)
        {
            return;
        }
        if (string.IsNullOrWhiteSpace(guid))
        {
            // 「不改变」也是有效选择：必须把已保存的计划清掉并落盘，
            // 否则切回该档时还会套用之前固定过的电源计划。
            bool hadPlan = _settings.PowerPlanGuid != null;
            _settings = _settings with { PowerPlanGuid = null };
            if (hadPlan)
            {
                // 只写这一个字段：界面里其它尚未应用的编辑不能顺带落盘。
                MechrevoLite.Mode.ModeSettings.Save(_current.Id,
                    MechrevoLite.Mode.ModeSettings.Load(_current.Id) with { PowerPlanGuid = null });
                // 服务层缓存里的档位设置还是旧的，切档会按缓存套旧计划，这里让它重读存储。
                L_Mechrevo.WpfP0.Services.WpfBackend.ReloadPerfModes();
            }
            StatusText.Text = hadPlan
                ? WpfStrings.L("电源计划：不改变（已取消固定）", "Power plan: not changed (unpinned)")
                : WpfStrings.L("电源计划：不改变（系统计划保持不动）", "Power plan: not changed (system untouched)");
            return;
        }
        try
        {
            bool ok = L_Mechrevo.WpfP0.Services.WpfBackend.WinPowerPlanSetActive(guid);
            if (ok)
            {
                _settings = _settings with { PowerPlanGuid = guid };
                MechrevoLite.Mode.ModeSettings.Save(_current.Id, _settings);
                StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_6;
            }
            else
            {
                StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_7;
                LoadPowerPlans(_settings.PowerPlanGuid);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_8 + ex.Message;
        }
    }

    private void ApplyPowerWallVisuals()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        if (hw == null || (!L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu))
        {
            Pl1Label.Text = WpfStrings.CustomModeWindow_xaml_Text_9;
            Pl2Label.Text = WpfStrings.CustomModeWindow_xaml_Text_10;
            TccLabel.Text = WpfStrings.CustomModeWindow_xaml_Text_11;
            return;
        }
        bool pl1Unset = L_Mechrevo.WpfP0.Services.WpfBackend.BaolongdaPl1Unset;
        bool pl2Unset = L_Mechrevo.WpfP0.Services.WpfBackend.BaolongdaPl2Unset;
        bool tccUnset = L_Mechrevo.WpfP0.Services.WpfBackend.BaolongdaTempWallUnset;
        bool smu = MechrevoLite.Mode.PerfModeCapabilities.UsesSmuForCustomPower(
            L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda,
            hw.IsBaolongda30Series,
            L_Mechrevo.WpfP0.Services.WpfBackend.SmuReady(),
            L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu);
        // AMD 走 SMU 时用短名（SPL/STAPM、fPPT），与 ApplyCpuPowerLabels 保持一致；
        // Intel 30 系仍用原来的 SMU 长名，避免把 AMD 术语套到 Intel 上。
        bool amdSmu = L_Mechrevo.WpfP0.Services.WpfBackend.IsAmdCpu() || L_Mechrevo.WpfP0.Services.WpfBackend.UsesAmdPowerFields();
        string pl1Base = smu ? (amdSmu ? "SPL" : MechrevoLite.Properties.Strings.SmuStapmLimitLabel) : WpfStrings.CustomPowerPl1Label;
        string pl2Base = smu ? (amdSmu ? "fPPT" : MechrevoLite.Properties.Strings.SmuFastLimitLabel) : WpfStrings.CustomPowerPl2Label;
        Pl1Label.Text = pl1Base + (pl1Unset ? UnsetMark : "");
        Pl2Label.Text = pl2Base + (pl2Unset ? UnsetMark : "");
        TccLabel.Text = WpfStrings.CustomModeWindow_xaml_Text_11 + (tccUnset ? UnsetMark : "");
        Pl1Label.ToolTip = pl1Unset ? PowerWallUnsetHint : null;
        Pl2Label.ToolTip = pl2Unset ? PowerWallUnsetHint : null;
        TccLabel.ToolTip = tccUnset ? PowerWallUnsetHint : null;
        if (_current?.IsCustom == true && _settings.IsUntouched)
        {
            Pl1Slider.Value = Pl1Slider.Minimum;
            Pl2Slider.Value = Pl2Slider.Minimum;
            TccSwitch.IsChecked = false;
            TccSlider.Value = TccSlider.Minimum;
            GpuOcSwitch.IsChecked = false;
            CoreOffsetSlider.Value = 0;
            MemoryOffsetSlider.Value = 0;
        }
    }

    private void RefreshGpuPowerLimit(int? savedWatts)
    {
        int minW = 0;
        int maxW = 0;
        int currentW = 0;
        bool visible = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram?.UsesBaolongda == true
            && NvmlHelper.TryGetPowerLimitBounds(out minW, out maxW, out currentW)
            && maxW > minW;
        GpuPowerLimitRow.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
        {
            return;
        }
        GpuPowerLimitSlider.Minimum = minW;
        GpuPowerLimitSlider.Maximum = maxW;
        int value = savedWatts is >= 0 && savedWatts <= maxW && savedWatts >= minW ? savedWatts.Value : currentW;
        SetSlider(GpuPowerLimitSlider, GpuPowerLimitText, value);
    }

    private static void SetSliderRange(System.Windows.Controls.Slider slider, int min, int max)
    {
        if (min >= 0 && max > min)
        {
            slider.Minimum = min;
            slider.Maximum = max;
        }
    }

    private static bool IsGcuTongfangMachine()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        return hw != null
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily
            && L_Mechrevo.WpfP0.Services.WpfBackend.IsGcuServiceInstalled;
    }

    private static bool IsGcuTongfangIntel()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        return IsGcuTongfangMachine()
            && L_Mechrevo.WpfP0.Services.WpfBackend.IsIntelCpu()
            && !L_Mechrevo.WpfP0.Services.WpfBackend.IsXingyaoPlatform;
    }

    private void ApplyHardwareControlLimits()
    {
        var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
        if (hw == null)
        {
            return;
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu)
        {
            Pl1Slider.Minimum = L_Mechrevo.WpfP0.Services.WpfBackend.SmuLimits().PlMin;
            Pl1Slider.Maximum = L_Mechrevo.WpfP0.Services.WpfBackend.SmuLimits().PlMax;
            Pl2Slider.Minimum = L_Mechrevo.WpfP0.Services.WpfBackend.SmuLimits().PlMin;
            Pl2Slider.Maximum = L_Mechrevo.WpfP0.Services.WpfBackend.SmuLimits().PlMax;
            TccSlider.Minimum = L_Mechrevo.WpfP0.Services.WpfBackend.SmuLimits().TccMin;
            TccSlider.Maximum = L_Mechrevo.WpfP0.Services.WpfBackend.SmuLimits().TccMax;
        }
        else
        {
            SetSliderRange(Pl1Slider, L_Mechrevo.WpfP0.Services.WpfBackend.Pl1Minimum, L_Mechrevo.WpfP0.Services.WpfBackend.Pl1Maximum);
            SetSliderRange(Pl2Slider, L_Mechrevo.WpfP0.Services.WpfBackend.Pl2Minimum, L_Mechrevo.WpfP0.Services.WpfBackend.Pl2Maximum);
        if (L_Mechrevo.WpfP0.Services.WpfBackend.LocalPowerConfig()
            && L_Mechrevo.WpfP0.Services.WpfBackend.TryReadTurboPl1Pl2(out int turboPl1, out int turboPl2))
            {
                // OpenRevo：默认上限 = 工厂 Turbo PL + 25W。
                if (turboPl1 > 0)
                {
                    SetSliderRange(Pl1Slider, 15, turboPl1 + 25);
                    Pl1Slider.Value = Math.Clamp(Pl1Slider.Value, 15, turboPl1 + 25);
                }
                if (turboPl2 > 0)
                {
                    SetSliderRange(Pl2Slider, 15, turboPl2 + 25);
                    Pl2Slider.Value = Math.Clamp(Pl2Slider.Value, 15, turboPl2 + 25);
                }
            }
        }
        SetSliderRange(Pl4Slider, L_Mechrevo.WpfP0.Services.WpfBackend.Pl4Minimum, L_Mechrevo.WpfP0.Services.WpfBackend.Pl4Maximum);
            Logger.WriteErrorIfChanged("pl4-range", "[pl4] 自定义窗口范围核对 → " + hw.Pl4Diagnostic() + " · 滑块=" + Pl4Slider.Minimum + "…" + Pl4Slider.Maximum);
        // GCU Intel 的 PL4/fPPT 可能只回当前值、不回范围；给可调范围，避免 fPPT 被整行隐藏。
        if (IsGcuTongfangMachine() && (L_Mechrevo.WpfP0.Services.WpfBackend.Pl4Minimum < 0 || L_Mechrevo.WpfP0.Services.WpfBackend.Pl4Maximum <= L_Mechrevo.WpfP0.Services.WpfBackend.Pl4Minimum))
        {
            SetSliderRange(Pl4Slider, 5, 300);
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TryRead(out bool pl4DoubleUnit))
        {
            _pl4Unit = pl4DoubleUnit ? 2 : 1;
            // 寄存器绝对上限 255×单位；界面默认上限按工厂 Turbo PL4 + 50W，和 OpenRevo 一致。
            int pl4Unit = pl4DoubleUnit ? 2 : 1;
            int pl4AbsMax = 255 * pl4Unit;
            int pl4DefaultMax = pl4AbsMax;
            if (L_Mechrevo.WpfP0.Services.WpfBackend.TryReadTurboPl4(out byte turboPl4Raw))
            {
                int turboPl4 = turboPl4Raw * pl4Unit;
                if (turboPl4 > 0)
                {
                    pl4DefaultMax = Math.Min(turboPl4 + 50, pl4AbsMax);
                }
            }
            SetSliderRange(Pl4Slider, 5, pl4DefaultMax);
            Pl4Slider.Value = Math.Clamp(Pl4Slider.Value, 5, pl4DefaultMax);
        }
        SetSliderRange(TccSlider, L_Mechrevo.WpfP0.Services.WpfBackend.TccMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.TccMaximum);
        SetSliderRange(GpuTgpSlider, L_Mechrevo.WpfP0.Services.WpfBackend.GpuTgpMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.GpuTgpMaximum);
        SetSliderRange(DbSlider, L_Mechrevo.WpfP0.Services.WpfBackend.GpuDbMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.GpuDbMaximum);
        if (L_Mechrevo.WpfP0.Services.WpfBackend.LocalPowerConfig() && L_Mechrevo.WpfP0.Services.WpfBackend.TryGetGpuTgpRange(hw, out var gpuCaps))
        {
            SetSliderRange(GpuTgpSlider, gpuCaps.FloorWatts, gpuCaps.BaseMaxWatts);
            GpuTgpSlider.Value = Math.Clamp(GpuTgpSlider.Value, gpuCaps.FloorWatts, gpuCaps.BaseMaxWatts);
            SetSliderRange(DbSlider, 0, gpuCaps.DbMaxWatts);
            DbSlider.Value = Math.Clamp(DbSlider.Value, 0, gpuCaps.DbMaxWatts);
        }
        SetSliderRange(FanDelaySlider, L_Mechrevo.WpfP0.Services.WpfBackend.FanSwitchSpeedMinimum, Math.Min(L_Mechrevo.WpfP0.Services.WpfBackend.FanSwitchSpeedMaximum, 12700));
        bool nucDirectUi = (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily)
            && !L_Mechrevo.WpfP0.Services.WpfBackend.LocalPowerConfig();
        bool intelXingyaoMsr = L_Mechrevo.WpfP0.Services.WpfBackend.IsIntelCpu()
            && L_Mechrevo.WpfP0.Services.WpfBackend.IsXingyaoPlatform
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily
            && !L_Mechrevo.WpfP0.Services.WpfBackend.IsGcuServiceInstalled;
        if (intelXingyaoMsr)
        {
            // 358H 实测可接受上限 100W；PL2 也不超过 100W。
            SetSliderRange(Pl1Slider, 5, 100);
            SetSliderRange(Pl2Slider, 5, 100);
        }
        if (nucDirectUi)
        {
            // NUC/UMI 也优先用设备/显卡物理范围，能力位缺失时才回退固定范围。
            SetSliderRange(Pl1Slider, L_Mechrevo.WpfP0.Services.WpfBackend.Pl1Minimum, L_Mechrevo.WpfP0.Services.WpfBackend.Pl1Maximum);
            SetSliderRange(Pl2Slider, L_Mechrevo.WpfP0.Services.WpfBackend.Pl2Minimum, L_Mechrevo.WpfP0.Services.WpfBackend.Pl2Maximum);
            SetSliderRange(Pl4Slider, L_Mechrevo.WpfP0.Services.WpfBackend.Pl4Minimum, L_Mechrevo.WpfP0.Services.WpfBackend.Pl4Maximum);
            Logger.WriteErrorIfChanged("pl4-range", "[pl4] 自定义窗口范围核对 → " + hw.Pl4Diagnostic() + " · 滑块=" + Pl4Slider.Minimum + "…" + Pl4Slider.Maximum);
            SetSliderRange(TccSlider, L_Mechrevo.WpfP0.Services.WpfBackend.TccMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.TccMaximum);
            SetSliderRange(GpuTgpSlider, L_Mechrevo.WpfP0.Services.WpfBackend.GpuTgpMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.GpuTgpMaximum);
            SetSliderRange(DbSlider, L_Mechrevo.WpfP0.Services.WpfBackend.GpuDbMinimum, L_Mechrevo.WpfP0.Services.WpfBackend.GpuDbMaximum);
            SetSliderRange(FanDelaySlider, L_Mechrevo.WpfP0.Services.WpfBackend.FanSwitchSpeedMinimum, Math.Min(L_Mechrevo.WpfP0.Services.WpfBackend.FanSwitchSpeedMaximum, 12700));
            if (L_Mechrevo.WpfP0.Services.WpfBackend.TryGetGpuTgpRange(hw, out var nucGpuCaps))
            {
                SetSliderRange(GpuTgpSlider, nucGpuCaps.FloorWatts, nucGpuCaps.BaseMaxWatts);
                SetSliderRange(DbSlider, 0, nucGpuCaps.DbMaxWatts);
            }
            if (Pl1Slider.Maximum <= Pl1Slider.Minimum) SetSliderRange(Pl1Slider, 5, 200);
            if (Pl2Slider.Maximum <= Pl2Slider.Minimum) SetSliderRange(Pl2Slider, 5, 250);
            if (Pl4Slider.Maximum <= Pl4Slider.Minimum) SetSliderRange(Pl4Slider, 5, 250);
            if (TccSlider.Maximum <= TccSlider.Minimum) SetSliderRange(TccSlider, 75, 100);
            if (GpuTgpSlider.Maximum <= GpuTgpSlider.Minimum) SetSliderRange(GpuTgpSlider, 60, 175);
            if (DbSlider.Maximum <= DbSlider.Minimum) SetSliderRange(DbSlider, 0, 30);
            if (FanDelaySlider.Maximum <= FanDelaySlider.Minimum) SetSliderRange(FanDelaySlider, 100, 10000);
        }
        // 30 系固件配置编辑器是完整参数页；能力位滞后时不能把整页做成只读。
        bool vendorProfile = _firmwareMode;
        bool ecPowerUi = L_Mechrevo.WpfP0.Services.WpfBackend.LocalPowerConfig();
        TccSwitch.IsEnabled = nucDirectUi || L_Mechrevo.WpfP0.Services.WpfBackend.TccAdjustable || vendorProfile || ecPowerUi;
        DbSwitch.IsEnabled = nucDirectUi || L_Mechrevo.WpfP0.Services.WpfBackend.GpuDynamicBoostAdjustable || vendorProfile || ecPowerUi;
        GpuTgpSlider.IsEnabled = nucDirectUi || L_Mechrevo.WpfP0.Services.WpfBackend.GpuTgpAdjustable || vendorProfile || ecPowerUi;
        // 风扇转换灵敏度（EC 1927）只对同方 EC 那套 16 点曲线表成立：其它通道没有这一位，整行不显示。
        bool fanSensitivityVisible = L_Mechrevo.WpfP0.Services.WpfBackend.IsTongfangFamily
            && L_Mechrevo.WpfP0.Services.WpfBackend.FanCurve16Supported();
        if (FanSensitivityRow != null)
        {
            FanSensitivityRow.Visibility = fanSensitivityVisible ? Visibility.Visible : Visibility.Collapsed;
        }
        FanSensitivitySwitch.IsEnabled = fanSensitivityVisible
            && (nucDirectUi || L_Mechrevo.WpfP0.Services.WpfBackend.SupportsFanSwitchSpeed || vendorProfile || ecPowerUi);
        GpuOcSwitch.IsEnabled = nucDirectUi || L_Mechrevo.WpfP0.Services.WpfBackend.SupportsGpuOverclock || vendorProfile || ecPowerUi;
        if (!L_Mechrevo.WpfP0.Services.WpfBackend.GpuTgpAdjustable && !nucDirectUi && !ecPowerUi)
        {
            GpuTgpSlider.Opacity = 0.45;
        }
        if (!L_Mechrevo.WpfP0.Services.WpfBackend.GpuDynamicBoostAdjustable && !nucDirectUi && !ecPowerUi)
        {
            DbSwitch.Opacity = 0.45;
            DbSlider.Opacity = 0.45;
        }
        else
        {
            DbSwitch.Opacity = 1.0;
            if (DbSwitch.IsChecked == true) DbSlider.Opacity = 1.0;
        }
        FanDelaySlider.Maximum = Math.Min(FanDelaySlider.Maximum, 1000);
        FanDelaySlider.Value = Math.Clamp(FanDelaySlider.Value, FanDelaySlider.Minimum, FanDelaySlider.Maximum);
    }

    /// <summary>读"处理器最大频率"输入框：空 = 不改变；0 或 400~6000 之间才算有效。</summary>
    private static int? ParseProcFreq(TextBox? box)
    {
        if (box == null)
        {
            return null;
        }
        string text = box.Text.Trim();
        if (text.Length == 0)
        {
            return null;
        }
        if (!int.TryParse(text, out int value))
        {
            return null;
        }
        if (value == 0)
        {
            return 0;
        }
        return (value >= 400 && value <= 6000) ? value : (int?)null;
    }

    private void RefreshOptions(int? current)
    {
        RefreshCombo.Items.Clear();
        RefreshCombo.Items.Add(new ComboBoxItem { Content = WpfStrings.CustomModeWindow_Content_4, Tag = "" });
        try
        {
            // 后端 HzList 优先；没有或不全时并入 Windows 当前显示设备档位。
            IEnumerable<int> rates = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram?.HzList ?? Array.Empty<int>();
            try
            {
                rates = rates.Concat(MechrevoLite.Display.ScreenNative.GetAvailableRefreshRates(null, allowCurrentDeviceFallback: true)
                    ?? Array.Empty<int>());
            }
            catch
            {
            }
            foreach (int hz in rates.Distinct().OrderByDescending(v => v))
            {
                RefreshCombo.Items.Add(new ComboBoxItem { Content = hz + "Hz", Tag = hz.ToString() });
            }
        }
        catch
        {
        }
        int selected = 0;
        for (int i = 0; i < RefreshCombo.Items.Count; i++)
        {
            if (RefreshCombo.Items[i] is ComboBoxItem item && item.Tag is string text
                && int.TryParse(text, out int hz) && hz == current)
            {
                selected = i;
                break;
            }
        }
        RefreshCombo.SelectedIndex = selected;
    }

    private static void SetSlider(Slider slider, TextBox text, int value)
    {
        value = (int)Math.Clamp(value, slider.Minimum, slider.Maximum);
        slider.Value = value;
        text.Text = value.ToString();
    }

    private static void SelectComboInt(ComboBox combo, int? value)
    {
        combo.SelectedIndex = 0;
        if (value.HasValue)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item && item.Tag is string text
                    && int.TryParse(text, out int parsed) && parsed == value.Value)
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }
    }

    private static void SelectComboBool(ComboBox combo, bool? value)
    {
        combo.SelectedIndex = 0;
        if (value.HasValue)
        {
            for (int i = 0; i < combo.Items.Count; i++)
            {
                if (combo.Items[i] is ComboBoxItem item && item.Tag is string text
                    && int.TryParse(text, out int parsed) && (parsed == 1) == value.Value)
                {
                    combo.SelectedIndex = i;
                    return;
                }
            }
        }
    }

    // 三个功耗滑块都按整数步进；这里再按四舍五入取值，保证显示值、保存值、下发值始终一致
    //（此前按截断取整，滑块落在 89.x 时会把 90 存成 89）。
    private void Pl1_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int pl1 = (int)Math.Round(e.NewValue);
        if (Pl1Text != null) Pl1Text.Text = pl1.ToString();
        // PL2 ≥ PL1：抬 PL1 时把 PL2 一起带上（只夹数值，不动滑块量程）。
        if (!_loadingUi && Pl2Slider != null && (int)Math.Round(Pl2Slider.Value) < pl1)
        {
            Pl2Slider.Value = pl1;
        }
        SyncPowerWalls("pl1");
    }

    private void Pl2_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int pl2 = (int)Math.Round(e.NewValue);
        if (Pl2Text != null) Pl2Text.Text = pl2.ToString();
        SyncPowerWalls("pl2");
    }

    private void Pl4_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Pl4Text != null) Pl4Text.Text = ((int)Math.Round(e.NewValue)).ToString();
        SyncPowerWalls("fppt");
    }

    private void RefreshPl4Readback(string prefix)
    {
        try
        {
            if (Pl4Slider == null || Pl4Text == null)
            {
                return;
            }
            if (!L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TryRead(out bool doubleUnit, out byte gateRaw)
                || !L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TryReadWatts(out int watts, out byte raw, out _))
            {
                if (!string.IsNullOrEmpty(prefix))
                {
                    Pl4UnitStatus.Text = prefix + "PL4 回读失败";
                    // 读不到就回落后端判据，不要沿用旧判据。
                    L_Mechrevo.WpfP0.Services.WpfBackend.ClearPl4UnitOverride();
                }
                return;
            }
            // 内层开关始终跟 EC 实际值一致（不写 EC），避免出现"显示与读取不一致"。
            _syncingPl4Unit = true;
            try
            {
                Pl4UnitSwitch.IsChecked = doubleUnit;
            }
            finally
            {
                _syncingPl4Unit = false;
            }
            _syncingPowerWalls = true;
            try
            {
                // EC 门控为权威，防止 GCU 回报把 Pl4Scale 改回去。
                WpfBackend.SetPl4UnitDouble(doubleUnit);
                Pl4Slider.Value = Math.Clamp(watts, (int)Pl4Slider.Minimum, (int)Pl4Slider.Maximum);
                Pl4Text.Text = ((int)Math.Round(Pl4Slider.Value)).ToString();
            }
            finally
            {
                _syncingPowerWalls = false;
            }
            Pl4UnitStatus.Text = prefix + Pl4StatusText(doubleUnit, gateRaw) + " · PL4回读=" + watts + "W";
        }
        catch
        {
        }
    }

    private static string Pl4DefaultKey()
    {
        string board = L_Mechrevo.WpfP0.Services.WpfBackend.BoardProduct();
        foreach (char ch in System.IO.Path.GetInvalidFileNameChars())
        {
            board = board.Replace(ch, '_');
        }
        return "pl4_unit_default_" + (string.IsNullOrWhiteSpace(board) ? "unknown" : board.Trim());
    }

    /// <summary>开关右侧的绿色状态：显示用户已设置的判据（没设置则不显示）。</summary>
    private void UpdatePl4SavedHint()
    {
        if (Pl4UnitSavedHint == null)
        {
            return;
        }
        if (Pl4UnitAutoApply.TryGetDesired(out bool desired))
        {
            Pl4UnitSavedHint.Text = desired ? "已设置双倍" : "已设置单倍";
            Pl4UnitSavedHint.Visibility = Visibility.Visible;
        }
        else
        {
            Pl4UnitSavedHint.Text = "";
            Pl4UnitSavedHint.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>本机 PL4 判据说明（不带裸 EC 术语，便于用户理解）。</summary>
    private static string Pl4StatusText(bool doubleUnit, byte raw)
    {
        return "本机默认为" + (doubleUnit ? "双倍" : "单倍") + " PL4 上限 · 开关开解锁双倍上限 PL4 · 开关关关闭双倍 PL4 · EC地址 0x" + raw.ToString("X2");
    }

    private void RecordPl4Default(bool defaultDouble)
    {
        string key = Pl4DefaultKey();
        if (MechrevoLite.AppConfig.Exists(key))
        {
            return;
        }
        MechrevoLite.AppConfig.Set(key, defaultDouble ? 1 : 0);
        MechrevoLite.AppConfig.Flush();
        Pl4UnitStatus.Text += " · 已记录默认=" + (defaultDouble ? "2W/LSB" : "1W/LSB");
    }

    private bool ReadPl4Default()
    {
        string key = Pl4DefaultKey();
        if (MechrevoLite.AppConfig.Exists(key))
        {
            return MechrevoLite.AppConfig.Get(key, 0) != 0;
        }
        return L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TryRead(out bool actual) && actual;
    }

    private void Pl4EditSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingUi || _syncingPl4Unit || Pl4UnitControls == null)
        {
            return;
        }
        bool open = Pl4EditSwitch.IsChecked == true;
        Pl4UnitControls.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        MechrevoLite.AppConfig.Set("pl4_edit_open", open ? 1 : 0);
        MechrevoLite.AppConfig.Flush();
        if (!open)
        {
            // 实验开关关闭：撤掉本次覆盖，判据交回后端/EC 自身。
            // 关闭外层 = 复位：清掉记录，之后不再自动下发。
            Pl4UnitAutoApply.Reset();
            UpdatePl4SavedHint();
            L_Mechrevo.WpfP0.Services.WpfBackend.ClearPl4UnitOverride();
            return;
        }
        // 首次打开：先按 EC 实际读取值显示，未拨动前不写 EC。
        if (L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TryRead(out bool ecDouble, out byte ecRaw))
        {
            _syncingPl4Unit = true;
            try
            {
                Pl4UnitSwitch.IsChecked = ecDouble;
                Pl4UnitSwitch.IsEnabled = true;
            }
            finally
            {
                _syncingPl4Unit = false;
            }
            _pl4Unit = ecDouble ? 2 : 1;
            WpfBackend.SetPl4UnitDouble(ecDouble);
            RecordPl4Default(ecDouble);
            Pl4UnitStatus.Text = Pl4StatusText(ecDouble, ecRaw);
            RefreshPl4Readback("");
        }
        else
        {
            Pl4UnitStatus.Text = "本机 EC 地址 0x0727 读取失败（判据按后端回报显示）";
        }
    }

    private void Pl4UnitDefault_Click(object sender, RoutedEventArgs e)
    {
        bool target = ReadPl4Default();
        _pl4DefaultRestoring = true;
        try
        {
            _syncingPl4Unit = true;
            try
            {
                Pl4UnitSwitch.IsChecked = target;
            }
            finally
            {
                _syncingPl4Unit = false;
            }
            Pl4UnitSwitch_Changed(Pl4UnitSwitch, new RoutedEventArgs());
        }
        finally
        {
            _pl4DefaultRestoring = false;
        }
        // 复位：清掉用户记录，之后 LM 不再自动下发。
        Pl4UnitAutoApply.Reset();
        UpdatePl4SavedHint();
        Pl4UnitStatus.Text = "已恢复本机默认（" + (target ? "双倍" : "单倍") + " PL4 上限） · 之后不再自动下发";
    }

    private void Pl4UnitSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingPl4Unit || _loadingUi || Pl4UnitSwitch == null)
        {
            return;
        }
        bool target = Pl4UnitSwitch.IsChecked == true;
        if (!L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4Supported())
        {
            _syncingPl4Unit = true;
            try
            {
                if (L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TryRead(out bool actual, out byte raw))
                {
                    Pl4UnitSwitch.IsChecked = actual;
                    Pl4UnitStatus.Text = Pl4StatusText(actual, raw) + " · 本机不可写，仅显示";
                    RefreshPl4Readback("仅预览 · ");
                }
            }
            finally
            {
                _syncingPl4Unit = false;
            }
            return;
        }
        if (!L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TrySetDouble(target, out string detail))
        {
            _syncingPl4Unit = true;
            try
            {
                if (L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TryRead(out bool actual, out byte raw))
                {
                    Pl4UnitSwitch.IsChecked = actual;
                    Pl4UnitStatus.Text = Pl4StatusText(actual, raw);
                }
            }
            finally
            {
                _syncingPl4Unit = false;
            }
            Pl4UnitStatus.Text = detail;
            return;
        }
        Pl4UnitStatus.Text = detail;
        int newUnit = target ? 2 : 1;
        if (newUnit != _pl4Unit)
        {
            int maxNew = 255 * newUnit;
            if (L_Mechrevo.WpfP0.Services.WpfBackend.TryReadTurboPl4(out byte turboRaw))
            {
                int turboPl4 = turboRaw * newUnit;
                if (turboPl4 > 0)
                {
                    maxNew = Math.Min(turboPl4 + 50, 255 * newUnit);
                }
            }
            double ratio = (double)newUnit / _pl4Unit;
            Pl4Slider.Maximum = maxNew;
            Pl4Slider.Value = Math.Clamp(Pl4Slider.Value * ratio, 5, maxNew);
            _pl4Unit = newUnit;
        }
        WpfBackend.SetPl4UnitDouble(target);
        RefreshPl4Readback(detail + " · ");
        if (!_pl4DefaultRestoring)
        {
            Pl4UnitAutoApply.Record(target);
        }
        MechrevoLite.AppConfig.Flush();
        UpdatePl4SavedHint();
    }

    /// <summary>fPPT 的下限随 sPPT 联动（下限 = sPPT + 20），由滑块自身拦住；PL1 与 PL2 各自独立。</summary>
    private int ApplyPl4Floor()
    {
        if (Pl2Slider == null || Pl4Slider == null)
        {
            return 0;
        }
        int pl2 = (int)Math.Round(Pl2Slider.Value);
        int floor = Math.Min((int)Pl4Slider.Maximum, pl2 + 20);
        if (floor > (int)Pl4Slider.Maximum)
        {
            floor = (int)Pl4Slider.Maximum;
        }
        // 只抬数值，不动滑块量程：改 Minimum 会把整条滑轨的比例一起改掉，
        // 降低 sPPT 时 fPPT 的填充反而变高，看着像反向联动。
        if ((int)Math.Round(Pl4Slider.Value) < floor)
        {
            Pl4Slider.Value = floor;
        }
        return floor;
    }

    private void SyncPowerWalls(string source)
    {
        if (_loadingUi || _syncingPowerWalls
            || Pl1Slider == null || Pl2Slider == null || Pl4Slider == null)
        {
            return;
        }
        _syncingPowerWalls = true;
        try
        {
            int pl1 = (int)Math.Round(Pl1Slider.Value);
            int pl2 = (int)Math.Round(Pl2Slider.Value);
            // PL1 ≤ PL2：sPPT 压到 SPL 以下时把 SPL 一起压低（只夹数值，不改量程）。
            if (pl1 > pl2)
            {
                pl1 = pl2;
                Pl1Slider.Value = pl1;
                if (Pl1Text != null) Pl1Text.Text = pl1.ToString();
            }
            int fppt = (int)Math.Round(Pl4Slider.Value);
            // 压低 fPPT 时反向联动：sPPT 压到 fPPT-20，sPPT 不够的话 SPL 也一起压。
            // 只在用户动 fPPT 时做，定时刷新/读回不走这条，避免自己把档位改小。
            if (source == "fppt" && fppt < pl2 + 20)
            {
                int newPl2 = Math.Max((int)Math.Round(Pl2Slider.Minimum), fppt - 20);
                if (newPl2 < pl2)
                {
                    pl2 = newPl2;
                    Pl2Slider.Value = pl2;
                    if (pl1 > pl2)
                    {
                        pl1 = pl2;
                        Pl1Slider.Value = pl1;
                    }
                }
            }
            int pl4Floor = ApplyPl4Floor();
            if (fppt < pl4Floor)
            {
                fppt = pl4Floor;
            }
            if ((int)Math.Round(Pl4Slider.Value) != fppt) Pl4Slider.Value = fppt;
            if (Pl1Text != null) Pl1Text.Text = pl1.ToString();
            if (Pl2Text != null) Pl2Text.Text = pl2.ToString();
            if (Pl4Text != null) Pl4Text.Text = fppt.ToString();
        }
        finally
        {
            _syncingPowerWalls = false;
        }
    }
    private void Tcc_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (TccText != null) TccText.Text = ((int)e.NewValue).ToString(); }
    private void Db_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (DbText != null) DbText.Text = ((int)e.NewValue).ToString(); }
    private void GpuTgp_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (GpuTgpText != null) GpuTgpText.Text = ((int)e.NewValue).ToString(); }
    private void StapmTime_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (StapmTimeText != null) StapmTimeText.Text = ((int)e.NewValue).ToString(); }
    private void SmuSlowLimit_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (SmuSlowLimitText != null) SmuSlowLimitText.Text = ((int)e.NewValue).ToString(); }
    private void SmuSlowTime_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (SmuSlowTimeText != null) SmuSlowTimeText.Text = ((int)e.NewValue).ToString(); }
    private void SmuFastTime_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (SmuFastTimeText != null) SmuFastTimeText.Text = ((int)e.NewValue).ToString(); }
    private void DbSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (DbSlider != null && DbSwitch != null)
        {
            DbSlider.IsEnabled = DbSwitch.IsChecked == true;
            DbSlider.IsHitTestVisible = DbSlider.IsEnabled;
            DbSlider.Opacity = DbSlider.IsEnabled ? 1.0 : 0.45;
        }
    }
	private void TccSwitch_Changed(object sender, RoutedEventArgs e) { ApplyTccEnabledState(); MarkDirty(); }

	/// <summary>温度墙开关关掉时滑块跟着置灰（只设 IsEnabled 在自定义样式上不加透明度，看着还是可拖）。</summary>
	private void ApplyTccEnabledState()
	{
		if (TccSlider == null || TccSwitch == null)
		{
			return;
		}

		bool on = TccSwitch.IsChecked == true;
		TccSlider.IsEnabled = on;
		TccSlider.IsHitTestVisible = on;
		TccSlider.Opacity = on ? 1.0 : 0.4;
	}
    private void GpuOcSwitch_Changed(object sender, RoutedEventArgs e) { bool on = GpuOcSwitch?.IsChecked == true; if (CoreOffsetSlider != null) CoreOffsetSlider.IsEnabled = on; if (MemoryOffsetSlider != null) MemoryOffsetSlider.IsEnabled = on; MarkDirty(); }
    private void GpuPowerLimit_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (GpuPowerLimitText != null) GpuPowerLimitText.Text = ((int)e.NewValue).ToString(); }
    private void FanDelay_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (FanDelayText != null) FanDelayText.Text = ((int)e.NewValue).ToString(); }
    private void FanSensitivitySwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (FanDelaySlider == null || FanSensitivitySwitch == null)
        {
            return;
        }
        bool on = FanSensitivitySwitch.IsChecked == true;
        FanDelaySlider.IsEnabled = on;
        FanDelaySlider.IsHitTestVisible = on;
        FanDelaySlider.Opacity = on ? 1.0 : 0.4;
        if (FanDelayText != null)
        {
            FanDelayText.IsEnabled = on;
            FanDelayText.Opacity = on ? 1.0 : 0.4;
        }
    }
    private void CoreOffset_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (CoreOffsetText != null) CoreOffsetText.Text = ((int)e.NewValue).ToString();
        UpdateGpuOcWarnings();
    }

    private void MemoryOffset_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MemoryOffsetText != null) MemoryOffsetText.Text = ((int)e.NewValue).ToString();
        UpdateGpuOcWarnings();
    }

    private void UpdateGpuOcWarnings()
    {
        if (CoreOffsetText == null || MemoryOffsetText == null)
        {
            return;
        }
        bool gen50 = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram?.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen50;
        int core = (int)Math.Round(CoreOffsetSlider.Value);
        int mem = (int)Math.Round(MemoryOffsetSlider.Value);
        int coreWarn = gen50 ? 300 : 150;
        int memWarn = gen50 ? 2000 : 1000;
        bool coreHigh = core >= coreWarn;
        bool memHigh = mem >= memWarn;
        CoreOffsetText.Foreground = coreHigh ? System.Windows.Media.Brushes.Red : null;
        if (!coreHigh)
        {
            CoreOffsetText.SetResourceReference(TextBox.ForegroundProperty, "TextBrush");
        }
        MemoryOffsetText.Foreground = memHigh ? System.Windows.Media.Brushes.Red : null;
        if (!memHigh)
        {
            MemoryOffsetText.SetResourceReference(TextBox.ForegroundProperty, "TextBrush");
        }
        CoreOffsetText.ToolTip = coreHigh ? $"核心偏移 {core} MHz 已超过安全提示线 {coreWarn} MHz，可能损坏硬件" : null;
        MemoryOffsetText.ToolTip = memHigh ? $"显存偏移 {mem} MHz 已超过安全提示线 {memWarn} MHz，可能损坏硬件" : null;
    }

    private async Task ApplyEcExperimentalCustomAsync()
    {
        ApplyButton.IsEnabled = false;
        try
        {
            int pl1 = (int)Math.Round(Pl1Slider.Value);
            int pl2 = (int)Math.Round(Pl2Slider.Value);
            int pl4 = (int)Math.Round(Pl4Slider.Value);
            int? tcc = TccSwitch.IsChecked == true ? (int)TccSlider.Value : null;
            MechrevoLite.Mode.PerfModeSettings edited = _settings with
            {
                Pl1 = pl1,
                Pl2 = pl2,
                Pl4 = pl4,
                TccOn = TccSwitch.IsChecked == true,
                TccTarget = (int)TccSlider.Value,
                GpuDynamicBoostOn = DbSwitch.IsChecked == true,
                GpuDynamicBoost = (int)DbSlider.Value,
                GpuTgp = (int)GpuTgpSlider.Value,
                GpuOverclockOn = GpuOcSwitch.IsChecked == true,
                GpuCoreOffset = (int)CoreOffsetSlider.Value,
                GpuMemoryOffset = (int)MemoryOffsetSlider.Value,
                StapmTimeSeconds = StapmTimeRow.Visibility == Visibility.Visible ? (int)StapmTimeSlider.Value : (int?)null,
                SmuSlowLimit = SmuSlowLimitRow.Visibility == Visibility.Visible ? (int)SmuSlowLimitSlider.Value : (int?)null,
                SmuSlowTimeSeconds = SmuSlowTimeRow.Visibility == Visibility.Visible ? (int)SmuSlowTimeSlider.Value : (int?)null,
                SmuFastTimeSeconds = SmuFastTimeRow.Visibility == Visibility.Visible ? (int)SmuFastTimeSlider.Value : (int?)null,
                FanSwitchSpeedOn = FanSensitivitySwitch.IsChecked == true,
                FanSwitchSpeedMs = (int)FanDelaySlider.Value,
                WindowsPowerMode = PowerModeCombo.SelectedItem is ComboBoxItem pm && pm.Tag is string pmText && int.TryParse(pmText, out int pmValue) ? pmValue : (int?)null,
                PowerPlanGuid = PowerPlanCombo.SelectedItem is ComboBoxItem plan && plan.Tag is string planTag && !string.IsNullOrWhiteSpace(planTag) ? planTag : null,
                CpuBoost = CpuBoostCombo.SelectedItem is ComboBoxItem cb && cb.Tag is string cbText && int.TryParse(cbText, out int cbValue) ? cbValue : (int?)null,
                FanBoost = null, // 强冷不再随自定义配置保存（只有快捷开关一个入口）
                RefreshHz = RefreshCombo.SelectedItem is ComboBoxItem rr && rr.Tag is string rrText && int.TryParse(rrText, out int rrValue) ? rrValue : (int?)null,
                // 处理器最大频率：留空 = 不改变（null），0 = 不限制；超出合理范围直接丢弃，避免把 1MHz 这种值写进去。
                ProcessorMaxFreqAc = ParseProcFreq(ProcFreqAcBox),
                ProcessorMaxFreqDc = ParseProcFreq(ProcFreqDcBox)
            };
            if (edited.GpuOverclockOn == true)
            {
                if ((edited.GpuCoreOffset ?? 0) == 0)
                {
                    edited = edited with { GpuCoreOffset = 105 };
                    CoreOffsetSlider.Value = 105;
                }
                if ((edited.GpuMemoryOffset ?? 0) == 0)
                {
                    edited = edited with { GpuMemoryOffset = 500 };
                    MemoryOffsetSlider.Value = 500;
                }
            }
            if (_current?.Id != null)
            {
                MechrevoLite.Mode.ModeSettings.Save(_current.Id, edited);
            }
            int pl4ForEc = pl4;
            if (L_Mechrevo.WpfP0.Services.WpfBackend.EcPl4TryRead(out bool pl4Double) && pl4Double)
            {
                pl4ForEc = Math.Max(0, pl4 / 2);
            }
            // 先落模式字节，再写自定义门控和 trigger，避免门控被后续模式写入清掉。
            L_Mechrevo.WpfP0.Services.WpfBackend.TrySetCustomModeGate();
            bool cpuOk = L_Mechrevo.WpfP0.Services.NucPerfApplyService.ApplyCpuCustom(
                pl1, pl2, pl4ForEc, tcc, out string detail);
        if (cpuOk)
        {
            L_Mechrevo.WpfP0.Services.PowerWallRestore.Save(pl1, pl2, pl4);
        }
            L_Mechrevo.WpfP0.Services.WpfBackend.GcuTryApplyMode(3, out string customModeDetail);
            detail += " · " + customModeDetail;
            // 不显示的项：不下发、也不参与成功/失败判定。
            bool gpuPowerOk = true;
            string gpuPowerDetail = "未显示（未下发）";
            if (GpuTgpRow.IsVisible
                && L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram is { } powerHw && edited.GpuTgp is int tgp && tgp > 0)
            {
            gpuPowerOk = L_Mechrevo.WpfP0.Services.WpfBackend.EcGpuPowerTryApply(
                tgp, edited.GpuDynamicBoost ?? 25,
                edited.GpuDynamicBoostOn == true, out gpuPowerDetail);
            }
            bool gpuOk = true;
            bool ocVisible = CoreOffsetSlider.IsVisible || GpuOcSwitch.IsVisible;
            if (!ocVisible)
            {
                // 超频项没显示 ⇒ 不下发、不检查（原来会因"直写初始化失败"把整体判成部分失败）。
                detail += " · GPU超频=未显示";
            }
            else if (L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram is not { } ocHw)
            {
                gpuOk = false;
            }
            else if (!ocHw.EnsureDirectGpuOverclock())
            {
                gpuOk = false;
                detail += " · GPU超频直写初始化失败";
            }
            else
            {
                if (edited.GpuOverclockOn == true)
                {
                    ocHw.TrySetDirectGpuOverclockField("GpuCoreClockOffsetOC", edited.GpuCoreOffset ?? 0);
                    ocHw.TrySetDirectGpuOverclockField("GpuMemoryClockOffsetOC", edited.GpuMemoryOffset ?? 0);
                    gpuOk = ocHw.TrySetDirectGpuOverclockField("OverClockingSwitch", 1);
                }
                else
                {
                    gpuOk = ocHw.TrySetDirectGpuOverclockField("OverClockingSwitch", 0);
                }
            }
            bool fanOk = true;
            string fanDetail = "未启用曲线";
            // 灵敏度是独立项：即使风扇曲线关闭，也要把 FanRamp(1927) 写进去。
            bool ramp = true;
            string rampDetail = "";
            if (FanDelaySlider.IsVisible)
            {
                ramp = L_Mechrevo.WpfP0.Services.NucPerfApplyService.ApplyFanRamp(
                    edited.FanSwitchSpeedOn == true, edited.FanSwitchSpeedMs ?? 300, out rampDetail);
                fanOk = fanOk && ramp;
                fanDetail += " · " + rampDetail;
            }
            if (FanCurveButton.IsVisible && edited.FanCurveOn != false
                && edited.CpuFanDuty is { Length: 16 } cpuFan
                && edited.GpuFanDuty is { Length: 16 } gpuFan)
            {
                bool curveOk = L_Mechrevo.WpfP0.Services.NucPerfApplyService.ApplyFanCurve(
                    cpuFan, gpuFan, out string curveDetail, out string isoDetail);
                fanOk = fanOk && curveOk;
                fanDetail += " · 曲线=" + curveDetail + " · " + isoDetail;
            }
            _settings = edited;
            _dirty = false;
            ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
            // 显卡这一组单独给一行结论：动态加速 / 超频偏移写得进去，但没有可信回读，统一标"未验证"。
            string gpuBits = "";
            if (edited.GpuDynamicBoostOn == true)
            {
                gpuBits += "动态加速 " + (edited.GpuDynamicBoost ?? 0) + " W · ";
            }
            gpuBits += edited.GpuOverclockOn == true
                ? "核心 +" + (edited.GpuCoreOffset ?? 0) + " MHz · 显存 +" + (edited.GpuMemoryOffset ?? 0) + " MHz"
                : "超频关闭";
            string gpuSummary = "显卡 " + gpuBits + " · " + (gpuOk ? "已应用（未验证）" : "未应用");
            StatusText.Text = (cpuOk && gpuOk && gpuPowerOk && fanOk ? "已应用：" : "部分未应用：")
                + detail
                + " · " + gpuSummary
                + (gpuPowerOk ? "" : " · 显卡功耗未下发")
                + (fanOk ? "" : " · 风扇曲线未写入");
            // 技术明细只进日志（界面只留结论，避免一堆地址/回读值糊在脸上）。
            Logger.WriteError("[gcu-ec] 自定义应用 cpu=" + cpuOk + " gpu=" + gpuOk + " fan=" + fanOk + " gpuPower=" + gpuPowerOk + " " + detail + " · " + gpuPowerDetail + " · " + fanDetail);
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            StatusText.Text = "EC 自定义应用失败：" + ex.GetType().Name + " " + ex.Message;
        }
        finally
        {
            ApplyButton.IsEnabled = true;
        }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null)
        {
            return;
        }
        // 这些机器的自定义功耗都不走 EC 功耗墙：
        //   · 无界 APU / 星耀 APU —— 本机 SMU
        //   · Intel 星耀       —— 本机 MSR
        //   · 宝龙达（含 30 系蛟龙）—— WMI 功能号 23
        bool vendorPowerChannel = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram != null
            && (L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsWujieSmuApu
                || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu
                || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
                || (L_Mechrevo.WpfP0.Services.WpfBackend.IsIntelCpu()
                    && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily
                    && L_Mechrevo.WpfP0.Services.WpfBackend.IsXingyaoPlatform));
        // ⭐ 非自定义档只改系统分类时，⛔ 不能走 EC 自定义参数下发那套（会把 PL 值重新写一遍固件）。
        if (!vendorPowerChannel
            && L_Mechrevo.WpfP0.Services.WpfBackend.LocalPowerConfig()
            && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected
            && (_firmwareMode || _current?.IsCustom == true))
        {
            await ApplyEcExperimentalCustomAsync();
            return;
        }
        if (L_Mechrevo.WpfP0.Services.WpfBackend.EnsurePerfModeService())
        {
            // 服务没建成时这里补建一次（启动顺序不同，可能还没建）。
        }
        MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
        if (perf == null)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_12;
            return;
        }
        ApplyButton.IsEnabled = false;
        try
        {
            // 本次应用以当前编辑内容为准；取消尚未启动的切换防抖，避免它稍后又在应用后切槽。
            _modeActivationDebounceCts?.Cancel();
            _modeSwitchSeq++;
            // 切换配置后的激活还在进行时，UpdateAsync 会因 PendingModeId 非空直接返回 null
            //（界面显示“没有返回下发结果”）。这里先等激活收尾，再执行本次应用。
            if (!await perf.WaitForActivationIdleAsync(TimeSpan.FromSeconds(8)))
            {
                StatusText.Text = WpfStrings.L("配置仍在切换，请稍后再试", "Mode switch still in progress; please retry");
                return;
            }
            int? ReadInt(ComboBox combo)
            {
                return combo.SelectedItem is ComboBoxItem item && item.Tag is string text && int.TryParse(text, out int value)
                    ? value : (int?)null;
            }
            MechrevoLite.Mode.PerfModeSettings edited = _settings with
            {
                Pl1 = (int)Math.Round(Pl1Slider.Value),
                Pl2 = (int)Math.Round(Pl2Slider.Value),
                Pl4 = (int)Math.Round(Pl4Slider.Value),
                TccOn = TccSwitch.IsChecked == true,
                TccTarget = (int)TccSlider.Value,
                GpuDynamicBoostOn = DbSwitch.IsChecked == true,
                GpuDynamicBoost = (int)DbSlider.Value,
                GpuTgp = (int)GpuTgpSlider.Value,
                StapmTimeSeconds = StapmTimeRow.Visibility == Visibility.Visible ? (int)StapmTimeSlider.Value : (int?)null,
                SmuSlowLimit = SmuSlowLimitRow.Visibility == Visibility.Visible ? (int)SmuSlowLimitSlider.Value : (int?)null,
                SmuSlowTimeSeconds = SmuSlowTimeRow.Visibility == Visibility.Visible ? (int)SmuSlowTimeSlider.Value : (int?)null,
                SmuFastTimeSeconds = SmuFastTimeRow.Visibility == Visibility.Visible ? (int)SmuFastTimeSlider.Value : (int?)null,
                FanSwitchSpeedOn = FanSensitivitySwitch.IsChecked == true,
                FanSwitchSpeedMs = (int)FanDelaySlider.Value,
                GpuOverclockOn = GpuOcSwitch.IsChecked == true,
                GpuCoreOffset = (int)CoreOffsetSlider.Value,
                GpuMemoryOffset = (int)MemoryOffsetSlider.Value,
                WindowsPowerMode = ReadInt(PowerModeCombo),
                PowerPlanGuid = PowerPlanCombo.SelectedItem is ComboBoxItem plan && plan.Tag is string planTag && !string.IsNullOrWhiteSpace(planTag) ? planTag : null,
                GpuPowerLimitW = GpuPowerLimitRow.Visibility == Visibility.Visible ? (int)GpuPowerLimitSlider.Value : (int?)null,
                CpuBoost = ReadInt(CpuBoostCombo),
                FanBoost = null, // 强冷不再随自定义配置保存（只有快捷开关一个入口）
                RefreshHz = ReadInt(RefreshCombo)
            };
            if (!_firmwareMode && _current?.IsCustom != true)
            {
                // ⭐ 2026-11-19（本机）：非自定义档下只有「系统」分类可改（走 Windows 侧、不走固件），
                //   其余卡片是置灰的 ⇒ 一律按原设置提交，⛔ 不把界面里的旧值当成用户改动写回档位。
                edited = _settings with
                {
                    WindowsPowerMode = edited.WindowsPowerMode,
                    PowerPlanGuid = edited.PowerPlanGuid,
                    CpuBoost = edited.CpuBoost,
                    RefreshHz = edited.RefreshHz
                };
            }
            if (_firmwareMode)
            {
                MechrevoLite.Mode.ModeSettings.SaveFirmwareProfile(_firmwareVisualMode, _firmwareProfileIndex, edited);
                // 30 系固件配置只写 fwXpY；不能把同一份字段写进内置档 turbo/balanced/silent，
                // 否则内置档会被改成 NeedsFirmwareSlot，后续切档走固件槽重放并失败。
                _settings = edited;
                _dirty = false;
                ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
                StatusText.Text = WpfStrings.L("配置已保存：模式 ", "Configuration saved: mode ") + _firmwareVisualMode + WpfStrings.L(" · 配置 ", " · profile ") + (_firmwareProfileIndex + 1) + WpfStrings.L("（切到该模式后生效）", " (applies after switching to this mode)");
                return;
            }
            bool nucDirect = L_Mechrevo.WpfP0.Services.WpfBackend.NucGpuModeSupported(L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram);
            if (nucDirect)
            {
                if (_current?.Id != null) MechrevoLite.Mode.ModeSettings.Save(_current.Id, edited);
                (bool ok, string detail) = L_Mechrevo.WpfP0.Services.NucPerfApplyService
                    .ApplyCustom(L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram, edited);
                _settings = MechrevoLite.Mode.ModeSettings.Load(_current.Id);
                StatusText.Text = ok
                    ? WpfStrings.L("自定义功耗墙已应用：", "Custom power limits applied: ") + detail
                    : WpfStrings.L("自定义功耗墙应用失败：", "Failed to apply custom power limits: ") + detail;
                if (ok)
                {
                    _dirty = false;
                    ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
                }
                return;
            }
            // 星耀 Intel PTL 没有 GCU 固件槽；自定义按本机 MSR 直接下发，避免
            // PerfModeService 走 FirmwareSlot 时返回空结果（界面显示“没有返回下发结果”）。
            bool xingyaoIntelMsr = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram != null
                && L_Mechrevo.WpfP0.Services.WpfBackend.IsIntelCpu()
                && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily
                && L_Mechrevo.WpfP0.Services.WpfBackend.IsXingyaoPlatform;
            if (xingyaoIntelMsr && _current?.IsCustom == true && WpfBackend.Service != null)
            {
                Dictionary<string, string> fields = new();
                if (edited.Pl1.HasValue) fields["PL1"] = edited.Pl1.Value.ToString();
                if (edited.Pl2.HasValue) fields["PL2"] = edited.Pl2.Value.ToString();
                if (edited.TccTarget.HasValue) fields["CpuTccOffset"] = edited.TccTarget.Value.ToString();
                MechrevoLite.Mode.ModeSettings.Save(_current.Id, edited);
                bool xyOk = fields.Count == 0 || await WpfBackend.Service.SetCustomDetail(fields);
                _settings = MechrevoLite.Mode.ModeSettings.Load(_current.Id);
                // Intel 星耀：PL1/PL2/温度墙走本机 MSR 直写（与 UXTU 那条路同一套寄存器），不经 EC/GCU。
                StatusText.Text = xyOk
                    ? WpfStrings.L("自定义功耗墙已应用（本机 MSR）：", "Custom power limits applied (local MSR): ") + string.Join(" ", fields.Select(kv => kv.Key + "=" + kv.Value))
                    : WpfStrings.L("自定义功耗墙应用失败（本机 MSR）：", "Failed to apply custom power limits (local MSR): ") + string.Join(" ", fields.Select(kv => kv.Key + "=" + kv.Value));
                if (xyOk)
                {
                    _dirty = false;
                    ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
                }
                Logger.WriteError("[xingyao-msr] 自定义应用 " + (xyOk ? "成功" : "失败") + "：" + string.Join(",", fields.Select(kv => kv.Key + "=" + kv.Value)));
                return;
            }
            MechrevoLite.Mode.PerfApplyOutcome? outcome = await perf.UpdateAsync(_current.Id, _ => edited, "wpf-editor");
            if (outcome == null)
            {
                // 上一次激活还没收尾时 UpdateAsync 会直接返回 null（不是失败）；等收尾后重试一次。
                if (await perf.WaitForActivationIdleAsync(TimeSpan.FromSeconds(5)))
                {
                    outcome = await perf.UpdateAsync(_current.Id, _ => edited, "wpf-editor");
                }
            }
            if (outcome == null)
            {
                // 仍然拿不到 ⇒ 直接按当前配置激活一次（自定义档应用就是激活本身）。
                outcome = await perf.ActivateAsync(_current.Id, "wpf-editor", forceParameters: true);
            }
            if (outcome == null)
            {
                StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_13;
                return;
            }
            _settings = MechrevoLite.Mode.ModeSettings.Load(_current.Id);
            bool amd = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram?.UsesAmdPowerFields == true;
            string summary = MechrevoLite.Mode.PerfModeText.Summary(outcome);
            string failure = outcome.AnyFailed
                ? WpfStrings.CustomFailedSuffix + MechrevoLite.Mode.PerfModeText.FailedItems(outcome, amd)
                : "";
            string stale = MechrevoLite.Mode.PerfModeText.StaleNote(outcome);
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_14 + ModeName(_current) + " · " + summary + failure + stale;
            if (!outcome.AnyFailed)
            {
                _dirty = false;
                ApplyButton.Content = WpfStrings.CpuTuningWindow_xaml_Content;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_6 + ex.Message;
        }
        finally
        {
            ApplyButton.IsEnabled = true;
            if (!_dirty)
            {
                _cleanUiSignature = BuildUiSignature();
            }
        }
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null)
        {
            return;
        }
        if (ShowDialogMessage(WpfStrings.CustomModeWindow_xaml_MessageBoxShowthis, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        MechrevoLite.Mode.ModeSettings.Reset(_current.Id);
        _settings = MechrevoLite.Mode.ModeSettings.Load(_current.Id);
        LoadSettingsToUi(_settings);
        StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_15 + ModeName(_current);
    }

    private async void New_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string? seedFrom = null;
            MechrevoLite.Mode.PerfModeService? perf = MechrevoLite.Mode.PerfModeService.Instance;
            MechrevoLite.Mode.PerfModeDefinition? mode = perf?.AddCustom(seedFrom)
                ?? MechrevoLite.Mode.ModeSettings.AddCustom(seedFrom);
            if (mode == null)
            {
                StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_16;
                return;
            }
            bool gcuMachine = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram != null
                && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda
                && !L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsSmuCustomApu;
            if (gcuMachine)
            {
                MechrevoLite.Mode.ModeSettings.Save(mode.Id, new MechrevoLite.Mode.PerfModeSettings
                {
                    Pl1 = 65,
                    Pl2 = 65,
                    Pl4 = 100,
                    TccOn = false,
                    TccTarget = 95,
                    GpuTgp = 115,
                    GpuDynamicBoostOn = true,
                    GpuDynamicBoost = 25,
                    FanSwitchSpeedOn = false,
                    FanSwitchSpeedMs = 300,
                    GpuOverclockOn = false,
                    GpuCoreOffset = 0,
                    GpuMemoryOffset = 0,
                    CpuFanDuty = FanCurveDefaultView.CpuDuties.ToArray(),
                    GpuFanDuty = FanCurveDefaultView.GpuDuties.ToArray()
                });
            }
            LoadModes(mode.Id);
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_17 + ModeName(mode);
            if (perf != null)
            {
                await perf.ActivateAsync(mode.Id, "wpf-editor-new", forceParameters: true);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_18 + ex.Message;
        }
    }

    /// <summary>宽屏内嵌时 this 从未 Show；不能把它直接当 Owner。</summary>
    private Window? DialogOwner()
    {
        if (IsVisible)
        {
            return this;
        }
        if (Application.Current != null)
        {
            foreach (Window window in Application.Current.Windows)
            {
                if (!ReferenceEquals(window, this) && window.IsVisible)
                {
                    return window;
                }
            }
        }
        return null;
    }

    private MessageBoxResult ShowDialogMessage(string text, MessageBoxButton buttons, MessageBoxImage image)
    {
        Window? owner = DialogOwner();
        return owner == null
            ? MessageBox.Show(text, "L-Mechrevo", buttons, image)
            : MessageBox.Show(owner, text, "L-Mechrevo", buttons, image);
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null)
        {
            return;
        }
        TextPromptWindow prompt = new(WpfStrings.CustomRenameTitle, WpfStrings.CustomRenamePrompt, ModeName(_current));
        Window? promptOwner = DialogOwner();
        if (promptOwner != null)
        {
            prompt.Owner = promptOwner;
        }
        if (prompt.ShowDialog() == true && !string.IsNullOrWhiteSpace(prompt.Value))
        {
            MechrevoLite.Mode.ModeSettings.SaveName(_current.Id, prompt.Value.Trim());
            LoadModes(_current.Id);
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_19;
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null || !_current.IsCustom)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_20;
            return;
        }
        if (ShowDialogMessage(WpfStrings.CustomModeWindow_xaml_MessageBoxShowthis_2 + ModeName(_current) + WpfStrings.CustomDeleteConfirmSuffix, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        string deletedId = _current.Id;
        System.Collections.Generic.List<MechrevoLite.Mode.PerfModeDefinition> customs =
            MechrevoLite.Mode.ModeSettings.Modes.Where(m => m.IsCustom).ToList();
        int deletedIndex = customs.FindIndex(m => string.Equals(m.Id, deletedId, StringComparison.Ordinal));
        string? previousId = deletedIndex > 0
            ? customs[deletedIndex - 1].Id
            : deletedIndex >= 0 && deletedIndex + 1 < customs.Count ? customs[deletedIndex + 1].Id : null;
        if (MechrevoLite.Mode.ModeSettings.RemoveCustom(deletedId))
        {
            bool stillExists = previousId != null
                && MechrevoLite.Mode.ModeSettings.Modes.Any(m => string.Equals(m.Id, previousId, StringComparison.Ordinal));
            if (stillExists)
            {
                LoadModes(previousId);
            }
            else
            {
                MechrevoLite.Mode.PerfModeDefinition? next = MechrevoLite.Mode.ModeSettings.Modes
                    .FirstOrDefault(m => m.IsCustom);
                LoadModes(next?.Id);
            }
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_21;
        }
        else
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_22;
        }
    }

    private void FanCurve_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var hw = L_Mechrevo.WpfP0.Services.WpfBackend.HwOrProgram;
            if (hw == null)
            {
                StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_23;
                return;
            }
            string targetId = _firmwareMode
                ? "fw" + _firmwareVisualMode + "p" + _firmwareProfileIndex
                : (_current?.Id ?? "balanced");
            FanCurveWindow fanWindow = new(targetId);
            Window? fanOwner = ResolveDialogOwner();
            if (fanOwner != null)
            {
                fanWindow.Owner = fanOwner;
            }
            fanWindow.Show();
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_24 + ex.Message;
        }
    }

    private Window? ResolveDialogOwner()
    {
        if (IsVisible && PresentationSource.FromVisual(this) != null)
        {
            return this;
        }
        Window? main = Application.Current?.MainWindow;
        return main != null && main.IsVisible && !ReferenceEquals(main, this) ? main : null;
    }

    private void CpuTuning_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CpuTuningWindow tuningWindow = new();
            Window? tuningOwner = ResolveDialogOwner();
            if (tuningOwner != null)
            {
                tuningWindow.Owner = tuningOwner;
            }
            tuningWindow.Show();
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CustomModeWindow_xaml_Text_25 + ex.Message;
        }
    }
}
