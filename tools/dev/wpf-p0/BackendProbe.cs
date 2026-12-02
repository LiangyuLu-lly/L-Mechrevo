using System;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MechrevoLite;
using MechrevoLite.Hardware;
using MechrevoLite.Helpers;

using L_Mechrevo.WpfP0.Resources;
namespace L_Mechrevo.WpfP0;

/// <summary>P1 试接：只读创建 MechrevoHw 并读取公开传感器字段，不下发任何硬件命令。</summary>
internal sealed class BackendProbe : IDisposable
{
    private MechrevoHw? _hw;
    private MechrevoService? _service;
    private static readonly Type? ShellType = typeof(MechrevoHw).Assembly.GetType("MechrevoLite.Helpers.ShellPersonalization");
    private static readonly Type? SleepType = typeof(MechrevoHw).Assembly.GetType("MechrevoLite.Helpers.PowerSleepGuard");
    private bool _disposed;
    private int _cameraSyncBusy;
    private int _cameraQuickState = -1;
    private int _gpuOcReplayStarted;
    private int _gpuOcReplayDone;
    private int _gpuOcReplayAttempts;
    // 快捷开关状态缓存：这些状态要读无线/摄像头/音频等系统通道，单次可达数十毫秒，
    // 界面每次 tick 都全量重读会把 UI 线程拖住（宽屏 home 卡片曾因此每 3 秒卡 ~0.8 秒）。
    private const int QuickStateCacheMs = 4000;
    private readonly Dictionary<string, (bool Value, long At)> _quickStateCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _quickStateCacheGate = new();
    // 刚下发成功的目标值：短期优先于硬件回读，避免状态刷新比写入先到而把开关弹回去。
    private readonly Dictionary<string, (bool Value, long At)> _quickOptimistic = new(StringComparer.OrdinalIgnoreCase);
    private const int QuickOptimisticMs = 2500;

    internal BackendProbe()
    {
    }

    /// <summary>UI 探针预览：直接挂合成硬件，不连接真实后端。</summary>
    internal BackendProbe(MechrevoHw hw, MechrevoService? service = null)
    {
        _hw = hw;
        _service = service;
        Connected = true;
    }

    internal bool Connected { get; private set; }

    internal string LastError { get; private set; } = "";

    internal async Task<bool> ConnectAsync()
    {
        try
        {
            _hw = new MechrevoHw();
            bool ok = await _hw.ConnectAsync().ConfigureAwait(false);
            if (!ok && (_hw.IsNucUmiFamily))
            {
                // NUC/UMI 的性能档、快捷键和大部分灯光/传感器走本地 ACPI/EC；
                // GCU 服务没起来时仍让窗口进入“已就绪”，否则性能键监听不会启动。
                ok = true;
                LastError = "";
                Logger.WriteLine("[backend] NUC/UMI GCU 未连接，使用本地 ACPI/EC 模式");
            }
            if (!ok && MechrevoLite.Hardware.XingyaoPmc2.IsXingyaoPlatform())
            {
                // 星耀不再安装 GCU：性能档/风扇/快捷开关走 WMAA；窗口仍要进入已就绪。
                _hw.MarkXingyaoLocalReady();
                _service ??= new MechrevoService(_hw);
                ok = true;
                LastError = "";
                Logger.WriteLine("[backend] 星耀 P916F GCU 未连接，使用 WMAA 本地模式");
            }
            if (ok)
            {
                MechrevoLite.Program.HwReady = true;
                _service = new MechrevoService(_hw);
            }
            Connected = ok;
            if (!ok)
            {
                LastError = WpfStrings.L("ConnectAsync 返回 false", "ConnectAsync returned false");
            }
            return ok;
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            Connected = false;
            return false;
        }
    }

    /// <summary>NUC/UMI 不依赖 GCU 时把探针标成本地就绪（仅当 Hw 已识别出机型）。</summary>
    internal bool TryEnableNucUmiLocalReady()
    {
        try
        {
            if (_hw == null || !(_hw.IsNucUmiFamily))
            {
                return false;
            }
            _service ??= new MechrevoService(_hw);
            _hw.MarkNucLocalReady();
            Connected = true;
            LastError = "";
            Logger.WriteLine("[backend] NUC/UMI 本地 ACPI/EC 就绪（GCU 未连接）");
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal MechrevoHw? Hw => _hw;

    internal readonly record struct RefreshLink(object? Identity, long Generation, bool IsConnected, bool GcuConnected);

    internal RefreshLink ReadRefreshLink()
    {
        var hw = _hw;
        return new RefreshLink(hw, hw?.ConnectionGeneration ?? 0, hw?.IsConnected == true, hw?.IsGcuConnected == true);
    }

    internal bool DgpuEverPresent => _hw?.DgpuEverPresent == true;
    internal bool CanOfferGpuModeSwitch => _hw?.CanOfferGpuModeSwitch == true;
    internal bool BatteryAbnormal => _hw?.BatteryAbnormal == true;
    internal string ReadBatteryHealthText() => _hw is { } hw ? Services.SettingsText.BatteryHealthText(hw) : string.Empty;

    internal sealed record LightingSwitchSnapshot(bool? EcKeyboardPower, bool? HardwareKeyboardPower,
        bool IsBaolongda, bool? Lightbar, bool? Logo, bool? Hinge, bool? Sync);

    internal LightingSwitchSnapshot? ReadLightingSwitches(Services.AppServices? services, bool allowOfflineEcLogo)
    {
        if (_hw is not { } hw) return null;
        if (!hw.IsConnected)
        {
            // EC direct can sample Logo without a connected GCU or legacy backend.
            bool? ecLogo = allowOfflineEcLogo ? services?.Lighting.ResolveLogoSwitchState(null) : null;
            return ecLogo.HasValue
                ? new LightingSwitchSnapshot(null, null, false, null, ecLogo, null, null)
                : null;
        }
        bool? ecPower = services?.Lighting.ResolveKeyboardSwitchState();
        bool hardwarePower = ecPower ?? (Services.KeyboardChannelPolicy.IsHidKeyboard(hw) ? Services.WpfBackend.rgb?.KbPowerOn ?? hw.KeyboardPower : hw.KeyboardPower);
        var quick = hw.QuickSwitches;
        bool? Channel(string key) => quick.TryGetValue(key, out bool on) ? on : null;
        bool? logoPower = Channel("logolight");
        if (services != null)
        {
            logoPower = services.Lighting.ResolveLogoSwitchState(logoPower);
        }
        return new LightingSwitchSnapshot(ecPower, hardwarePower, hw.UsesBaolongda,
            Channel("lightbar"), logoPower, Channel("hingelight"), Channel("synclight"));
    }

    internal string ReadTraySensorTooltip(Services.AppServices? services, Services.PowerStatusSnapshot power)
    {
        if (_hw is not { } hw) return "L-Mechrevo";
        try
        {
            L_Mechrevo.WpfP0.Services.SensorSnapshot sensor = services?.Sensors.Read() ?? L_Mechrevo.WpfP0.Services.SensorSnapshot.Empty;
            int battery = power.Percent;
            string cpuFan = L_Mechrevo.WpfP0.Services.WpfBackend.CpuFanRpm > 0
                ? " " + L_Mechrevo.WpfP0.Services.WpfBackend.CpuFanRpm + "rpm"
                : " " + hw.CpuFanDuty + "%";
            string gpuFan = L_Mechrevo.WpfP0.Services.WpfBackend.GpuFanRpm > 0
                ? " " + L_Mechrevo.WpfP0.Services.WpfBackend.GpuFanRpm + "rpm"
                : " " + hw.GpuFanDuty + "%";
            string cpuPower = sensor.CpuPowerWatts.HasValue ? " " + sensor.CpuPowerWatts.Value.ToString("0") + "W" : "";
            string gpuPower = sensor.GpuPowerWatts.HasValue ? " " + sensor.GpuPowerWatts.Value.ToString("0") + "W" : "";
            string text = "CPU" + L_Mechrevo.WpfP0.Services.WpfBackend.CpuTemp + "°" + cpuFan + cpuPower
                + " | GPU" + L_Mechrevo.WpfP0.Services.WpfBackend.GpuTemp + "°" + gpuFan + gpuPower
                + (battery > 0 ? " | " + battery + "%" : "");
            return text;
        }
        catch
        {
            return "L-Mechrevo";
        }
    }

    internal MechrevoService? Service => _service;


    internal MechrevoDeviceCapabilities? Capabilities => _hw?.Capabilities;

    internal bool SupportsQuick(string key)
    {
        try
        {
            // 纯本机通道的开关：不依赖后端是否就绪（后端句柄还没建好时也要保留入口）。
            switch (key)
            {
                case "apuboost":
                case "capslock":
                case "micmute":
                case "numpad":
                case "highperf":
                case "monitoroff":
                case "transparency":
                case "darktheme":
                case "sleepnetoff":
                case "sleepaway":
                case "sleepsysreq":
                case "sleeprtcwake":
                case "sleepdeep":
                case "sleephibernate":
                case "winupdate":
                    return true;
                case "webcam":
                    // 摄像头按真实设备判定：有设备才给入口，避免点了没反应。
                    return L_Mechrevo.WpfP0.Services.WpfBackend.HasCamera;
            }
            if (_hw == null)
            {
                return false;
            }
            // 声明控制：声明表明文写了 none ⇒ 不显示入口，不看机型、也不看实验开关
            //（下面几个分支会绕过 hw 判定，所以这一层必须单独查一次声明）。
            switch (key)
            {
                case "usb":
                    if (MechrevoLite.Hardware.DeclarationRuntime.FeatureBlocked("usbCharge", "ec", "mqtt")) return false;
                    break;
                case "acrecovery":
                    if (MechrevoLite.Hardware.DeclarationRuntime.FeatureBlocked("acRecovery", "ec")) return false;
                    break;
                case "fanboost":
                    if (MechrevoLite.Hardware.DeclarationRuntime.FeatureBlocked("fanBoost", "ec", "gcu", "wmi-mailbox")) return false;
                    break;
                case "winkey":
                    // Win 键锁在这支模具上写不进也读不出 ⇒ 声明 none 时不出入口。
                    if (MechrevoLite.Hardware.DeclarationRuntime.FeatureBlocked("winkey", "ec", "wmi-mailbox")) return false;
                    break;
            }
            if (_hw.SupportsQuickSwitch(key))
            {
                return true;
            }
            switch (key)
            {
                case "acrecovery":
                    return _hw.Capabilities.AcRecovery || GcuEcExperimental.LocalQuickSwitch;
                case "usb":
                case "copilot":
                    return GcuEcExperimental.LocalQuickSwitch || _hw.SupportsQuickSwitch(key);
                case "fanboost":
                    bool legacyFanBoost = _hw.Capabilities.FanBoost || _hw.UsesBaolongda
                        || _hw.IsNucUmiFamily
                        || GcuEcExperimental.LocalQuickSwitch;
                    return MechrevoLite.Hardware.Architecture.FeatureGate.ResolveSupportOrLegacy(
                        MechrevoLite.Hardware.Architecture.FeatureId.FanBoost, _hw, legacyFanBoost);
                case "winkey":
                case "fnkey":
                case "touchpad":
                    return GcuEcExperimental.LocalQuickSwitch || _hw.Capabilities.Keyboard || _hw.SupportsQuickSwitch(key);
                default:
                    return false;
            }
        }
        catch
        {
            return false;
        }
    }

    internal int CurrentMode
    {
        get
        {
            int mode = _service?.CurrentMode ?? -1;
            if (mode >= 0)
            {
                return mode;
            }
            if (GcuEcExperimental.TryReadVisualMode(out int ecMode))
            {
                return ecMode;
            }
            return -1;
        }
    }

    private int _nucBatteryMode = -1;

    internal int BatteryMode
    {
        get
        {
            if (_hw?.IsNucUmiFamily == true)
            {
                if (NucBatteryMode.TryReadMode(out int mode))
                {
                    _nucBatteryMode = mode;
                    return mode;
                }
                return _nucBatteryMode;
            }
            // GCU 在线才信 GCU 的 BatteryProtection；GCU 离线时它可能是默认 0/stale，
            // 会把本地 EC 刚写的档位误读成长效模式。
            if (_hw?.IsGcuConnected == true
                && _hw.BatteryProtection is int protection && protection >= 0)
            {
                return protection;
            }
            // GCU 离线/EC 实验：直接读 0x7A6 bit4/5 档位。
            if (MechrevoLite.Hardware.EcChargeLimitOverride.TryReadMode(out int ecMode, out _, out _))
            {
                return ecMode;
            }
            if (_hw?.BatteryProtection is int fallbackProtection && fallbackProtection >= 0)
            {
                return fallbackProtection;
            }
            return -1;
        }
    }

    internal int GpuMode => _hw?.GpuMode ?? -1;

    internal bool SupportsLcdOverdrive
    {
        get
        {
            try
            {
                return _hw?.SupportsLcdOverdrive ?? false;
            }
            catch
            {
                return false;
            }
        }
    }

    internal bool LcdOverdrive
    {
        get
        {
            try
            {
                return _hw?.LcdOverdrive ?? false;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>通道判据统一在 <see cref="L_Mechrevo.WpfP0.Services.WpfBackend.SwitchLcdOverdriveAsync"/>（避免两处各写一套）。</summary>
    internal Task<bool> SetLcdOverdriveAsync(bool on)
        => L_Mechrevo.WpfP0.Services.WpfBackend.SwitchLcdOverdriveAsync(on);

    internal bool SupportsColorCalibration
    {
        get
        {
            try
            {
                // 本地通道（Windows 颜色管理 + 已落地 ICC 文件）也算可用：OEM 校色位只是其中一条腿。
                bool legacy = (_hw?.SupportsColorCalibration ?? false) || HasLocalIccProfile();
                bool value = MechrevoLite.Hardware.Architecture.FeatureGate.ResolveSupportOrLegacy(
                    MechrevoLite.Hardware.Architecture.FeatureId.ColorCalibration, _hw, legacy);
                MechrevoLite.Hardware.Architecture.FeatureGateShadow.LogFeature(
                    MechrevoLite.Hardware.Architecture.FeatureId.ColorCalibration, _hw, legacy, "probe-calibration");
                return value;
            }
            catch
            {
                return false;
            }
        }
    }
    /// <summary>本地是否有可用的 ICC 配置文件（官方目录或自定义目录里有 .icm/.icc）。</summary>
    private static bool HasLocalIccProfile()
    {
        try
        {
            foreach (string dir in new[]
            {
                MechrevoLite.Display.IccHelper.OfficialIccDir,
                MechrevoLite.Display.IccHelper.CustomIccDir
            })
            {
                if (!System.IO.Directory.Exists(dir))
                {
                    continue;
                }
                if (System.IO.Directory.EnumerateFiles(dir, "*.ic[cm]").Any())
                {
                    return true;
                }
            }
        }
        catch
        {
        }
        return false;
    }


    internal int ColorCalibrationLevel
    {
        get
        {
            try
            {
                if (_hw?.IsGcuConnected != true)
                {
                    // EC 无 GCU：档位由云端/本地标准 ICC 文件决定（default/sRGB/P3/AdobeRGB）。
                    return Math.Clamp(Math.Max(1, MechrevoLite.Display.IccHelper.HighestStandardLevel()), 1, 4);
                }
                int level = _hw?.MqttColorCalibrationLevel ?? L_Mechrevo.WpfP0.Services.WpfBackend.ColorCalibrationLevel();
                return Math.Clamp(level, 1, 4);
            }
            catch
            {
                return 1;
            }
        }
    }

    /// <summary>当前后端是否提供了 GCU 色彩档位表；没有时改用本地软件色彩增强。</summary>
    private bool HasGcuDisplayProfiles
    {
        get
        {
            try
            {
                return _hw?.DisplayEffectProfiles.Count > 0;
            }
            catch
            {
                return false;
            }
        }
    }

    internal async Task<bool> ApplyDisplayEffectProfileAsync(string mode)
    {
        try
        {
            if (_hw?.IsNucUmiFamily == true)
            {
                return SoftwareColorEnhancement.Apply(mode);
            }
            if (_service == null || _hw == null || !_hw.DisplayEffectProfiles.TryGetValue(mode, out DisplayEffectProfile? profile))
            {
                // 40 系等部分 GCU 不上报 ProfileNameList；此时用本地 gamma/矩阵色彩增强，
                // 保证档位按钮实际有可见效果，而不是返回失败。
                Logger.WriteLine("[display-effect] GCU 无档位表，改用本地软件色彩增强 mode=" + mode
                    + " · GCU 档位名=" + (_hw.DisplayEffectProfiles.Count == 0
                        ? "（空）"
                        : string.Join("/", _hw.DisplayEffectProfiles.Keys)));
                return SoftwareColorEnhancement.Apply(mode);
            }
            return await _service.ApplyDisplayEffectProfile(profile).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal async Task RequestDisplayEffectStatusAsync()
    {
        try
        {
            if (_hw?.IsNucUmiFamily == true) return;
            if (_service != null)
            {
                await _service.RequestDisplayEffectStatus().ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    internal void SyncTongfangEcQuickSwitches()
    {
        if (_hw is { IsNucUmiFamily: true } hw)
        {
            SyncQuickMirrors(hw, () => TongfangEcQuickSwitches.Sync(hw));
        }
    }

    internal void SyncEcExperimentalQuickSwitches()
    {
        if (_hw is { UsesBaolongda: false, IsNucUmiFamily: false } hw)
        {
            SyncQuickMirrors(hw, () =>
            {
                using (L_Mechrevo.WpfP0.Services.UiTrace.Phase("ec-quick-nuc"))
                {
                    TongfangEcQuickSwitches.Sync(hw);
                }
                using (L_Mechrevo.WpfP0.Services.UiTrace.Phase("ec-quick-clamp"))
                {
                    if (TongfangEcQuickSwitches.TryReadFanBoostFromDriver(out bool fanBoost))
                    {
                        hw.QuickSwitches["fanboost"] = fanBoost;
                    }
                }
            });
        }
    }

    private static readonly string[] QuickMirrorKeys = { "fnkey", "webcam", "winkey", "touchpad", "acrecovery", "fanboost", "usb" };

    private void SyncQuickMirrors(MechrevoHw hw, Action read)
    {
        bool? Value(string key) => hw.QuickSwitches.TryGetValue(key, out bool on) ? on : null;
        var previous = Array.ConvertAll(QuickMirrorKeys, Value);
        read();
        lock (_quickStateCacheGate)
        {
            for (int i = 0; i < QuickMirrorKeys.Length; i++)
            {
                string key = QuickMirrorKeys[i];
                if (previous[i] != Value(key)) _quickStateCache.Remove(key);
            }
        }
    }

    private bool TrySetEcQuickSwitch(string key, bool on, out string detail)
    {
        detail = "";
        MechrevoHw? hw = _hw;
        if (hw == null || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsBaolongda || L_Mechrevo.WpfP0.Services.WpfBackend.MachineIsNucUmiFamily)
        {
            return false;
        }
        try
        {
            bool ok;
            bool confirmed = false;
            switch (key)
            {
                case "fanboost":
                    ok = hw.TrySetEcFanBoost(on, out confirmed)
                        || hw.TrySetFanBoostViaBackend(on, out confirmed);
                    break;
                case "fnkey":
                    ok = TongfangEcQuickSwitches.TrySetFnLock(on, out confirmed);
                    break;
                case "camera":
                    ok = TongfangEcQuickSwitches.TrySetCamera(on, out confirmed);
                    break;
                case "winkey":
                    ok = TongfangEcQuickSwitches.TrySetWinKeyLock(on, out confirmed);
                    break;
                case "touchpad":
                    // 宝龙达走厂商通道（功能号 12）；不适用时才退到 Windows 触摸板开关。
                    if (hw.UsesBaolongda && hw.TrySetTouchpadViaBackend(on, out confirmed))
                    {
                        ok = true;
                        hw.QuickSwitches["touchpad"] = on;
                    }
                    else
                    {
                        ok = TongfangEcQuickSwitches.TrySetTouchpad(on, out confirmed);
                    }
                    break;
                case "acrecovery":
                    ok = TongfangEcQuickSwitches.TrySetAcRecovery(on, out confirmed);
                    break;
                case "copilot":
                    ok = TongfangEcQuickSwitches.TrySetCopilot(on, out confirmed);
                    break;
                default:
                    return false;
            }
            if (ok)
            {
                hw.QuickSwitches[key] = on;
            }
            detail = "ok=" + ok + " confirmed=" + confirmed;
            return ok;
        }
        catch (Exception ex)
        {
            detail = ex.GetType().Name + " " + ex.Message;
            return false;
        }
    }

    /// <summary>摄像头设备状态异步回读；PnP 枚举不能阻塞 UI 线程。</summary>
    internal void SyncCameraQuickState()
    {
        MechrevoHw? hw = _hw;
        if (hw == null || Interlocked.Exchange(ref _cameraSyncBusy, 1) != 0)
        {
            return;
        }
        _ = Task.Run(() =>
        {
            try
            {
                if (CameraPnpControl.TryGetEnabled(out bool enabled, out _))
                {
                    Volatile.Write(ref _cameraQuickState, enabled ? 1 : 0);
                    hw.QuickSwitches["webcam"] = enabled;
                }
            }
            catch
            {
            }
            finally
            {
                Interlocked.Exchange(ref _cameraSyncBusy, 0);
            }
        });
    }

    /// <summary>用户刚切换摄像头时立即更新读数，避免后台回读把 UI 拉回旧值。</summary>
    internal void SetCameraQuickState(bool on)
    {
        Volatile.Write(ref _cameraQuickState, on ? 1 : 0);
        if (_hw != null)
        {
            _hw.QuickSwitches["webcam"] = on;
        }
    }

    internal void MarkUserModeSwitch()
    {
        try
        {
            _service?.MarkUserModeSwitch();
        }
        catch
        {
        }
    }

    internal async Task<int> RefreshCurrentModeAsync()
    {
        try
        {
            if (_hw?.IsNucUmiFamily == true)
            {
                return MechrevoLite.Hardware.NucPerformanceMode.TryReadVisualMode(out int nucMode) ? nucMode : -1;
            }
            if (MechrevoLite.Hardware.XingyaoPerformanceMode.IsApplicable(_hw)
                && MechrevoLite.Hardware.XingyaoPerformanceMode.TryReadVisualMode(out int xyMode, out _))
            {
                return xyMode;
            }
            return _service == null ? -1 : await _service.RefreshCurrentModeAsync(_service.CurrentMode).ConfigureAwait(false);
        }
        catch
        {
            return -1;
        }
    }

    internal async Task<MechrevoService.ModeSwitchResult> SwitchModeResultAsync(int mode)
    {
        try
        {
            if (_service == null)
            {
                return MechrevoService.ModeSwitchResult.Failed;
            }
            return await _service.SwitchMode(mode).ConfigureAwait(false);
        }
        catch
        {
            return MechrevoService.ModeSwitchResult.Failed;
        }
    }

    internal async Task<bool> SwitchModeAsync(int mode)
    {
        return await SwitchModeResultAsync(mode).ConfigureAwait(false) == MechrevoService.ModeSwitchResult.Ok;
    }

    internal async Task<bool> SetBatteryModeAsync(int mode)
    {
        try
        {
            if (_hw?.IsNucUmiFamily == true)
            {
                bool ok = NucBatteryMode.TrySet(mode, out string detail);
                Logger.WriteLine("[nuc-battery] " + detail);
                if (ok) _nucBatteryMode = mode;
                return ok;
            }
            return _hw != null && await _hw.SetBatteryProtection(mode).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal async Task<bool> SwitchAutoRefreshAsync(bool on)
    {
        try
        {
            return _service != null && await _service.SwitchAutoRefreshRate(on).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>通道判据统一在 <see cref="L_Mechrevo.WpfP0.Services.WpfBackend.SwitchLocalDimmingAsync"/>（避免两处各写一套）。</summary>
    internal Task<bool> SwitchLocalDimmingAsync(bool on)
        => L_Mechrevo.WpfP0.Services.WpfBackend.SwitchLocalDimmingAsync(on);

    internal async Task<bool> SwitchRefreshRateAsync(int hz)
    {
        try
        {
            return _service != null && await _service.SwitchRefreshRate(hz).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal async Task<bool> SwitchQuickAsync(string key, bool on)
    {
        if (string.Equals(key, "micmute", StringComparison.OrdinalIgnoreCase))
        {
            // 界面上的「开」表示录音可用，Core 的命令仍以静音为语义。
            return MechrevoLite.Helpers.MicrophoneService.SetMuted(!on);
        }
        bool ok = await SwitchQuickCoreAsync(key, on).ConfigureAwait(false);
        if (ok)
        {
            // 开关成功后立刻丢掉状态缓存，并短期以目标值为准：
            // 否则界面下一次刷新可能先读到旧值 / 硬件回读还没稳定（看起来像开关自己弹回去）。
            NoteQuickStateApplied(key, on);
        }
        // 强冷只有快捷开关一个入口（自定义档不再保存）：把用户最后一次选择记下来，开机按它补发。
        if (ok && string.Equals(key, "fanboost", StringComparison.OrdinalIgnoreCase)
            && (!on || _hw?.UsesBaolongda != true || MechrevoHw.FanBoostActive))
        {
            try
            {
                MechrevoLite.AppConfig.Set("fanboost_quick", on ? 1 : 0);
                MechrevoLite.AppConfig.Flush();
                Logger.WriteLine("[fan] 强冷快捷开关记忆 ⇒ " + (on ? "开" : "关"));
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[fan] 强冷记忆写入失败（已吞掉）：" + ex.Message);
            }
        }
        return ok;
    }

    private async Task<bool> SwitchQuickCoreAsync(string key, bool on)
    {
        try
        {
            // ⭐ task-24：息屏（monitoroff）由 Core VirtualDisplayBlank 接管（等价旧 SettingsForm.ApplyQuickMonitorOffAsync）。
            //   放在 _service 判空之前：息屏是纯显示层动作，不需要 GCU/MQTT 服务连接；
            //   原 taskbarautohide/transparency/darktheme/sleep* 分支保持不动。
            //   一次性语义：on=true 启动息屏（失败返回 false 供 UI 回弹并已记日志），on=false 无动作返回 false。
            if (L_Mechrevo.WpfP0.Services.VirtualDisplayBlankService.TryHandleQuickSwitch(key, on, out bool blankConfirmed))
            {
                return blankConfirmed;
            }
            if (string.Equals(key, "winupdate", StringComparison.OrdinalIgnoreCase))
            {
                WindowsUpdateGuard.Result result = WindowsUpdateGuard.SetDisabled(on);
                Logger.WriteLine("[winupdate] " + (on ? "禁用" : "恢复") + " · " + result.UserDetail());
                return result.Ok;
            }
            bool? systemResult = SetSystemQuick(key, on);
            if (systemResult.HasValue)
            {
                return systemResult.Value;
            }
            if (string.Equals(key, "gcuosd", StringComparison.OrdinalIgnoreCase))
            {
                // GCU 自己的 OSD：走 MechrevoService.SwitchQuick("osd")，
                // 不改 lm_osd_enabled（那是 LM 自身 OSD）。
                bool gcuOsdOk = _service != null && await _service.SwitchQuick("osd", on).ConfigureAwait(false);
                Logger.WriteError("[gcuosd] " + (on ? "显示" : "隐藏") + " ⇒ " + gcuOsdOk);
                return gcuOsdOk;
            }
            if (string.Equals(key, "osd", StringComparison.OrdinalIgnoreCase))
            {
                MechrevoLite.AppConfig.Set("lm_osd_enabled", on ? 1 : 0);
                MechrevoLite.AppConfig.Flush();
                if (on) OsdService.Show("", WpfStrings.QuickOsd, WpfStrings.StateOn);
                Logger.WriteError("[osd] 本地 OSD 开关=" + on);
                return true;
            }
            // 星耀 WMAA 快捷开关不依赖 GCU service。
            if (MechrevoLite.Hardware.XingyaoQuickSwitch.IsApplicable(_hw)
                && (key is "winkey" or "fnkey" or "copilot" or "touchpad")
                && MechrevoLite.Hardware.XingyaoQuickSwitch.TrySet(key, on, out string xingyaoDetail))
            {
                Logger.WriteLine("[xingyao-quick] " + xingyaoDetail);
                return true;
            }
            // 关机 USB 供电：GCU 在线时走绝对 ON/OFF 命令，拿得到设备状态；
            // 没有 GCU 时走 同方 EC 电平写并回读确认，开关状态以软件记忆（usb_charge）为准。
            bool usbCharger = string.Equals(key, "usb", StringComparison.OrdinalIgnoreCase);
            if (usbCharger && _service != null && _hw?.IsGcuConnected == true)
            {
                bool usbOk = await _service.SwitchUsbCharger(on).ConfigureAwait(false);
                Logger.WriteError("[usb] GCU 绝对开关 " + (on ? "开" : "关") + " ⇒ " + usbOk);
                return usbOk;
            }
            if (usbCharger)
            {
                if (_service != null)
                {
                    bool ecUsbOk = _service.SwitchUsbViaEc(on);
                    Logger.WriteError("[usb] 同方 EC 电平写 " + (on ? "开" : "关") + " ⇒ " + ecUsbOk);
                    return ecUsbOk;
                }
                bool levelOk = TongfangEcQuickSwitches.TrySetUsbChargingLevel(on, out bool levelConfirmed);
                if (levelConfirmed)
                {
                    MechrevoLite.AppConfig.Set("usb_charge", on ? 1 : 0);
                    MechrevoLite.AppConfig.Flush();
                    if (_hw != null) _hw.QuickSwitches["usb"] = on;
                }
                Logger.WriteError("[usb] 同方 EC 电平写（无服务实例）" + (on ? "开" : "关") + " ⇒ 写=" + levelOk + " 确认=" + levelConfirmed);
                return levelConfirmed;
            }
            if (TrySetEcQuickSwitch(key, on, out string ecDetail))
            {
                Logger.WriteError("[quick] 快捷开关·" + MechrevoLite.Hardware.TongfangEcQuickSwitches.DescribeChannel(key)
                    + " · " + key + "=" + on + "：" + ecDetail);
                return true;
            }
            if (_service == null)
            {
                return false;
            }
            if (string.Equals(key, "fanboost", StringComparison.OrdinalIgnoreCase))
            {
                return await _service.SwitchFanBoost(on).ConfigureAwait(false);
            }
            return await _service.SwitchQuick(key, on).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal async Task<bool> SetColorCalibrationAsync(int mode)
    {
        try
        {
            if (_hw?.IsNucUmiFamily == true)
            {
                // NUC/UMI 没有 GCU 校色通道：原生/关闭只清本地 ICC，不做任何 MQTT。
                if (mode <= 1)
                {
                    // EC 默认档：有默认 ICC 就应用默认文件，否则清掉本地关联。
                    string factory = MechrevoLite.Display.IccHelper.EnsureFactoryIccBound();
                    string factoryPath = string.IsNullOrWhiteSpace(factory)
                        ? ""
                        : System.IO.Path.Combine(MechrevoLite.Display.IccHelper.OfficialIccDir, factory);
                    if (!string.IsNullOrWhiteSpace(factoryPath) && System.IO.File.Exists(factoryPath))
                    {
                        return await Task.Run(() => MechrevoLite.Display.IccHelper.ApplyIcc(factoryPath)).ConfigureAwait(false);
                    }
                    await Task.Run(MechrevoLite.Display.IccHelper.ClearAllIcc).ConfigureAwait(false);
                    return true;
                }
                return false;
            }
            if (MechrevoLite.Hardware.GcuEcMode.IsEcMode
                || _service == null
                || _hw?.IsGcuConnected != true)
            {
                // EC 模式没有 GCU：档位映射到云端/本地标准 ICC 文件，不走 GCU。
                if (mode <= 1)
                {
                    await Task.Run(MechrevoLite.Display.IccHelper.ClearAllIcc).ConfigureAwait(false);
                    return true;
                }
                string? icc = MechrevoLite.Display.IccHelper.FindStandardIcc(mode);
                if (string.IsNullOrWhiteSpace(icc))
                {
                    return false;
                }
                string path = System.IO.Path.Combine(MechrevoLite.Display.IccHelper.OfficialIccDir, icc);
                if (!System.IO.File.Exists(path))
                {
                    return false;
                }
                return await Task.Run(() => MechrevoLite.Display.IccHelper.ApplyIcc(path)).ConfigureAwait(false);
            }
            return _service != null && await _service.SetColorCalibration(mode).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal bool FanTierSupported => EcFanTier.InUse;

    /// <summary>该性能模式是否允许改风扇三档（判定在后端声明里，界面只读结果）。</summary>
    internal bool FanTierAllows(string? modeId) => EcFanTier.InUse;

    /// <summary>读回当前风扇档（0=慢 1=中 2=快，读不到返回 -1）。</summary>
    internal int FanTierCurrent(string? modeId) => EcFanTier.ResolveForUi(modeId);

    internal int ReadFanTierExact() => EcFanTier.ReadExact();

    /// <summary>该模式下记住的风扇档（0..2）。</summary>
    internal int FanTierRemembered(string? modeId) => EcFanTier.LastTierFor(modeId);

    /// <summary>切换风扇档，并按当前模式分别记忆。</summary>
    internal bool ApplyFanTier(int tier, string? modeId) => EcFanTier.TrySet(tier, modeId);

    internal bool GpuOcSupported
    {
        get
        {
            MechrevoHw? hw = _hw;
            // 0.293.5.1 基线：只要 GCU 能力位承认超频就显示，不按载荷变体号硬屏蔽。
            // 没有独显的机型不显示显卡超频（能力位缺省为「可用」时的兜底要靠硬件事实，不能只看服务在不在）。
            if (hw == null || !hw.HasDiscreteGpu)
            {
                return false;
            }
            return (L_Mechrevo.WpfP0.Services.WpfBackend.MachineGcuConnected || _service == null)
                && (hw.SupportsGpuOverclock || L_Mechrevo.WpfP0.Services.WpfBackend.CapabilityFlag("OverclockSettings") || hw.GcuGpuOverclockAvailable
                    || _service == null);
        }
    }

    internal async Task<bool> ApplyGpuOverclockAsync(bool on, bool rememberIntent = true)
    {
        try
        {
            if (_service != null)
            {
                return await _service.ApplyGpuOverclock(on, rememberIntent).ConfigureAwait(false);
            }
            MechrevoHw? hw = _hw;
            if (hw == null)
            {
                return false;
            }
            // 非狂暴档不能生效：只记意图、不下发。判据必须走 probe 的 IsGpuOcTurboNow（含 EC 回读）。
            if (on && !IsGpuOcTurboNow())
            {
                Logger.WriteError("[gpu-oc] 当前档位不是狂暴 ⇒ 不启用超频（记忆保留）");
                return false;
            }
            bool direct = await Task.Run(() =>
            {
                if (!hw.EnsureDirectGpuOverclock())
                {
                    Logger.WriteError("[gpu-oc] EC直写初始化失败");
                    return false;
                }
                if (on)
                {
                    bool restored = hw.RestoreDirectGpuOverclockProfile(0);
                    Logger.WriteError("[gpu-oc] EC直写恢复配置档=" + restored);
                    hw.TryGetDirectGpuOverclockReadback(out int core, out int memory);
                    if (core == 0)
                    {
                        bool coreOk = hw.TrySetDirectGpuOverclockField("GpuCoreClockOffsetOC", 105);
                        Logger.WriteError("[gpu-oc] EC直写默认核心偏移 +105 ⇒ " + coreOk);
                    }
                    if (memory == 0)
                    {
                        bool memOk = hw.TrySetDirectGpuOverclockField("GpuMemoryClockOffsetOC", 500);
                        Logger.WriteError("[gpu-oc] EC直写默认显存偏移 +500 ⇒ " + memOk);
                    }
                }
                bool written = hw.TrySetDirectGpuOverclockField("OverClockingSwitch", on ? 1 : 0);
                Logger.WriteError("[gpu-oc] EC直写开关=" + on + " ⇒ " + written);
                return written;
            }).ConfigureAwait(false);
            if (direct && rememberIntent)
            {
                MechrevoService.SaveGpuOcIntent(on);
            }
            return direct;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// （显卡超频记忆重放）：开关状态由硬件层记忆（gpu_oc），开机按记忆补发一次。
    /// 只在下发通道可用且当前是狂暴档时重放；非狂暴档不生效、也不重放（记忆保留）。
    /// </summary>
    internal async Task<bool> ReplayGpuOcOnStartupAsync()
    {
        if (Volatile.Read(ref _gpuOcReplayDone) == 1)
        {
            return false;
        }
        if (Interlocked.CompareExchange(ref _gpuOcReplayStarted, 1, 0) != 0)
        {
            return false;
        }
        try
        {
            if (Interlocked.Increment(ref _gpuOcReplayAttempts) > 3)
            {
                Volatile.Write(ref _gpuOcReplayDone, 1);
                Logger.WriteLine("[gpu-oc] 开机重放：本次开机已尝试 3 次 ⇒ 不再重放");
                return false;
            }
            if (!MechrevoService.GpuOcIntentOn)
            {
                Volatile.Write(ref _gpuOcReplayDone, 1);
                Logger.WriteLine("[gpu-oc] 开机重放：记忆为关 ⇒ 跳过");
                return false;
            }
            if (!GpuOcSupported)
            {
                // 能力位可能还没到：不置“已完成”，等后续那次再判。
                Logger.WriteLine("[gpu-oc] 开机重放：暂未拿到超频能力位 ⇒ 稍后再判");
                return false;
            }
            // 档位重放可能同时在别处下发，先等一拍再判档位（狂暴才生效）。
            if (!IsGpuOcTurboNow())
            {
                await Task.Delay(3000).ConfigureAwait(false);
                try
                {
                    await RefreshCurrentModeAsync().ConfigureAwait(false);
                }
                catch
                {
                }
            }
            if (!IsGpuOcTurboNow())
            {
                // 档位重放可能还没跑完：不置“已完成”，让后续（最终同步）那次再判一次。
                Logger.WriteError("[gpu-oc] 开机重放：当前不是狂暴档 ⇒ 不重放（记忆保留）");
                return false;
            }
            bool ok = await ApplyGpuOverclockAsync(true).ConfigureAwait(false);
            if (!ok)
            {
                await Task.Delay(1000).ConfigureAwait(false);
                ok = await ApplyGpuOverclockAsync(true).ConfigureAwait(false);
            }
            if (ok)
            {
                Volatile.Write(ref _gpuOcReplayDone, 1);
            }
            Logger.WriteError("[gpu-oc] 开机重放：按记忆开启显卡超频 ⇒ " + ok);
            return ok;
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[gpu-oc] 开机重放失败：" + ex.Message);
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _gpuOcReplayStarted, 0);
        }
    }

    /// <summary>显卡超频当前是否已经与期望一致（开机重放用：一致就不重复下发）。</summary>
    internal bool IsGpuOcAlreadyApplied(int core, int mem)
    {
        try
        {
            MechrevoHw? hw = _hw;
            if (hw == null || !hw.GpuOverclockEnabled)
            {
                return false;
            }
            if (_service == null)
            {
                if (!hw.TryGetDirectGpuOverclockReadback(out int directCore, out int directMemory))
                {
                    return false;
                }
                return directCore == core && directMemory == mem;
            }
            return hw.EffectiveGpuCoreClockOffset == core && hw.EffectiveGpuMemoryClockOffset == mem;
        }
        catch
        {
            return false;
        }
    }

    private bool IsGpuOcTurboNow()
    {
        MechrevoHw? hw = _hw;
        if (hw == null)
        {
            return false;
        }
        return CurrentMode == 1 || MechrevoService.GpuOcModeIsTurbo(hw);
    }

    /// <summary>按指定 core/mem 应用显卡超频（自定义档启动恢复用；EC 路走 NVAPI P0）。</summary>
    internal async Task<bool> ApplyGpuOverclockValuesAsync(bool on, int core, int memory)
    {
        try
        {
            MechrevoHw? hw = _hw;
            if (hw == null)
            {
                return false;
            }
            bool coreOut = hw.GpuCoreOffsetMaximum > hw.GpuCoreOffsetMinimum
                && (core > hw.GpuCoreOffsetMaximum || core < hw.GpuCoreOffsetMinimum);
            bool memOut = hw.GpuMemoryOffsetMaximum > hw.GpuMemoryOffsetMinimum
                && (memory > hw.GpuMemoryOffsetMaximum || memory < hw.GpuMemoryOffsetMinimum);
            if (on && _service != null && (coreOut || memOut))
            {
                bool nvOk = MechrevoLite.Gpu.NvapiPStates.TrySetP0Offsets(core, memory, out int ac, out int am);
                Logger.WriteError("[gpu-oc] 自定义超范围 ⇒ NVAPI P0 core=" + core + " mem=" + memory
                    + " ok=" + nvOk + " 回读=" + ac + "/" + am);
                if (nvOk)
                {
                    await _service.ApplyGcuGpuOverclock(false, 0, 0).ConfigureAwait(false);
                    return true;
                }
            }
            if (_service != null)
            {
                return await _service.ApplyGcuGpuOverclock(on, core, memory).ConfigureAwait(false);
            }
            return await Task.Run(() =>
            {
                if (!hw.EnsureDirectGpuOverclock())
                {
                    Logger.WriteError("[gpu-oc] EC直写初始化失败");
                    return false;
                }
                if (on)
                {
                    bool coreOk = hw.TrySetDirectGpuOverclockField("GpuCoreClockOffsetOC", core);
                    bool memOk = hw.TrySetDirectGpuOverclockField("GpuMemoryClockOffsetOC", memory);
                    Logger.WriteError("[gpu-oc] EC直写自定义 core=" + core + " mem=" + memory + " ⇒ " + coreOk + "/" + memOk);
                }
                bool ok = hw.TrySetDirectGpuOverclockField("OverClockingSwitch", on ? 1 : 0);
                Logger.WriteError("[gpu-oc] EC直写开关=" + on + " ⇒ " + ok);
                return ok;
            }).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>色彩增强开关 + 档位下发：GCU 侧切换是异步的，先等一拍再下发档位，最后再补一次，避免首次开启被状态包盖掉。</summary>
    /// <summary>色彩增强开关 + 档位下发：GCU 档位表可能在启动后异步到达，失败时请求状态并重试。</summary>
    internal async Task<bool> ApplyDisplayEffectAsync(bool on, string? mode)
    {
        // NUC/UMI 没有 GCU Display/Control；色彩增强是本地软件 gamma/matrix，不能走 GCU 状态请求。
        if (_hw?.IsNucUmiFamily == true)
        {
            string target = string.IsNullOrWhiteSpace(mode)
                ? (MechrevoLite.AppConfig.GetString("display_effect_mode") ?? "")
                : mode;
            if (on)
            {
                if (string.IsNullOrWhiteSpace(target)) target = "VibrantMode";
                bool applied = MechrevoLite.Hardware.SoftwareColorEnhancement.Apply(target);
                Logger.WriteLine("[nuc-color] software color effect mode=" + target + " ok=" + applied);
                return applied;
            }
            bool reset = MechrevoLite.Hardware.SoftwareColorEnhancement.Reset();
            Logger.WriteLine("[nuc-color] software color reset ok=" + reset);
            return reset;
        }
        bool ok = await SetDisplayEffectSwitchAsync(on).ConfigureAwait(false);
        if (!ok)
        {
            return false;
        }
        if (!on)
        {
            await RequestDisplayEffectStatusAsync().ConfigureAwait(false);
            return true;
        }
        if (string.IsNullOrWhiteSpace(mode))
        {
            mode = _hw?.DisplayEffectMode;
        }
        if (string.IsNullOrWhiteSpace(mode))
        {
            return false;
        }
        for (int attempt = 0; attempt < 6; attempt++)
        {
            await Task.Delay(160).ConfigureAwait(false);
            bool applied = await ApplyDisplayEffectProfileAsync(mode).ConfigureAwait(false);
            await RequestDisplayEffectStatusAsync().ConfigureAwait(false);
            if (applied)
            {
                // 状态包可能稍后覆盖，最后一次档位在状态请求之后补发。
                await Task.Delay(120).ConfigureAwait(false);
                await ApplyDisplayEffectProfileAsync(mode).ConfigureAwait(false);
                return true;
            }
        }
        return false;
    }

    internal async Task<bool> SetDisplayEffectSwitchAsync(bool on)
    {
        try
        {
            if (_hw?.IsNucUmiFamily == true)
            {
                return on
                    ? SoftwareColorEnhancement.Apply(MechrevoLite.AppConfig.GetString("display_effect_mode"))
                    : SoftwareColorEnhancement.Reset();
            }
            // GCU 的档位表是启动后异步上报的：即使此刻还没拿到表，开关也必须发给 GCU，
            // 否则之后切档位时 GCU 侧仍是「效果关」，表现为切换档位不生效。
            if (_service != null)
            {
                bool sent = await _service.SetDisplayEffectSwitch(on).ConfigureAwait(false);
                if (sent)
                {
                    return true;
                }
            }
            // 没有 GCU 通道（或下发失败）才退回本地软件色彩增强。
            return on
                ? SoftwareColorEnhancement.Apply(MechrevoLite.AppConfig.GetString("display_effect_mode"))
                : SoftwareColorEnhancement.Reset();
        }
        catch
        {
            return false;
        }
    }

    internal async Task<bool> SetKeyboardPowerAsync(bool on)
    {
        if (LightPreviewSkip("keyboard-power:" + on))
        {
            return true;
        }
        try
        {
            if (_service != null)
            {
                return await _service.SetKeyboardPower(on).ConfigureAwait(false);
            }
            if (GcuEcKeyboard.Active)
            {
                // EC 模式：按探测到的键盘类型分流；HID 由 KeyboardRgb 路径处理，这里不碰 EC。
                return GcuEcKeyboard.ApplyFromSettings(null, on);
            }
            if (_hw?.IsUmiMachine != true && NucKeyboardLighting.IsSingleZone())
            {
                int level = NucKeyboardLighting.TryReadBrightness(out int current) && current > 0 ? current : 3;
                NucKeyboardLighting.Apply("Single", on, on ? level : 0, 1, unchecked((int)0xFFFFFFFF), Array.Empty<int>());
                return true;
            }
            if (EcKeyboardLight.IsChannelAvailable())
            {
                return EcKeyboardLight.TrySetPower(on);
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>预览版：灯光下发一律跳过，只回报成功（开关不回弹、不碰硬件）。</summary>
    private static bool LightPreviewSkip(string what)
    {
        if (!L_Mechrevo.WpfP0.Services.LightPreviewMode.Enabled)
        {
            return false;
        }
        Logger.WriteErrorIfChanged("light-preview-" + what, "[light-preview] 跳过灯光下发 · " + what);
        return true;
    }

    internal async Task<bool> SetLightPowerAsync(string topic, bool on)
    {
        if (LightPreviewSkip("power:" + topic))
        {
            return true;
        }
        try
        {
            if (string.Equals(topic, "Keyboard/Ctrl", StringComparison.Ordinal))
            {
                return await SetKeyboardPowerAsync(on).ConfigureAwait(false);
            }
            if (_hw?.IsNucUmiFamily == true && string.Equals(topic, "HidLightbar/Ctrl", StringComparison.Ordinal))
            {
                bool local = UmiLightbar.SetPower(on);
                bool? state = UmiLightbar.TryReadStatus(out bool readOn, out _, out _, out _) ? readOn : (bool?)null;
                if (state == on)
                {
                    return true;
                }
                // EC 写返回成功但回读没变：再走一次 GCU/服务通道，避免「点了关不掉」。
                bool remote = _service != null && await _service.SetLightPower(topic, on).ConfigureAwait(false);
                Logger.WriteError("[umi-lightbar] 电源回读不匹配 requested=" + on + " read=" + state?.ToString() + " local=" + local + " remote=" + remote);
                return local || remote;
            }
            if (MechrevoLite.Hardware.GcuEcExperimental.LocalFanCurve)
            {
                string localDetail;
                bool localOk = topic switch
                {
                    "HidLightbar/Ctrl" => IteLightingLocal.TryApplyLightbar("Single", on, 4, 0, unchecked((int)0xFFFFFFFF), out localDetail),
                    "HidLightbar_Hinge/Ctrl" => IteLightingLocal.TryApplyHinge("Single", on, 4, 0, unchecked((int)0xFFFFFFFF), out localDetail),
                    "HidLightbar_Logo/Ctrl" => IteLightingLocal.TryApplyLogo("Single", on, 4, 0, unchecked((int)0xFFFFFFFF), out localDetail),
                    _ => false
                };
                if (localOk) return true;
            }
            return _service != null && await _service.SetLightPower(topic, on).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal async Task<bool> SetKeyboardEffectAsync(string effect)
    {
        if (LightPreviewSkip("keyboard:" + effect))
        {
            return true;
        }
        try
        {
            (int light, int speed, Color? color) = ReadLightArgs("Keyboard/Ctrl", effect, keyboard: true);
            if (_service != null)
            {
                return await _service.SetKeyboardEffect(effect, light, speed, "None", color, true).ConfigureAwait(false);
            }
            if (GcuEcKeyboard.Active)
            {
                return GcuEcKeyboard.ApplyFromSettings(effect, true, light);
            }
            if (_hw?.IsUmiMachine != true && NucKeyboardLighting.IsSingleZone())
            {
                int argb = color?.ToArgb() ?? unchecked((int)0xFFFFFFFF);
                NucKeyboardLighting.Apply(effect, true, light, speed, argb, Array.Empty<int>());
                return true;
            }
            if (EcKeyboardLight.IsChannelAvailable())
            {
                bool on = !string.Equals(effect, "Off", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(effect, "None", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(effect, "关闭", StringComparison.Ordinal);
                return EcKeyboardLight.TrySetPower(on);
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal bool SupportsLightbar
    {
        get
        {
            try
            {
                if (MechrevoLite.Hardware.GcuEcExperimental.LocalLightbar)
                {
                    return true;
                }
                return _hw?.SupportsLightbar ?? false;
            }
            catch
            {
                return false;
            }
        }
    }

    internal bool SupportsHingeLight => (_hw?.SupportsHingeLight == true)
        || (MechrevoLite.Hardware.GcuEcExperimental.LocalHingeLight);

    internal bool SupportsSyncLight => _hw?.SupportsSyncLight == true;

    private static (int Light, int Speed, Color? Color) ReadLightArgs(string topic, string effect, bool keyboard)
    {
        try
        {
            MechrevoLite.Contracts.LightChannelSettings settings = MechrevoLite.Hardware.LightingSettingsStore.Load(topic, effect);
            // 键盘：宝龙达用实际 ARGB；非宝龙达只有 Single 带颜色（原版 SettingsForm/RgbForm 逐字如此）。
            // 灯带/Logo/铰链/同步：原版 LightForm 对所有单色系效果带颜色。
            bool baolongda = L_Mechrevo.WpfP0.Services.WpfBackend.Hw?.UsesBaolongda == true;
            Color? color;
            if (keyboard)
            {
                color = baolongda
                    ? Color.FromArgb(settings.EffectiveColorArgb())
                    : (string.Equals(effect, "Single", StringComparison.Ordinal)
                        ? Color.FromArgb(settings.ColorArgb)
                        : null);
            }
            else
            {
                color = MechrevoLite.Contracts.KeyboardFirmwareEffects.IsSingleColorEffect(effect)
                    ? Color.FromArgb(settings.ColorArgb)
                    : null;
            }
            return (settings.Light, settings.Speed, color);
        }
        catch
        {
            return (4, 1, null);
        }
    }

    internal async Task<bool> SetHingeEffectAsync(string effect)
    {
        if (LightPreviewSkip("hinge:" + effect))
        {
            return true;
        }
        try
        {
            (int light, int speed, Color? color) = ReadLightArgs("HidLightbar_Hinge/Ctrl", effect, keyboard: false);
            if (MechrevoLite.Hardware.GcuEcExperimental.LocalHingeLight)
            {
                return IteLightingLocal.TryApplyHinge(effect, true, light, speed,
                    color?.ToArgb() ?? unchecked((int)0xFFFFFFFF), out _);
            }
            return _service != null && await _service.SetLightEffect("HidLightbar_Hinge/Ctrl", effect, light, speed, "None", color, true).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal async Task<bool> SetSyncEffectAsync(string effect)
    {
        if (LightPreviewSkip("sync:" + effect))
        {
            return true;
        }
        try
        {
            (int light, int speed, Color? color) = ReadLightArgs("HidLightbar_Sync/Ctrl", effect, keyboard: false);
            return _service != null && await _service.SetLightEffect("HidLightbar_Sync/Ctrl", effect, light, speed, "None", color, true).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal bool ApplyIntelNucLightbar(string effect, int light, System.Drawing.Color? color)
    {
        return _hw?.IsNucUmiFamily == true && UmiLightbar.SetEffect(effect, color, light);
    }

    internal async Task<bool> SetLightbarEffectAsync(string effect)
    {
        if (LightPreviewSkip("lightbar:" + effect))
        {
            return true;
        }
        try
        {
            (int light, int speed, Color? color) = ReadLightArgs("HidLightbar/Ctrl", effect, keyboard: false);
            if (_hw?.IsNucUmiFamily == true)
            {
                // 灯带 Monocolor / Rainbow 都会写 RGB；不是单色效果也要带颜色，
                // 否则彩虹模式的亮度和混色不会变。
                if (color == null)
                {
                    try
                    {
                        color = System.Drawing.Color.FromArgb(
                            MechrevoLite.Hardware.LightingSettingsStore.Load("HidLightbar/Ctrl", effect).ColorArgb);
                    }
                    catch
                    {
                    }
                }
                return UmiLightbar.SetEffect(effect, color, light);
            }
            if (MechrevoLite.Hardware.GcuEcExperimental.LocalLightbar)
            {
                return IteLightingLocal.TryApplyLightbar(effect, true, light, speed,
                    color?.ToArgb() ?? unchecked((int)0xFFFFFFFF), out _);
            }
            return _service != null && await _service.SetLightEffect("HidLightbar/Ctrl", effect, light, speed, "None", color, true).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal async Task<bool> SetLogoEffectAsync(string effect)
    {
        if (LightPreviewSkip("logo:" + effect))
        {
            return true;
        }
        try
        {
            (int light, int speed, Color? color) = ReadLightArgs("HidLightbar_Logo/Ctrl", effect, keyboard: false);
            if (MechrevoLite.Hardware.GcuEcExperimental.LocalLogoLight)
            {
                return IteLightingLocal.TryApplyLogo(effect, true, light, speed,
                    color?.ToArgb() ?? unchecked((int)0xFFFFFFFF), out _);
            }
            return _service != null && await _service.SetLightEffect("HidLightbar_Logo/Ctrl", effect, light, speed, "None", color, true).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal bool HasPendingGpuRestart => GcuEcExperimental.Enabled
        ? MechrevoLite.Gpu.GpuRestartVerifier.HasPendingSinceMark()
        : MechrevoLite.Gpu.GpuRestartVerifier.HasPendingThisBoot();

    internal int PendingGpuTarget => GcuEcExperimental.Enabled
        ? MechrevoLite.Gpu.GpuRestartVerifier.PendingTargetSinceMark
        : MechrevoLite.Gpu.GpuRestartVerifier.PendingTarget;

    internal void MarkGpuRestartPending(int targetMode)
    {
        MechrevoLite.Gpu.GpuRestartVerifier.MarkPending(targetMode);
        AppConfig.Flush();
    }

    internal void ClearGpuRestartPending()
    {
        MechrevoLite.Gpu.GpuRestartVerifier.Clear();
        AppConfig.Flush();
    }

    internal int CurrentGpuMode
    {
        get
        {
            int serviceMode = _service?.CurrentGpuMode ?? -1;
            if (serviceMode >= 0)
            {
                return serviceMode;
            }
            try
            {
                if (UefiGpuMux.TryRead(out int raw, out _, out _))
                {
                    bool isAmd = _hw?.IsAmdPlatformForLimits == true || MechrevoLite.Hardware.CpuVendor.IsAmd;
                    MechrevoLite.Gpu.GpuRoute? route = MechrevoLite.Gpu.GpuRouteInference.DecodeOemDisplayMode(
                        (byte)raw, isAmd);
                    if (route.HasValue)
                    {
                        int mode = MechrevoLite.Gpu.GpuRouteInference.ToGpuMode(route.Value);
                        if (mode >= 0)
                        {
                            return mode;
                        }
                    }
                }
            }
            catch
            {
            }
            return -1;
        }
    }

    internal bool CanSwitchGpuMode(int mode)
    {
        try
        {
            return _hw?.CanSwitchGpuMode(mode) ?? false;
        }
        catch
        {
            return false;
        }
    }

    internal MechrevoBackendKind ActiveBackend
    {
        get
        {
            try
            {
                return _hw?.ActiveBackend ?? MechrevoBackendKind.None;
            }
            catch
            {
                return MechrevoBackendKind.None;
            }
        }
    }

    internal bool IsNonGcuBackend
    {
        get
        {
            MechrevoBackendKind backend = ActiveBackend;
            return backend != MechrevoBackendKind.None && backend != MechrevoBackendKind.Gcu;
        }
    }

    internal bool IsGcuConnected
    {
        get
        {
            try
            {
                return _hw?.IsGcuConnected ?? false;
            }
            catch
            {
                return false;
            }
        }
    }

    internal bool IsReconnecting
    {
        get
        {
            try
            {
                return _hw?.IsReconnecting ?? false;
            }
            catch
            {
                return false;
            }
        }
    }

    internal bool IsSessionAwaitingSubscribe
    {
        get
        {
            try
            {
                return _hw?.IsSessionAwaitingSubscribe ?? false;
            }
            catch
            {
                return false;
            }
        }
    }

    internal bool EverConnected
    {
        get
        {
            try
            {
                return (_hw?.ConnectionGeneration ?? 0) > 0;
            }
            catch
            {
                return false;
            }
        }
    }

    internal bool IsBaolongda
    {
        get
        {
            try
            {
                return _hw?.UsesBaolongda ?? false;
            }
            catch
            {
                return false;
            }
        }
    }

    internal bool SwitchGpuModeBaolongda(int mode, out bool confirmed)
    {
        confirmed = false;
        try
        {
            if (_hw == null)
            {
                return false;
            }
            int backendMode = mode == 2 ? BaolongdaWmi.GpuModeDiscrete : BaolongdaWmi.GpuModeHybrid;
            return _hw.TrySetGpuModeViaBackend(backendMode, out confirmed);
        }
        catch
        {
            return false;
        }
    }

    internal async Task<bool> SwitchGpuModeAsync(int mode)
    {
        try
        {
            return _service != null && await _service.SwitchGpuMode(mode).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal async Task<bool> RequestGpuModeRestartAsync(int mode)
    {
        try
        {
            return _service != null && await _service.RequestGpuModeRestartAsync(mode).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    internal async Task RefreshGpuModeAsync()
    {
        try
        {
            if (_service != null)
            {
                await _service.RefreshGpuModeStatus().ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    private long _quickStateRevision;
    internal long QuickStateRevision => Volatile.Read(ref _quickStateRevision);

    internal bool QuickState(string key)
    {
        if (string.Equals(key, "micmute", StringComparison.OrdinalIgnoreCase))
        {
            return MechrevoLite.Helpers.MicrophoneService.Available
                && !MechrevoLite.Helpers.MicrophoneService.IsMuted;
        }
        // 命中缓存直接返回（开关点过之后会主动失效，见 InvalidateQuickState）
        long now = Environment.TickCount64;
        long revision;
        lock (_quickStateCacheGate)
        {
            if (TryReadQuickOptimistic(key, now, out bool optimistic)) return optimistic;
            revision = _quickStateRevision;
            if (_quickStateCache.TryGetValue(key, out (bool Value, long At) cached)
                && now - cached.At < QuickStateCacheMs)
            {
                return cached.Value;
            }
        }
        bool value = QuickStateCore(key);
        lock (_quickStateCacheGate)
        {
            // 硬件回读可能与用户点击重叠。过期读数不能重新填回刚失效的缓存。
            if (TryReadQuickOptimistic(key, Environment.TickCount64, out bool optimistic)) return optimistic;
            if (_quickStateRevision == revision) _quickStateCache[key] = (value, now);
        }
        return value;
    }

    /// <summary>外部通道（热键 / 直接注入按键）改了状态后登记：短期内界面以该值为准。</summary>
    internal void NoteQuickStateApplied(string key, bool on)
    {
        if (string.IsNullOrEmpty(key))
        {
            return;
        }
        lock (_quickStateCacheGate)
        {
            _quickOptimistic[key] = (on, Environment.TickCount64);
            _quickStateCache.Remove(key);
            Interlocked.Increment(ref _quickStateRevision);
        }
    }

    /// <summary>让快捷开关状态缓存立刻失效（开关切换、外部状态变化后调用）。</summary>
    internal void InvalidateQuickState(string? key = null)
    {
        lock (_quickStateCacheGate)
        {
            Interlocked.Increment(ref _quickStateRevision);
            if (string.IsNullOrEmpty(key))
            {
                _quickStateCache.Clear();
            }
            else
            {
                _quickStateCache.Remove(key);
            }
        }
    }

    // 调用方持有 _quickStateCacheGate。乐观值不再进入 TTL 回读缓存。
    private bool TryReadQuickOptimistic(string key, long now, out bool on)
    {
        if (_quickOptimistic.TryGetValue(key, out var optimistic) && now - optimistic.At < QuickOptimisticMs)
        {
            on = optimistic.Value;
            return true;
        }
        on = false;
        return false;
    }

    private bool QuickStateCore(string key)
    {
        if (_hw == null && !string.Equals(key, "winupdate", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (string.Equals(key, "winupdate", StringComparison.OrdinalIgnoreCase))
        {
            return WindowsUpdateGuard.IsDisabled() == true;
        }
        if (string.Equals(key, "touchpad", StringComparison.OrdinalIgnoreCase))
        {
            // 宝龙达：状态以硬件功能号 12 回读为准（Windows 的 PTP 状态不随厂商通道变化）。
            if (_hw.UsesBaolongda && _hw.QuickSwitches.TryGetValue("touchpad", out bool hwTouchpad))
            {
                return hwTouchpad;
            }
            try
            {
                object? ptp = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status",
                    "Enabled", null);
                if (ptp != null)
                {
                    return Convert.ToInt32(ptp) != 0;
                }
            }
            catch
            {
            }
        }
        if (string.Equals(key, "webcam", StringComparison.OrdinalIgnoreCase))
        {
            int camera = Volatile.Read(ref _cameraQuickState);
            if (camera >= 0)
            {
                return camera == 1;
            }
        }
        if (string.Equals(key, "wifi", StringComparison.OrdinalIgnoreCase)
            && MechrevoLite.Helpers.RadioSwitch.Available(MechrevoLite.Helpers.RadioSwitchKind.Wifi)
            && MechrevoLite.Helpers.RadioSwitch.TryGet(MechrevoLite.Helpers.RadioSwitchKind.Wifi, out bool radioWifi, out _))
        {
            return radioWifi;
        }
        if (string.Equals(key, "bt", StringComparison.OrdinalIgnoreCase)
            && MechrevoLite.Helpers.RadioSwitch.Available(MechrevoLite.Helpers.RadioSwitchKind.Bluetooth)
            && MechrevoLite.Helpers.RadioSwitch.TryGet(MechrevoLite.Helpers.RadioSwitchKind.Bluetooth, out bool radioBt, out _))
        {
            return radioBt;
        }
        bool? system = ReadSystemQuick(key);
        if (system.HasValue)
        {
            return system.Value;
        }
        if (MechrevoLite.Hardware.XingyaoQuickSwitch.IsApplicable(_hw)
            && MechrevoLite.Hardware.XingyaoQuickSwitch.TryGet(key, out bool xingyaoQuick, out _))
        {
            return xingyaoQuick;
        }
        if (string.Equals(key, "logolight", StringComparison.OrdinalIgnoreCase)
            && _hw.UsesBaolongda && _hw.TryReadLogoLightViaBackend(out bool logoOn))
        {
            // 0.293.5.1：宝龙达 Logo 灯状态以硬件功能号 15 直读为准，不读 3 秒镜像。
            return logoOn;
        }
        if (string.Equals(key, "fanboost", StringComparison.OrdinalIgnoreCase))
        {
            if (_hw.UsesBaolongda) return MechrevoHw.FanBoostActive;
            if (_hw.IsNucUmiFamily)
            {
                // NUC/UMI 强冷状态来自 EC 0x751，由 TongfangEcQuickSwitches.Sync 回填。
                return _hw.QuickSwitches.TryGetValue("fanboost", out bool quickOn) && quickOn;
            }
            if (!_hw.IsGcuConnected && TongfangEcQuickSwitches.TryReadFanBoostFromDriver(out bool fanBoost))
            {
                return fanBoost;
            }
            return _hw.FanBoost;
        }
        if (string.Equals(key, "winkey", StringComparison.OrdinalIgnoreCase)
            && MechrevoLite.Hardware.TongfangEcQuickSwitches.TryReadWinKeyLock(out bool winLocked))
        {
            return winLocked;
        }
        if (string.Equals(key, "copilot", StringComparison.OrdinalIgnoreCase))
        {
            return TongfangEcQuickSwitches.TryReadCopilotFromDriver(out bool copilotOn) && copilotOn;
        }
        if (string.Equals(key, "usb", StringComparison.OrdinalIgnoreCase))
        {
            // GCU 有状态回包时优先；否则用本地持久化的用户选择。
            if (_hw?.UsbChargerSeen == true)
            {
                return _hw.UsbCharger;
            }
            return MechrevoLite.AppConfig.Get("usb_charge", 0) != 0;
        }
        if (string.Equals(key, "acrecovery", StringComparison.OrdinalIgnoreCase))
        {
            if (TongfangEcQuickSwitches.TryReadAcRecoveryFromDriver(out bool acOn))
            {
                return acOn;
            }
            return _hw?.QuickSwitches.TryGetValue("acrecovery", out bool acOld) == true && acOld;
        }
        if (string.Equals(key, "highperf", StringComparison.OrdinalIgnoreCase))
        {
            // 50 系 GCU：状态来自 GCU 的 HighPerformancePowerModeSwitch 回包。
            if (_hw?.IsGcuConnected == true
                && !_hw.UsesBaolongda
                && !_hw.IsNucUmiFamily
                && _hw.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen50
                && _hw.QuickSwitches.TryGetValue("highperf", out bool gcuHighPerf))
            {
                return gcuHighPerf;
            }
            // 非 GCU 高性能电源开关就是 LM 自己的持久化开关；
            // 不能依赖 PerfModeService 临时实例（重连/重建期间 Instance 为空会让磁贴回弹）。
            return MechrevoLite.AppConfig.Get("bd_power_overlay", 1) != 0;
        }
        if (string.Equals(key, "gcuosd", StringComparison.OrdinalIgnoreCase))
        {
            return _hw != null && _hw.QuickSwitches.TryGetValue("osd", out bool gcuOsd) && gcuOsd;
        }
        if (string.Equals(key, "osd", StringComparison.OrdinalIgnoreCase))
        {
            return MechrevoLite.AppConfig.Get("lm_osd_enabled", 1) != 0;
        }
        if (string.Equals(key, "apuboost", StringComparison.OrdinalIgnoreCase))
        {
            return MechrevoLite.Mode.PerfModeService.Instance?.ApuAntiDegradeEnabled == true;
        }
        return _hw.QuickSwitches.TryGetValue(key, out bool value) && value;
    }

    private static bool? ReadSystemQuick(string key)
    {
        try
        {
            switch (key)
            {
                case "capslock":
                    return MechrevoLite.Helpers.NativeLockKey.IsCapsLockOn();
                case "numpad":
                    return MechrevoLite.Helpers.NativeLockKey.IsNumLockOn();
                case "transparency":
                    return InvokeBool(ShellType, "IsTransparencyEnabled");
                case "darktheme":
                    return InvokeBool(ShellType, "IsDarkTheme");
            }
            if (string.Equals(key, "capslock", StringComparison.OrdinalIgnoreCase))
            {
                return MechrevoLite.Helpers.NativeLockKey.IsCapsLockOn();
            }
            if (string.Equals(key, "numpad", StringComparison.OrdinalIgnoreCase))
            {
                return MechrevoLite.Helpers.NativeLockKey.IsNumLockOn();
            }
            if (string.Equals(key, "apuboost", StringComparison.OrdinalIgnoreCase))
            {
                return MechrevoLite.Mode.PerfModeService.ApuAntiDegradeStaticEnabled;
            }
            if (string.Equals(key, "highperf", StringComparison.OrdinalIgnoreCase))
            {
                return MechrevoLite.AppConfig.Get("bd_power_overlay", 1) != 0;
            }
            if (key.StartsWith("sleep", StringComparison.OrdinalIgnoreCase))
            {
                return InvokeSleepRead(key, SleepScopeAc());
            }
        }
        catch
        {
        }
        return null;
    }

    private static bool? SetSystemQuick(string key, bool on)
    {
        try
        {
            switch (key)
            {
                case "capslock":
                    return MechrevoLite.Helpers.NativeLockKey.TrySetCapsLock(on, out _);
                case "numpad":
                    return MechrevoLite.Helpers.NativeLockKey.TrySetNumLock(on, out _);
                case "apuboost":
                    return MechrevoLite.Mode.PerfModeService.SetApuAntiDegradeStatic(on);
                case "highperf":
                    MechrevoLite.Mode.PerfModeService.SetWindowsPowerOverlayEnabledStatic(on);
                    return true;
                case "transparency":
                    return InvokeBool(ShellType, "SetTransparencyEnabled", on);
                case "darktheme":
                    return InvokeBool(ShellType, "SetDarkTheme", on);
                case "webcam":
                case "camera":
                    bool cameraOk = MechrevoLite.Hardware.CameraPnpControl.TrySetEnabled(on, out _, out string cameraDetail);
                    Logger.WriteError("[camera] PnP " + (on ? "启用" : "禁用") + " ⇒ " + cameraOk + " · " + cameraDetail);
                    return cameraOk;
            }
            if (string.Equals(key, "capslock", StringComparison.OrdinalIgnoreCase))
            {
                return MechrevoLite.Helpers.NativeLockKey.IsCapsLockOn();
            }
            if (string.Equals(key, "numpad", StringComparison.OrdinalIgnoreCase))
            {
                return MechrevoLite.Helpers.NativeLockKey.IsNumLockOn();
            }
            if (string.Equals(key, "apuboost", StringComparison.OrdinalIgnoreCase))
            {
                return MechrevoLite.Mode.PerfModeService.ApuAntiDegradeStaticEnabled;
            }
            if (string.Equals(key, "highperf", StringComparison.OrdinalIgnoreCase))
            {
                return MechrevoLite.AppConfig.Get("bd_power_overlay", 1) != 0;
            }
            if (key.StartsWith("sleep", StringComparison.OrdinalIgnoreCase))
            {
                MethodInfo? method = SleepType?.GetMethod("TrySetEnabled", BindingFlags.Public | BindingFlags.Static);
                if (method == null)
                {
                    return null;
                }
                object?[] args = { key, on, SleepScopeAc(), null };
                object? result = method.Invoke(null, args);
                return result is bool ok && ok;
            }
        }
        catch
        {
        }
        return null;
    }

    private static bool? InvokeBool(Type? type, string name, params object?[] args)
    {
        MethodInfo? method = type?.GetMethod(name, BindingFlags.Public | BindingFlags.Static);
        object? result = method?.Invoke(null, args);
        return result is bool value ? value : null;
    }

    private static bool SleepScopeAc()
    {
        try
        {
            return MechrevoLite.AppConfig.Get("sleep_scope_ac", 1) != 0;
        }
        catch
        {
            return true;
        }
    }

    private static bool? InvokeSleepRead(string key, bool ac)
    {
        MethodInfo? method = SleepType?.GetMethod("ReadEnabled", BindingFlags.Public | BindingFlags.Static);
        object? result = method?.Invoke(null, new object?[] { key, ac });
        return result is bool value ? value : null;
    }

    internal string Snapshot()
    {
        MechrevoHw? hw = _hw;
        if (hw == null)
        {
            return LastError.Length == 0 ? WpfStrings.L("未连接", "Not connected") : LastError;
        }
        try
        {
            return "CPU " + hw.CpuTemp + "℃ · GPU " + hw.GpuTemp
                + WpfStrings.L("℃ · 风扇 ", "°C · fans ") + hw.CpuFanRpm + "/" + hw.GpuFanRpm
                + WpfStrings.L(" rpm · 电池 ", " rpm · battery ") + hw.BatteryPercent + "%"
                + " · " + (L_Mechrevo.WpfP0.Services.WpfBackend.MachineConnected ? WpfStrings.L("已连接", "Connected") : WpfStrings.L("未连接", "Not connected"))
                + (Connected ? "" : WpfStrings.L(" · 连接未确认", " · connection unconfirmed"));
        }
        catch (Exception ex)
        {
            return WpfStrings.L("读取异常：", "Read error: ") + ex.GetType().Name;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        try
        {
            _hw?.Dispose();
        }
        catch
        {
        }
        _hw = null;
        _service = null;
        Connected = false;
    }
}
