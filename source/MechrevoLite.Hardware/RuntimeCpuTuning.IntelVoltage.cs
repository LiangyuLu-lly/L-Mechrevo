using System;
using System.Collections.Generic;
using System.Linq;

namespace MechrevoLite.Hardware;

internal sealed partial class RuntimeCpuTuning
{
    private const string IntelVoltageAutoApplyKey = "cpu_intel_voltage_auto_apply";

    internal static bool IntelVoltageAutoApplyEnabled => AppConfig.Is(IntelVoltageAutoApplyKey);

    internal static bool SetIntelVoltageAutoApply(bool enabled)
    {
        lock (SyncRoot)
        {
            AppConfig.Set(IntelVoltageAutoApplyKey, enabled ? 1 : 0);
            return AppConfig.TryFlush();
        }
    }

    internal static IReadOnlyDictionary<string, int> LoadSavedIntelVoltage()
    {
        lock (SyncRoot)
        {
            var offsets = new Dictionary<string, int>();
            foreach (var (id, _, _, key) in IntelVoltageOptions)
            {
                int offset = AppConfig.Get(key, int.MinValue);
                if (offset is >= IntelVoltageMinMv and <= IntelVoltageMaxMv)
                {
                    offsets.Add(id, offset);
                }
            }
            return offsets;
        }
    }

    // 保存草稿只写配置。应用单项成功后可用同一路径更新该项的存档。
    internal static bool SaveIntelVoltage(IReadOnlyDictionary<string, int> offsets)
    {
        if (offsets.Count == 0 || offsets.Any(pair =>
                pair.Value is < IntelVoltageMinMv or > IntelVoltageMaxMv ||
                !IntelVoltageOptions.Any(option => option.Id == pair.Key)))
        {
            return false;
        }
        lock (SyncRoot)
        {
            foreach (var (id, _, _, key) in IntelVoltageOptions)
            {
                if (offsets.TryGetValue(id, out int offset))
                {
                    AppConfig.Set(key, offset);
                }
            }
            return AppConfig.TryFlush();
        }
    }

    internal CpuTuningResult ApplyAndSaveIntelVoltage(string id, int offset)
    {
        if (offset is < IntelVoltageMinMv or > IntelVoltageMaxMv || !IntelVoltageOptions.Any(option => option.Id == id))
        {
            return new(false, false, "Invalid Intel voltage offset.");
        }
        lock (SyncRoot)
        {
            CpuTuningResult result = Apply(id, offset);
            if (!result.Success || !result.Verified)
            {
                return result;
            }
            return SaveIntelVoltage(new Dictionary<string, int> { [id] = offset })
                ? result : new(false, true, result.Detail + " Could not save the applied offset.");
        }
    }

    internal CpuTuningResult ApplySavedIntelVoltage()
    {
        lock (SyncRoot)
        {
            var offsets = LoadSavedIntelVoltage();
            if (offsets.Count == 0)
            {
                return new(false, false, "No valid saved Intel voltage offsets.");
            }

            // 与打开调节页使用同一套 XTU、驱动和固件能力检查。
            CpuTuningProbe probe = ProbeIntelVoltage();
            if (offsets.Keys.Any(id => !probe.Options.Any(option => option.Id == id && option.CanWrite)))
            {
                return new(false, false, "Saved Intel voltage offsets could not be applied. " + probe.Detail);
            }

            var details = new List<string>();
            foreach (var (id, _, _, _) in IntelVoltageOptions)
            {
                if (offsets.TryGetValue(id, out int offset))
                {
                    CpuTuningResult result = Apply(id, offset);
                    details.Add(result.Detail);
                    if (!result.Success || !result.Verified)
                    {
                        return new(result.Success, result.Verified, string.Join(Environment.NewLine, details));
                    }
                }
            }
            return new(true, true, string.Join(Environment.NewLine, details));
        }
    }

    private CpuTuningResult ResetIntelVoltageLocked()
    {
        if (CheckIntelVoltageAvailability(out string detail) != null)
        {
            return new(false, false, detail);
        }
        CpuTuningResult result = RestoreIntelVoltageLocked();
        if (result.Success && result.Verified && LoadSavedIntelVoltage().Count > 0)
        {
            foreach (var (_, _, _, key) in IntelVoltageOptions)
            {
                AppConfig.Remove(key);
            }
            if (!AppConfig.TryFlush())
            {
                return new(false, true, result.Detail + " Could not persist removal of the saved offsets.");
            }
        }
        return result;
    }

    private CpuTuningResult AutoApplyIntelVoltage(CpuCoShutdownVerdict guard, bool simulate)
    {
        if (!IntelVoltageAutoApplyEnabled)
        {
            return new(false, false, "Intel voltage startup auto-apply is off.");
        }
        if (guard == CpuCoShutdownVerdict.Abnormal)
        {
            if (!simulate)
            {
                SkippedByGuard = true;
                SetIntelVoltageAutoApply(false);
            }
            return new(false, false, "Intel voltage auto-apply skipped after an unclean shutdown.");
        }
        if (simulate)
        {
            return new(false, false, "Intel voltage startup simulation: no driver connection or voltage write.");
        }
        return ApplySavedIntelVoltage();
    }
}
