using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using MechrevoLite;
using MechrevoLite.Helpers;
using Microsoft.Win32;

using L_Mechrevo.WpfP0.Resources;
using L_Mechrevo.WpfP0.Services;
namespace L_Mechrevo.WpfP0;

public partial class SettingsWindow : Window
{
    private readonly OriginalStyleWindow _owner;
    private readonly PeripheralsService _peripheralsService = new();
    private bool _peripheralRefreshScheduled;
    private bool _syncing = true;
    private bool _logoChannelSyncing;
    private (string label, int value)[] _logoChannelOptions = Array.Empty<(string, int)>();
    private bool _overlaySyncing;
    private bool _sysSnapUiRefreshing;
    private bool _isolated;

    public SettingsWindow(OriginalStyleWindow owner)
    {
        InitializeComponent();
        try
        {
			// 设置里这四张卡片都是同方模具内部的手动纠偏（检测可能不准时由用户指定）；
			// 非同方模具本身按声明支持走，不需要纠偏 ⇒ 一律不出现。
			// 声明表写死没有该通道的机型（Code 01、无界 X）连卡片都不出现：声明优先于纠偏。
			bool tongfangMold = owner.IsTongfangFamilyForSettings;

			if (!tongfangMold || WpfBackend.CpuLacksIgpuSilicon || !owner.GpuModeSwitchRowAvailable)
			{
				IgpuModeCard.Visibility = Visibility.Collapsed;
			}

			if (!tongfangMold)
			{
				KbdKindCard.Visibility = Visibility.Collapsed;
			}

			if (!tongfangMold || owner.LightbarDeclaredNone)
			{
				StripRowCard.Visibility = Visibility.Collapsed;
			}

			if (!tongfangMold || owner.LogoDeclaredNone)
			{
				LogoRowCard.Visibility = Visibility.Collapsed;
				// 通道下拉与卡片同进同出：卡片都不该出现的机型，不该留一个选了也不下发的入口。
				LogoChannelRow.Visibility = Visibility.Collapsed;
				LogoChannelHint.Visibility = Visibility.Collapsed;
			}

			string kbdKind = (MechrevoLite.AppConfig.GetString("kbd_kind_override") ?? "auto").Trim().ToLowerInvariant();
			foreach (ComboBoxItem item in KbdKindCombo.Items)
			{
				if (string.Equals(item.Tag as string, kbdKind, StringComparison.Ordinal))
				{
					KbdKindCombo.SelectedItem = item;
					break;
				}
			}

			if (KbdKindCombo.SelectedItem == null)
			{
				KbdKindCombo.SelectedIndex = 0;
			}
        }
        catch
        {
        }
        L_Mechrevo.WpfP0.Services.WindowWorkAreaPolicy.ClampOnLoaded(this);
        FontFamily = (System.Windows.Media.FontFamily)Application.Current.Resources["AppFontFamily"];
        _owner = owner;
        Owner = owner;
        _owner.BackendReady += OwnerBackendReady;
        Closed += (_, _) => _owner.BackendReady -= OwnerBackendReady;
        Closed += (_, _) => OverlayWindow.ItemMaskChanged -= OnOverlayItemMaskChanged;
        try
        {
            LoadState();
            LoadOverlayState();
        }
        catch (Exception ex)
        {
            Status(WpfStrings.SettingsLoadExceptionPrefix + ex.Message);
        }
        SourceInitialized += (_, _) =>
  {
      ApplyDarkTitleBar();
      RemoveMinMaxButtons();
  };
  Loaded += (_, _) =>
  {
      LoadCustomButtonAction();
      RefreshSysSnap();
      PositionAdjacentToOwner();
      SchedulePeripheralBatteryRefresh();
  };
    }

	private void KbdKindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_syncing || !(KbdKindCombo.SelectedItem is ComboBoxItem item))
		{
			return;
		}

		string tag = item.Tag as string ?? "auto";
		MechrevoLite.AppConfig.Set("kbd_kind_override", tag);
		// 立刻重探一次，免得用户改完还得重启才生效。
		try { WpfBackend.MarkEcKeyboardActive(); } catch { }
		Status("键盘灯类型纠偏：" + item.Content);
	}

    private void OwnerBackendReady()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                LoadState();
            }
            catch
            {
            }
        }));
    }

    /// <summary>
    /// ⭐ 外设电量：与旧版 <c>RefreshPeripheralsBattery</c> 同一时机（设置页可见后延迟 2.5s、后台读一次）。
    /// <para>⛔ 不新增定时器/高频轮询；服务内部 60s 缓存，失败或没有设备时卡片保持隐藏。</para>
    /// </summary>
    private void SchedulePeripheralBatteryRefresh()
    {
        if (_peripheralRefreshScheduled)
        {
            return;
        }
        _peripheralRefreshScheduled = true;
        _ = RefreshPeripheralBatteryAsync();
    }

    private async Task RefreshPeripheralBatteryAsync()
    {
        try
        {
            // 旧版 SettingsForm 在界面显示后 Task.Delay(2500) 再调 RefreshPeripheralsBattery，
            // 这里沿用同一延迟，避免和设置页自身的加载/主题/后端刷新抢资源。
            await Task.Delay(2500);
            if (!IsVisible)
            {
                _peripheralRefreshScheduled = false;
                return;
            }

            IReadOnlyList<PeripheralBatteryInfo> items = await _peripheralsService.GetAsync();
            ApplyPeripheralBatteries(items);
        }
        catch
        {
            // 读取失败（无蓝牙/HID 权限、无设备等）：保持卡片隐藏，⛔ 不弹错
            TryHidePeripheralCard();
        }
    }

    private void ApplyPeripheralBatteries(IReadOnlyList<PeripheralBatteryInfo> items)
    {
        try
        {
            PeripheralBatteryPanel.Children.Clear();
            if (items == null || items.Count == 0)
            {
                TryHidePeripheralCard();
                return;
            }

            foreach (PeripheralBatteryInfo item in items.Take(3))
            {
                Grid row = new() { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock name = new()
                {
                    Text = item.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                TextBlock source = new()
                {
                    Text = item.Source,
                    Style = (Style)FindResource("Hint"),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                TextBlock percent = new()
                {
                    Text = item.Percent + "%",
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(source, 1);
                Grid.SetColumn(percent, 2);
                row.Children.Add(name);
                row.Children.Add(source);
                row.Children.Add(percent);
                PeripheralBatteryPanel.Children.Add(row);
            }

            PeripheralBatteryStatus.Text = items.Count > 3 ? WpfStrings.PeripheralCountPrefix + items.Count + WpfStrings.UnitDevicesSuffix : "";
            PeripheralBatteryCard.Visibility = Visibility.Visible;
        }
        catch
        {
            TryHidePeripheralCard();
        }
    }

    private void TryHidePeripheralCard()
    {
        try
        {
            PeripheralBatteryCard.Visibility = Visibility.Collapsed;
            PeripheralBatteryStatus.Text = "";
        }
        catch
        {
        }
    }

    private void LoadOverlayState()
    {
        _overlaySyncing = true;
        try
        {
            int mode = Math.Clamp(MechrevoLite.AppConfig.Get("overlay_wpf_mode", 1), 0, 2);
            int opacity = Math.Clamp(MechrevoLite.AppConfig.Get("overlay_opacity", 72), 30, 100);
            // 默认 2 秒（与 Core 采样泵的 DefaultSampleIntervalMs 一致，改一处不够）。
        int interval = Math.Clamp(MechrevoLite.AppConfig.Get("overlay_interval_ms", 2000), 500, 10000);
            foreach (ComboBoxItem item in OverlayModeCombo.Items)
            {
                if (item.Tag as string == mode.ToString())
                {
                    OverlayModeCombo.SelectedItem = item;
                    break;
                }
            }
            OverlayOpacitySlider.Value = opacity;
            OverlayOpacityText.Text = opacity + "%";
            OverlayLockCheck.IsChecked = _owner?.WideOverlayLocked == true;
            LoadOverlayItems();
            // 点悬浮窗会改显示项目，设置这里跟着同步勾选。
            OverlayWindow.ItemMaskChanged -= OnOverlayItemMaskChanged;
            OverlayWindow.ItemMaskChanged += OnOverlayItemMaskChanged;
            foreach (ComboBoxItem item in OverlayIntervalCombo.Items)
            {
                if (item.Tag as string == interval.ToString())
                {
                    OverlayIntervalCombo.SelectedItem = item;
                    break;
                }
            }
        }
        catch
        {
        }
        finally
        {
            _overlaySyncing = false;
        }
    }

    private (int Mode, int Opacity, int Interval) OverlayValues()
    {
        int mode = 1;
        int interval = 1000;
        double opacity = 80;
        if (OverlayModeCombo?.SelectedItem is ComboBoxItem modeItem
            && modeItem.Tag is string modeText && int.TryParse(modeText, out int parsedMode))
        {
            mode = parsedMode;
        }
        if (OverlayIntervalCombo?.SelectedItem is ComboBoxItem intervalItem
            && intervalItem.Tag is string intervalText && int.TryParse(intervalText, out int parsedInterval))
        {
            interval = parsedInterval;
        }
        if (OverlayOpacitySlider != null)
        {
            opacity = OverlayOpacitySlider.Value;
        }
        return (mode, (int)Math.Round(opacity), interval);
    }

    private void ApplyOverlayValues(bool resetPosition = false)
    {
        if (_overlaySyncing || _owner == null || OverlayOpacitySlider == null)
        {
            return;
        }
        (int mode, int opacity, int interval) = OverlayValues();
        MechrevoLite.AppConfig.Set("overlay_wpf_mode", mode);
        MechrevoLite.AppConfig.Set("overlay_opacity", opacity);
        MechrevoLite.AppConfig.Set("overlay_interval_ms", interval);
        // 同一个「刷新间隔」也决定硬件采样的节奏（Core 侧会夹在安全范围里）。
        MechrevoLite.HardwareControl.SetLocalSampleInterval(interval);
        _owner.ApplyOverlayAppearance(opacity, mode, interval, resetPosition);
    }

    private void CustomTileJump_Click(object sender, RoutedEventArgs e)
    {
        MechrevoLite.AppConfig.Set("custom_tile_jump_enabled", CustomTileJumpCheck.IsChecked == true ? 1 : 0);
        MechrevoLite.AppConfig.Flush();
        Status(CustomTileJumpCheck.IsChecked == true
            ? WpfStrings.L("宽屏下点「自定义」档时会跳到自定义页", "Wide mode: clicking Custom jumps to the custom page")
            : WpfStrings.L("宽屏下点「自定义」档只切档，不跳页", "Wide mode: clicking Custom only switches mode"));
    }

    private void OverlayMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        ApplyOverlayValues();
        // 选档位等于套用该档位的预设显示项目（自定义勾选留给单独的复选框）。
        if (_overlaySyncing || _owner == null)
        {
            return;
        }
        // 档位只决定行内项目，电池开关保持用户当前勾选。
        int mask = OverlayWindow.PresetFor(OverlayValues().Mode) | (SelectedItemMask() & OverlayWindow.ItemBattery);
        MechrevoLite.AppConfig.Set("overlay_items", mask | OverlayWindow.ItemsMarker);
        ApplyItemChecks(mask);
        _owner.ApplyOverlayItems(mask);
    }

    private void LoadOverlayItems()
    {
        int mode = Math.Clamp(MechrevoLite.AppConfig.Get("overlay_wpf_mode", 1), 0, 2);
        ApplyItemChecks(OverlayWindow.ResolveSavedItems(mode));
    }

    private void ApplyItemChecks(int mask)
    {
        _overlaySyncing = true;
        try
        {
            OverlayItemCpuTemp.IsChecked = (mask & OverlayWindow.ItemCpuTemp) != 0;
            OverlayItemCpuFreq.IsChecked = (mask & OverlayWindow.ItemCpuFreq) != 0;
            OverlayItemCpuRpm.IsChecked = (mask & OverlayWindow.ItemCpuRpm) != 0;
            OverlayItemCpuDuty.IsChecked = (mask & OverlayWindow.ItemCpuDuty) != 0;
            OverlayItemCpuPower.IsChecked = (mask & OverlayWindow.ItemCpuPower) != 0;
            OverlayItemCpuUsage.IsChecked = (mask & OverlayWindow.ItemCpuUsage) != 0;
            OverlayItemCpuMemory.IsChecked = (mask & OverlayWindow.ItemCpuMemory) != 0;
            OverlayItemGpuTemp.IsChecked = (mask & OverlayWindow.ItemGpuTemp) != 0;
            OverlayItemGpuFreq.IsChecked = (mask & OverlayWindow.ItemGpuFreq) != 0;
            OverlayItemGpuRpm.IsChecked = (mask & OverlayWindow.ItemGpuRpm) != 0;
            OverlayItemGpuDuty.IsChecked = (mask & OverlayWindow.ItemGpuDuty) != 0;
            OverlayItemGpuPower.IsChecked = (mask & OverlayWindow.ItemGpuPower) != 0;
            OverlayItemGpuUsage.IsChecked = (mask & OverlayWindow.ItemGpuUsage) != 0;
            OverlayItemGpuMemory.IsChecked = (mask & OverlayWindow.ItemGpuMemory) != 0;
            OverlayItemBattery.IsChecked = (mask & OverlayWindow.ItemBattery) != 0;
        }
        catch
        {
        }
        finally
        {
            _overlaySyncing = false;
        }
    }

    private int SelectedItemMask()
    {
        int mask = 0;
        if (OverlayItemCpuTemp.IsChecked == true) mask |= OverlayWindow.ItemCpuTemp;
        if (OverlayItemCpuFreq.IsChecked == true) mask |= OverlayWindow.ItemCpuFreq;
        if (OverlayItemCpuRpm.IsChecked == true) mask |= OverlayWindow.ItemCpuRpm;
        if (OverlayItemCpuDuty.IsChecked == true) mask |= OverlayWindow.ItemCpuDuty;
        if (OverlayItemCpuPower.IsChecked == true) mask |= OverlayWindow.ItemCpuPower;
        if (OverlayItemCpuUsage.IsChecked == true) mask |= OverlayWindow.ItemCpuUsage;
        if (OverlayItemCpuMemory.IsChecked == true) mask |= OverlayWindow.ItemCpuMemory;
        if (OverlayItemGpuTemp.IsChecked == true) mask |= OverlayWindow.ItemGpuTemp;
        if (OverlayItemGpuFreq.IsChecked == true) mask |= OverlayWindow.ItemGpuFreq;
        if (OverlayItemGpuRpm.IsChecked == true) mask |= OverlayWindow.ItemGpuRpm;
        if (OverlayItemGpuDuty.IsChecked == true) mask |= OverlayWindow.ItemGpuDuty;
        if (OverlayItemGpuPower.IsChecked == true) mask |= OverlayWindow.ItemGpuPower;
        if (OverlayItemGpuUsage.IsChecked == true) mask |= OverlayWindow.ItemGpuUsage;
        if (OverlayItemGpuMemory.IsChecked == true) mask |= OverlayWindow.ItemGpuMemory;
        if (OverlayItemBattery.IsChecked == true) mask |= OverlayWindow.ItemBattery;
        return mask;
    }

    private void OverlayItem_Click(object sender, RoutedEventArgs e)
    {
        if (_overlaySyncing)
        {
            return;
        }
        int mask = SelectedItemMask();
        MechrevoLite.AppConfig.Set("overlay_items", mask | OverlayWindow.ItemsMarker);
        _owner?.ApplyOverlayItems(mask);
    }

    /// <summary>悬浮窗那边点了切换：把勾选和档位一起拉回来，避免界面与实际显示不一致。</summary>
    private void OnOverlayItemMaskChanged(int mask)
    {
        try
        {
            ApplyItemChecks(mask);
            int preset = OverlayWindow.NearestPreset(mask);
            _overlaySyncing = true;
            try
            {
                foreach (ComboBoxItem item in OverlayModeCombo.Items)
                {
                    if (string.Equals(item.Tag as string, preset.ToString(), StringComparison.Ordinal))
                    {
                        OverlayModeCombo.SelectedItem = item;
                        break;
                    }
                }
            }
            finally
            {
                _overlaySyncing = false;
            }
        }
        catch
        {
        }
    }

    private void OverlayOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayOpacityText != null)
        {
            OverlayOpacityText.Text = ((int)Math.Round(e.NewValue)) + "%";
        }
        ApplyOverlayValues();
    }

    private void OverlayInterval_Changed(object sender, SelectionChangedEventArgs e)
    {
        ApplyOverlayValues();
    }

    private void OverlayToggle_Click(object sender, RoutedEventArgs e)
    {
        _owner.ToggleOverlayFromSettings();
        Status(WpfStrings.OverlayStateToggled);
    }

    private void OverlayLock_Click(object sender, RoutedEventArgs e)
    {
        bool locked = OverlayLockCheck.IsChecked == true;
        _owner?.SetOverlayLockedFromSettings(locked);
        Status(locked ? "悬浮窗已锁定，可在托盘菜单或设置中解锁" : "悬浮窗已解锁");
    }

    private void OverlayReset_Click(object sender, RoutedEventArgs e)
    {
        ApplyOverlayValues(resetPosition: true);
        Status(WpfStrings.OverlayPositionReset);
    }

    private void LoadState()
    {
        _syncing = true;
        DarkButton.IsChecked = _owner.IsDark;
        LightButton.IsChecked = !_owner.IsDark;
        FollowSystemCheck.IsChecked = AppConfig.Is("ui_theme_follow_system");
        StartupCheck.IsChecked = Startup.IsScheduled();
        WaterCoolingCheck.IsChecked = AppConfig.Is("force_liquid_cooling_menu");
        TraySensorTooltipCheck.IsChecked = _owner.WideTraySensorEnabled;
        // 分区控光已移到「屏幕」页（亮度下面一行），这里只剩 OD/HDR/FHD 三行。
        DisplayCard.Visibility = _owner.SupportsLcdOverdrive || _owner.SupportsFhd || _owner.SupportsHdrControl
            ? Visibility.Visible
            : Visibility.Collapsed;
        // 开关和它的说明文字一起显示/隐藏，避免开关藏了提示还挂着。
        OverdriveRow.Visibility = _owner.SupportsLcdOverdrive ? Visibility.Visible : Visibility.Collapsed;
        OverdriveCheck.IsChecked = _owner.LcdOverdrive;
        HdrControlRow.Visibility = _owner.SupportsHdrControl ? Visibility.Visible : Visibility.Collapsed;
        HdrControlCheck.IsChecked = _owner.HdrControlOn;
        FhdRow.Visibility = _owner.SupportsFhd ? Visibility.Visible : Visibility.Collapsed;
        FhdButton.Content = _owner.FhdOn ? "UHD" : "FHD";
        AboutVersionText.Text = "L-Mechrevo " + L_Mechrevo.WpfP0.Services.WpfBackend.ReleaseLabel;
        CheckUpdatesCheck.IsChecked = MechrevoLite.Update.UpdateChecker.AutoCheckEnabled;

        string language = AppConfig.GetString("language") ?? "zh-CN";
        LanguageCombo.SelectedIndex = language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        string level = AppConfig.GetString("log_level") ?? "error";
        LogLevelCombo.SelectedIndex = level switch
        {
            "off" => 0,
            "all" => 2,
            _ => 1
        };
        CrashDumpUploadCheck.Content = WpfStrings.L(
            "自动上传崩溃转储（可能包含内存片段，默认关闭）",
            "Upload crash dumps automatically (may contain memory fragments; off by default)");
        CrashDumpUploadCheck.IsChecked = AppConfig.Get("crash_dump_upload", 0) == 1;

        SetChoices(AppConfig.GetString("igpu_only_ui") ?? "auto", IgpuAutoButton, IgpuShowButton, IgpuHideButton);
        SetChoices(AppConfig.GetString("light_strip_ui") ?? "auto", StripAutoButton, StripShowButton, StripHideButton);
        SetChoices(AppConfig.GetString("light_logo_ui") ?? "auto", LogoAutoButton, LogoShowButton, LogoHideButton);
        InitLogoChannelChoices();

        string? accentText = AppConfig.GetString("ui_accent_color");
        if (!string.IsNullOrWhiteSpace(accentText))
        {
            try
            {
                ApplyAccent((Color)ColorConverter.ConvertFromString(accentText), save: false);
            }
            catch
            {
            }
        }

        RefreshOfficialConsole();
        RefreshPawnIO();
        BackgroundOpacitySlider.Value = Math.Clamp(AppConfig.Get("ui_bg_opacity", 65), 0, 100);
        BackgroundScrimSlider.Value = Math.Clamp(AppConfig.Get("ui_bg_scrim", 50), 0, 100);
        BackgroundBlurSlider.Value = Math.Clamp(AppConfig.Get("ui_bg_blur", 12), 0, 40);
        BackgroundOpacityText.Text = (int)BackgroundOpacitySlider.Value + "%";
        BackgroundScrimText.Text = (int)BackgroundScrimSlider.Value + "%";
        BackgroundBlurText.Text = ((int)BackgroundBlurSlider.Value).ToString();
        WideBackgroundOpacitySlider.Value = Math.Clamp(AppConfig.Get("wide_bg_opacity", 78), 0, 100);
        WideBackgroundOpacityText.Text = (int)WideBackgroundOpacitySlider.Value + "%";
        WideBackgroundBlurSlider.Value = Math.Clamp(AppConfig.Get("wide_bg_blur", 12), 0, 40);
        WideBackgroundBlurText.Text = ((int)WideBackgroundBlurSlider.Value).ToString();
        RefreshBackgroundPathText();
        RefreshWideBackgroundPathText();
        DockOpacitySlider.Value = Math.Clamp(AppConfig.Get("ui_dock_opacity", 70), 0, 100);
        DockOpacityText.Text = (int)DockOpacitySlider.Value + "%";
        CardOpacitySlider.Value = Math.Clamp(AppConfig.Get("ui_card_opacity", 100), 0, 100);
        CardOpacityText.Text = (int)CardOpacitySlider.Value + "%";
        ButtonOpacitySlider.Value = Math.Clamp(AppConfig.Get("ui_button_opacity", 60), 0, 100);
        ButtonOpacityText.Text = (int)ButtonOpacitySlider.Value + "%";
        CheckUpdateButton.Visibility = L_Mechrevo.WpfP0.Services.UpdatePolicy.TemporarilyHidden
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (FeedbackButtonsPanel != null)
        {
            FeedbackButtonsPanel.Visibility = AppConfig.Is("ui_show_privacy_feedback")
                ? Visibility.Visible : Visibility.Collapsed;
        }
        if (ControlModeCard != null)
        {
            // 门控结论由后端给出（宝龙达恒为不支持），这里只做绑定。
            bool tongfang = _owner?.IsTongfangFamilyForSettings == true;
            ControlModeCard.Visibility = tongfang ? Visibility.Visible : Visibility.Collapsed;
            // 导入 / 移除 GCU 同样只给同方模具：宝龙达不是同方模具，不该出现这些选项。
            if (GcuPackagePanel != null)
            {
                GcuPackagePanel.Visibility = tongfang ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        if (ControlModeCombo != null)
        {
            bool ecMode = L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive;
            ControlModeCombo.SelectedIndex = ecMode ? 1 : 0;
            if (ControlModeStatus != null)
            {
                ControlModeStatus.Text = ecMode ? "当前：EC 控制模式" : "当前：GCU 模式";
            }
        }
        if (PerfOnBatteryCheck != null)
        {
            PerfOnBatteryCheck.IsChecked = AppConfig.Is("perf_allow_on_battery");
        }
        if (CustomTileJumpCheck != null)
        {
            CustomTileJumpCheck.Content = WpfStrings.L(
                "宽屏下点「自定义」档时直接跳到自定义页",
                "Wide mode: jump to the custom page when clicking the Custom preset");
            // 默认开：没写过这个键就按"开"显示。
            CustomTileJumpCheck.IsChecked = AppConfig.IsNotFalse("custom_tile_jump_enabled");
        }
        LoadCustomButtonAction();
        _syncing = false;
        if (TrayCustomExpandCheck != null)
        {
            TrayCustomExpandCheck.Content = WpfStrings.L("展开自定义配置", "Expand custom profiles");
            TrayCustomExpandCheck.IsChecked = TrayMenuConfig.ExpandCustom;
        }
        BuildTrayMenuOptions();
    }

    private void BuildTrayMenuOptions()
    {
        if (TrayMenuPanel == null) return;
        TrayMenuPanel.Children.Clear();
        HashSet<string> enabled = _owner.Services != null ? _owner.Services.TrayMenu.LoadEnabled() : TrayMenuConfig.Load();
        foreach ((string key, string label) in TrayMenuConfig.Catalog)
        {
            CheckBox box = new()
            {
                Content = label,
                Style = (Style)FindResource("HeaderSwitch"),
                IsChecked = enabled.Contains(key),
                Tag = key,
                Margin = new Thickness(0, 0, 14, 8)
            };
            box.Click += (_, _) =>
            {
                List<string> selected = new();
                foreach (object child in TrayMenuPanel.Children)
                {
                    if (child is CheckBox item && item.IsChecked == true && item.Tag is string itemKey)
                    {
                        selected.Add(itemKey);
                    }
                }
                if (_owner.Services != null) { _owner.Services.TrayMenu.SaveEnabled(selected); } else { TrayMenuConfig.Save(selected); }
                _owner.WideRefreshTrayMenu();
                Status(WpfStrings.TraySaved);
            };
            TrayMenuPanel.Children.Add(box);
        }
    }

    private void LoadCustomButtonAction()
    {
        _syncing = true;
        try
        {
            var hw = _owner?.CurrentBackend?.Hw ?? L_Mechrevo.WpfP0.Services.WpfBackend.Hw;
            bool family = hw?.IsTongfangFamily == true;
            if (!family)
            {
                try { family = L_Mechrevo.WpfP0.Services.WpfBackend.TongfangFamily(); } catch { }
            }
            bool eligible = family && L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsWujieSmuApu != true;
            CustomButtonCard.Visibility = eligible ? Visibility.Visible : Visibility.Collapsed;
            if (!eligible)
            {
                return;
            }
            string action = AppConfig.GetString("perf_key_action") ?? "mode";
            int actionIndex = 0;
            for (int i = 0; i < CustomButtonActionCombo.Items.Count; i++)
            {
                if (CustomButtonActionCombo.Items[i] is ComboBoxItem item
                    && string.Equals(item.Tag as string, action, StringComparison.OrdinalIgnoreCase))
                {
                    actionIndex = i;
                    break;
                }
            }
            CustomButtonActionCombo.SelectedIndex = actionIndex;
            CustomButtonQuickRow.Visibility = action == "quick" ? Visibility.Visible : Visibility.Collapsed;
            CustomButtonAppRow.Visibility = action == "app" ? Visibility.Visible : Visibility.Collapsed;
            UpdateCustomButtonAppPath();

            CustomButtonQuickCombo.Items.Clear();
            string savedKey = AppConfig.GetString("perf_key_quick") ?? "fanboost";
            int quickIndex = 0;
            int i2 = 0;
            foreach (QuickSwitchItem item in QuickSwitchService.CustomButtonQuickItems())
            {
                CustomButtonQuickCombo.Items.Add(new ComboBoxItem { Content = item.Label, Tag = item.Key });
                if (string.Equals(item.Key, savedKey, StringComparison.OrdinalIgnoreCase))
                {
                    quickIndex = i2;
                }
                i2++;
            }
            if (CustomButtonQuickCombo.Items.Count > 0)
            {
                CustomButtonQuickCombo.SelectedIndex = quickIndex;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void CustomButtonAction_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        string action = (CustomButtonActionCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "mode";
        AppConfig.Set("perf_key_action", action);
        if (action == "quick" && string.IsNullOrWhiteSpace(AppConfig.GetString("perf_key_quick")))
        {
            AppConfig.Set("perf_key_quick", "fanboost");
        }
        AppConfig.Flush();
        CustomButtonQuickRow.Visibility = action == "quick" ? Visibility.Visible : Visibility.Collapsed;
        CustomButtonAppRow.Visibility = action == "app" ? Visibility.Visible : Visibility.Collapsed;
        UpdateCustomButtonAppPath();
    }

    private void UpdateCustomButtonAppPath()
    {
        string path = AppConfig.GetString("perf_key_app") ?? "";
        CustomButtonAppPath.Text = string.IsNullOrWhiteSpace(path) ? "未选择" : path;
        CustomButtonAppPath.ToolTip = string.IsNullOrWhiteSpace(path) ? null : path;
    }

    private void CustomButtonChooseApp_Click(object sender, RoutedEventArgs e)
    {
        if (AppLauncherService.PickAndRemember("选择性能模式按键要启动的应用"))
        {
            UpdateCustomButtonAppPath();
        }
    }

    private void CustomButtonQuick_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing) return;
        if (CustomButtonQuickCombo.SelectedItem is ComboBoxItem item && item.Tag is string key)
        {
            AppConfig.Set("perf_key_quick", key);
            AppConfig.Flush();
        }
    }

    private void RestartApplicationForControlMode()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    "cmd.exe",
                    "/c timeout /t 2 >nul & start \"\" \"" + exe + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
                });
            }
        }
        catch
        {
        }
        Application.Current.Shutdown();
    }

    /// <summary>刷新"系统设置恢复基准"那张卡：显示已记录的原值，未记录的写明自动记录时机。</summary>
    private void RefreshSysSnap()
    {
        try
        {
            if (SysSnapPlanText == null)
            {
                return;
            }
            if (SysSnapTitle != null)
            {
                SysSnapTitle.Text = WpfStrings.L("自定义恢复基准", "Custom restore baseline");
            }
            if (SysSnapHint != null)
            {
                SysSnapHint.Text = WpfStrings.L(
                    "自定义模式「系统」里改过的选项，切换模式时会先按这里的值恢复，再下发新模式的设置；每项只在第一次要改它时记录一次，之后不再被覆盖。",
                    "Options changed in the custom mode System section are restored to the values below before the new mode is applied. Each field is captured once, the first time it has to change.");
            }
            SysSnapPlanText.Text = DescribeSysSnap(MechrevoLite.Mode.ModeSystemSnapshot.Field.PowerPlan);
            SysSnapOverlayText.Text = DescribeSysSnap(MechrevoLite.Mode.ModeSystemSnapshot.Field.PowerOverlay);
            SysSnapBoostText.Text = DescribeSysSnap(MechrevoLite.Mode.ModeSystemSnapshot.Field.CpuBoost);
            SysSnapHzText.Text = DescribeSysSnap(MechrevoLite.Mode.ModeSystemSnapshot.Field.RefreshHz);
            SysSnapFreqText.Text = DescribeSysSnap(MechrevoLite.Mode.ModeSystemSnapshot.Field.ProcessorMaxFreq);
            bool enabled = MechrevoLite.Mode.ModeSystemSnapshot.Enabled;
            _sysSnapUiRefreshing = true;
            try
            {
                if (SysSnapEnableCheck != null)
                {
                    SysSnapEnableCheck.IsChecked = enabled;
                }
            }
            finally
            {
                _sysSnapUiRefreshing = false;
            }
            SysSnapStatus.Text = enabled
                ? WpfStrings.L("自动恢复已开启：切模式时先恢复这里的值，再下发新模式的配置。",
                    "Auto restore is on: switching modes restores these values before applying the new mode.")
                : WpfStrings.L("自动恢复已关闭：切模式只改不恢复（等于旧行为）。要重新启用点「以当前系统状态重新记录」。",
                    "Auto restore is off: switching modes only applies settings. Use \"Capture current system state\" to enable it again.");
            SysSnapClearButton.Content = WpfStrings.L("清理基准记忆", "Clear captured baseline");
            SysSnapRecaptureButton.Content = WpfStrings.L("以当前系统状态重新记录", "Capture current system state");
        }
        catch (Exception ex)
        {
            if (SysSnapStatus != null)
            {
                SysSnapStatus.Text = "读取基准失败：" + ex.Message;
            }
        }
    }

    private static string DescribeSysSnap(MechrevoLite.Mode.ModeSystemSnapshot.Field field)
    {
        string? saved = MechrevoLite.Mode.ModeSystemSnapshot.Get(field);
        if (string.IsNullOrWhiteSpace(saved))
        {
            // 从未记录和「记录了 0（不限频）」必须在显示上分开，否则用户以为这里什么都没写。
            return WpfStrings.L(
                "—  未记录（第一次要改它时，自动记录当时的系统值）",
                "—  Not captured yet (captured automatically the first time this field has to change)");
        }
        string text = saved;
        bool allUnlimited = false;
        if (field == MechrevoLite.Mode.ModeSystemSnapshot.Field.PowerPlan)
        {
            // 电源计划存的是 GUID，显示成中文名更好认；查不到就原样显示。
            try
            {
                foreach (var plan in WpfBackend.WinPowerPlanPlans())
                {
                    if (string.Equals(plan.Guid, saved, StringComparison.OrdinalIgnoreCase))
                    {
                        text = plan.Name;
                        break;
                    }
                }
            }
            catch
            {
            }
        }
        else if (field == MechrevoLite.Mode.ModeSystemSnapshot.Field.PowerOverlay)
        {
            text = saved switch
            {
                "0" => WpfStrings.L("最佳能效", "Best efficiency"),
                "2" => WpfStrings.L("最佳性能", "Best performance"),
                _ => WpfStrings.L("平衡", "Balanced")
            };
        }
        else if (field == MechrevoLite.Mode.ModeSystemSnapshot.Field.RefreshHz)
        {
            text = saved + " Hz";
        }
        else if (field == MechrevoLite.Mode.ModeSystemSnapshot.Field.ProcessorMaxFreq)
        {
            // 存的是 "插电,离电"（MHz，0 = 不限制）。
            string[] parts = saved.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 2)
            {
                string Show(string v) => (v == "0") ? WpfStrings.L("不限制", "no limit") : (v + " MHz");
                allUnlimited = parts[0] == "0" && parts[1] == "0";
                text = WpfStrings.L("插电 ", "AC ") + Show(parts[0])
                    + WpfStrings.L(" · 离电 ", " · DC ") + Show(parts[1]);
            }
        }
        string suffix = allUnlimited
            ? WpfStrings.L("（已记录：两项都是不限频）", " (recorded: both unlimited)")
            : WpfStrings.L("（已记录）", " (recorded)");
        return text + suffix;
    }

    private void SysSnapRecapture_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            int count = MechrevoLite.Mode.ModeSystemSnapshot.RecaptureAll();
            RefreshSysSnap();
            SysSnapStatus.Text = count > 0
                ? WpfStrings.L("已用当前系统状态重记 " + count + "/5 项基准。",
                    "Recaptured " + count + "/5 baseline fields from the current system state.")
                : WpfStrings.L("当前系统状态读不到（电源/刷新率接口无响应），未改动基准。",
                    "Could not read the current system state (power/refresh-rate interfaces did not respond); baseline unchanged.");
        }
        catch (Exception ex)
        {
            SysSnapStatus.Text = "重新记录失败：" + ex.Message;
        }
    }

    private void SysSnapEnable_Changed(object sender, RoutedEventArgs e)
    {
        if (_sysSnapUiRefreshing)
        {
            return;
        }
        try
        {
            MechrevoLite.Mode.ModeSystemSnapshot.Enabled = SysSnapEnableCheck.IsChecked == true;
            AppConfig.Flush();
            RefreshSysSnap();
        }
        catch (Exception ex)
        {
            SysSnapStatus.Text = "保存失败：" + ex.Message;
        }
    }

    private void SysSnapClear_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            MechrevoLite.Mode.ModeSystemSnapshot.ClearBaseline();
            RefreshSysSnap();
            SysSnapStatus.Text = "已清理基准记忆（自动恢复开关未变）。";
        }
        catch (Exception ex)
        {
            SysSnapStatus.Text = "清理失败：" + ex.Message;
        }
    }

    private void PerfOnBattery_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Set("perf_allow_on_battery", PerfOnBatteryCheck.IsChecked == true ? 1 : 0);
        AppConfig.Flush();
        _owner?.ReloadCapabilities();
    }

    private async void ImportGcu_Click(object sender, RoutedEventArgs e)
    {
        if (ImportGcuButton != null)
        {
            ImportGcuButton.IsEnabled = false;
        }
        try
        {
            if (GcuActionStatus != null)
            {
                GcuActionStatus.Text = "正在导入…";
            }
            using SettingsOwnerWindow owner = new(this);
            // 手动点「导入 GCU 包」：直接进选包流程，不再多弹一层确认。
            await GcuPackageImport.OfferAsync(owner, askConfirm: false);
            if (GcuActionStatus != null)
            {
                GcuActionStatus.Text = "导入流程已结束：如提示安装成功，请把上方控制模式切到「GCU 模式」并重启程序。";
            }
        }
        catch (Exception ex)
        {
            if (GcuActionStatus != null)
            {
                GcuActionStatus.Text = "导入 GCU 失败：" + ex.Message;
            }
        }
        finally
        {
            if (ImportGcuButton != null)
            {
                ImportGcuButton.IsEnabled = true;
            }
        }
    }

    private async void RemoveGcu_Click(object sender, RoutedEventArgs e)
    {
        if (RemoveGcuButton != null)
        {
            RemoveGcuButton.IsEnabled = false;
        }
        try
        {
            using SettingsOwnerWindow owner = new(this);
            (bool Ok, string Detail) result = await GcuPackageRemoval.RemoveAsync(owner);
            if (GcuActionStatus != null)
            {
                GcuActionStatus.Text = result.Detail.Replace(Environment.NewLine, " · ");
            }
            if (result.Ok)
            {
                Status("GCU 已移除，建议切到「EC 控制模式」后重启程序");
            }
        }
        catch (Exception ex)
        {
            if (GcuActionStatus != null)
            {
                GcuActionStatus.Text = "移除 GCU 失败：" + ex.Message;
            }
        }
        finally
        {
            if (RemoveGcuButton != null)
            {
                RemoveGcuButton.IsEnabled = true;
            }
        }
    }

    /// <summary>把 WPF 窗口句柄包成 WinForms 弹窗所需的 owner。</summary>
    private sealed class SettingsOwnerWindow : System.Windows.Forms.IWin32Window, IDisposable
    {
        private readonly WindowInteropHelper _helper;

        public SettingsOwnerWindow(Window window)
        {
            _helper = new WindowInteropHelper(window);
        }

        public nint Handle => _helper.Handle;

        public void Dispose()
        {
        }
    }

    private async void ControlMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || ControlModeCombo == null)
        {
            return;
        }
        bool ecMode = (ControlModeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "ec";
        if (ecMode && MessageBox.Show(this,
                "切换到 EC 控制模式会停止 GCUBridge 和 GCUService，之后由本地 EC 接管。\n\n继续？",
                "控制模式", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            _syncing = true;
            ControlModeCombo.SelectedIndex = 0;
            _syncing = false;
            return;
        }
        if (!ecMode && !WpfBackend.IsGcuServiceInstalled)
        {
                // 切到 GCU 模式但本机没装 GCU：先问清楚要不要导入，避免切过去连不上又退回 EC。
                if (_owner != null)
                {
                        await _owner.AskGcuOrEcOnStartupAsync(askOnce: false);
                }
                // 询问里选择了改用 EC ⇒ 这次切 GCU 就不继续了。
                if (L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive)
                {
                        _syncing = true;
                        ControlModeCombo.SelectedIndex = 1;
                        _syncing = false;
                        Status("本机没有 GCU 服务，先按 EC 控制模式运行。装好 GCU 后可再切回 GCU 模式。");
                        return;
                }
        }
        (bool Ok, string Detail) result = await L_Mechrevo.WpfP0.Services.WpfBackend.SetEcModeAsync(ecMode);
        Status(result.Detail);
        if (ControlModeStatus != null)
        {
            ControlModeStatus.Text = ecMode ? "当前：EC 控制模式" : "当前：GCU 模式";
        }
        if (result.Ok)
        {
            // 控制模式改变后必须重建后端路由；直接自动重启，避免用户忘记重启后
            // 仍用旧后端操作 EC/GCU。
            Status("控制模式已切换，正在自动重启…");
            RestartApplicationForControlMode();
        }
        else
        {
            _syncing = true;
            ControlModeCombo.SelectedIndex = L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive ? 1 : 0;
            _syncing = false;
        }
    }

    private void TrayCustomExpand_Click(object sender, RoutedEventArgs e)
    {
        TrayMenuConfig.SetExpandCustom(TrayCustomExpandCheck.IsChecked == true);
        _owner.WideRefreshTrayMenu();
        Status(WpfStrings.TraySaved);
    }

    private static void SetChoices(string value, params ToggleButton[] buttons)
    {
        foreach (ToggleButton button in buttons)
        {
            button.IsChecked = string.Equals(button.Tag as string, value, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void CheckOnly(ToggleButton selected)
    {
        if (selected.Parent is not StackPanel panel)
        {
            return;
        }
        foreach (object child in panel.Children)
        {
            if (child is ToggleButton button)
            {
                button.IsChecked = ReferenceEquals(button, selected);
            }
        }
    }

    private void Dark_Click(object sender, RoutedEventArgs e)
    {
        DarkButton.IsChecked = true;
        LightButton.IsChecked = false;
        FollowSystemCheck.IsChecked = false;
        AppConfig.Set("ui_theme_follow_system", 0);
        AppConfig.Set("ui_dark_theme", 1);
        AppConfig.Flush();
        _owner.ApplyThemeFromSettings(true);
        ApplyDarkTitleBar();
    }

    private void Light_Click(object sender, RoutedEventArgs e)
    {
        LightButton.IsChecked = true;
        DarkButton.IsChecked = false;
        FollowSystemCheck.IsChecked = false;
        AppConfig.Set("ui_theme_follow_system", 0);
        AppConfig.Set("ui_dark_theme", 0);
        AppConfig.Flush();
        _owner.ApplyThemeFromSettings(false);
        ApplyDarkTitleBar();
    }

    private void FollowSystem_Click(object sender, RoutedEventArgs e)
    {
        bool on = FollowSystemCheck.IsChecked == true;
        AppConfig.Set("ui_theme_follow_system", on ? 1 : 0);
        if (on)
        {
            bool systemDark = IsSystemDarkTheme();
            _owner.ApplyThemeFromSettings(systemDark);
            DarkButton.IsChecked = systemDark;
            LightButton.IsChecked = !systemDark;
            ApplyDarkTitleBar();
        }
    }

    private static bool IsSystemDarkTheme()
    {
        try
        {
            object? value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1);
            return value is int i && i == 0;
        }
        catch
        {
            return true;
        }
    }

    private void PickAccent_Click(object sender, RoutedEventArgs e)
    {
        using System.Windows.Forms.ColorDialog dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(
                (Application.Current.Resources["AccentColor"] as Color? ?? Color.FromRgb(59, 130, 246)).R,
                (Application.Current.Resources["AccentColor"] as Color? ?? Color.FromRgb(59, 130, 246)).G,
                (Application.Current.Resources["AccentColor"] as Color? ?? Color.FromRgb(59, 130, 246)).B)
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }
        ApplyAccent(Color.FromArgb(dialog.Color.A, dialog.Color.R, dialog.Color.G, dialog.Color.B), save: true);
        Status(WpfStrings.AccentSaved);
    }

    private void DefaultAccent_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Set("ui_accent_color", "");
        ApplyAccent(Color.FromRgb(59, 130, 246), save: false);
        Status(WpfStrings.AccentReset);
    }

    private void ApplyAccent(Color color, bool save)
    {
        Application.Current.Resources["AccentColor"] = color;
        Application.Current.Resources["AccentBrush"] = new SolidColorBrush(color);
        AccentSwatch.Background = new SolidColorBrush(color);
        if (save)
        {
            AppConfig.Set("ui_accent_color", "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2"));
        }
    }

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || LanguageCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        AppConfig.Set("language", item.Tag as string ?? "zh-CN");
        AppConfig.Flush();
        // 立即同步 GCU 悬浮窗语言；LM 自身界面仍按提示重启生效。
        _owner.SyncGcuLanguage(item.Tag as string ?? "zh-CN");
        MessageBoxResult restart = MessageBox.Show(
            this,
            WpfStrings.LanguageRestartPrompt,
            WpfStrings.LanguageRestartTitle,
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (restart == MessageBoxResult.Yes)
        {
            try
            {
                string? exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    Process.Start(new ProcessStartInfo(
                        "cmd.exe",
                        "/c timeout /t 2 >nul & start \"\" \"" + exe + "\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                }
            }
            catch
            {
            }
            Application.Current.Shutdown();
        }
        else
        {
            Status(WpfStrings.LanguageSaved);
        }
    }

    private void LogLevel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || LogLevelCombo.SelectedItem is not ComboBoxItem item)
        {
            return;
        }
        AppConfig.Set("log_level", item.Tag as string ?? "error");
        Status(WpfStrings.LogLevelSaved);
    }

    private void CrashDumpUpload_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }
        bool enabled = CrashDumpUploadCheck.IsChecked == true;
        AppConfig.Set("crash_dump_upload", enabled ? 1 : 0);
        AppConfig.Flush();
        Status(enabled
            ? WpfStrings.L("已开启崩溃转储自动上传（发生崩溃后下次启动最多上传 2 个）", "Automatic crash dump upload enabled (at most 2 per launch)")
            : WpfStrings.L("已关闭崩溃转储自动上传", "Automatic crash dump upload disabled"));
    }

    private void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = CheckUpdatesCheck.IsChecked == true;
        AppConfig.Set("check_updates", enabled ? 1 : 0);
        AppConfig.Flush();
        Status(enabled ? WpfStrings.L("已启用启动时检查更新", "Startup update checks enabled") : WpfStrings.L("已关闭启动时检查更新", "Startup update checks disabled"));
    }

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        bool on = StartupCheck.IsChecked == true;
        try
        {
            bool ok = on ? Startup.Schedule() : Startup.UnSchedule();
            if (!ok)
            {
                StartupCheck.IsChecked = !on;
                Status(WpfStrings.StartupSettingFailed);
                return;
            }
            AppConfig.Set("startup_enabled", on ? 1 : 0);
            Status(on ? WpfStrings.StartupEnabled : WpfStrings.StartupDisabled);
        }
        catch (Exception ex)
        {
            StartupCheck.IsChecked = !on;
            Status(WpfStrings.StartupSettingExceptionPrefix + ex.Message);
        }
    }

    private void WaterCooling_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Set("force_liquid_cooling_menu", WaterCoolingCheck.IsChecked == true ? 1 : 0);
        AppConfig.Flush();
        _owner.ApplyUiVisibilityFromConfig();
        Status(WpfStrings.LiquidMenuSaved);
    }

    private void IgpuRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton button && button.Tag is string value)
        {
            CheckOnly(button);
            AppConfig.Set("igpu_only_ui", value);
            AppConfig.Flush();
            _owner.ApplyUiVisibilityFromConfig();
            Status(WpfStrings.IgpuModeDisplayPrefix + value);
        }
    }

    private void LightStripRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton button && button.Tag is string value)
        {
            CheckOnly(button);
            AppConfig.Set("light_strip_ui", value);
            AppConfig.Flush();
            _owner.ApplyUiVisibilityFromConfig();
            Status(WpfStrings.LightStripRowPrefix + value);
        }
    }

    private void LightLogoRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleButton button && button.Tag is string value)
        {
            CheckOnly(button);
            AppConfig.Set("light_logo_ui", value);
            AppConfig.Flush();
            _owner.ApplyUiVisibilityFromConfig();
            Status(WpfStrings.LogoRowPrefix + value);
        }
    }

    /// <summary>Logo 灯通道：0=自动（按声明与本地证据），2=A 面 EC，1=USB(HID)。</summary>
    private void InitLogoChannelChoices()
    {
        LogoChannelTitle.Text = WpfStrings.L("Logo 灯通道", "Logo light channel");
        int current = AppConfig.Get("logo_channel", 0);
        if (current != 0 && current != 1 && current != 2)
        {
            // 3（试运行）这类只给排查用的值不该出现在常规配置里，读到时归零并写回。
            current = 0;
            AppConfig.Set("logo_channel", 0);
            AppConfig.Flush();
        }
        (string label, int value)[] options = new (string, int)[]
        {
            (WpfStrings.L("自动（按机型声明）", "Auto (per declaration)"), 0),
            (WpfStrings.L("EC（A 面 Logo）", "EC (lid logo)"), 2),
            (WpfStrings.L("USB（HID Logo）", "USB (HID logo)"), 1)
        };
        _logoChannelOptions = options;
        _logoChannelSyncing = true;
        try
        {
            LogoChannelCombo.Items.Clear();
            foreach ((string label, int value) in options)
            {
                LogoChannelCombo.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            }
            int index = Array.FindIndex(options, o => o.value == current);
            LogoChannelCombo.SelectedIndex = index < 0 ? 0 : index;
        }
        finally
        {
            _logoChannelSyncing = false;
        }
        RefreshLogoChannelHint();
    }

    private void RefreshLogoChannelHint()
    {
        int current = AppConfig.Get("logo_channel", 0);
        string hint = current switch
        {
            2 => WpfStrings.L("强制走 A 面 EC 通道（0x7AB/0x78C/0x7C5）。写入会与键盘背光共用提交位。", "Force EC channel (0x7AB/0x78C/0x7C5). Shares the commit bit with keyboard backlight."),
            1 => WpfStrings.L("强制走 USB HID 通道（需要 USB 7001/7000 Logo）。", "Force USB HID channel (requires USB 7001/7000 logo)."),
            _ => WpfStrings.L("按机型声明与本地证据自动判定；判定为不支持时本通道不发指令。", "Resolved from declaration and local evidence; no command is sent when unsupported.")
        };
        LogoChannelHint.Text = hint;
    }

    private void LogoChannel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_logoChannelSyncing || LogoChannelCombo.SelectedItem is not ComboBoxItem item || item.Tag is not int value)
        {
            return;
        }
        AppConfig.Set("logo_channel", value);
        AppConfig.Flush();
        RefreshLogoChannelHint();
        Status(WpfStrings.L("Logo 灯通道已改为 ", "Logo channel set to ") + (item.Content?.ToString() ?? value.ToString()));
    }

    private void RefreshBackgroundPathText()
    {
        string path = AppConfig.GetString("ui_bg_image") ?? "";
        BackgroundPathText.Text = string.IsNullOrWhiteSpace(path)
            ? WpfStrings.ImageNotSelected
            : System.IO.Path.GetFileName(path);
    }

    private void CardOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || CardOpacityText == null) return;
        int value = (int)Math.Round(e.NewValue);
        CardOpacityText.Text = value + "%";
        AppConfig.Set("ui_card_opacity", value);
        AppConfig.Flush();
        AppTheme.ApplyCardOpacity();
    }

    private void ButtonOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || ButtonOpacityText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        ButtonOpacityText.Text = value + "%";
        AppConfig.Set("ui_button_opacity", value);
        AppConfig.Flush();
        _owner.ApplyButtonOpacity();
    }

    private void DockOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || DockOpacityText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        DockOpacityText.Text = value + "%";
        AppConfig.Set("ui_dock_opacity", value);
        AppConfig.Flush();
        _owner.ApplyDockOpacity();
    }

    private void BackgroundOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || BackgroundOpacityText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        BackgroundOpacityText.Text = value + "%";
        AppConfig.Set("ui_bg_opacity", value);
        AppConfig.Flush();
        _owner.ApplyBackgroundAppearance();
    }

    private void BackgroundBlur_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || BackgroundBlurText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        BackgroundBlurText.Text = value.ToString();
        AppConfig.Set("ui_bg_blur", value);
        AppConfig.Flush();
        _owner.ApplyBackgroundAppearance();
    }

    private void BackgroundScrim_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || BackgroundScrimText == null)
        {
            return;
        }
        int value = (int)Math.Round(e.NewValue);
        BackgroundScrimText.Text = value + "%";
        AppConfig.Set("ui_bg_scrim", value);
        AppConfig.Flush();
        _owner.ApplyBackgroundAppearance();
    }

    private void RefreshWideBackgroundPathText()
    {
        string path = AppConfig.GetString("wide_bg_image") ?? "";
        WideBackgroundPathText.Text = string.IsNullOrWhiteSpace(path)
            ? WpfStrings.ImageNotSelected
            : System.IO.Path.GetFileName(path);
    }

    private void PickWideBackground_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Filter = WpfStrings.ImageFileFilter,
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;
        AppConfig.Set("wide_bg_image", dialog.FileName);
        AppConfig.Flush();
        RefreshWideBackgroundPathText();
        _owner.RefreshWideBackground();
        Status(WpfStrings.WideBackgroundAppliedPrefix + System.IO.Path.GetFileName(dialog.FileName));
    }

    private void ClearWideBackground_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Set("wide_bg_image", "");
        AppConfig.Flush();
        RefreshWideBackgroundPathText();
        _owner.RefreshWideBackground();
        Status(WpfStrings.WideBackgroundCleared);
    }

    private void WideBackgroundOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || WideBackgroundOpacityText == null) return;
        int value = (int)Math.Round(e.NewValue);
        WideBackgroundOpacityText.Text = value + "%";
        AppConfig.Set("wide_bg_opacity", value);
        AppConfig.Flush();
        _owner.RefreshWideBackground();
    }

    private void WideBackgroundBlur_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || WideBackgroundBlurText == null) return;
        int value = (int)Math.Round(e.NewValue);
        WideBackgroundBlurText.Text = value.ToString();
        AppConfig.Set("wide_bg_blur", value);
        AppConfig.Flush();
        _owner.RefreshWideBackground();
    }

    private void PickBackground_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new OpenFileDialog
        {
            Filter = WpfStrings.ImageFileFilter,
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        AppConfig.Set("ui_bg_image", dialog.FileName);
        AppConfig.Flush();
        RefreshBackgroundPathText();
        _owner.ReloadBackgroundImage();
        _owner.SetBackgroundFromSettings(true);
        Status(WpfStrings.BackgroundAppliedPrefix + System.IO.Path.GetFileName(dialog.FileName));
    }

    private void ClearBackground_Click(object sender, RoutedEventArgs e)
    {
        AppConfig.Set("ui_bg_image", "");
        AppConfig.Flush();
        RefreshBackgroundPathText();
        _owner.ReloadBackgroundImage();
        _owner.SetBackgroundFromSettings(false);
        Status(WpfStrings.BackgroundCleared);
    }

    private void RefreshOfficialConsole()
    {
        var status = OfficialConsoleIsolation.GetStatus(_owner.BackendConnected);
        _isolated = status.Isolated;
        OfficialStatus.Text = status.OfficialUiInstalled
            ? (status.OfficialUiRunning ? WpfStrings.OfficialRunning : WpfStrings.OfficialInstalled)
            : WpfStrings.OfficialNotDetected;
        IsolationButton.Content = status.Isolated ? WpfStrings.CancelIsolation : WpfStrings.IsolateOfficial;
        if (status.Isolated)
        {
            bool ecMode = L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive;
            if (status.GcuServicesDisabled)
            {
                OfficialStatus.Text += ecMode
                    ? " · EC 模式：GCU 服务已停用（开机不自启）"
                    : " · GCU 模式：GCU 服务尚未恢复（点「取消隔离」恢复）";
            }
            else if (!ecMode)
            {
                OfficialStatus.Text += " · GCU 模式：GCU 服务保留";
            }
        }
    }

    private async void Isolation_Click(object sender, RoutedEventArgs e)
    {
        IsolationButton.IsEnabled = false;
        try
        {
            bool ecMode = L_Mechrevo.WpfP0.Services.WpfBackend.EcModeActive;
            var result = await OfficialConsoleIsolation.SetIsolationAsync(!_isolated, ecMode);
            Status(result.Message);
            RefreshOfficialConsole();
        }
        catch (Exception ex)
        {
            Status(WpfStrings.IsolationFailed + ex.Message);
        }
        finally
        {
            IsolationButton.IsEnabled = true;
        }
    }

    private void RefreshPawnIO()
    {
        (bool Installed, string Version) status = WpfBackend.PawnIoStatus();
        PawnStatus.Text = status.Installed
            ? WpfStrings.PawnDriverInstalled + (string.IsNullOrWhiteSpace(status.Version) ? "" : " (" + status.Version + ")")
            : WpfStrings.PawnDriverNotInstalled;
    }

    private async void ReinstallPawnIO_Click(object sender, RoutedEventArgs e)
    {
        ReinstallPawnButton.IsEnabled = false;
        try
        {
            int code = await WpfBackend.PawnIoInstallAsync();
            Status(code == 0 ? WpfStrings.PawnInstallDone : WpfStrings.PawnInstallReturn + code);
            RefreshPawnIO();
        }
        catch (Exception ex)
        {
            Status(WpfStrings.PawnInstallFailed + ex.Message);
        }
        finally
        {
            ReinstallPawnButton.IsEnabled = true;
        }
    }

    private void ExportBackup_Click(object sender, RoutedEventArgs e)
    {
        SaveFileDialog dialog = new SaveFileDialog
        {
            Title = WpfStrings.SettingsWindow_xaml_Title,
            Filter = WpfStrings.ZipFileFilter,
            DefaultExt = "zip",
            FileName = SettingsBackup.BuildFileName(DateTime.Now),
            InitialDirectory = SettingsBackup.ResolveDefaultDirectory()
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        try
        {
            SettingsBackupExportResult result = SettingsBackup.Export(dialog.FileName, DateTime.Now);
            Status(WpfStrings.BackupExportedPrefix + result.Included.Count + WpfStrings.BackupExportedSuffix);
        }
        catch (Exception ex)
        {
            Status(WpfStrings.ExportFailedPrefix + ex.Message);
        }
    }

    private void ImportBackup_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new OpenFileDialog
        {
            Title = WpfStrings.SettingsWindow_xaml_Title_2,
            Filter = WpfStrings.ZipFileFilter,
            InitialDirectory = SettingsBackup.ResolveDefaultDirectory()
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }
        if (MessageBox.Show(this, WpfStrings.SettingsWindow_xaml_MessageBoxShowthis, "L-Mechrevo",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }
        try
        {
            SettingsBackup.Import(dialog.FileName, DateTime.Now);
            Status(WpfStrings.SettingsImported);
        }
        catch (Exception ex)
        {
            Status(WpfStrings.ImportFailedPrefix + ex.Message);
        }
    }

    private void HdrControl_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }
        _owner.ToggleHdrControl();
        HdrControlCheck.IsChecked = _owner.HdrControlOn;
    }

    private void Fhd_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }
        _owner.ToggleFhd();
    }

    private async void Overdrive_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }
        bool requested = OverdriveCheck.IsChecked == true;
        OverdriveCheck.IsEnabled = false;
        try
        {
            bool ok = await _owner.SetLcdOverdriveAsync(requested);
            if (!ok)
            {
                _syncing = true;
                OverdriveCheck.IsChecked = _owner.LcdOverdrive;
                _syncing = false;
                Status(WpfStrings.DisplayResponseToggleFailed);
            }
            else
            {
                // 记忆归硬件层（GCU/EC 各自下发成功即落盘）⇒ 界面只显示结果，⛔ 不写配置。
                Status(requested ? WpfStrings.DisplayResponseOn : WpfStrings.DisplayResponseOff);
            }
        }
        catch (Exception ex)
        {
            Status(WpfStrings.DisplayResponseExceptionPrefix + ex.Message);
        }
        finally
        {
            OverdriveCheck.IsEnabled = true;
        }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (L_Mechrevo.WpfP0.Services.UpdatePolicy.TemporarilyHidden)
        {
            Status(WpfStrings.OnlineUpdateDisabled);
            return;
        }
        Button? updateButton = sender as Button;
        if (updateButton != null)
        {
            updateButton.IsEnabled = false;
        }
        try
        {
            MechrevoLite.Update.UpdateInfo? info = await MechrevoLite.Update.UpdateChecker.CheckSourcesAsync(force: true);
            if (info == null)
            {
                Status(WpfStrings.UpdateCheckNoResult);
                return;
            }
            if (!info.UpdateAvailable)
            {
                // 没有更新也打开窗口，显示服务器上最新版本的内容。
                Status(WpfStrings.UpdateLatestPrefix + L_Mechrevo.WpfP0.Services.WpfBackend.ReleaseVersion);
                new UpdateWindow(info) { Owner = this }.ShowDialog();
                return;
            }
            new UpdateWindow(info) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            Status(WpfStrings.UpdateCheckFailedPrefix + ex.Message);
        }
        finally
        {
            if (updateButton != null)
            {
                updateButton.IsEnabled = true;
            }
        }
    }

    private void Hotkeys_Click(object sender, RoutedEventArgs e)
    {
        new HotkeySettingsWindow { Owner = this }.ShowDialog();
    }

    private void TraySensorTooltip_Click(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }
        _owner.WideSetTraySensorEnabled(TraySensorTooltipCheck.IsChecked == true);
        Status(TraySensorTooltipCheck.IsChecked == true
            ? WpfStrings.TraySensorOn
            : WpfStrings.TraySensorOff);
    }

    private void OpenRepository_Click(object sender, RoutedEventArgs e) => OpenExternalUrl("https://github.com/LiangyuLu-lly/L-Mechrevo");

    private void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Status(WpfStrings.LinkOpenFailedPrefix + ex.Message);
        }
    }

    private void OpenFeedback_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new FeedbackWindow(_owner) { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            Status(WpfStrings.FeedbackOpenFailedPrefix + ex.Message);
        }
    }

    private void OpenIssues_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/LiangyuLu-lly/L-Mechrevo/issues")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            Status(WpfStrings.LinkOpenFailedPrefix + ex.Message);
        }
    }

    private void OpenLicenses_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            new LicensesWindow { Owner = this }.ShowDialog();
        }
        catch (Exception ex)
        {
            Status(WpfStrings.LicenseOpenFailedPrefix + ex.Message);
        }
    }

    private void RemoveMinMaxButtons()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            return;
        }
        const int GWL_STYLE = -16;
        const int WS_MINIMIZEBOX = 0x00020000;
        const int WS_MAXIMIZEBOX = 0x00010000;
        nint style = GetWindowLongPtr(hwnd, GWL_STYLE);
        long value = style.ToInt64();
        value &= ~(long)(WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        SetWindowLongPtr(hwnd, GWL_STYLE, new nint(value));
        SetWindowPos(hwnd, nint.Zero, 0, 0, 0, 0, 0x0027);
    }

    private void PositionAdjacentToOwner()
    {
        // 宽屏设置窗统一居中显示，不再贴主窗右侧。
        Rect area = SystemParameters.WorkArea;
        double width = Width > 0 ? Width : ActualWidth;
        double height = Height > 0 ? Height : ActualHeight;
        Left = area.Left + Math.Max(0, (area.Width - width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - height) / 2);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = AppContext.BaseDirectory,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void Status(string text)
    {
        StatusText.Text = AppVersion.Display + " · " + text;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void ApplyDarkTitleBar()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            return;
        }
        int enabled = _owner.IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint flags);
}
