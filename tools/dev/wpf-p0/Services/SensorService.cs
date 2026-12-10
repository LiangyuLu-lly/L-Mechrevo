using MechrevoLite;
using MechrevoLite.Hardware;

namespace L_Mechrevo.WpfP0.Services;

/// <summary>
/// 传感器读取（两窗共用同一份快照判据）。
/// <para>本服务只做「后端快照 → 显示快照」的映射：⛔ 不读 NVML / nvidia-smi / EC，
/// ⛔ 不触发采样（采样由后端的 2.5 s 常驻采样泵负责，见 HardwareControl.CurrentLocalSnapshot）。</para>
/// </summary>
internal interface ISensorService
{
    /// <summary>读一次传感器快照；未连接/异常 ⇒ <see cref="SensorSnapshot.Empty" />。</summary>
    SensorSnapshot Read();
}

/// <inheritdoc />
internal sealed class SensorService : ISensorService
{
    private readonly BackendAccessor _backend;

    internal SensorService(BackendAccessor backend)
    {
        _backend = backend;
    }

    private static int Prefer(int backend, int local)
    {
        // 30/50 GCU 某些遥测字段为 0/未就绪；旧版直接读 LHM/NVML 本地值，
        // 这里在 backend 值为空时回退到本地采样，避免整页显示 --。
        return backend > 0 ? backend : local;
    }

    /// <summary>
    /// 取一次传感器快照。
    /// <para>本地值一律来自后端快照，界面线程不碰任何硬件通道 —— 原先在界面线程上同步读
    /// EC 风扇寄存器 / NVML / nvidia-smi，会与后台采样泵争同一条串行通路，窗口在前台时每 2 s 卡一次。</para>
    /// </summary>
    /// <summary>转速折算出占空比；转速拿不到时才用后端/本地给的占空比。</summary>
    private static int DutyPercentFromRpm(int rpm, int rpmFull, int hwDuty, int localDuty)
    {
        if (rpm >= 0 && rpmFull > 0)
        {
            return Math.Min(100, (int)Math.Round(rpm * 100.0 / rpmFull));
        }
        return Prefer(hwDuty, localDuty);
    }

    public SensorSnapshot Read()
    {
        MechrevoHw? hw = _backend.Hw;
        bool connected = hw != null && hw.IsConnected;
            // EC-only 机型 GCU 离线 ⇒ IsConnected=false，但后端对象仍由本地采样泵回写；
            // 数值有就照用，否则主界面有值、悬浮窗却是 0/空。
            bool hwUsable = hw != null && (connected || hw.CpuFanRpm > 0 || hw.CpuFanDuty > 0 || hw.GpuFanRpm > 0 || hw.GpuFanDuty > 0);
        try
        {
            HardwareControl.LocalSensorSnapshot snap = HardwareControl.CurrentLocalSnapshot();
            bool preferLocalTemp = hw?.SmuCustomApu == true || hw?.WujieSmuApu == true
                || hw?.IsNucUmiFamily == true
                || hw?.IsYaoshiMachine == true;
            int cpuTemp = preferLocalTemp && snap.CpuTemp > 0
                ? snap.CpuTemp
                : Prefer(connected ? hw!.CpuTemp : -1, snap.CpuTemp);
            int gpuTemp = preferLocalTemp && snap.GpuTemp > 0
                ? snap.GpuTemp
                : Prefer(connected ? hw!.GpuTemp : -1, snap.GpuTemp);
            int cpuFanRpm = Prefer(hwUsable ? hw!.CpuFanRpm : -1, snap.CpuFanRpm);
            int gpuFanRpm = Prefer(hwUsable ? hw!.GpuFanRpm : -1, snap.GpuFanRpm);
            // 占空比与主窗口同一判据：只有"只报转速、没有占空比读数"的机型（FanRpmPercentDisplayMax>0）
            // 才按转速折算；其余机型仍直接用后端/本地给的占空比，⛔ 不拿 6000 去折算别人的转速。
            int rpmFull = hwUsable ? hw!.FanRpmPercentDisplayMax : 0;
            int cpuDutyPercent = DutyPercentFromRpm(cpuFanRpm, rpmFull, hwUsable ? hw!.CpuFanDuty : -1, snap.CpuFanDuty ?? 0);
            int gpuDutyPercent = DutyPercentFromRpm(gpuFanRpm, rpmFull, hwUsable ? hw!.GpuFanDuty : -1, snap.GpuFanDuty ?? 0);
            // 频率与主界面同源：本地快照是「性能计数器 → LHM → 厂商报文」三路择优结果，
            // 厂商报文只在本地拿不到时兜底，不能反过来盖掉实时值。
            int cpuFreqMhz = snap.CpuFrequency > 0 ? snap.CpuFrequency : (hwUsable ? hw!.CpuFrequency : -1);
            int gpuCoreMhz = snap.GpuCoreFreq > 0 ? snap.GpuCoreFreq : (hwUsable ? hw!.GpuCoreFreq : -1);

            // 悬浮窗与主窗口共用这一份快照：数值变化才落一行，便于对齐两边显示。
            Logger.WriteErrorIfChanged("sensor-fan",
                "[sensor] 风扇 CPU=" + cpuFanRpm + "rpm/" + cpuDutyPercent + "% · GPU=" + gpuFanRpm + "rpm/" + gpuDutyPercent + "% · 频率=" + cpuFreqMhz + "MHz · 后端可用=" + hwUsable);
            return new SensorSnapshot(
                HardwareAvailable: true,
                CpuTempC: cpuTemp,
                GpuTempC: gpuTemp,
                CpuFanRpm: cpuFanRpm,
                GpuFanRpm: gpuFanRpm,
                CpuUsagePercent: Prefer(connected ? hw!.CpuUsage : -1, snap.CpuUsage ?? 0),
                GpuUsagePercent: Prefer(connected ? hw!.GpuUsage : -1, snap.GpuUsage ?? 0),
                CpuFanDutyPercent: cpuDutyPercent,
                GpuFanDutyPercent: gpuDutyPercent,
                CpuFrequencyMhz: cpuFreqMhz,
                GpuCoreFrequencyMhz: gpuCoreMhz,
                FanRpmMaxForPercent: connected ? hw!.FanRpmPercentDisplayMax : 6000,
                CpuPowerWatts: snap.CpuPower,
                GpuPowerWatts: snap.GpuPower,
                GpuMemoryClockMhz: snap.GpuMemoryClockMhz > 0 ? snap.GpuMemoryClockMhz : null,
                GpuVramUsagePercent: snap.VramUsage ?? -1);
        }
        catch
        {
            return SensorSnapshot.Empty;
        }
    }
}