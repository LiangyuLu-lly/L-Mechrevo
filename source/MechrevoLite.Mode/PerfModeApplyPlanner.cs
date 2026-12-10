using System;
using System.Collections.Generic;
using System.Globalization;

namespace MechrevoLite.Mode;

public static class PerfModeApplyPlanner
{
	public const int FieldDelayMs = 120;

	internal const string BalancedPlanGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";

	public static IReadOnlyList<PerfApplyStep> Build(PerfModeDefinition mode, FirmwareSlotPlan? slotPlan, PerfModeCapabilities caps, bool includeSwitch = true, PerfModeRoute? routeOverride = null)
	{
		ArgumentNullException.ThrowIfNull(mode, "mode");
		ArgumentNullException.ThrowIfNull(caps, "caps");
		List<PerfApplyStep> list = new List<PerfApplyStep>(16);
		PerfModeSettings settings = mode.Settings;
		PerfModeRoute perfModeRoute = routeOverride ?? mode.Route;
		// ⭐⭐ 2026-10-16（宝龙达 · 自定义档诚实性）：⭐ 本后端【写不了固件自定义档】时，不生成那两步 ✅
		//   ⭐ 依据见 PerfModeCapabilities.SupportsFirmwareSlot 的长注释 ——
		//      档位步 `SwitchFirmwareSlot` 会经 `MechrevoService.SwitchCustomProfile*` 的两道 `!IsGcuConnected` 闸
		//      而【恒失败】❌；⭐ 而 Runner 一见档位步失败就 `break` ⇒ ⭐ 把后面【所有】步骤（含本该能用的
		//      电源计划/覆盖层/睿频/刷新率）一起废掉 ❌。
		//   ⇒ ⭐ 所以宝龙达下退化为「只做后端无关的那些步骤」＝ 配置保存在本机（⭐ `perf_custom*_` 键本来就存得下 ✅）。
		//   ⚠️ 非 FirmwareSlot 路由 ⇒ 恒 true ⇒ ⭐ 内置档路径【逐位不变】✅；
		//   ⚠️ `caps.SupportsFirmwareSlot` 默认 true ⇒ ⭐ 所有既有后端（GCU/老接口）【逐位不变】✅。
		bool canWriteFirmwareSlot = perfModeRoute != PerfModeRoute.FirmwareSlot || caps.SupportsFirmwareSlot;
		if (perfModeRoute == PerfModeRoute.FirmwareSlot)
		{
			if ((object)slotPlan == null)
			{
				throw new ArgumentNullException("slotPlan", "走固件自定义档的模式必须先做档位决策");
			}
			if (canWriteFirmwareSlot && includeSwitch)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.SwitchFirmwareSlot, null, null, slotPlan.SlotIndex, IsCpuCurve: false, null, PerfApplyVerify.ModeReadback));
			}
		}
		else if (includeSwitch && !caps.WujieSmuLocalOnly)
		{
			list.Add(new PerfApplyStep(PerfApplyStepKind.SwitchBuiltIn, null, null, (int)mode.Kind, IsCpuCurve: false, null, PerfApplyVerify.ModeReadback));
			bool flag = caps.SupportsTurboSubMode;
			if (flag)
			{
				PerfModeKind kind = mode.Kind;
				bool flag2 = (uint)(kind - 2) <= 1u;
				flag = flag2;
			}
			if (flag)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.SwitchTurboSubMode, null, null, (mode.Kind == PerfModeKind.SilentTurbo) ? 1 : 0));
			}
		}
		if (canWriteFirmwareSlot && perfModeRoute == PerfModeRoute.FirmwareSlot && (object)slotPlan != null && slotPlan.NeedsParameterWrite)
		{
			if (caps.SupportsTcc && settings.TccOn.HasValue)
			{
				list.Add(Field("CpuTccOffsetSwitch", settings.TccOn.Value ? 1 : 0));
			}
			if (caps.SupportsDynamicBoost && settings.GpuDynamicBoostOn.HasValue)
			{
				list.Add(Field("GpuDynamicBoostSwitch", settings.GpuDynamicBoostOn.Value ? 1 : 0));
			}
			// GCU 自定义档：GPU 超频改走 ApplyGpuOverclock（后端直写并回读确认），
			// 不再逐字段写 GpuCoreClockOffsetOC/GpuMemoryClockOffsetOC —— 旧字段路径在
			// GCU 上只发 MQTT，OC 开关/偏移经常不生效。下面仍保留字段路径给非 GCU 后端。
			bool gcuGpuOverclockStep = !caps.SupportsGpuOverclock;
			if (settings.GpuOverclockOn.HasValue && gcuGpuOverclockStep)
			{
				list.Add(Field("OverClockingSwitch", settings.GpuOverclockOn.Value ? 1 : 0));
			}
			if (caps.SupportsFanSwitchSpeed && settings.FanSwitchSpeedOn.HasValue)
			{
				list.Add(Field("FanSwitchSpeedEnabled", settings.FanSwitchSpeedOn.Value ? 1 : 0));
			}
			// ⭐⭐ 2026-10-16（宝龙达 · 功耗墙真下发）：⭐ 下面这三项（PL1 / PL2 / CpuTccOffset）
			//   ⭐ 在"能用 WMI 写功耗墙"的后端（宝龙达 ✅）下【改到本方法末尾单独生成】✅
			//   ⭐ 原因：⭐ 它们在宝龙达上**不走固件槽**、而是走 WMI 功能号 23 ✅
			//      ⇒ ⭐ 所以这里加反向条件、避免与那一支重复生成 ✅
			//   ⚠️ `SupportsWmiPowerFields` 默认 false ⇒ ⭐ 所有既有后端【逐位不变】✅
			if (!caps.SupportsWmiPowerFields && caps.SupportsPl1 && settings.Pl1.HasValue)
			{
				list.Add(Field("PL1", settings.Pl1.Value, PerfApplyVerify.CpuPackagePower));
			}
			if (!caps.SupportsWmiPowerFields && caps.SupportsPl2 && settings.Pl2.HasValue)
			{
				list.Add(Field("PL2", settings.Pl2.Value, PerfApplyVerify.CpuPackagePower));
			}
			if (caps.SupportsPl4 && settings.Pl4.HasValue)
			{
				list.Add(Field("PL4", settings.Pl4.Value, PerfApplyVerify.CpuPackagePower));
			}
			// 2026-10-21：慢速功率/时间窗是独立字段（无界可能没有 PL4）⇒ 不能嵌在 PL4 块里，否则切档重放整段被跳过
			if (!caps.SupportsWmiPowerFields && caps.SupportsTcc && settings.TccTarget.HasValue)
			{
				list.Add(Field("CpuTccOffset", settings.TccTarget.Value));
			}
			if (settings.GpuTgp.HasValue && caps.SupportsTgp)
			{
				list.Add(Field("GpuConfigurableTGPTarget", settings.GpuTgp.Value, PerfApplyVerify.GpuPowerLimit));
			}
			if (caps.SupportsDynamicBoost && settings.GpuDynamicBoost.HasValue)
			{
				list.Add(Field("GpuDynamicBoost", settings.GpuDynamicBoost.Value, PerfApplyVerify.GpuPowerLimit));
			}
			if (settings.GpuCoreOffset.HasValue && gcuGpuOverclockStep)
			{
				list.Add(Field("GpuCoreClockOffsetOC", settings.GpuCoreOffset.Value, PerfApplyVerify.GpuClockOffset));
			}
			if (settings.GpuMemoryOffset.HasValue && gcuGpuOverclockStep)
			{
				list.Add(Field("GpuMemoryClockOffsetOC", settings.GpuMemoryOffset.Value, PerfApplyVerify.GpuClockOffset));
			}
			if (caps.SupportsFanSwitchSpeed && settings.FanSwitchSpeedMs.HasValue)
			{
				list.Add(Field("FanSwitchSpeed", settings.FanSwitchSpeedMs.Value));
			}
			int[] cpuFanDuty = settings.CpuFanDuty;
			int[] gpuFanDutyPre = settings.GpuFanDuty;
			// 风扇曲线下发开关（未设置 = true 兼容旧行为；false = 只保存不推送）
			if (settings.FanCurveOn == false)
			{
				cpuFanDuty = null;
				gpuFanDutyPre = null;
			}
			if ((caps.SupportsFanCurve || settings.CpuFanDuty != null) && cpuFanDuty != null && cpuFanDuty.Length == 16)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.WriteFanCurve, null, null, 0, IsCpuCurve: true, settings.CpuFanDuty, PerfApplyVerify.FanDuty));
			}
			int[] gpuFanDuty = gpuFanDutyPre;
			if ((caps.SupportsFanCurve || settings.GpuFanDuty != null) && gpuFanDuty != null && gpuFanDuty.Length == 16)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.WriteFanCurve, null, null, 0, IsCpuCurve: false, settings.GpuFanDuty, PerfApplyVerify.FanDuty));
			}
		}
		else if (perfModeRoute == PerfModeRoute.BuiltIn)
		{
			if (caps.SupportsTcc && settings.TccOn.HasValue)
			{
				list.Add(Field("CpuTccOffsetSwitch", settings.TccOn.Value ? 1 : 0));
			}
			if (caps.SupportsFanSwitchSpeed && settings.FanSwitchSpeedOn.HasValue)
			{
				list.Add(Field("FanSwitchSpeedEnabled", settings.FanSwitchSpeedOn.Value ? 1 : 0));
			}
			if (caps.SupportsTcc && settings.TccTarget.HasValue)
			{
				list.Add(Field("CpuTccOffset", settings.TccTarget.Value));
			}
			if (caps.SupportsFanSwitchSpeed && settings.FanSwitchSpeedMs.HasValue)
			{
				list.Add(Field("FanSwitchSpeed", settings.FanSwitchSpeedMs.Value));
			}
			if (caps.SupportsGpuOverclock && (settings.GpuOverclockOn.HasValue || settings.GpuCoreOffset.HasValue || settings.GpuMemoryOffset.HasValue))
			{
				bool flag3 = settings.GpuOverclockOn ?? true;
				list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyGpuOverclock, null, null, flag3 ? 1 : 0, IsCpuCurve: false, null, PerfApplyVerify.GpuClockOffset, flag3 ? (settings.GpuCoreOffset.GetValueOrDefault(), settings.GpuMemoryOffset.GetValueOrDefault()) : (0, 0)));
			}
		}
		// ⭐⭐ 2026-10-16（宝龙达 · 自定义档 · 功耗墙真下发）：⭐ 把 CPU 功耗墙三项【单独生成】✅
		//   ⭐ 为什么单独：⭐ 它们与"固件槽"无关 —— 后端在 `MechrevoService.SetCustomDetail` 开头
		//      就把这几个键就地摘出来、改写 WMI 功能号 23 ✅
		//      （⭐ 见 `PerfModeCapabilities.SupportsWmiPowerFields` 的注释 ⚠️）
		//   ⭐ 为什么仍要求 `NeedsParameterWrite`：⭐ 那是"⭐ 本次应用确实要改参数"⭐ 的语义 ⚠️
		//      ⇒ ⭐ 只读 / 守卫场景（⭐ `NeedsParameterWrite = false` ✅）**不会**真去写功耗墙 ✅
		//   ⭐ 为什么放这里（if/else 链之外）：⭐ 宝龙达下 `canWriteFirmwareSlot = false` ⇒
		//      上面那个 FirmwareSlot 大块整块跳过（⭐ 连同那些**只走 MQTT**的字段一起 ✅）
		//      ⇒ ⭐ 而功耗墙这三项**另有 WMI 通路**、不该被一起关掉 ✅ —— 这就是本次修的东西 ✅
		//   ⚠️ `SupportsWmiPowerFields` 默认 false ⇒ ⭐ 所有既有后端【逐位不变】✅
		if (caps.SupportsWmiPowerFields && perfModeRoute == PerfModeRoute.FirmwareSlot && slotPlan != null && slotPlan.NeedsParameterWrite)
		{
			if (caps.SupportsPl1 && settings.Pl1.HasValue)
			{
				list.Add(Field("PL1", settings.Pl1.Value, PerfApplyVerify.CpuPackagePower));
			}
			if (caps.SupportsPl2 && settings.Pl2.HasValue)
			{
				list.Add(Field("PL2", settings.Pl2.Value, PerfApplyVerify.CpuPackagePower));
			}
			// 步骤顺序与 UI 行顺序一致（日志/执行顺序一眼可对照）
			if (caps.SupportsSmuPowerControls && settings.StapmTimeSeconds.HasValue)
			{
				list.Add(Field("SmuStapmTimeSeconds", settings.StapmTimeSeconds.Value));
			}
			if (caps.SupportsSmuPowerControls && !caps.WujieSmuLocalOnly)
			{
				if (settings.SmuSlowLimit.HasValue)
				{
					list.Add(Field("SmuSlowLimit", settings.SmuSlowLimit.Value, PerfApplyVerify.CpuPackagePower));
				}
				if (settings.SmuSlowTimeSeconds.HasValue)
				{
					list.Add(Field("SmuSlowTimeSeconds", settings.SmuSlowTimeSeconds.Value));
				}
				if (settings.SmuFastTimeSeconds.HasValue)
				{
					list.Add(Field("SmuFastTimeSeconds", settings.SmuFastTimeSeconds.Value));
				}
			}
			if (caps.SupportsTcc && settings.TccTarget.HasValue)
			{
				list.Add(Field("CpuTccOffset", settings.TccTarget.Value));
			}
		}
		// ⭐⭐ 2026-10-17（宝龙达 · 自定义档风扇曲线本地化）：⭐ 无固件槽的后端**不产生** GCU 的
		//   `WriteFanCurve`（上面那个大块整块跳过），但风扇曲线**能**走本机软件闭环（功能号 20/21）✅
		//   ⇒ ⭐ 这里单独生成步骤；执行侧（`PerfModeBackend.WriteFanCurveAsync`）在宝龙达下改为
		//      把"占空比 %"换算成 RPM、存进 `BaolongdaFanCurveStore` 并启用 ✅
		//   ⚠️ 仅 `SupportsWmiPowerFields`（=宝龙达）且确实要改参数时生成 ⇒ GCU/老接口逐位不变 ✅
		if (!caps.WujieSmuLocalOnly && caps.SupportsWmiPowerFields && perfModeRoute == PerfModeRoute.FirmwareSlot && slotPlan != null && slotPlan.NeedsParameterWrite)
		{
			bool fanCurveOn = settings.FanCurveOn != false;
			if (fanCurveOn && (caps.SupportsFanCurve || settings.CpuFanDuty != null) && settings.CpuFanDuty != null && settings.CpuFanDuty.Length == 16)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.WriteFanCurve, null, null, 0, IsCpuCurve: true, settings.CpuFanDuty, PerfApplyVerify.FanDuty));
			}
			if (fanCurveOn && (caps.SupportsFanCurve || settings.GpuFanDuty != null) && settings.GpuFanDuty != null && settings.GpuFanDuty.Length == 16)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.WriteFanCurve, null, null, 0, IsCpuCurve: false, settings.GpuFanDuty, PerfApplyVerify.FanDuty));
			}
		}
		// （显卡功耗上限 · 本机 NVML）： 只有"能写厂商 WMI 的本机后端"（宝龙达）才生成该步
		if (!caps.WujieSmuLocalOnly && caps.SupportsWmiPowerFields && perfModeRoute == PerfModeRoute.FirmwareSlot && slotPlan != null && slotPlan.NeedsParameterWrite && settings.GpuPowerLimitW.HasValue)
		{
			list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyGpuPowerLimit, null, null, settings.GpuPowerLimitW.Value, IsCpuCurve: false, null, PerfApplyVerify.ServiceEcho));
		}
		// 规划结果（生成/未生成 + 原因）由 **PerfModeService**（唯一有 route/slotPlan/日志上下文的地方）
		if (caps.SupportsDirectGpuOverclock && perfModeRoute == PerfModeRoute.FirmwareSlot && slotPlan != null && slotPlan.NeedsParameterWrite
			&& (settings.GpuOverclockOn.HasValue || settings.GpuCoreOffset.HasValue || settings.GpuMemoryOffset.HasValue))
		{
			bool gpuOcOn = settings.GpuOverclockOn ?? true;
			list.Add(new PerfApplyStep(
				PerfApplyStepKind.ApplyGpuOverclock,
				WireKey: null,
				Value: null,
				Number: gpuOcOn ? 1 : 0,
				IsCpuCurve: false,
				Curve: null,
				Verify: PerfApplyVerify.GpuClockOffset,
				GpuOffsets: gpuOcOn
					? (settings.GpuCoreOffset.GetValueOrDefault(), settings.GpuMemoryOffset.GetValueOrDefault())
					: (0, 0)));
		}
		// GCU 自定义档：走专用 ApplyGpuOverclock 步骤（MechrevoService.ApplyGcuGpuOverclock）。
		// 原字段路径只在 BuiltIn 分支生成该步，FirmwareSlot 自定义档因此“保存了但不下发”。
		if (perfModeRoute == PerfModeRoute.FirmwareSlot && canWriteFirmwareSlot
			&& slotPlan != null && slotPlan.NeedsParameterWrite
			&& caps.SupportsGpuOverclock
			&& (settings.GpuOverclockOn.HasValue || settings.GpuCoreOffset.HasValue || settings.GpuMemoryOffset.HasValue))
		{
			bool gpuOcOn = settings.GpuOverclockOn ?? true;
			list.Add(new PerfApplyStep(
				PerfApplyStepKind.ApplyGpuOverclock,
				WireKey: null,
				Value: null,
				Number: gpuOcOn ? 1 : 0,
				IsCpuCurve: false,
				Curve: null,
				Verify: PerfApplyVerify.GpuClockOffset,
				GpuOffsets: gpuOcOn
					? (settings.GpuCoreOffset.GetValueOrDefault(), settings.GpuMemoryOffset.GetValueOrDefault())
					: (0, 0)));
		}
		// 声明表说本机没有强冷通道 ⇒ 不生成步骤（否则每次切档都会去写一次，注定失败）。
		if (caps.SupportsFanBoost && settings.FanBoost.HasValue
			&& !MechrevoLite.Hardware.DeclarationRuntime.FeatureBlocked("fanBoost", "ec", "gcu", "wmi-mailbox"))
		{
			list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyFanBoost, null, null, settings.FanBoost.Value ? 1 : 0));
		}
		bool flag4 = !string.IsNullOrEmpty(settings.PowerPlanGuid);
		if (flag4)
		{
			list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyPowerPlan, null, settings.PowerPlanGuid, 0, IsCpuCurve: false, null, PerfApplyVerify.PowerPlan));
		}
		// 「高性能电源」开关开着时，非自定义档的 Windows 电源模式由开关按档位决定 ⇒
		// 本档不再下发（也不生成步骤，所以不会被判失败）。
		bool overlayHeldBySwitch = !mode.IsCustom && AppConfig.Get("bd_power_overlay", 0) != 0;
		if (settings.WindowsPowerMode.HasValue && overlayHeldBySwitch)
		{
			Logger.WriteLineIfChanged("overlay-held-" + mode.Id,
				"[power] 高性能电源开关已开 ⇒ " + mode.Id + " 的 Windows 电源模式不下发（由开关按档位决定）");
		}
		if (settings.WindowsPowerMode.HasValue && (!flag4 || IsBalancedPlan(settings.PowerPlanGuid)) && !overlayHeldBySwitch)
		{
			list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyPowerOverlay, null, null, settings.WindowsPowerMode.Value, IsCpuCurve: false, null, PerfApplyVerify.PowerOverlay));
		}
		if (settings.CpuBoost.HasValue)
		{
			list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyCpuBoost, null, null, settings.CpuBoost.Value, IsCpuCurve: false, null, PerfApplyVerify.CpuBoost));
		}
		if (settings.ProcessorMaxFreqAc.HasValue || settings.ProcessorMaxFreqDc.HasValue)
		{
			// -1 = 该侧不动：只填了插电侧时不要顺手把电池侧改成 0。
			int acFreq = settings.ProcessorMaxFreqAc ?? (-1);
			int dcFreq = settings.ProcessorMaxFreqDc ?? (-1);
			list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyProcessorMaxFreq, null, null, acFreq, IsCpuCurve: false, new int[1] { dcFreq }, PerfApplyVerify.ProcessorMaxFreq));
		}
		int? refreshHz = settings.RefreshHz;
		if (caps.SupportsRefreshRate && refreshHz.HasValue && refreshHz.GetValueOrDefault() > 0)
		{
			list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyRefreshRate, null, null, settings.RefreshHz.Value, IsCpuCurve: false, null, PerfApplyVerify.RefreshRate));
		}
		return list;
	}

	internal static bool IsBalancedPlan(string? guid)
	{
		if (Guid.TryParse(guid, out var result))
		{
			return result == new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
		}
		return false;
	}

	private static PerfApplyStep Field(string wireKey, int value, PerfApplyVerify verify = PerfApplyVerify.ServiceEcho)
	{
		return new PerfApplyStep(PerfApplyStepKind.WriteFirmwareField, wireKey, value.ToString(CultureInfo.InvariantCulture), value, IsCpuCurve: false, null, verify);
	}

	internal static bool IsGateField(string? wireKey)
	{
		switch (wireKey)
		{
		case "CpuTccOffsetSwitch":
		case "GpuDynamicBoostSwitch":
		case "OverClockingSwitch":
		case "FanSwitchSpeedEnabled":
			return true;
		default:
			return false;
		}
	}
}
