using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading;

namespace MechrevoLite.Hardware;

/// <summary>
/// 免 GCU 的核显省电热切：root\WMI AcpiTest_MULong GetSetULong。
/// cmd=3 addr=3 支持位（85 支持/170 不支持），addr=2 状态位，addr=1 ON/OFF。
/// 写入前停 NVIDIA 显示容器；写入后三重校验，失败回滚。
/// </summary>
internal static class AcpiGpuHotSwitch
{
    private const string WmiClass = "root\\WMI";
    private const string Query = "SELECT * FROM AcpiTest_MULong";
    private const ulong RawSupport = 0x3_0000_0000_03;
    private const ulong RawStatus = 0x3_0000_0000_02;
    private const ulong RawOn = 0x3_0000_0000_01;
    private const ulong RawOff = 0x3_0000_0000_00;
    private const int SupportYes = 85;
    private const int StatusOn = 85;
    private const int StatusOff = 170;

    private static readonly object Gate = new();
    private static bool? _supported;

    internal static bool IsSupported
    {
        get
        {
            lock (Gate)
            {
                if (_supported.HasValue)
                {
                    return _supported.Value;
                }
                _supported = TryReadRaw(RawSupport, out ulong value) && (int)(value & 0xFF) == SupportYes;
                return _supported.Value;
            }
        }
    }

    internal static bool IsPnpFallbackAvailable => FindNvidiaInstance(out string instance, out _) && instance.Length > 0;

    internal static bool CanUseLocalSilence => IsSupported || IsPnpFallbackAvailable;

    internal static bool TryGetState(out bool active, out string detail)
    {
        active = false;
        detail = "";
        if (!IsSupported)
        {
            if (!FindNvidiaInstance(out string instance, out bool enabled))
            {
                detail = "没有 NVIDIA PnP 设备";
                return false;
            }
            active = !enabled;
            detail = "PnP 静默状态=" + (enabled ? "独显启用" : "独显禁用");
            return true;
        }
        if (!TryReadRaw(RawStatus, out ulong value))
        {
            detail = "ACPI 状态读取失败";
            return false;
        }
        int code = (int)(value & 0xFF);
        active = code == StatusOn;
        detail = "ACPI 状态=" + code;
        return code is StatusOn or StatusOff;
    }

    // 首次下发 + 一次补发；补发只补一次，避免把“失败”拖成“卡住”。
    private const int MaxApplyAttempts = 2;
    private const int ConfirmWindowSeconds = 6;
    private static readonly object SwitchLock = new();
    private static readonly string[] NvContainerServices =
    {
        "NVDisplay.ContainerLocalSystem",
        "NVContainerLocalSystem",
        "NVDisplay.ContainerUser",
        "NVContainerUser"
    };

    internal static bool TrySetIgpuOnly(bool on, bool stopDisplayContainer, out string detail)
        => TrySetIgpuOnly(on, stopDisplayContainer, out detail, out _);

    /// <summary>rolledBack：开启失败后已把独显拉回可用状态。</summary>
    internal static bool TrySetIgpuOnly(bool on, bool stopDisplayContainer, out string detail, out bool rolledBack)
    {
        lock (SwitchLock)
        {
            return TrySetIgpuOnlyCore(on, stopDisplayContainer, out detail, out rolledBack);
        }
    }

    private static bool TrySetIgpuOnlyCore(bool on, bool stopDisplayContainer, out string detail, out bool rolledBack)
    {
        detail = "";
        rolledBack = false;
        if (!CanUseLocalSilence)
        {
            detail = "本机没有可用的独显静默通道";
            return false;
        }
        MarkRescuePending();
        return on
            ? SilentDgpu(stopDisplayContainer, out detail, out rolledBack)
            : RestoreDgpu(out detail);
    }

    /// <summary>独显静默：停容器服务 → 禁用设备 → 等设备停下；未确认就补发一次，仍失败则回滚。</summary>
    private static bool SilentDgpu(bool stopDisplayContainer, out string detail, out bool rolledBack)
    {
        rolledBack = false;
        string stopDetail = "";
        string[] services = stopDisplayContainer ? StopNvContainers(out stopDetail) : Array.Empty<string>();
        detail = stopDetail;
        bool silenced = false;
        int applied = 0;
        for (int attempt = 1; attempt <= MaxApplyAttempts && !silenced; attempt++)
        {
            if (attempt > 1)
            {
                // 半状态：设备仍可用 ⇒ 补发一次禁用，只补一次，避免把失败拖成卡住。
                Logger.WriteError("[pnp-gpu] 静默未确认，补发一次禁用");
            }
            applied = attempt;
            SilenceDgpuOnce(out string applyDetail);
            silenced = WaitSilenceConfirmed(ConfirmWindowSeconds);
            detail = applyDetail;
        }
        if (!silenced)
        {
            // 静默没确认：设备和容器服务一起拉回，绝不留在半禁用。
            RestoreContainers(services.Length > 0 ? services : NvContainerServices);
            bool recovered = TryRescueDgpu(out string rescueDetail);
            rolledBack = true;
            detail = "独显静默未确认（共下发 " + applied + " 次） · " + detail + " · " + rescueDetail;
            Logger.WriteError("[pnp-gpu] 静默失败，已保底回滚 recovered=" + recovered + " · " + detail);
            return false;
        }
        // 设备已停用；固件支持时再补一次断电，这只是附加效果，不参与判据。
        if (IsSupported && TryWriteRaw(RawOn))
        {
            Logger.WriteError("[pnp-gpu] 静默完成后补写断电");
        }
        ClearRescuePending();
        detail = "独显静默成功（第" + applied + "次下发确认）"
            + (services.Length > 0 ? " · 已停容器" : "")
            + (detail.Length > 0 ? " · " + detail : "");
        Logger.WriteError("[pnp-gpu] " + detail);
        return true;
    }

    /// <summary>恢复独显：先上电，再启用设备，最后起容器服务；未确认就补发一次，仍失败走保底。</summary>
    private static bool RestoreDgpu(out string detail)
    {
        detail = "";
        if (IsSupported)
        {
            _ = TryWriteRaw(RawOff);
        }
        bool restored = false;
        int applied = 0;
        for (int attempt = 1; attempt <= MaxApplyAttempts && !restored; attempt++)
        {
            applied = attempt;
            if (attempt > 1)
            {
                ScanDevices(out _);
                Logger.WriteError("[pnp-gpu] 恢复未确认，补发一次启用");
            }
            EnableDgpuOnce(out string applyDetail);
            RestoreContainers(NvContainerServices);
            restored = WaitDgpuUsable(ConfirmWindowSeconds);
            detail = applyDetail;
        }
        if (restored)
        {
            ClearRescuePending();
            detail = "独显已恢复（第" + applied + "次下发确认）"
                + (detail.Length > 0 ? " · " + detail : "");
            Logger.WriteError("[pnp-gpu] " + detail);
            return true;
        }
        bool rescued = TryRescueDgpu(out string rescueDetail);
        detail = "独显恢复未确认（共下发 " + applied + " 次） · " + detail + " · " + rescueDetail;
        Logger.WriteError("[pnp-gpu] 恢复失败，已保底拉回 rescued=" + rescued + " · " + detail);
        return rescued;
    }

    /// <summary>对所有 NVIDIA 显示适配器实例发一次禁用（Disable-PnpDevice 优先，pnputil 兜底）。</summary>
    private static void SilenceDgpuOnce(out string detail)
    {
        detail = "";
        List<(string InstanceId, bool Enabled)> instances = FindNvidiaDisplayInstances();
        foreach ((string instanceId, bool enabled) in instances)
        {
            if (!enabled)
            {
                continue;
            }
            if (!RunPnpPowerShell("Disable-PnpDevice", instanceId, out string psDetail))
            {
                RunPnp("/disable-device", instanceId, force: true, out psDetail);
            }
            detail = detail.Length == 0 ? psDetail : detail + "；" + psDetail;
        }
        if (detail.Length == 0)
        {
            detail = instances.Count == 0 ? "未发现可禁用的 NVIDIA 显示设备" : "独显当前已是停用状态";
        }
    }

    /// <summary>对所有 NVIDIA 显示适配器实例发一次启用。</summary>
    private static void EnableDgpuOnce(out string detail)
    {
        detail = "";
        List<(string InstanceId, bool Enabled)> instances = FindNvidiaDisplayInstances();
        if (instances.Count == 0)
        {
            ScanDevices(out _);
            Thread.Sleep(1500);
            instances = FindNvidiaDisplayInstances();
        }
        foreach ((string instanceId, bool enabled) in instances)
        {
            if (enabled)
            {
                continue;
            }
            EnablePnpInstance(instanceId, out string enableDetail);
            detail = detail.Length == 0 ? enableDetail : detail + "；" + enableDetail;
        }
        if (detail.Length == 0)
        {
            detail = instances.Count == 0 ? "未发现 NVIDIA 显示设备" : "独显当前已是启用状态";
        }
    }

    private static bool WaitSilenceConfirmed(int seconds)
    {
        for (int i = 0; i < seconds * 2; i++)
        {
            Thread.Sleep(500);
            if (IsDgpuSilenced())
            {
                return true;
            }
            if (i % 4 == 3)
            {
                ScanDevices(out _);
            }
        }
        return false;
    }

    private static bool WaitDgpuUsable(int seconds)
    {
        for (int i = 0; i < seconds * 2; i++)
        {
            Thread.Sleep(500);
            if (IsDgpuUsable())
            {
                return true;
            }
            if (i % 4 == 3)
            {
                ScanDevices(out _);
            }
        }
        return false;
    }

    internal static bool IsDgpuSilenced()
    {
        List<(string InstanceId, bool Enabled)> instances = FindNvidiaDisplayInstances();
        return instances.Count == 0 || instances.All(static item => !item.Enabled);
    }

    private static bool IsDgpuUsable()
    {
        List<(string InstanceId, bool Enabled)> instances = FindNvidiaDisplayInstances();
        return instances.Count > 0 && instances.All(static item => item.Enabled);
    }

    private const string RescuePendingKey = "acpi_igpu_rescue_pending";

    /// <summary>
    /// 保底拉回：固件上电 → 重新扫描 → 启用所有 NVIDIA 显示设备 → 启动驱动服务 → 校验。
    /// 万一固件只下电没有恢复、或设备节点被删/残留禁用，靠这套把独显拉回来；幂等，可随时重跑。
    /// </summary>
    internal static bool TryRescueDgpu(out string detail) => TryRescueDgpu(TimeSpan.FromSeconds(20), out detail);

    internal static bool TryRescueDgpu(TimeSpan timeout, out string detail)
    {
        StringBuilder log = new();
        try
        {
            // 第 1 步：固件上电（本来就在位时无害）
            if (IsSupported)
            {
                log.Append(TryWriteRaw(RawOff) ? "上电指令已发送" : "上电指令写入失败");
            }
            else
            {
                log.Append("无 ACPI 通道，跳过上电");
            }

            // 第 2 步：让设备重新出现在枚举里（节点被删时必需）
            ScanDevices(out _);
            Thread.Sleep(1500);

            // 第 3 步：启用所有 NVIDIA 显示适配器实例
            List<(string InstanceId, bool Enabled)> instances = FindNvidiaDisplayInstances();
            if (instances.Count == 0)
            {
                ScanDevices(out _);
                Thread.Sleep(2000);
                instances = FindNvidiaDisplayInstances();
            }
            if (instances.Count == 0)
            {
                // 本机根本没有独显设备：不写待办标记，免得每次开机都白跑一遍。
                detail = "保底拉回跳过 · 未发现 NVIDIA 显示设备";
                Logger.WriteError("[pnp-gpu] " + detail);
                return false;
            }
            int enabledCount = 0;
            foreach ((string instanceId, bool enabled) in instances)
            {
                if (enabled)
                {
                    continue;
                }
                if (EnablePnpInstance(instanceId, out string enableDetail))
                {
                    enabledCount++;
                }
                log.Append(" · ").Append(enableDetail);
            }
            log.Append(" · 设备实例=").Append(instances.Count).Append(" 新启用=").Append(enabledCount);

            // 第 4 步：启动 NVIDIA 容器服务（用户态驱动）
            RestoreContainers(new[] { "NVDisplay.ContainerLocalSystem", "NVContainerLocalSystem" });

            // 第 5 步：校验，未就绪时每 5 秒补一次重新扫描
            bool ready = WaitDgpuReady(timeout);
            detail = (ready ? "保底拉回成功" : "保底拉回未确认") + " · " + log.ToString().TrimStart(' ', '·');
            if (ready)
            {
                ClearRescuePending();
            }
            else
            {
                MarkRescuePending();
            }
            Logger.WriteError("[pnp-gpu] " + detail);
            return ready;
        }
        catch (Exception ex)
        {
            MarkRescuePending();
            detail = "保底拉回异常 · " + ex.GetType().Name + " " + ex.Message;
            Logger.WriteError("[pnp-gpu] " + detail);
            return false;
        }
    }

    private static bool WaitDgpuReady(TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        DateTime lastScan = DateTime.MinValue;
        while (DateTime.UtcNow < deadline)
        {
            List<(string InstanceId, bool Enabled)> instances = FindNvidiaDisplayInstances();
            if (instances.Count > 0 && instances.All(static item => item.Enabled))
            {
                return true;
            }
            if ((DateTime.UtcNow - lastScan).TotalSeconds >= 5)
            {
                ScanDevices(out _);
                lastScan = DateTime.UtcNow;
            }
            Thread.Sleep(1000);
        }
        return false;
    }

    private static void MarkRescuePending()
    {
        try
        {
            MechrevoLite.AppConfig.Set(RescuePendingKey, 1);
            MechrevoLite.AppConfig.Flush();
        }
        catch
        {
        }
    }

    private static void ClearRescuePending()
    {
        try
        {
            MechrevoLite.AppConfig.Remove(RescuePendingKey);
            MechrevoLite.AppConfig.Flush();
        }
        catch
        {
        }
    }

    /// <summary>上次切换没收尾时，开机先跑一次保底拉回。</summary>
    internal static bool TryRecoverPendingRescueOnStartup(out string detail)
    {
        detail = "";
        try
        {
            if (MechrevoLite.AppConfig.Get(RescuePendingKey, 0) == 0)
            {
                return false;
            }
            Logger.WriteError("[pnp-gpu] 上次切换未完成收尾，开机执行保底拉回");
            return TryRescueDgpu(out detail);
        }
        catch (Exception ex)
        {
            detail = ex.GetType().Name + " " + ex.Message;
            return false;
        }
    }

    private static bool ScanDevices(out string detail)
    {
        detail = "";
        try
        {
            using Process p = Process.Start(new ProcessStartInfo("pnputil.exe", "/scan-devices")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            detail = (p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd()).Trim();
            p.WaitForExit(20000);
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            detail = ex.GetType().Name + " " + ex.Message;
            return false;
        }
    }

    private static bool EnablePnpInstance(string instanceId, out string detail)
    {
        bool ps = RunPnpPowerShell("Enable-PnpDevice", instanceId, out string psDetail);
        if (ps)
        {
            detail = psDetail;
            return true;
        }
        bool pnp = RunPnp("/enable-device", instanceId, force: false, out string pnpDetail);
        detail = pnp ? pnpDetail : psDetail + " · " + pnpDetail;
        return pnp;
    }

    /// <summary>枚举所有 NVIDIA 显示适配器实例（含禁用状态）。</summary>
    private static List<(string InstanceId, bool Enabled)> FindNvidiaDisplayInstances()
    {
        List<(string, bool)> result = new();
        try
        {
            using ManagementObjectSearcher searcher = new(@"root\CIMV2",
                "SELECT DeviceID,Status,PNPDeviceID,PNPClass,Service FROM Win32_PnPEntity");
            foreach (ManagementObject item in searcher.Get())
            {
                string? id = item["DeviceID"]?.ToString();
                string? pnp = item["PNPDeviceID"]?.ToString();
                string? devClass = item["PNPClass"]?.ToString();
                string? service = item["Service"]?.ToString();
                if (string.IsNullOrWhiteSpace(id) || pnp == null
                    || !pnp.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                bool isDisplay = string.Equals(devClass, "Display", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(service, "nvlddmkm", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("&CC_0300", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("&CC_0302", StringComparison.OrdinalIgnoreCase);
                if (!isDisplay)
                {
                    continue;
                }
                result.Add((id, string.Equals(item["Status"]?.ToString(), "OK", StringComparison.OrdinalIgnoreCase)));
            }
        }
        catch
        {
        }
        return result;
    }

    /// <summary>强制开启前清理占用：只结束本会话、可安全结束的进程。</summary>
    internal static int KillClosableOccupants(out string detail)
    {
        detail = "";
        if (!MechrevoLite.Gpu.NVidia.NvidiaGpuControl.TryGetActiveDgpuApplications(out var applications))
        {
            detail = "占用读取失败";
            return 0;
        }
        int currentPid = Environment.ProcessId;
        int session = Process.GetCurrentProcess().SessionId;
        int killed = 0;
        foreach (var app in MechrevoLite.Gpu.DgpuApplicationSafety.FilterClosable(applications, currentPid, session))
        {
            try
            {
                using Process process = Process.GetProcessById(app.ProcessId);
                process.Kill(entireProcessTree: false);
                killed++;
            }
            catch (Exception ex)
            {
                detail += app.ProcessName + ":" + ex.GetType().Name + " ";
            }
        }
        if (detail.Length == 0)
        {
            detail = "已结束 " + killed + " 个占用进程";
        }
        return killed;
    }


    private static bool TryReadRaw(ulong raw, out ulong value)
    {
        value = 0;
        try
        {
            using ManagementObjectSearcher searcher = new(WmiClass, Query);
            foreach (ManagementObject item in searcher.Get())
            {
                using ManagementBaseObject inParams = item.GetMethodParameters("GetSetULong");
                inParams["Data"] = raw;
                using ManagementBaseObject outParams = item.InvokeMethod("GetSetULong", inParams, null);
                object? result = outParams?["Return"];
                if (result == null) continue;
                string text = result.ToString() ?? "";
                value = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? Convert.ToUInt64(text.Substring(2), 16)
                    : Convert.ToUInt64(result);
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    private static bool TryWriteRaw(ulong raw)
    {
        try
        {
            using ManagementObjectSearcher searcher = new(WmiClass, Query);
            foreach (ManagementObject item in searcher.Get())
            {
                using ManagementBaseObject inParams = item.GetMethodParameters("GetSetULong");
                inParams["Data"] = raw;
                using ManagementBaseObject outParams = item.InvokeMethod("GetSetULong", inParams, null);
                return outParams != null;
            }
        }
        catch
        {
        }
        return false;
    }

    private static string[] StopNvContainers(out string detail)
    {
        string[] names = { "NVDisplay.ContainerLocalSystem", "NVContainerLocalSystem", "NVDisplay.ContainerUser", "NVContainerUser" };
        var stopped = new System.Collections.Generic.List<string>();
        detail = "";
        foreach (string name in names)
        {
            try
            {
                using Process p = Process.Start(new ProcessStartInfo("net", "stop \"" + name + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                })!;
                p.WaitForExit(5000);
                // 已在运行时 net stop 返回非0，按“可能已停”继续。
                stopped.Add(name);
            }
            catch
            {
            }
        }
        detail = "已请求停止 NVIDIA 显示容器";
        return stopped.ToArray();
    }

    private static void RestoreContainers(string[] names)
    {
        foreach (string name in names)
        {
            try
            {
                using Process p = Process.Start(new ProcessStartInfo("net", "start \"" + name + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                })!;
                p.WaitForExit(5000);
            }
            catch
            {
            }
        }
    }

    private static bool FindNvidiaInstance(out string instanceId, out bool enabled)
    {
        instanceId = "";
        enabled = false;
        try
        {
            using ManagementObjectSearcher searcher = new("root\\CIMV2",
                "SELECT DeviceID,Status,PNPDeviceID,PNPClass,Service,Name FROM Win32_PnPEntity");
            foreach (ManagementObject item in searcher.Get())
            {
                string? id = item["DeviceID"]?.ToString();
                string? pnp = item["PNPDeviceID"]?.ToString();
                string? devClass = item["PNPClass"]?.ToString();
                string? service = item["Service"]?.ToString();
                if (string.IsNullOrWhiteSpace(id) || pnp == null
                    || !pnp.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)) continue;
                bool isDisplay = string.Equals(devClass, "Display", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(service, "nvlddmkm", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("&CC_0300", StringComparison.OrdinalIgnoreCase)
                    || id.Contains("&CC_0302", StringComparison.OrdinalIgnoreCase);
                if (!isDisplay) continue;
                instanceId = id;
                enabled = string.Equals(item["Status"]?.ToString(), "OK", StringComparison.OrdinalIgnoreCase);
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    private static bool RunPnpPowerShell(string action, string instanceId, out string detail)
    {
        detail = "";
        try
        {
            string command = action + " -InstanceId '" + instanceId.Replace("'", "''") + "' -Confirm:$false";
            using Process p = Process.Start(new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -Command \"" + command + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(15000);
            detail = "PowerShell " + action + " exit=" + p.ExitCode + " " + output.Trim();
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            detail = ex.GetType().Name + " " + ex.Message;
            return false;
        }
    }

    private static bool RunPnp(string action, string instanceId, bool force, out string detail)
    {
        detail = "";
        try
        {
            string args = action + " \"" + instanceId + "\"" + (force ? " /force" : "");
            using Process p = Process.Start(new ProcessStartInfo("pnputil.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(15000);
            detail = "pnputil " + action + " exit=" + p.ExitCode + " " + output.Trim();
            return p.ExitCode == 0;
        }
        catch (Exception ex)
        {
            detail = ex.GetType().Name + " " + ex.Message;
            return false;
        }
    }

    private static bool NvidiaPresent()
    {
        try
        {
            using ManagementObjectSearcher searcher = new("root\\CIMV2",
                "SELECT PNPDeviceID,PNPClass,Service FROM Win32_PnPEntity");
            foreach (ManagementObject item in searcher.Get())
            {
                string? pnp = item["PNPDeviceID"]?.ToString();
                string? devClass = item["PNPClass"]?.ToString();
                string? service = item["Service"]?.ToString();
                if (pnp != null && pnp.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)
                    && (string.Equals(devClass, "Display", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(service, "nvlddmkm", StringComparison.OrdinalIgnoreCase)))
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
}
