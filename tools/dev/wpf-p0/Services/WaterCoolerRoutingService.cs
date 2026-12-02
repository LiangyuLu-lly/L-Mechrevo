using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MechrevoLite;
using MechrevoLite.Hardware;

using L_Mechrevo.WpfP0.Resources;
namespace L_Mechrevo.WpfP0.Services;

/// <summary>
/// 水冷控制路由：GCU 可用时仍走 GCU（行为不变）；GCU 不可用且检测到 BLE 水冷时走旧 WaterCoolerBle。
/// 没有已保存/已观察到的 BLE 设备时不扫描、不显示 BLE 控件。
/// </summary>
internal sealed class WaterCoolerRoutingService : IDisposable
{
    private readonly MechrevoHw? _hw;
    private readonly MechrevoService? _service;
    private WaterCoolerBle? _ble;
    private int _initStarted;
    private int _connecting;
    private SystemBluetoothConnectionObservation _observation;
    private int _disposed;
    private int _manualDisconnect;
    private int _reconnectQueued;
    private Timer? _curveTimer;
    private readonly SemaphoreSlim _curveGate = new(1, 1);
    private CurveOutput _curveOutput = new();

    private sealed class CurveOutput
    {
        public int FanDuty = -1;
        public WaterCoolerBle.PumpMode? PumpMode;
    }

    internal WaterCoolerRoutingService(MechrevoHw? hw, MechrevoService? service, bool runCurve = true)
    {
        _hw = hw;
        _service = service;
        if (runCurve)
        {
            _curveTimer = new Timer(_ => CurveTick(), null, 2000, 2000);
        }
    }

    internal bool CurveEnabled => MechrevoLite.AppConfig.Is(WaterCoolerCurve.EnabledKey)
        && IsBleRoute
        && _ble?.IsConnected == true;

    internal IReadOnlyList<WaterCoolerCurvePoint> CurvePoints => WaterCoolerCurve.Load();

    internal async Task<bool> SetCurveAsync(IReadOnlyList<WaterCoolerCurvePoint> points, int? pumpStart = null, int? pumpTurbo = null)
    {
        await _curveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsBleRoute || _ble?.IsConnected != true || points == null || points.Count < 2)
            {
                return false;
            }
            if (pumpStart.HasValue)
            {
                WaterCoolerCurve.PumpStartTemp = Math.Clamp(pumpStart.Value, 30, 95);
            }
            if (pumpTurbo.HasValue)
            {
                int start = WaterCoolerCurve.PumpStartTemp;
                WaterCoolerCurve.PumpTurboTemp = Math.Max(start + 5, Math.Clamp(pumpTurbo.Value, 35, 100));
            }
            WaterCoolerCurve.Save(points);
            AppConfig.Set(WaterCoolerCurve.EnabledKey, 1);
            AppConfig.Flush();
            ResetCurveOutput();
            return await ApplyCurveAsync().ConfigureAwait(false);
        }
        finally
        {
            _curveGate.Release();
        }
    }

    private void DisableCurve()
    {
        AppConfig.Set(WaterCoolerCurve.EnabledKey, 0);
        AppConfig.Flush();
        ResetCurveOutput();
    }

    private void ResetCurveOutput() => Volatile.Write(ref _curveOutput, new CurveOutput());

    private async void CurveTick()
    {
        if (!CurveEnabled || !_curveGate.Wait(0))
        {
            return;
        }
        try
        {
            await ApplyCurveAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[water-curve] failed: " + ex.Message);
        }
        finally
        {
            _curveGate.Release();
        }
    }

    private async Task<bool> ApplyCurveAsync()
    {
        WaterCoolerBle? ble = _ble;
        CurveOutput output = Volatile.Read(ref _curveOutput);
        if (ble == null || !CurveEnabled)
        {
            return false;
        }
        int temp = CurrentTemperature();
        int duty = WaterCoolerCurve.Evaluate(CurvePoints, temp);
        bool fanOk = output.FanDuty == duty;
        if (!fanOk && await ble.WriteFan(duty).ConfigureAwait(false))
        {
            fanOk = true;
            output.FanDuty = duty;
            Logger.WriteLine($"[water-curve] temp={temp}°C fan={duty}%");
        }
        if (!CurveEnabled || !ReferenceEquals(output, Volatile.Read(ref _curveOutput)))
        {
            return false;
        }
        if (SelectCurvePumpMode(temp, WaterCoolerCurve.PumpStartTemp, WaterCoolerCurve.PumpTurboTemp)
            is WaterCoolerBle.PumpMode mode && mode != output.PumpMode)
        {
            if (!await ble.WritePumpAsync(mode).ConfigureAwait(false))
            {
                return false;
            }
            output.PumpMode = mode;
            Logger.WriteLine($"[water-curve] temp={temp}°C pump={mode}");
        }
        return fanOk;
    }

    private static WaterCoolerBle.PumpMode? SelectCurvePumpMode(int temp, int start, int turbo)
    {
        // 无有效温度时保持当前泵档，防止误判为低温而停泵。
        if (!LiquidCoolingAutoPolicy.TemperatureUsable(temp))
        {
            return null;
        }
        if (temp < start)
        {
            return WaterCoolerBle.PumpMode.Off;
        }
        return temp >= Math.Max(start + 5, turbo) ? WaterCoolerBle.PumpMode.Turbo : WaterCoolerBle.PumpMode.Cruise;
    }

    private int CurrentTemperature()
    {
        try
        {
            return Math.Max(0, Math.Max(_hw?.CpuTemp ?? 0, _hw?.GpuTemp ?? 0));
        }
        catch
        {
            return 0;
        }
    }

    private volatile LiquidCoolingControlRoute _route;

    private bool GcuCanControl => _service != null && _hw is { IsGcuConnected: true, LcGcuControllable: true }
        && _hw.IsLcStatusFresh(TimeSpan.FromSeconds(15));

    internal LiquidCoolingControlRoute Route
    {
        get => SelectRoute(_route, _ble?.IsConnected == true, GcuCanControl, Volatile.Read(ref _disposed) != 0);
        private set => _route = value;
    }

    internal static LiquidCoolingControlRoute SelectRoute(LiquidCoolingControlRoute fallback, bool directConnected, bool gcuCanControl, bool disposed)
    {
        if (disposed) return LiquidCoolingControlRoute.None;
        if (directConnected) return LiquidCoolingControlRoute.DirectBle;
        if (gcuCanControl) return LiquidCoolingControlRoute.Gcu;
        return fallback is LiquidCoolingControlRoute.BluetoothObserved or LiquidCoolingControlRoute.DirectBle
            ? LiquidCoolingControlRoute.BluetoothObserved : LiquidCoolingControlRoute.None;
    }

    internal bool IsGcuRoute => Route == LiquidCoolingControlRoute.Gcu;

    internal bool IsBleRoute => Route == LiquidCoolingControlRoute.DirectBle;

    internal bool IsObservedBle => Route == LiquidCoolingControlRoute.BluetoothObserved;

    internal bool HasBleDevice => _ble != null && (_ble.HasSavedDevice || _ble.IsConnected || _observation.IsConnected);

    internal bool IsBleConnected => _ble?.IsConnected == true;

    internal bool IsBoundDevice => _ble?.HasBoundDevice == true;

    internal string BoundDeviceName => _ble?.BoundDeviceName ?? "";

    internal void UnbindDevice()
    {
        _ble?.UnbindDevice();
        RouteChanged?.Invoke();
    }

    internal bool HasBleBackend => _ble != null;

    internal ulong BoundAddress => _ble?.BoundAddress ?? 0uL;

    internal IReadOnlyList<(string Name, ulong Address, short Rssi)> DevicesSnapshot()
    {
        if (_ble == null)
        {
            return Array.Empty<(string, ulong, short)>();
        }
        return _ble.Devices.ToArray();
    }

    internal void ClearDevices() => _ble?.ClearDevices();

    internal void StartPairingScan()
    {
        try
        {
            _ble?.StartScan();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("BLE 配对扫描启动失败：" + ex.Message);
        }
    }

    internal void StopPairingScan() => _ble?.StopScan();

    internal async Task<bool> BindDeviceAsync(ulong address, string name)
    {
        if (_ble == null)
        {
            return false;
        }
        bool ok = await _ble.BindDeviceAsync(address, name).ConfigureAwait(false);
        if (ok)
        {
            Route = LiquidCoolingControlRoute.DirectBle;
        }
        RouteChanged?.Invoke();
        return ok;
    }

    internal bool SupportsFanLed => _ble?.SupportsFanLed == true;

    internal int PumpProfile
    {
        get
        {
            int value = IsGcuRoute ? (_hw?.LcPumpControl ?? -1) : (_ble?.SavedPumpProfile ?? -1);
            return value < -1 ? -1 : value;
        }
    }

    internal int FanProfile
    {
        get
        {
            if (CurveEnabled)
            {
                return -3;
            }
            int value = IsGcuRoute ? (_hw?.LcFanControl ?? -1) : (_ble?.SavedFanProfile ?? -1);
            return value < -1 ? -1 : value;
        }
    }

    internal string StatusText => Route switch
    {
        LiquidCoolingControlRoute.Gcu => _hw?.LcReportedConnected == true ? WpfStrings.L("水冷已连接", "Liquid cooler connected") : WpfStrings.L("水冷未连接", "Liquid cooler disconnected"),
        LiquidCoolingControlRoute.DirectBle => WpfStrings.L("蓝牙水冷已连接", "Bluetooth liquid cooler connected"),
        LiquidCoolingControlRoute.BluetoothObserved => WpfStrings.L("检测到蓝牙水冷（未连接）", "Bluetooth liquid cooler detected (not connected)"),
        _ => WpfStrings.L("未检测到水冷", "No liquid cooler detected")
    };

    internal event Action? RouteChanged;

    internal async Task InitializeAsync()
    {
        if (Interlocked.Exchange(ref _initStarted, 1) != 0)
        {
            return;
        }
        try
        {
            _ble = new WaterCoolerBle();
            _ble.ConnectionChanged += connected =>
            {
                ResetCurveOutput();
                if (connected && _ble?.IsConnected == true)
                {
                    Route = LiquidCoolingControlRoute.DirectBle;
                }
                else if (_ble != null && _ble.HasSavedDevice)
                {
                    // 断开后必须从 DirectBle 退回“已观察到/未连接”，
                    // 否则状态按钮仍按 BLE 已连接分支执行，只会再次 Disconnect，无法重连。
                    Route = LiquidCoolingControlRoute.BluetoothObserved;
                }
                else
                {
                    Route = LiquidCoolingControlRoute.None;
                }
                if (!connected)
                {
                    ScheduleReconnect();
                }
                RouteChanged?.Invoke();
            };
            try
            {
                _observation = await _ble.ProbeSystemConnectionAsync(_hw?.LcDeviceMacs, force: false).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("BLE 水冷：系统蓝牙探测失败（保持隐藏）：" + ex.Message);
                Route = LiquidCoolingControlRoute.None;
                return;
            }
            if (_ble.IsConnected)
            {
                Route = LiquidCoolingControlRoute.DirectBle;
                return;
            }
            if (_ble.HasSavedDevice)
            {
                // 只有已保存的 BLE 设备才允许发起自动连接（内部才会扫描）；未知广播不扫描。
                Route = LiquidCoolingControlRoute.BluetoothObserved;
                _ = ConnectSavedAsync();
                return;
            }
            if (_observation.IsConnected)
            {
                Route = LiquidCoolingControlRoute.BluetoothObserved;
                return;
            }
            // GCU 没报水冷、但机型支持水冷：给 BLE 一次自动连接/扫描机会。
            // 已配对设备会先走 PnP 快速连接；没有配对时才进入广播扫描。
            if (_hw?.SupportsLiquidCooling == true)
            {
                Route = LiquidCoolingControlRoute.BluetoothObserved;
                _ = ConnectSavedAsync();
                return;
            }
            Route = LiquidCoolingControlRoute.None;
        }
        catch (Exception ex)
        {
            Logger.WriteLine("BLE 水冷路由初始化失败（忽略，GCU/其它功能不受影响）：" + ex.Message);
            Route = LiquidCoolingControlRoute.None;
        }
        finally
        {
            RouteChanged?.Invoke();
        }
    }

    private void ScheduleReconnect()
    {
        if (GcuCanControl || _ble?.HasSavedDevice != true
            || Volatile.Read(ref _manualDisconnect) != 0
            || Volatile.Read(ref _disposed) != 0
            || Interlocked.Exchange(ref _reconnectQueued, 1) != 0)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(3000).ConfigureAwait(false);
                if (_ble?.IsConnected != true
                    && Volatile.Read(ref _manualDisconnect) == 0
                    && Volatile.Read(ref _disposed) == 0)
                {
                    await ConnectSavedAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _reconnectQueued, 0);
            }
        });
    }

    private async Task ConnectSavedAsync()
    {
        Volatile.Write(ref _manualDisconnect, 0);
        if (_ble == null || GcuCanControl || Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _connecting, 1) != 0)
        {
            return;
        }
        try
        {
            if (GcuCanControl) return;
            bool ok = await _ble.AutoConnectAsync().ConfigureAwait(false);
            Route = ok && _ble.IsConnected
                ? LiquidCoolingControlRoute.DirectBle
                : LiquidCoolingControlRoute.BluetoothObserved;
        }
        catch (Exception ex)
        {
            Logger.WriteLine("BLE 水冷自动连接失败（保持隐藏/仅状态）：" + ex.Message);
            Route = LiquidCoolingControlRoute.BluetoothObserved;
        }
        finally
        {
            Interlocked.Exchange(ref _connecting, 0);
            RouteChanged?.Invoke();
        }
    }

    /// <summary>断开后重新连接 BLE 水冷（使用绑定/已配对/扫描回退）。</summary>
    internal async Task<bool> ReconnectAsync()
    {
        if (_ble == null || Volatile.Read(in _disposed) != 0)
        {
            return false;
        }
        await ConnectSavedAsync().ConfigureAwait(false);
        return IsBleRoute && _ble.IsConnected;
    }

    internal async Task<bool> RefreshAsync()
    {
        if (IsGcuRoute)
        {
            if (_service == null)
            {
                return false;
            }
            return await _service.RefreshLiquidCoolingStatus().ConfigureAwait(false);
        }
        if (_ble != null)
        {
            try
            {
                _observation = await _ble.ProbeSystemConnectionAsync(_hw?.LcDeviceMacs, force: true).ConfigureAwait(false);
                if (_ble.IsConnected)
                {
                    Route = LiquidCoolingControlRoute.DirectBle;
                }
                else if (_ble.HasSavedDevice)
                {
                    Route = LiquidCoolingControlRoute.BluetoothObserved;
                    _ = ConnectSavedAsync();
                }
                else
                {
                    Route = _observation.IsConnected
                        ? LiquidCoolingControlRoute.BluetoothObserved
                        : LiquidCoolingControlRoute.None;
                }
                return _observation.IsConnected || Route != LiquidCoolingControlRoute.None;
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    internal void Disconnect()
    {
        Volatile.Write(ref _manualDisconnect, 1);
        if (_ble == null)
        {
            return;
        }
        try
        {
            _ble.Disconnect();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("BLE 水冷断开失败：" + ex.Message);
        }
        Route = _ble.HasSavedDevice ? LiquidCoolingControlRoute.BluetoothObserved : LiquidCoolingControlRoute.None;
        RouteChanged?.Invoke();
    }

    /// <summary>不发下发的档位占位：保存时忽略此项。</summary>
    private const int NotSaved = -2;

    internal async Task<bool> SetPumpAsync(int profile)
    {
        bool ok = await SetPumpCoreAsync(profile).ConfigureAwait(false);
        if (ok)
        {
            WaterCoolerRestore.Save(profile, NotSaved);
        }
        return ok;
    }

    private async Task<bool> SetPumpCoreAsync(int profile)
    {
        if (IsGcuRoute)
        {
            if (_service == null)
            {
                return false;
            }
            return profile < 0
                ? await _service.SwitchLcFanAuto().ConfigureAwait(false)
                : await _service.SwitchLcPump(profile).ConfigureAwait(false);
        }
        await _curveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            WaterCoolerBle? ble = _ble;
            return IsBleRoute && ble != null && !CurveEnabled
                && await ble.ApplyPumpProfileAsync(profile, Temperature()).ConfigureAwait(false);
        }
        finally
        {
            _curveGate.Release();
        }
    }

    internal async Task<bool> SetFanAsync(int profile)
    {
        bool ok = await SetFanCoreAsync(profile).ConfigureAwait(false);
        if (ok)
        {
            WaterCoolerRestore.Save(NotSaved, profile);
        }
        return ok;
    }

    private async Task<bool> SetFanCoreAsync(int profile)
    {
        if (IsGcuRoute)
        {
            if (profile >= 0)
            {
                DisableCurve();
            }
            if (_service == null)
            {
                return false;
            }
            return profile < 0
                ? await _service.SwitchLcFanAuto().ConfigureAwait(false)
                : await _service.SwitchLcFan(profile).ConfigureAwait(false);
        }

        await _curveGate.WaitAsync().ConfigureAwait(false);
        try
        {
            WaterCoolerBle? ble = _ble;
            if (!IsBleRoute || ble == null)
            {
                return false;
            }
            if (profile < -1 || profile > 4)
            {
                return false;
            }
            int temp = Temperature();
            bool leavingCurve = CurveEnabled;
            if (leavingCurve && profile == WaterCoolerBle.ProfileAutomatic && !LiquidCoolingAutoPolicy.TemperatureUsable(temp))
            {
                return false;
            }
            if (leavingCurve)
            {
                ResetCurveOutput();
                int pump = ble.SavedPumpProfile;
                if (pump == WaterCoolerBle.ProfileUnset
                    || (pump < 0 && !LiquidCoolingAutoPolicy.TemperatureUsable(temp)))
                {
                    pump = WaterCoolerBle.PumpCruiseProfile;
                }
                if (!await ble.ApplyPumpProfileAsync(pump, temp, persist: false).ConfigureAwait(false))
                {
                    return false;
                }
            }
            if (!await ble.ApplyFanProfileAsync(profile, temp).ConfigureAwait(false))
            {
                return false;
            }
            if (leavingCurve)
            {
                DisableCurve();
            }
            return true;
        }
        finally
        {
            _curveGate.Release();
        }
    }

    internal bool SupportsLight => IsGcuRoute
        ? LiquidCoolingLightService.SupportsColor(_hw)
        : IsBleRoute && _ble?.IsConnected == true;

    internal IReadOnlyList<LiquidLightOption> LightOptions
    {
        get
        {
            if (IsGcuRoute)
            {
                return LiquidCoolingLightService.Options(_hw);
            }
            List<LiquidLightOption> options = LiquidCoolingLightService.Options(null).ToList();
            // OpenRevo 的旋转光斑：水冷头模式 4，风扇通道支持时同时下发。
            options.Insert(options.Count - 1, new LiquidLightOption("rotate", WpfStrings.L("旋转光斑", "Rotating spot")));
            if (SupportsFanLed)
            {
                options.Insert(options.Count - 1, new LiquidLightOption("fan_rotate", WpfStrings.L("风扇旋转", "Fan spin")));
                options.Insert(options.Count - 1, new LiquidLightOption("fan_rainbow", WpfStrings.L("风扇彩虹", "Fan rainbow")));
            }
            return options;
        }
    }

    internal Color LightColor => IsGcuRoute
        ? LiquidCoolingLightService.SavedColor
        : (_ble?.SavedLightColor ?? LiquidCoolingLightService.SavedColor);

    internal string LightProfile => IsGcuRoute
        ? LiquidCoolingLightService.SavedProfile
        : (_ble?.SavedLightProfile ?? LiquidCoolingLightService.SavedProfile);

    internal async Task<bool> ApplyLightAsync(string profile, Color color)
    {
        // 与旧版一致：GCU 路由才走 GCU 灯效；BLE 路由走 BLE，不互相兜底。
        if (IsGcuRoute)
        {
            bool ok = await LiquidCoolingLightService.ApplyAsync(_service, _hw, profile, color).ConfigureAwait(false);
            if (ok && _service != null)
            {
                _ = _service.RefreshLiquidCoolingStatus();
            }
            return ok;
        }
        if (IsBleRoute && _ble != null)
        {
            return await _ble.ApplyLightProfileAsync(profile, color).ConfigureAwait(false);
        }
        return false;
    }

    internal void SaveLightColor(Color color) => LiquidCoolingLightService.SaveColor(color);

    private int Temperature()
    {
        try
        {
            return Math.Max(0, _hw?.CpuTemp ?? 0);
        }
        catch
        {
            return 0;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        try
        {
            _ble?.Dispose();
        }
        catch
        {
        }
        _curveTimer?.Dispose();
        _curveTimer = null;
        _ble = null;
        Route = LiquidCoolingControlRoute.None;
    }
}
