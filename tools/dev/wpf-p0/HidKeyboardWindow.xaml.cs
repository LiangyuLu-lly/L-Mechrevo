using System;
using System.Windows;
using System.Linq;
using System.Windows.Controls;
using MechrevoLite;
using L_Mechrevo.WpfP0.Services;

using L_Mechrevo.WpfP0.Resources;namespace L_Mechrevo.WpfP0;

public partial class HidKeyboardWindow : Window
{
    private readonly L_Mechrevo.WpfP0.Services.PerKeyRgbView _rgb;
    private OriginalStyleWindow? _powerOwner;
    private bool _powerEditPending;
    private bool _applying;

    private readonly (int Mode, string Name)[] _effects;
    private System.Drawing.Color _color = System.Drawing.Color.FromArgb(0, 120, 255);

    public HidKeyboardWindow(L_Mechrevo.WpfP0.Services.PerKeyRgbView rgb)
    {
        InitializeComponent();
        _rgb = rgb;
        _effects = LightingCatalog.VisibleHidEffects(L_Mechrevo.WpfP0.Services.WpfBackend.Hw?.Capabilities.KeyboardType ?? 0)
            .ToArray();
        PowerCheck.IsChecked = _rgb.KbPowerOn;
        InitWelcomeSection();
        PowerCheck.Click += (_, _) => _powerEditPending = true;
        InputSourceCombo.SelectedIndex = _rgb.UseGlobalInput ? 0 : 1;
        BrightnessSlider.Value = Math.Clamp(_rgb.Brightness, 0, 100);
        BrightnessText.Text = ((int)BrightnessSlider.Value) + "%";
        BrightnessSlider.ValueChanged += (_, e) => BrightnessText.Text = ((int)e.NewValue) + "%";
        int selected = 0;
        for (int i = 0; i < _effects.Length; i++)
        {
            EffectCombo.Items.Add(new ComboBoxItem { Content = _effects[i].Name, Tag = _effects[i].Mode });
            if (_effects[i].Mode == _rgb.KbHidMode)
            {
                selected = i;
            }
        }
        EffectCombo.SelectedIndex = selected;
        int targetFps = _rgb.TargetFps;
        foreach (ComboBoxItem item in FpsCombo.Items)
        {
            if (item.Tag as string == targetFps.ToString())
            {
                FpsCombo.SelectedItem = item;
                break;
            }
        }
        RefreshParams();
    }

    internal void ObservePowerFrom(OriginalStyleWindow? owner)
    {
        _powerOwner = owner;
        owner?.ObserveLightPower(LightingTopics.Keyboard, this, on =>
        {
            if (!_powerEditPending && !_applying)
            {
                PowerCheck.IsChecked = on;
            }
        });
    }

    private static bool HasColor(int mode) => mode is 0 or 3 or 9;
    private static bool HasSpeed(int mode) => mode is 0 or 1 or 2 or 4 or 5 or 6 or 7 or 8;

    private void Effect_Changed(object sender, SelectionChangedEventArgs e)
    {
        RefreshParams();
    }

    private void RefreshParams()
    {
        int mode = HidStreamerEffects.ToLocalModeFromSelection(SelectedMode);
        ColorRow.Visibility = HidStreamerEffects.HasColor(mode) ? Visibility.Visible : Visibility.Collapsed;
        SpeedRow.Visibility = HidStreamerEffects.HasSpeed(mode) ? Visibility.Visible : Visibility.Collapsed;
        bool wave = mode == 1;
        DirectionRow.Visibility = wave ? Visibility.Visible : Visibility.Collapsed;
        AngleRow.Visibility = wave ? Visibility.Visible : Visibility.Collapsed;
        if (wave)
        {
            int directionIndex = Math.Abs(_rgb.WaveAngle - 180) < 45 ? 1
                : Math.Abs(_rgb.WaveAngle - 90) < 45 ? 2
                : Math.Abs(_rgb.WaveAngle - 270) < 45 ? 3
                : 0;
            DirectionCombo.SelectedIndex = directionIndex;
        }
        if (HidStreamerEffects.HasColor(mode))
        {
            _color = mode switch
            {
                0 => _rgb.BreathColor,
                3 => _rgb.ReactiveColor,
                _ => _rgb.StaticColor
            };
            UpdateColorButton();
        }
        int speed = mode switch
        {
            0 => _rgb.BreathSpeed,
            1 => _rgb.WaveSpeed,
            2 => _rgb.SparkleSpeed,
            4 => _rgb.WheelSpeed,
            5 => _rgb.LightningSpeed,
            6 => _rgb.FlameSpeed,
            7 => _rgb.RainSpeed,
            8 => _rgb.MatrixSpeed,
            _ => 5
        };
        (double speedMin, double speedMax) = mode switch
        {
            0 => (1, 30),
            1 => (1, 20),
            2 => (1, 20),
            3 => (5, 60),
            4 => (1, 20),
            5 => (1, 20),
            6 => (1, 20),
            7 => (1, 20),
            8 => (1, 20),
            _ => (1, 10)
        };
        SpeedSlider.Minimum = speedMin;
        SpeedSlider.Maximum = speedMax;
        SpeedSlider.Value = Math.Clamp(speed, speedMin, speedMax);
        SpeedText.Text = ((int)SpeedSlider.Value).ToString();
        AngleSlider.Value = Math.Clamp(_rgb.WaveAngle, 0, 360);
        AngleText.Text = ((int)AngleSlider.Value) + "°";
        RefreshExtras(mode);
    }

    private void ConfigureExtra(Slider slider, TextBlock label, TextBlock value, string text, double min, double max, double current)
    {
        label.Text = text;
        slider.Minimum = min;
        slider.Maximum = max;
        slider.Value = Math.Clamp(current, min, max);
        value.Text = ((int)slider.Value).ToString();
    }

    private void RefreshExtras(int mode)
    {
        Extra1Row.Visibility = Visibility.Collapsed;
        Extra2Row.Visibility = Visibility.Collapsed;
        Extra3Row.Visibility = Visibility.Collapsed;
        ExtraCheck.Visibility = Visibility.Collapsed;
        ExtraCheck.IsChecked = false;
        switch (mode)
        {
            case 0:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraSmooth, 2, 100, _rgb.BreathSmooth);
                break;
            case 2:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraDensity, 1, 20, _rgb.SparkleDensity);
                break;
            case 3:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraDuration, 5, 60, _rgb.ReactiveDuration);
                ExtraCheck.Visibility = Visibility.Visible;
                ExtraCheck.Content = WpfStrings.HidKeyboardWindow_xaml_Content;
                ExtraCheck.IsChecked = _rgb.ReactiveRandom;
                break;
            case 4:
                ExtraCheck.Visibility = Visibility.Visible;
                ExtraCheck.Content = WpfStrings.HidKeyboardWindow_xaml_Content_2;
                ExtraCheck.IsChecked = _rgb.WheelReverse;
                break;
            case 5:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraWidth, 1, 4, _rgb.LightningWidth);
                Extra2Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra2Slider, Extra2Label, Extra2Text, WpfStrings.HidExtraConcurrent, 1, 4, _rgb.LightningConcurrent);
                Extra3Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra3Slider, Extra3Label, Extra3Text, WpfStrings.HidExtraSmooth, 1, 40, _rgb.LightningSmooth);
                break;
            case 6:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraSmooth, 1, 40, _rgb.FlameSmooth);
                break;
            case 7:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraDensity, 1, 5, _rgb.RainDensity);
                break;
            case 8:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraDensity, 1, 5, _rgb.MatrixDensity);
                Extra2Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra2Slider, Extra2Label, Extra2Text, WpfStrings.HidExtraStyle, 0, 3, _rgb.MatrixStyle);
                break;
            case 9:
                Extra1Row.Visibility = Visibility.Visible;
                ConfigureExtra(Extra1Slider, Extra1Label, Extra1Text, WpfStrings.HidExtraLayout, 0, 1, _rgb.StaticLayout);
                break;
        }
        RefreshMultiColors(mode);
    }

    private void RefreshMultiColors(int mode)
    {
        ColorCountRow.Visibility = Visibility.Collapsed;
        MultiColorPanel.Visibility = Visibility.Collapsed;
        if (mode == 7)
        {
            ColorCountRow.Visibility = Visibility.Visible;
            MultiColorPanel.Visibility = Visibility.Visible;
            ColorCountLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text;
            ColorCountSlider.Minimum = 1;
            ColorCountSlider.Maximum = 5;
            ColorCountSlider.Value = Math.Clamp(_rgb.RainColorCount, 1, 5);
            MultiColorLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text_2;
            BuildMultiColors(_rgb.RainColors, 5);
        }
        else if (mode == 8)
        {
            ColorCountRow.Visibility = Visibility.Visible;
            MultiColorPanel.Visibility = Visibility.Visible;
            ColorCountLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text_3;
            ColorCountSlider.Minimum = 1;
            ColorCountSlider.Maximum = 3;
            ColorCountSlider.Value = Math.Clamp(_rgb.MatrixColorCount, 1, 3);
            MultiColorLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text_4;
            BuildMultiColors(_rgb.MatrixColors, 3);
        }
        else if (mode == 9)
        {
            ColorCountRow.Visibility = Visibility.Visible;
            MultiColorPanel.Visibility = Visibility.Visible;
            ColorCountLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text_5;
            ColorCountSlider.Minimum = 1;
            ColorCountSlider.Maximum = 10;
            ColorCountSlider.Value = Math.Clamp(_rgb.StaticZones, 1, 10);
            MultiColorLabel.Text = WpfStrings.HidKeyboardWindow_xaml_Text_6;
            BuildMultiColors(_rgb.StaticColors, 10);
        }
    }

    private void BuildMultiColors(System.Drawing.Color[] colors, int max)
    {
        MultiColorGrid.Children.Clear();
        int count = Math.Clamp((int)ColorCountSlider.Value, 1, max);
        for (int i = 0; i < count; i++)
        {
            int index = i;
            System.Drawing.Color c = colors[Math.Clamp(index, 0, colors.Length - 1)];
            Button button = new()
            {
                Height = 26,
                Margin = new Thickness(2),
                Padding = new Thickness(0),
                Tag = index,
                Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B)),
                ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}"
            };
            button.Click += MultiColor_Click;
            MultiColorGrid.Children.Add(button);
        }
    }

    private void ColorCount_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ColorCountText != null)
        {
            ColorCountText.Text = ((int)e.NewValue).ToString();
        }
        if (MultiColorGrid != null)
        {
            int mode = SelectedMode;
            if (mode == 7)
            {
                BuildMultiColors(_rgb.RainColors, 5);
            }
            else if (mode == 8)
            {
                BuildMultiColors(_rgb.MatrixColors, 3);
            }
            else if (mode == 9)
            {
                BuildMultiColors(_rgb.StaticColors, 10);
            }
        }
    }

    private void MultiColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: int index } button)
        {
            return;
        }
        int mode = SelectedMode;
        System.Drawing.Color current = mode switch
        {
            7 => _rgb.RainColors[Math.Clamp(index, 0, _rgb.RainColors.Length - 1)],
            8 => _rgb.MatrixColors[Math.Clamp(index, 0, _rgb.MatrixColors.Length - 1)],
            _ => _rgb.StaticColors[Math.Clamp(index, 0, _rgb.StaticColors.Length - 1)]
        };
        ColorPickerWindow picker = new(current) { Owner = this };
        if (picker.ShowDialog() != true || picker.Result is not System.Drawing.Color picked)
        {
            return;
        }
        if (mode == 7)
        {
            _rgb.RainColors[Math.Clamp(index, 0, _rgb.RainColors.Length - 1)] = picked;
        }
        else if (mode == 8)
        {
            _rgb.MatrixColors[Math.Clamp(index, 0, _rgb.MatrixColors.Length - 1)] = picked;
        }
        else
        {
            _rgb.StaticColors[Math.Clamp(index, 0, _rgb.StaticColors.Length - 1)] = picked;
        }
        button.Background = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromArgb(picked.A, picked.R, picked.G, picked.B));
    }

    private void Extra1_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Extra1Text != null)
        {
            Extra1Text.Text = ((int)e.NewValue).ToString();
        }
    }

    private void Extra2_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Extra2Text != null)
        {
            Extra2Text.Text = ((int)e.NewValue).ToString();
        }
    }

    private void Extra3_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Extra3Text != null)
        {
            Extra3Text.Text = ((int)e.NewValue).ToString();
        }
    }

    private void UpdateColorButton()
    {
        ColorButton.Content = $"#{_color.R:X2}{_color.G:X2}{_color.B:X2}";
        ColorButton.Foreground = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromArgb(_color.A, _color.R, _color.G, _color.B));
    }

    private (byte R, byte G, byte B)[] _welcomeColors = Array.Empty<(byte R, byte G, byte B)>();
    private bool _welcomeArmed;

    private void InitWelcomeSection()
    {
        _welcomeColors = WpfBackend.LoadWelcomeColors();
        BuildWelcomeSwatches();
    }

    private void BuildWelcomeSwatches()
    {
        WelcomeColorRow.Children.Clear();
        for (int i = 0; i < _welcomeColors.Length; i++)
        {
            int index = i;
            Button swatch = new()
            {
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(
                    _welcomeColors[index].R, _welcomeColors[index].G, _welcomeColors[index].B)),
                ToolTip = "第 " + (index + 1) + " 个颜色，点击修改"
            };
            swatch.Click += (_, _) => PickWelcomeColor(index);
            WelcomeColorRow.Children.Add(swatch);
        }
    }

    private void PickWelcomeColor(int index)
    {
        ColorPickerWindow picker = new(System.Drawing.Color.FromArgb(
            _welcomeColors[index].R, _welcomeColors[index].G, _welcomeColors[index].B))
        {
            Owner = this
        };
        if (picker.ShowDialog() == true && picker.Result is System.Drawing.Color picked)
        {
            _welcomeColors[index] = ((byte)picked.R, (byte)picked.G, (byte)picked.B);
            WpfBackend.SaveWelcomeColors(_welcomeColors);
            BuildWelcomeSwatches();
            StatusText.Text = "迎宾配色已更新";
        }
    }

    private bool _welcomeBusy;

    private async void WelcomeWrite_Click(object sender, RoutedEventArgs e)
    {
        if (_welcomeBusy) return;
        if (!_welcomeArmed)
        {
            _welcomeArmed = true;
            StatusText.Text = "再点一次确认写入（会写进键盘闪存，完全关机后上电播放）";
            return;
        }
        var colors = WpfBackend.LoadWelcomeColors();
        await RunWelcomeCommandAsync(() => WpfBackend.WriteFirmwareWelcomeAsync(3, 5, 100, 1, colors),
            "已写入固件迎宾，完全关机后再开机生效", "固件迎宾写入未完成，请确认键盘已连接后重试");
    }

    private async void WelcomeClear_Click(object sender, RoutedEventArgs e)
    {
        if (_welcomeBusy) return;
        await RunWelcomeCommandAsync(WpfBackend.ClearFirmwareWelcomeAsync,
            "已发送清除命令，完全关机后可验证", "固件迎宾清除命令发送失败");
    }

    private async Task RunWelcomeCommandAsync(Func<Task<bool>> command, string success, string failure)
    {
        _welcomeArmed = false;
        _welcomeBusy = true;
        WelcomeActions.IsEnabled = false;
        WelcomeColorRow.IsEnabled = false;
        StatusText.Text = "正在设置固件迎宾…";
        bool ok = false;
        try
        {
            ok = await command();
        }
        catch (Exception ex)
        {
            Logger.WriteError("[firmware-welcome] 操作失败：" + ex.Message);
        }
        finally
        {
            _welcomeBusy = false;
            WelcomeActions.IsEnabled = true;
            WelcomeColorRow.IsEnabled = true;
        }
        if (IsLoaded) StatusText.Text = ok ? success : failure;
    }

    private void Color_Click(object sender, RoutedEventArgs e)
    {
        ColorPickerWindow picker = new(_color) { Owner = this };
        if (picker.ShowDialog() == true && picker.Result is System.Drawing.Color picked)
        {
            _color = picked;
            UpdateColorButton();
        }
    }

    private void Speed_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SpeedText != null)
        {
            SpeedText.Text = ((int)e.NewValue).ToString();
        }
    }

    private void Angle_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AngleText != null)
        {
            AngleText.Text = ((int)e.NewValue) + "°";
        }
    }

    private void InputSource_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (InputSourceCombo.SelectedItem is ComboBoxItem item && item.Tag is string text && int.TryParse(text, out int global))
        {
            _rgb.UseGlobalInput = global != 0;
        }
    }

    private void Direction_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DirectionCombo.SelectedItem is not ComboBoxItem item || !int.TryParse(item.Tag as string, out int angle))
        {
            return;
        }
        AngleSlider.Value = angle;
        _rgb.WaveAngle = angle;
    }

    private void ApplyEffectParams(int mode)
    {
        int speed = Math.Clamp((int)Math.Round(SpeedSlider.Value), 1, 10);
        switch (mode)
        {
            case 0:
                _rgb.BreathColor = _color;
                _rgb.BreathSpeed = speed;
                break;
            case 1:
                _rgb.WaveAngle = Math.Clamp((int)Math.Round(AngleSlider.Value), 0, 360);
                _rgb.WaveSpeed = speed;
                break;
            case 2:
                _rgb.SparkleSpeed = speed;
                break;
            case 3:
                _rgb.ReactiveColor = _color;
                _rgb.ReactiveDuration = Math.Clamp(speed * 4, 4, 100);
                break;
            case 4:
                _rgb.WheelSpeed = speed;
                break;
            case 5:
                _rgb.LightningSpeed = speed;
                break;
            case 6:
                _rgb.FlameSpeed = speed;
                break;
            case 7:
                _rgb.RainSpeed = speed;
                break;
            case 8:
                _rgb.MatrixSpeed = speed;
                break;
            case 9:
                _rgb.StaticColor = _color;
                break;
        }
        ApplyExtras(mode);
    }

    private void ApplyExtras(int mode)
    {
        int extra1 = (int)Math.Round(Extra1Slider.Value);
        int extra2 = (int)Math.Round(Extra2Slider.Value);
        bool check = ExtraCheck.IsChecked == true;
        switch (mode)
        {
            case 0: _rgb.BreathSmooth = extra1; break;
            case 2: _rgb.SparkleDensity = extra1; break;
            case 3:
                _rgb.ReactiveDuration = Math.Clamp(extra1, 4, 100);
                _rgb.ReactiveRandom = check;
                break;
            case 4: _rgb.WheelReverse = check; break;
            case 5:
                _rgb.LightningWidth = Math.Clamp(extra1, 1, 4);
                _rgb.LightningConcurrent = Math.Clamp(extra2, 1, 4);
                _rgb.LightningSmooth = Math.Clamp((int)Math.Round(Extra3Slider.Value), 1, 40);
                break;
            case 6: _rgb.FlameSmooth = extra1; break;
            case 7:
                _rgb.RainDensity = extra1;
                _rgb.RainColorCount = Math.Clamp((int)ColorCountSlider.Value, 1, 5);
                break;
            case 8:
                _rgb.MatrixDensity = extra1;
                _rgb.MatrixStyle = extra2;
                _rgb.MatrixColorCount = Math.Clamp((int)ColorCountSlider.Value, 1, 3);
                break;
            case 9:
                _rgb.StaticZones = Math.Clamp((int)ColorCountSlider.Value, 1, 10);
                _rgb.StaticLayout = Math.Clamp(extra1, 0, 1);
                break;
        }
    }

    private int SelectedMode =>
        EffectCombo.SelectedItem is ComboBoxItem { Tag: int mode } ? mode : _effects[0].Mode;

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_applying)
        {
            return;
        }
        _applying = true;
        _powerEditPending = false;
        PowerCheck.IsEnabled = false;
        bool power = PowerCheck.IsChecked == true;
        bool powerWasOn = _powerOwner?.DisplayedLightPower(LightingTopics.Keyboard) ?? _rgb.KbPowerOn;
        try
        {
            if (!_rgb.IsConnected && !await _rgb.EnsureHidReadyAsync() && !_rgb.Connect())
            {
                StatusText.Text = (power ? WpfStrings.HidKeyboardWindow_xaml_Text_9 : WpfStrings.HidKeyboardWindow_xaml_Text_7)
                    + _rgb.LastError;
                return;
            }
            _rgb.KbPowerOn = power;
            if (!power)
            {
                await Task.Run(_rgb.StopCurrentEffect);
                _rgb.SaveConfig();
                PublishAppliedPower(power, powerWasOn);
                StatusText.Text = WpfStrings.HidKeyboardWindow_xaml_Text_8;
                return;
            }
            int brightness = Math.Clamp((int)Math.Round(BrightnessSlider.Value), 0, 100);
            _rgb.Brightness = brightness;
            int localMode = HidStreamerEffects.ToLocalModeFromSelection(SelectedMode);
            ApplyEffectParams(localMode);
            if (FpsCombo.SelectedItem is ComboBoxItem fpsItem
                && fpsItem.Tag is string fpsText
                && int.TryParse(fpsText, out int fps))
            {
                _rgb.TargetFps = Math.Clamp(fps, 15, 60);
            }
            _rgb.KbHidMode = localMode;
            await Task.Run(() =>
            {
                _rgb.StartMode(localMode);
                _rgb.ApplyBrightnessToDevice();
            });
            _rgb.SaveConfig();
            // ⭐ 2026-11-19（本机）：HID 键盘亮度是连续的 0..100 ⇒ 精确值也写进通道存档，
            //   开机重放才能还原到这个百分比（rgb.cfg 只是设备侧副本）。
            try
            {
                var savedChannel = L_Mechrevo.WpfP0.Services.WpfBackend
                    .LoadLightChannelSettings("Keyboard/Ctrl", "hid:" + localMode) with
                {
                    Effect = "hid:" + localMode,
                    BrightnessPct = brightness,
                    Light = L_Mechrevo.WpfP0.Services.WpfBackend.MapPercentToLevel(brightness)
                };
                L_Mechrevo.WpfP0.Services.WpfBackend.SaveLightChannelSettings("Keyboard/Ctrl", savedChannel);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[light-cfg] 单键 RGB 亮度存档失败：" + ex.GetType().Name);
            }
            PublishAppliedPower(power, powerWasOn);
            StatusText.Text = WpfStrings.HidKeyboardWindow_xaml_Text_10;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.CpuTuningWindow_xaml_Text_6 + ex.Message;
        }
        finally
        {
            _applying = false;
            PowerCheck.IsEnabled = true;
            PowerCheck.IsChecked = _powerOwner?.DisplayedLightPower(LightingTopics.Keyboard) ?? _rgb.KbPowerOn;
        }
    }

    private void PublishAppliedPower(bool power, bool powerWasOn)
    {
        if (power != powerWasOn)
        {
            WpfBackend.SaveLightChannelPower(LightingTopics.Keyboard, power, "HID 键盘灯光编辑器");
            _powerOwner?.ShowAppliedLightPower(LightingTopics.Keyboard, power);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
