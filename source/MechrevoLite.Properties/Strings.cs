using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;

namespace MechrevoLite.Properties;

[GeneratedCode("System.Resources.Tools.StronglyTypedResourceBuilder", "17.0.0.0")]
[DebuggerNonUserCode]
[CompilerGenerated]
internal class Strings
{
	private static ResourceManager resourceMan;

	private static CultureInfo resourceCulture;

	[EditorBrowsable(EditorBrowsableState.Advanced)]
	internal static ResourceManager ResourceManager
	{
		get
		{
			if (resourceMan == null)
			{
				resourceMan = new ResourceManager("MechrevoLite.Properties.Strings", typeof(Strings).Assembly);
			}
			return resourceMan;
		}
	}

	[EditorBrowsable(EditorBrowsableState.Advanced)]
	internal static CultureInfo Culture
	{
		get
		{
			return resourceCulture;
		}
		set
		{
			resourceCulture = value;
		}
	}

	internal static string AlertUltimateOff => ResourceManager.GetString("AlertUltimateOff", resourceCulture);

	internal static string AlertUltimateOn => ResourceManager.GetString("AlertUltimateOn", resourceCulture);

	internal static string AlertUltimateTitle => ResourceManager.GetString("AlertUltimateTitle", resourceCulture);

	internal static string AmbientModeResources => ResourceManager.GetString("AmbientModeResources", resourceCulture);

	internal static string Apply => ResourceManager.GetString("Apply", resourceCulture);

	internal static string AuraRandomColor => ResourceManager.GetString("AuraRandomColor", resourceCulture);

	internal static string AutoMode => ResourceManager.GetString("AutoMode", resourceCulture);

	internal static string AutoRefreshTooltip => ResourceManager.GetString("AutoRefreshTooltip", resourceCulture);

	internal static string BacklightDown => ResourceManager.GetString("BacklightDown", resourceCulture);

	internal static string BacklightUp => ResourceManager.GetString("BacklightUp", resourceCulture);

	internal static string Balanced => ResourceManager.GetString("Balanced", resourceCulture);

	internal static string Battery => ResourceManager.GetString("Battery", resourceCulture);

	internal static string BatteryCharge => ResourceManager.GetString("BatteryCharge", resourceCulture);

	internal static string BatteryChargeLimit => ResourceManager.GetString("BatteryChargeLimit", resourceCulture);

	internal static string BatteryHealth => ResourceManager.GetString("BatteryHealth", resourceCulture);

	internal static string BatteryLimitFull => ResourceManager.GetString("BatteryLimitFull", resourceCulture);

	internal static string Boot => ResourceManager.GetString("Boot", resourceCulture);

	internal static string Brightness => ResourceManager.GetString("Brightness", resourceCulture);

	/// <summary>⭐ 本机不支持软件调亮度（读不到系统亮度时滑块置灰后的标注）。</summary>
	internal static string BrightnessUnsupported => ResourceManager.GetString("BrightnessUnsupported", resourceCulture);

	internal static string BrightnessDown => ResourceManager.GetString("BrightnessDown", resourceCulture);

	internal static string BrightnessUp => ResourceManager.GetString("BrightnessUp", resourceCulture);

	internal static string Charging => ResourceManager.GetString("Charging", resourceCulture);

	internal static string Color => ResourceManager.GetString("Color", resourceCulture);

	internal static string Contrast => ResourceManager.GetString("Contrast", resourceCulture);

	internal static string Controller => ResourceManager.GetString("Controller", resourceCulture);

	internal static string Custom => ResourceManager.GetString("Custom", resourceCulture);

	internal static string Default => ResourceManager.GetString("Default", resourceCulture);

	internal static string DisableDynamicLighting => ResourceManager.GetString("DisableDynamicLighting", resourceCulture);

	internal static string Discharging => ResourceManager.GetString("Discharging", resourceCulture);

	internal static string Donate => ResourceManager.GetString("Donate", resourceCulture);

	internal static string ThankYou => ResourceManager.GetString("ThankYou", resourceCulture);

	internal static string EcoGPUTooltip => ResourceManager.GetString("EcoGPUTooltip", resourceCulture);

	internal static string EcoMode => ResourceManager.GetString("EcoMode", resourceCulture);

	internal static string Export => ResourceManager.GetString("Export", resourceCulture);

	internal static string Extra => ResourceManager.GetString("Extra", resourceCulture);

	internal static string ExtraSettings => ResourceManager.GetString("ExtraSettings", resourceCulture);

	internal static string FanSpeed => ResourceManager.GetString("FanSpeed", resourceCulture);

	internal static string FnLock => ResourceManager.GetString("FnLock", resourceCulture);

	internal static string GPUChanging => ResourceManager.GetString("GPUChanging", resourceCulture);

	internal static string GPUMode => ResourceManager.GetString("GPUMode", resourceCulture);

	internal static string GPUModeEco => ResourceManager.GetString("GPUModeEco", resourceCulture);

	internal static string GPUModeStandard => ResourceManager.GetString("GPUModeStandard", resourceCulture);

	internal static string GPUModeUltimate => ResourceManager.GetString("GPUModeUltimate", resourceCulture);

	internal static string High => ResourceManager.GetString("High", resourceCulture);

	internal static string Keyboard => ResourceManager.GetString("Keyboard", resourceCulture);

	internal static string Language => ResourceManager.GetString("Language", resourceCulture);

	internal static string LanguageRestartPrompt => ResourceManager.GetString("LanguageRestartPrompt", resourceCulture);

	internal static string LanguageRestartTitle => ResourceManager.GetString("LanguageRestartTitle", resourceCulture);

	internal static string LaptopBacklight => ResourceManager.GetString("LaptopBacklight", resourceCulture);

	internal static string LaptopKeyboard => ResourceManager.GetString("LaptopKeyboard", resourceCulture);

	internal static string LaptopScreen => ResourceManager.GetString("LaptopScreen", resourceCulture);

	internal static string Lid => ResourceManager.GetString("Lid", resourceCulture);

	internal static string Lightbar => ResourceManager.GetString("Lightbar", resourceCulture);
	internal static string LightChannelHinge => ResourceManager.GetString("LightChannelHinge", resourceCulture);
	internal static string LightChannelSync => ResourceManager.GetString("LightChannelSync", resourceCulture);
	internal static string LightHingeTitle => ResourceManager.GetString("LightHingeTitle", resourceCulture);
	internal static string LightSyncTitle => ResourceManager.GetString("LightSyncTitle", resourceCulture);

	internal static string Lighting => ResourceManager.GetString("Lighting", resourceCulture);

	internal static string LogLevel => ResourceManager.GetString("LogLevel", resourceCulture);

	internal static string LogLevelAll => ResourceManager.GetString("LogLevelAll", resourceCulture);

	internal static string LogLevelClearOverrideButton => ResourceManager.GetString("LogLevelClearOverrideButton", resourceCulture);

	internal static string LogLevelClearOverrideConfirm => ResourceManager.GetString("LogLevelClearOverrideConfirm", resourceCulture);

	internal static string LogLevelClearOverrideDone => ResourceManager.GetString("LogLevelClearOverrideDone", resourceCulture);

	internal static string LogLevelClearOverrideMachineOnly => ResourceManager.GetString("LogLevelClearOverrideMachineOnly", resourceCulture);

	internal static string LogLevelEnvOverride => ResourceManager.GetString("LogLevelEnvOverride", resourceCulture);

	internal static string LogLevelErrorOnly => ResourceManager.GetString("LogLevelErrorOnly", resourceCulture);

	internal static string LogLevelOff => ResourceManager.GetString("LogLevelOff", resourceCulture);

	internal static string LogLevelTip => ResourceManager.GetString("LogLevelTip", resourceCulture);

	internal static string Logo => ResourceManager.GetString("Logo", resourceCulture);

	internal static string Low => ResourceManager.GetString("Low", resourceCulture);

	internal static string MaxRefreshTooltip => ResourceManager.GetString("MaxRefreshTooltip", resourceCulture);

	internal static string MinRefreshTooltip => ResourceManager.GetString("MinRefreshTooltip", resourceCulture);

	internal static string Minutes => ResourceManager.GetString("Minutes", resourceCulture);

	internal static string Multizone => ResourceManager.GetString("Multizone", resourceCulture);

	internal static string MultizoneStrong => ResourceManager.GetString("MultizoneStrong", resourceCulture);

	internal static string Muted => ResourceManager.GetString("Muted", resourceCulture);

	internal static string Off => ResourceManager.GetString("Off", resourceCulture);

	internal static string On => ResourceManager.GetString("On", resourceCulture);

	internal static string OneZone => ResourceManager.GetString("OneZone", resourceCulture);



	internal static string Other => ResourceManager.GetString("Other", resourceCulture);

	internal static string Overdrive => ResourceManager.GetString("Overdrive", resourceCulture);

	internal static string PerformanceMode => ResourceManager.GetString("PerformanceMode", resourceCulture);

	internal static string PowerLimits => ResourceManager.GetString("PowerLimits", resourceCulture);

	internal static string PrintScreen => ResourceManager.GetString("PrintScreen", resourceCulture);

	internal static string Profile => ResourceManager.GetString("Profile", resourceCulture);

	internal static string Quit => ResourceManager.GetString("Quit", resourceCulture);

	internal static string Overlay => ResourceManager.GetString("Overlay", resourceCulture);

	internal static string Reset => ResourceManager.GetString("Reset", resourceCulture);

	internal static string RestartingNVServices => ResourceManager.GetString("RestartingNVServices", resourceCulture);

	internal static string RPM => ResourceManager.GetString("RPM", resourceCulture);

	internal static string RunOnStartup => ResourceManager.GetString("RunOnStartup", resourceCulture);

	internal static string Shutdown => ResourceManager.GetString("Shutdown", resourceCulture);

	internal static string Silent => ResourceManager.GetString("Silent", resourceCulture);

	internal static string Sleep => ResourceManager.GetString("Sleep", resourceCulture);

	internal static string StandardGPUTooltip => ResourceManager.GetString("StandardGPUTooltip", resourceCulture);

	internal static string StandardMode => ResourceManager.GetString("StandardMode", resourceCulture);

	internal static string Start => ResourceManager.GetString("Start", resourceCulture);

	internal static string Stop => ResourceManager.GetString("Stop", resourceCulture);

	internal static string StopGPUApps => ResourceManager.GetString("StopGPUApps", resourceCulture);

	internal static string ToggleFnLock => ResourceManager.GetString("ToggleFnLock", resourceCulture);

	internal static string Turbo => ResourceManager.GetString("Turbo", resourceCulture);

	internal static string TurnedOff => ResourceManager.GetString("TurnedOff", resourceCulture);

	internal static string UltimateGPUTooltip => ResourceManager.GetString("UltimateGPUTooltip", resourceCulture);

	internal static string UltimateMode => ResourceManager.GetString("UltimateMode", resourceCulture);

	internal static string Updates => ResourceManager.GetString("Updates", resourceCulture);

	internal static string Zoom => ResourceManager.GetString("Zoom", resourceCulture);

	internal static string TurboMode => ResourceManager.GetString("TurboMode", resourceCulture);

	internal static string TurboHighEnergy => ResourceManager.GetString("TurboHighEnergy", resourceCulture);

	internal static string SilentTurbo => ResourceManager.GetString("SilentTurbo", resourceCulture);

	internal static string PerfSwitchFailed => ResourceManager.GetString("PerfSwitchFailed", resourceCulture);

	/// <summary>
	/// 2026-10-09（30 系「模式 × 配置」失败可见化）：模式本身切成功、但设备未确认该模式绑定的
	/// 配置号（ProfileIndex）时给用户的可见提示。判据见 MechrevoService.VerifyProfileIndexAsync。
	/// </summary>
	internal static string PerfProfileIndexUnconfirmed => ResourceManager.GetString("PerfProfileIndexUnconfirmed", resourceCulture);

	internal static string StartupFailed => ResourceManager.GetString("StartupFailed", resourceCulture);

	internal static string QuickSwitchFailed => ResourceManager.GetString("QuickSwitchFailed", resourceCulture);

	internal static string AuraFailed => ResourceManager.GetString("AuraFailed", resourceCulture);

	internal static string AutoRefresh => ResourceManager.GetString("AutoRefresh", resourceCulture);

	/// <summary>2026-10-15：手选档位**不再关**自动刷新率；若此刻自动开着，只出这一条**极简 OSD**
	/// （「已切换 XXHz 自动刷新率开启时，此设置可能会被覆盖」）。占位符：仅 {0} = 刚选的档（Hz）。</summary>
	internal static string HzManualWhileAutoOn => ResourceManager.GetString("HzManualWhileAutoOn", resourceCulture);

	internal static string Screen => ResourceManager.GetString("Screen", resourceCulture);

	internal static string ColorCalibration => ResourceManager.GetString("ColorCalibration", resourceCulture);

	internal static string ColorCalibrationFailed => ResourceManager.GetString("ColorCalibrationFailed", resourceCulture);

	internal static string CalibApplyOnStartup => ResourceManager.GetString("CalibApplyOnStartup", resourceCulture);

	internal static string CalibApplyOnStartupHint => ResourceManager.GetString("CalibApplyOnStartupHint", resourceCulture);

	internal static string CustomCalibration => ResourceManager.GetString("CustomCalibration", resourceCulture);

	internal static string CustomCalibrationHint => ResourceManager.GetString("CustomCalibrationHint", resourceCulture);

	internal static string Import => ResourceManager.GetString("Import", resourceCulture);

	internal static string NotConnected => ResourceManager.GetString("NotConnected", resourceCulture);


	internal static string AdminRequired => ResourceManager.GetString("AdminRequired", resourceCulture);

	internal static string AlreadyDonated => ResourceManager.GetString("AlreadyDonated", resourceCulture);

	internal static string Auto => ResourceManager.GetString("Auto", resourceCulture);

	internal static string AutoModeTooltip => ResourceManager.GetString("AutoModeTooltip", resourceCulture);

	internal static string AutoOffOnBattery => ResourceManager.GetString("AutoOffOnBattery", resourceCulture);
	internal static string LightingAutoOffTime => ResourceManager.GetString("LightingAutoOffTime", resourceCulture);


	internal static string BalancedMode => ResourceManager.GetString("BalancedMode", resourceCulture);

	internal static string BatteryAbnormal => ResourceManager.GetString("BatteryAbnormal", resourceCulture);

	internal static string BatteryCycles => ResourceManager.GetString("BatteryCycles", resourceCulture);

	internal static string BleAwaitingTakeover => ResourceManager.GetString("BleAwaitingTakeover", resourceCulture);

	internal static string BreathColor => ResourceManager.GetString("BreathColor", resourceCulture);

	internal static string Cancel => ResourceManager.GetString("Cancel", resourceCulture);

	internal static string ChargeLimitFailedRestored => ResourceManager.GetString("ChargeLimitFailedRestored", resourceCulture);

	internal static string ChargeLimitGcuDisconnected => ResourceManager.GetString("ChargeLimitGcuDisconnected", resourceCulture);

	/// <summary>2026-10-12（实测现象「可以补」）：GCU 官方限充路径**没确认这个档位**时的用户可见反馈
	/// （与 EC 侧 ChargeLimitUnconfirmed「限充模式切换未确认，请重试」区分：这条只说 GCU 没确认，⛔ 未写 EC）。</summary>
	internal static string ChargeLimitGcuUnconfirmed => ResourceManager.GetString("ChargeLimitGcuUnconfirmed", resourceCulture);

	internal static string ChargeLimitOff => ResourceManager.GetString("ChargeLimitOff", resourceCulture);

	internal static string ChargeLimitShort => ResourceManager.GetString("ChargeLimitShort", resourceCulture);

	internal static string ChargeLimitSwitch => ResourceManager.GetString("ChargeLimitSwitch", resourceCulture);

	/// <summary>2026-10-15（限充真效果判据上屏）：0x0742 bit2 的三种判定文案（生效/未生效/无法判定）。</summary>
	internal static string ChargeLimitEffectOk => ResourceManager.GetString("ChargeLimitEffectOk", resourceCulture);

	internal static string ChargeLimitEffectBad => ResourceManager.GetString("ChargeLimitEffectBad", resourceCulture);

	internal static string ChargeLimitEffectUnknown => ResourceManager.GetString("ChargeLimitEffectUnknown", resourceCulture);

	/// <summary>2026-10-15（写入前门控预读）：按证据判定本机 EC 固件不支持充电上限时的用户可见文案。</summary>
	internal static string ChargeLimitFirmwareUnsupported => ResourceManager.GetString("ChargeLimitFirmwareUnsupported", resourceCulture);

	internal static string ChargeLimitBadge => ResourceManager.GetString("ChargeLimitBadge", resourceCulture);

	internal static string ChargeLimitSwitchDesc => ResourceManager.GetString("ChargeLimitSwitchDesc", resourceCulture);

	internal static string ChargeLimitSwitchTip => ResourceManager.GetString("ChargeLimitSwitchTip", resourceCulture);

	/// <summary>2026-10-09（无极限充滑块 · 实验性功能）：电池卡片里控制滑块显隐的两态开关文案。</summary>
	internal static string ChargeLimitSliderSwitch => ResourceManager.GetString("ChargeLimitSliderSwitch", resourceCulture);

	internal static string ChargeLimitSliderSwitchTip => ResourceManager.GetString("ChargeLimitSliderSwitchTip", resourceCulture);

	/// <summary>2026-10-10（限充门控持久化 · 安全警告）：打开无极限充实验开关时的弹窗文案。</summary>
	internal static string ChargeLimitSliderWarning => ResourceManager.GetString("ChargeLimitSliderWarning", resourceCulture);

	internal static string ChargeLimitStateLine => ResourceManager.GetString("ChargeLimitStateLine", resourceCulture);

	internal static string ChargeLimitWindowsNote => ResourceManager.GetString("ChargeLimitWindowsNote", resourceCulture);

	internal static string ChargeLimitUnavailable => ResourceManager.GetString("ChargeLimitUnavailable", resourceCulture);

	internal static string ChargeLimitUnconfirmed => ResourceManager.GetString("ChargeLimitUnconfirmed", resourceCulture);

	internal static string ChargeLimitUnparsable => ResourceManager.GetString("ChargeLimitUnparsable", resourceCulture);

	internal static string ChargeLimitUnsupportedModel => ResourceManager.GetString("ChargeLimitUnsupportedModel", resourceCulture);

	internal static string ChargeLimitPending => ResourceManager.GetString("ChargeLimitPending", resourceCulture);

	internal static string ChargeLimitVerified => ResourceManager.GetString("ChargeLimitVerified", resourceCulture);

	internal static string ChargeLimitIneffective => ResourceManager.GetString("ChargeLimitIneffective", resourceCulture);

	internal static string ForceWaterCoolingMenu => ResourceManager.GetString("ForceWaterCoolingMenu", resourceCulture);

	internal static string ForceWaterCoolingMenuTip => ResourceManager.GetString("ForceWaterCoolingMenuTip", resourceCulture);

	internal static string ChargeModeBalanced => ResourceManager.GetString("ChargeModeBalanced", resourceCulture);

	internal static string ChargeModeLongevity => ResourceManager.GetString("ChargeModeLongevity", resourceCulture);

	internal static string ChargeModeWorkstation => ResourceManager.GetString("ChargeModeWorkstation", resourceCulture);

	internal static string ChargeModeTip => ResourceManager.GetString("ChargeModeTip", resourceCulture);

	internal static string ChargeTaskLocationTitle => ResourceManager.GetString("ChargeTaskLocationTitle", resourceCulture);

	internal static string ChargeTaskLocationBody => ResourceManager.GetString("ChargeTaskLocationBody", resourceCulture);

	internal static string ChargeTaskLocationFixed => ResourceManager.GetString("ChargeTaskLocationFixed", resourceCulture);

	internal static string ChargeTaskLocationFailed => ResourceManager.GetString("ChargeTaskLocationFailed", resourceCulture);

	internal static string ModeConfigShort => ResourceManager.GetString("ModeConfigShort", resourceCulture);

	/// <summary>2026-10-05: 窄下拉框专用短标签（en "Cfg" / zh "配置"），见 PerfConfigComboText。</summary>
	internal static string ModeConfigTiny => ResourceManager.GetString("ModeConfigTiny", resourceCulture);

	internal static string CheckUpdates => ResourceManager.GetString("CheckUpdates", resourceCulture);

	internal static string CheckUpdatesDot => ResourceManager.GetString("CheckUpdatesDot", resourceCulture);

	internal static string ColorCount => ResourceManager.GetString("ColorCount", resourceCulture);

	internal static string ColorInterval => ResourceManager.GetString("ColorInterval", resourceCulture);

	internal static string Concurrent => ResourceManager.GetString("Concurrent", resourceCulture);

	internal static string ConfirmedAt => ResourceManager.GetString("ConfirmedAt", resourceCulture);

	internal static string Connected => ResourceManager.GetString("Connected", resourceCulture);

	internal static string ConnectFailedColon => ResourceManager.GetString("ConnectFailedColon", resourceCulture);

	internal static string Connecting => ResourceManager.GetString("Connecting", resourceCulture);

	internal static string ConnectingKeyboardRgb => ResourceManager.GetString("ConnectingKeyboardRgb", resourceCulture);

	internal static string CoreClockOffset => ResourceManager.GetString("CoreClockOffset", resourceCulture);

	internal static string CpuFppt => ResourceManager.GetString("CpuFppt", resourceCulture);

	internal static string CpuPl1 => ResourceManager.GetString("CpuPl1", resourceCulture);

	/// <summary>2026-10-19（30 系 · SMU 功耗墙）：PL1 行的悬浮提示 —— 正面说明"它是什么 + 单位"。</summary>
	internal static string CpuPl1Hint => ResourceManager.GetString("CpuPl1Hint", resourceCulture);

	internal static string CpuPl2 => ResourceManager.GetString("CpuPl2", resourceCulture);

	/// <summary>2026-10-19（30 系 · SMU 功耗墙）：PL2 行的悬浮提示 —— 正面说明"它是什么 + 单位"。</summary>
	internal static string CpuPl2Hint => ResourceManager.GetString("CpuPl2Hint", resourceCulture);

	/// <summary>2026-10-19（30 系 · SMU 功耗时间窗）：行标题「功耗时间窗（STAPM，秒）」。</summary>
	internal static string CpuStapmTimeWindow => ResourceManager.GetString("CpuStapmTimeWindow", resourceCulture);
	internal static string SmuSlowLimitLabel => ResourceManager.GetString("SmuSlowLimitLabel", resourceCulture);
	internal static string SmuStapmLimitLabel => ResourceManager.GetString("SmuStapmLimitLabel", resourceCulture);
	internal static string SmuFastLimitLabel => ResourceManager.GetString("SmuFastLimitLabel", resourceCulture);
	internal static string SmuSlowTimeLabel => ResourceManager.GetString("SmuSlowTimeLabel", resourceCulture);
	internal static string SmuFastTimeLabel => ResourceManager.GetString("SmuFastTimeLabel", resourceCulture);

	/// <summary>2026-10-19（30 系 · SMU 功耗时间窗）：该行的悬浮提示 —— 正面说明"它是什么 + 单位"。</summary>
	internal static string CpuStapmTimeWindowHint => ResourceManager.GetString("CpuStapmTimeWindowHint", resourceCulture);

	/// <summary>2026-10-19（30 系 · SMU 温度墙）：温度墙行的悬浮提示 —— 正面说明"它是什么 + 单位"。</summary>
	internal static string CpuTempWallHint => ResourceManager.GetString("CpuTempWallHint", resourceCulture);

	internal static string CpuPl4 => ResourceManager.GetString("CpuPl4", resourceCulture);

	internal static string CpuTempWall => ResourceManager.GetString("CpuTempWall", resourceCulture);

	internal static string Create => ResourceManager.GetString("Create", resourceCulture);

	internal static string CustomMode => ResourceManager.GetString("CustomMode", resourceCulture);

	internal static string CustomModeCurrent => ResourceManager.GetString("CustomModeCurrent", resourceCulture);

	internal static string CustomModeRightClickTip => ResourceManager.GetString("CustomModeRightClickTip", resourceCulture);

	internal static string CustomPerformanceMode => ResourceManager.GetString("CustomPerformanceMode", resourceCulture);

	internal static string CustomProfileActivated => ResourceManager.GetString("CustomProfileActivated", resourceCulture);

	internal static string CustomProfileActivatedPowerUnconfirmed => ResourceManager.GetString("CustomProfileActivatedPowerUnconfirmed", resourceCulture);

	internal static string CustomProfileN => ResourceManager.GetString("CustomProfileN", resourceCulture);

	internal static string CustomProfilePowerPlanUnconfirmed => ResourceManager.GetString("CustomProfilePowerPlanUnconfirmed", resourceCulture);

	internal static string DarkTheme => ResourceManager.GetString("DarkTheme", resourceCulture);

	internal static string DeepSleepOff => ResourceManager.GetString("DeepSleepOff", resourceCulture);

	internal static string DeepSleepOn => ResourceManager.GetString("DeepSleepOn", resourceCulture);

	internal static string Delete => ResourceManager.GetString("Delete", resourceCulture);

	internal static string Density => ResourceManager.GetString("Density", resourceCulture);

	internal static string Detecting => ResourceManager.GetString("Detecting", resourceCulture);

	internal static string DgpuElevationPrompt => ResourceManager.GetString("DgpuElevationPrompt", resourceCulture);

	internal static string DgpuInUsePrompt => ResourceManager.GetString("DgpuInUsePrompt", resourceCulture);

	internal static string DgpuRecheckFailed => ResourceManager.GetString("DgpuRecheckFailed", resourceCulture);

	internal static string DgpuRiskDgpuDrivesDisplay => ResourceManager.GetString("DgpuRiskDgpuDrivesDisplay", resourceCulture);

	internal static string DgpuSnapshotUnavailable => ResourceManager.GetString("DgpuSnapshotUnavailable", resourceCulture);

	internal static string DgpuStillInUsePrompt => ResourceManager.GetString("DgpuStillInUsePrompt", resourceCulture);

	internal static string DgpuStuckCancelled => ResourceManager.GetString("DgpuStuckCancelled", resourceCulture);

	internal static string Diagnostics => ResourceManager.GetString("Diagnostics", resourceCulture);

	internal static string DirectMode => ResourceManager.GetString("DirectMode", resourceCulture);

	internal static string DirectModeTooltip => ResourceManager.GetString("DirectModeTooltip", resourceCulture);

	internal static string DirectShort => ResourceManager.GetString("DirectShort", resourceCulture);

	internal static string DisconnectBleWaterCooler => ResourceManager.GetString("DisconnectBleWaterCooler", resourceCulture);

	internal static string Disconnected => ResourceManager.GetString("Disconnected", resourceCulture);

	internal static string DisplaySection => ResourceManager.GetString("DisplaySection", resourceCulture);

	internal static string DonateAttribution => ResourceManager.GetString("DonateAttribution", resourceCulture);

	internal static string DonateQrMissing => ResourceManager.GetString("DonateQrMissing", resourceCulture);

	internal static string DonateScanHint => ResourceManager.GetString("DonateScanHint", resourceCulture);

	internal static string DonateSource => ResourceManager.GetString("DonateSource", resourceCulture);

	internal static string DonateSourceMine => ResourceManager.GetString("DonateSourceMine", resourceCulture);

	internal static string DonateThanks => ResourceManager.GetString("DonateThanks", resourceCulture);

	internal static string DonateTitle => ResourceManager.GetString("DonateTitle", resourceCulture);

	internal static string DontRemind => ResourceManager.GetString("DontRemind", resourceCulture);

	internal static string DragCurveHint => ResourceManager.GetString("DragCurveHint", resourceCulture);

	internal static string Duration => ResourceManager.GetString("Duration", resourceCulture);

	internal static string DynamicBoostValue => ResourceManager.GetString("DynamicBoostValue", resourceCulture);

	internal static string Edit => ResourceManager.GetString("Edit", resourceCulture);

	internal static string EffectAurora => ResourceManager.GetString("EffectAurora", resourceCulture);

	internal static string EffectBlink => ResourceManager.GetString("EffectBlink", resourceCulture);

	internal static string EffectBreathing => ResourceManager.GetString("EffectBreathing", resourceCulture);

	internal static string EffectFlame => ResourceManager.GetString("EffectFlame", resourceCulture);

	internal static string EffectFlowRainbow => ResourceManager.GetString("EffectFlowRainbow", resourceCulture);

	internal static string EffectGaming => ResourceManager.GetString("EffectGaming", resourceCulture);

	internal static string EffectImpact => ResourceManager.GetString("EffectImpact", resourceCulture);

	internal static string EffectLightning => ResourceManager.GetString("EffectLightning", resourceCulture);

	internal static string EffectManual => ResourceManager.GetString("EffectManual", resourceCulture);

	internal static string EffectMarquee => ResourceManager.GetString("EffectMarquee", resourceCulture);

	internal static string EffectMatrix => ResourceManager.GetString("EffectMatrix", resourceCulture);

	internal static string EffectMeteor => ResourceManager.GetString("EffectMeteor", resourceCulture);

	internal static string EffectMix => ResourceManager.GetString("EffectMix", resourceCulture);

	internal static string EffectColors => ResourceManager.GetString("EffectColors", resourceCulture);

	internal static string EffectRainbow => ResourceManager.GetString("EffectRainbow", resourceCulture);

	internal static string EffectRainbowWheel => ResourceManager.GetString("EffectRainbowWheel", resourceCulture);

	internal static string EffectRaindrop => ResourceManager.GetString("EffectRaindrop", resourceCulture);

	internal static string EffectReactive => ResourceManager.GetString("EffectReactive", resourceCulture);

	internal static string EffectRipple => ResourceManager.GetString("EffectRipple", resourceCulture);

	internal static string EffectSingle => ResourceManager.GetString("EffectSingle", resourceCulture);

	internal static string EffectSpark => ResourceManager.GetString("EffectSpark", resourceCulture);

	internal static string EffectStatic => ResourceManager.GetString("EffectStatic", resourceCulture);

	internal static string EffectWave => ResourceManager.GetString("EffectWave", resourceCulture);

	internal static string Enable => ResourceManager.GetString("Enable", resourceCulture);

	internal static string EnablingFanIndep => ResourceManager.GetString("EnablingFanIndep", resourceCulture);

	internal static string ExportDiagnostics => ResourceManager.GetString("ExportDiagnostics", resourceCulture);

	internal static string Extreme => ResourceManager.GetString("Extreme", resourceCulture);

	internal static string Fan => ResourceManager.GetString("Fan", resourceCulture);

	internal static string FanBoostStrong => ResourceManager.GetString("FanBoostStrong", resourceCulture);

	internal static string FanCurve => ResourceManager.GetString("FanCurve", resourceCulture);

	internal static string FanCurveCurrentProfile => ResourceManager.GetString("FanCurveCurrentProfile", resourceCulture);

	internal static string FanCurveTitleHint => ResourceManager.GetString("FanCurveTitleHint", resourceCulture);

	internal static string FanIndepDefaultOn => ResourceManager.GetString("FanIndepDefaultOn", resourceCulture);

	internal static string FanIndependentControl => ResourceManager.GetString("FanIndependentControl", resourceCulture);

	internal static string FanIndepHelp => ResourceManager.GetString("FanIndepHelp", resourceCulture);

	internal static string FanIndepUnconfirmed => ResourceManager.GetString("FanIndepUnconfirmed", resourceCulture);

	internal static string FanSwitchSensitivity => ResourceManager.GetString("FanSwitchSensitivity", resourceCulture);

	internal static string FanTableNotReady => ResourceManager.GetString("FanTableNotReady", resourceCulture);

	internal static string FanTablePrefix => ResourceManager.GetString("FanTablePrefix", resourceCulture);

	internal static string FirstRun => ResourceManager.GetString("FirstRun", resourceCulture);

	internal static string FirstRunIntro => ResourceManager.GetString("FirstRunIntro", resourceCulture);

	internal static string FirstRunStep1Body => ResourceManager.GetString("FirstRunStep1Body", resourceCulture);

	internal static string FirstRunStep1Title => ResourceManager.GetString("FirstRunStep1Title", resourceCulture);

	internal static string FirstRunStep2Body => ResourceManager.GetString("FirstRunStep2Body", resourceCulture);

	internal static string FirstRunStep2Title => ResourceManager.GetString("FirstRunStep2Title", resourceCulture);

	internal static string FirstRunStep3Body => ResourceManager.GetString("FirstRunStep3Body", resourceCulture);

	internal static string FirstRunStep3Title => ResourceManager.GetString("FirstRunStep3Title", resourceCulture);

	internal static string FirstRunStep4Body => ResourceManager.GetString("FirstRunStep4Body", resourceCulture);

	internal static string FirstRunStep4BodyShort => ResourceManager.GetString("FirstRunStep4BodyShort", resourceCulture);

	internal static string FirstRunStep4No => ResourceManager.GetString("FirstRunStep4No", resourceCulture);

	internal static string FirstRunStep4Title => ResourceManager.GetString("FirstRunStep4Title", resourceCulture);

	internal static string FirstRunStep4Unknown => ResourceManager.GetString("FirstRunStep4Unknown", resourceCulture);

	internal static string FirstRunStep4Yes => ResourceManager.GetString("FirstRunStep4Yes", resourceCulture);

	internal static string FirstRunStep5Body => ResourceManager.GetString("FirstRunStep5Body", resourceCulture);

	internal static string FirstRunStep5Title => ResourceManager.GetString("FirstRunStep5Title", resourceCulture);

	internal static string FirstRunWelcome => ResourceManager.GetString("FirstRunWelcome", resourceCulture);

	internal static string FlowFault => ResourceManager.GetString("FlowFault", resourceCulture);

	internal static string FollowSystem => ResourceManager.GetString("FollowSystem", resourceCulture);

	internal static string FrameRate => ResourceManager.GetString("FrameRate", resourceCulture);

	internal static string Game => ResourceManager.GetString("Game", resourceCulture);

	internal static string GcuConnectedText => ResourceManager.GetString("GcuConnectedText", resourceCulture);
	internal static string GcuImportTitle => ResourceManager.GetString("GcuImportTitle", resourceCulture);
	internal static string GcuImportAsk => ResourceManager.GetString("GcuImportAsk", resourceCulture);
	internal static string GcuImportNoPackage => ResourceManager.GetString("GcuImportNoPackage", resourceCulture);
	internal static string GcuImportDone => ResourceManager.GetString("GcuImportDone", resourceCulture);
	internal static string GcuImportFailed => ResourceManager.GetString("GcuImportFailed", resourceCulture);

	internal static string GcuConnectFailedTitle => ResourceManager.GetString("GcuConnectFailedTitle", resourceCulture);
	internal static string GcuConnectFailedAsk => ResourceManager.GetString("GcuConnectFailedAsk", resourceCulture);

	internal static string GcuConnectedTooltip => ResourceManager.GetString("GcuConnectedTooltip", resourceCulture);

	internal static string GcuConnectingText => ResourceManager.GetString("GcuConnectingText", resourceCulture);

	internal static string GcuConnectingTooltip => ResourceManager.GetString("GcuConnectingTooltip", resourceCulture);

	internal static string GcuDisconnected => ResourceManager.GetString("GcuDisconnected", resourceCulture);

	internal static string GcuDisconnectedText => ResourceManager.GetString("GcuDisconnectedText", resourceCulture);

	internal static string GcuDisconnectedTooltip => ResourceManager.GetString("GcuDisconnectedTooltip", resourceCulture);

	internal static string GcuServiceNotReady => ResourceManager.GetString("GcuServiceNotReady", resourceCulture);

	internal static string GcuStatusUnknown => ResourceManager.GetString("GcuStatusUnknown", resourceCulture);

	internal static string GcuUnknownText => ResourceManager.GetString("GcuUnknownText", resourceCulture);

	internal static string GcuUnknownTooltip => ResourceManager.GetString("GcuUnknownTooltip", resourceCulture);

	internal static string GearShiftDelay => ResourceManager.GetString("GearShiftDelay", resourceCulture);

	internal static string GoToSystemPage => ResourceManager.GetString("GoToSystemPage", resourceCulture);

	internal static string GpuCannotResolveSid => ResourceManager.GetString("GpuCannotResolveSid", resourceCulture);

	internal static string GpuDynamicBoost => ResourceManager.GetString("GpuDynamicBoost", resourceCulture);

	internal static string GpuElevationCancelledNoWrite => ResourceManager.GetString("GpuElevationCancelledNoWrite", resourceCulture);

	internal static string GpuElevationPrompt2 => ResourceManager.GetString("GpuElevationPrompt2", resourceCulture);

	internal static string GpuInUseSwitchPrompt => ResourceManager.GetString("GpuInUseSwitchPrompt", resourceCulture);

	internal static string GpuModeUnreadable => ResourceManager.GetString("GpuModeUnreadable", resourceCulture);

	internal static string GpuModeUnsupported => ResourceManager.GetString("GpuModeUnsupported", resourceCulture);

	internal static string GpuNvOverclockInterfaceMissing => ResourceManager.GetString("GpuNvOverclockInterfaceMissing", resourceCulture);

	internal static string GpuNvRangeExceeded => ResourceManager.GetString("GpuNvRangeExceeded", resourceCulture);

	internal static string GpuNvReadbackMismatch => ResourceManager.GetString("GpuNvReadbackMismatch", resourceCulture);

	internal static string GpuOverclock => ResourceManager.GetString("GpuOverclock", resourceCulture);

	internal static string GpuRestartManualPrompt => ResourceManager.GetString("GpuRestartManualPrompt", resourceCulture);

	internal static string GpuRestartPrompt => ResourceManager.GetString("GpuRestartPrompt", resourceCulture);

	internal static string GpuRestartRequestFailed => ResourceManager.GetString("GpuRestartRequestFailed", resourceCulture);

	internal static string GpuRestartUnsupported => ResourceManager.GetString("GpuRestartUnsupported", resourceCulture);

	internal static string GpuSomeUnclosable => ResourceManager.GetString("GpuSomeUnclosable", resourceCulture);

	internal static string GpuStillOccupied => ResourceManager.GetString("GpuStillOccupied", resourceCulture);

	internal static string GpuSwitchFailedRestored => ResourceManager.GetString("GpuSwitchFailedRestored", resourceCulture);

	internal static string GpuTgpTarget => ResourceManager.GetString("GpuTgpTarget", resourceCulture);

	internal static string GpuWriteHelperCannotLaunch => ResourceManager.GetString("GpuWriteHelperCannotLaunch", resourceCulture);

	internal static string GpuWriteHelperLaunchFailed => ResourceManager.GetString("GpuWriteHelperLaunchFailed", resourceCulture);

	internal static string GpuWriteHelperTimeout => ResourceManager.GetString("GpuWriteHelperTimeout", resourceCulture);

	internal static string GpuWriteRequestEmpty => ResourceManager.GetString("GpuWriteRequestEmpty", resourceCulture);

	internal static string GpuWriteRequestInvalid => ResourceManager.GetString("GpuWriteRequestInvalid", resourceCulture);

	internal static string GpuWriteRequestValidationFailed => ResourceManager.GetString("GpuWriteRequestValidationFailed", resourceCulture);

	internal static string Hex => ResourceManager.GetString("Hex", resourceCulture);

	internal static string HorizontalZones => ResourceManager.GetString("HorizontalZones", resourceCulture);

	internal static string HotSwitchTimeoutPrompt => ResourceManager.GetString("HotSwitchTimeoutPrompt", resourceCulture);

	internal static string HybridMode => ResourceManager.GetString("HybridMode", resourceCulture);

	internal static string HybridModeTooltip => ResourceManager.GetString("HybridModeTooltip", resourceCulture);

	internal static string HybridShort => ResourceManager.GetString("HybridShort", resourceCulture);

	internal static string IgpuMode => ResourceManager.GetString("IgpuMode", resourceCulture);

	internal static string IgpuModeTooltip => ResourceManager.GetString("IgpuModeTooltip", resourceCulture);

	internal static string IgpuOnNextRestart => ResourceManager.GetString("IgpuOnNextRestart", resourceCulture);

	internal static string IgpuOnlyGuideIntro => ResourceManager.GetString("IgpuOnlyGuideIntro", resourceCulture);

	internal static string IgpuOnlyGuideTitle => ResourceManager.GetString("IgpuOnlyGuideTitle", resourceCulture);

	internal static string IgpuOnlyForceSecondConfirm => ResourceManager.GetString("IgpuOnlyForceSecondConfirm", resourceCulture);

	internal static string IgpuOnlyModeAuto => ResourceManager.GetString("IgpuOnlyModeAuto", resourceCulture);

	internal static string IgpuOnlyModeForceShowHint => ResourceManager.GetString("IgpuOnlyModeForceShowHint", resourceCulture);

	internal static string IgpuOnlyModeHide => ResourceManager.GetString("IgpuOnlyModeHide", resourceCulture);

	internal static string IgpuOnlyModeShow => ResourceManager.GetString("IgpuOnlyModeShow", resourceCulture);

	internal static string IgpuOnlyModeTip => ResourceManager.GetString("IgpuOnlyModeTip", resourceCulture);

	internal static string IgpuOnlyShowToggle => ResourceManager.GetString("IgpuOnlyShowToggle", resourceCulture);

	internal static string IgpuOnlyShowToggleTip => ResourceManager.GetString("IgpuOnlyShowToggleTip", resourceCulture);

	internal static string IgpuOnlyShowToggleUnavailableTip => ResourceManager.GetString("IgpuOnlyShowToggleUnavailableTip", resourceCulture);

	internal static string IgpuOnlyUnverifiedHint => ResourceManager.GetString("IgpuOnlyUnverifiedHint", resourceCulture);

	internal static string IgpuOnlyUnverifiedTip => ResourceManager.GetString("IgpuOnlyUnverifiedTip", resourceCulture);

	internal static string IgpuShort => ResourceManager.GetString("IgpuShort", resourceCulture);

	internal static string IgpuSaving => ResourceManager.GetString("IgpuSaving", resourceCulture);

	internal static string IgpuSavingOff => ResourceManager.GetString("IgpuSavingOff", resourceCulture);

	internal static string IgpuSavingOn => ResourceManager.GetString("IgpuSavingOn", resourceCulture);

	internal static string IgpuSavingAuto => ResourceManager.GetString("IgpuSavingAuto", resourceCulture);

	internal static string IsolateOfficialConsole => ResourceManager.GetString("IsolateOfficialConsole", resourceCulture);

	internal static string IsolatePrompt => ResourceManager.GetString("IsolatePrompt", resourceCulture);

	internal static string Isolating => ResourceManager.GetString("Isolating", resourceCulture);

	internal static string KeyboardBrightnessRestored => ResourceManager.GetString("KeyboardBrightnessRestored", resourceCulture);

	internal static string KeyboardChannelDisabled => ResourceManager.GetString("KeyboardChannelDisabled", resourceCulture);

	internal static string KeyboardChannelNotReady => ResourceManager.GetString("KeyboardChannelNotReady", resourceCulture);

	internal static string KeyboardControllerUnsupported => ResourceManager.GetString("KeyboardControllerUnsupported", resourceCulture);

	internal static string KeyboardDeviceNotReady => ResourceManager.GetString("KeyboardDeviceNotReady", resourceCulture);

	internal static string KeyboardLighting => ResourceManager.GetString("KeyboardLighting", resourceCulture);

	internal static string KeyboardRgbNotConnected => ResourceManager.GetString("KeyboardRgbNotConnected", resourceCulture);

	internal static string KillCannotLaunchElevated => ResourceManager.GetString("KillCannotLaunchElevated", resourceCulture);

	internal static string KillCannotLaunchElevated2 => ResourceManager.GetString("KillCannotLaunchElevated2", resourceCulture);

	internal static string KillCannotReadIdentity => ResourceManager.GetString("KillCannotReadIdentity", resourceCulture);

	internal static string KilledN => ResourceManager.GetString("KilledN", resourceCulture);

	internal static string KillElevationCancelled => ResourceManager.GetString("KillElevationCancelled", resourceCulture);

	internal static string KillInvalidResult => ResourceManager.GetString("KillInvalidResult", resourceCulture);

	internal static string KillMissingStartTime => ResourceManager.GetString("KillMissingStartTime", resourceCulture);

	internal static string KillNoResult => ResourceManager.GetString("KillNoResult", resourceCulture);

	internal static string KillPidReusedName => ResourceManager.GetString("KillPidReusedName", resourceCulture);

	internal static string KillPidReusedStartTime => ResourceManager.GetString("KillPidReusedStartTime", resourceCulture);

	internal static string KillTargetProtected => ResourceManager.GetString("KillTargetProtected", resourceCulture);

	internal static string Later => ResourceManager.GetString("Later", resourceCulture);

	internal static string Layout => ResourceManager.GetString("Layout", resourceCulture);

	internal static string LcAllOff => ResourceManager.GetString("LcAllOff", resourceCulture);

	internal static string LcBleConnected => ResourceManager.GetString("LcBleConnected", resourceCulture);

	internal static string LcBleDetectedNotControllable => ResourceManager.GetString("LcBleDetectedNotControllable", resourceCulture);

	internal static string LcBleWaitingGcu => ResourceManager.GetString("LcBleWaitingGcu", resourceCulture);

	internal static string LcColorful => ResourceManager.GetString("LcColorful", resourceCulture);

	internal static string LcColorfulBreath => ResourceManager.GetString("LcColorfulBreath", resourceCulture);

	internal static string LcConfirmingFlow => ResourceManager.GetString("LcConfirmingFlow", resourceCulture);

	internal static string LcConnectFailedBusy => ResourceManager.GetString("LcConnectFailedBusy", resourceCulture);

	internal static string LcConnectFailedRetry => ResourceManager.GetString("LcConnectFailedRetry", resourceCulture);

	internal static string LcConnecting => ResourceManager.GetString("LcConnecting", resourceCulture);

	internal static string LcConnectingBox => ResourceManager.GetString("LcConnectingBox", resourceCulture);

	internal static string LcCustomBreath => ResourceManager.GetString("LcCustomBreath", resourceCulture);

	internal static string LcCustomColorHeader => ResourceManager.GetString("LcCustomColorHeader", resourceCulture);

	internal static string LcCustomStatic => ResourceManager.GetString("LcCustomStatic", resourceCulture);

	internal static string LcCyanBreath => ResourceManager.GetString("LcCyanBreath", resourceCulture);

	internal static string LcCyanStatic => ResourceManager.GetString("LcCyanStatic", resourceCulture);

	internal static string LcDeviceIsReady => ResourceManager.GetString("LcDeviceIsReady", resourceCulture);

	internal static string LcDeviceNotReady => ResourceManager.GetString("LcDeviceNotReady", resourceCulture);

	internal static string LcDirectConnected => ResourceManager.GetString("LcDirectConnected", resourceCulture);

	internal static string LcEffectApplied => ResourceManager.GetString("LcEffectApplied", resourceCulture);

	internal static string LcEffectConfirmed => ResourceManager.GetString("LcEffectConfirmed", resourceCulture);

	internal static string LcEffectNeedsFanLed => ResourceManager.GetString("LcEffectNeedsFanLed", resourceCulture);

	internal static string LcEffectSent => ResourceManager.GetString("LcEffectSent", resourceCulture);

	internal static string LcEffectWriteFailed => ResourceManager.GetString("LcEffectWriteFailed", resourceCulture);

	internal static string LcFanConfirmed => ResourceManager.GetString("LcFanConfirmed", resourceCulture);

	internal static string LcFanFallback => ResourceManager.GetString("LcFanFallback", resourceCulture);

	internal static string LcFanLedHeader => ResourceManager.GetString("LcFanLedHeader", resourceCulture);

	internal static string LcFanRainbow => ResourceManager.GetString("LcFanRainbow", resourceCulture);

	internal static string LcFanRotate => ResourceManager.GetString("LcFanRotate", resourceCulture);

	internal static string LcFanSent => ResourceManager.GetString("LcFanSent", resourceCulture);

	internal static string LcFanWriteFailed => ResourceManager.GetString("LcFanWriteFailed", resourceCulture);

	internal static string LcFlowFault => ResourceManager.GetString("LcFlowFault", resourceCulture);

	internal static string LcGcuConnected => ResourceManager.GetString("LcGcuConnected", resourceCulture);

	internal static string LcGcuConnecting => ResourceManager.GetString("LcGcuConnecting", resourceCulture);

	internal static string LcGcuReportsFault => ResourceManager.GetString("LcGcuReportsFault", resourceCulture);

	internal static string LcGcuWaterCoolingPrefix => ResourceManager.GetString("LcGcuWaterCoolingPrefix", resourceCulture);

	internal static string LcHeadEffectHeader => ResourceManager.GetString("LcHeadEffectHeader", resourceCulture);

	internal static string LcMeterFault => ResourceManager.GetString("LcMeterFault", resourceCulture);

	internal static string LcNotConnectedClick => ResourceManager.GetString("LcNotConnectedClick", resourceCulture);

	internal static string LcNotControllableYet => ResourceManager.GetString("LcNotControllableYet", resourceCulture);

	internal static string LcNotFoundRetry => ResourceManager.GetString("LcNotFoundRetry", resourceCulture);

	internal static string LcPumpConfirmed => ResourceManager.GetString("LcPumpConfirmed", resourceCulture);

	internal static string LcPumpFallback => ResourceManager.GetString("LcPumpFallback", resourceCulture);

	internal static string LcPumpSent => ResourceManager.GetString("LcPumpSent", resourceCulture);

	internal static string LcPumpWriteFailed => ResourceManager.GetString("LcPumpWriteFailed", resourceCulture);

	internal static string LcRefreshing => ResourceManager.GetString("LcRefreshing", resourceCulture);

	internal static string LcScanning => ResourceManager.GetString("LcScanning", resourceCulture);

	internal static string LcSetLightFirstConnect => ResourceManager.GetString("LcSetLightFirstConnect", resourceCulture);

	internal static string LcSetLightWaitDone => ResourceManager.GetString("LcSetLightWaitDone", resourceCulture);

	internal static string LcSetLightWaitGcu => ResourceManager.GetString("LcSetLightWaitGcu", resourceCulture);

	internal static string LcSystemNotConnected => ResourceManager.GetString("LcSystemNotConnected", resourceCulture);

	internal static string LcWaitConnectable => ResourceManager.GetString("LcWaitConnectable", resourceCulture);

	internal static string LcWaitingStatus => ResourceManager.GetString("LcWaitingStatus", resourceCulture);

	internal static string LightEffectDawn => ResourceManager.GetString("LightEffectDawn", resourceCulture);

	internal static string LightEffectFlash => ResourceManager.GetString("LightEffectFlash", resourceCulture);

	internal static string LightbarEffect => ResourceManager.GetString("LightbarEffect", resourceCulture);

	internal static string LightChannelsOn => ResourceManager.GetString("LightChannelsOn", resourceCulture);

	internal static string LightLogoUiHint => ResourceManager.GetString("LightLogoUiHint", resourceCulture);

	internal static string LightLogoUiTip => ResourceManager.GetString("LightLogoUiTip", resourceCulture);

	internal static string LightLogoUiTitle => ResourceManager.GetString("LightLogoUiTitle", resourceCulture);

	internal static string LightingOff => ResourceManager.GetString("LightingOff", resourceCulture);

	internal static string LightSettingFailed => ResourceManager.GetString("LightSettingFailed", resourceCulture);

	internal static string LightStripUiHint => ResourceManager.GetString("LightStripUiHint", resourceCulture);

	internal static string LightStripUiTip => ResourceManager.GetString("LightStripUiTip", resourceCulture);

	internal static string LightStripUiTitle => ResourceManager.GetString("LightStripUiTitle", resourceCulture);

	internal static string LightTheme => ResourceManager.GetString("LightTheme", resourceCulture);

	internal static string LiquidCoolingShort => ResourceManager.GetString("LiquidCoolingShort", resourceCulture);

	internal static string LiquidCoolingSystem => ResourceManager.GetString("LiquidCoolingSystem", resourceCulture);

	internal static string LogoEffect => ResourceManager.GetString("LogoEffect", resourceCulture);

	internal static string ManualModel => ResourceManager.GetString("ManualModel", resourceCulture);

	internal static string MatrixFlow => ResourceManager.GetString("MatrixFlow", resourceCulture);

	internal static string MatrixLaser => ResourceManager.GetString("MatrixLaser", resourceCulture);

	internal static string MatrixRain => ResourceManager.GetString("MatrixRain", resourceCulture);

	internal static string MatrixRipple => ResourceManager.GetString("MatrixRipple", resourceCulture);

	internal static string MaxGear => ResourceManager.GetString("MaxGear", resourceCulture);

	internal static string MemClockOffset => ResourceManager.GetString("MemClockOffset", resourceCulture);

	internal static string ModelOverrideAuto => ResourceManager.GetString("ModelOverrideAuto", resourceCulture);

	internal static string ModelOverrideInvalid => ResourceManager.GetString("ModelOverrideInvalid", resourceCulture);

	internal static string ModelOverridePinned => ResourceManager.GetString("ModelOverridePinned", resourceCulture);

	internal static string ModelUnparsable => ResourceManager.GetString("ModelUnparsable", resourceCulture);

	internal static string ModelUnsupported => ResourceManager.GetString("ModelUnsupported", resourceCulture);

	internal static string MoreApplications => ResourceManager.GetString("MoreApplications", resourceCulture);

	internal static string MoreSwitches => ResourceManager.GetString("MoreSwitches", resourceCulture);

	internal static string NoElevatedKillTargets => ResourceManager.GetString("NoElevatedKillTargets", resourceCulture);

	internal static string NotConnectedNotSaved => ResourceManager.GetString("NotConnectedNotSaved", resourceCulture);

	internal static string OffConsoleAlreadyIsolated => ResourceManager.GetString("OffConsoleAlreadyIsolated", resourceCulture);

	internal static string OffConsoleCannotLaunchElevated => ResourceManager.GetString("OffConsoleCannotLaunchElevated", resourceCulture);

	internal static string OffConsoleElevationCancelled => ResourceManager.GetString("OffConsoleElevationCancelled", resourceCulture);

	internal static string OffConsoleElevationFailed => ResourceManager.GetString("OffConsoleElevationFailed", resourceCulture);

	internal static string OffConsoleElevationIncomplete => ResourceManager.GetString("OffConsoleElevationIncomplete", resourceCulture);

	internal static string OffConsoleIsolatedGcuOnly => ResourceManager.GetString("OffConsoleIsolatedGcuOnly", resourceCulture);

	internal static string OffConsoleIsolatedWaiting => ResourceManager.GetString("OffConsoleIsolatedWaiting", resourceCulture);

	internal static string OffConsoleIsolationError => ResourceManager.GetString("OffConsoleIsolationError", resourceCulture);

	internal static string OffConsoleIsolationFailedRestored => ResourceManager.GetString("OffConsoleIsolationFailedRestored", resourceCulture);

	internal static string OffConsoleIsolationFailedRollback => ResourceManager.GetString("OffConsoleIsolationFailedRollback", resourceCulture);

	internal static string OffConsoleNotDetected => ResourceManager.GetString("OffConsoleNotDetected", resourceCulture);

	internal static string OffConsoleNothingRestored => ResourceManager.GetString("OffConsoleNothingRestored", resourceCulture);

	internal static string OffConsoleNothingToRestore => ResourceManager.GetString("OffConsoleNothingToRestore", resourceCulture);

	internal static string OffConsoleNoUninstall => ResourceManager.GetString("OffConsoleNoUninstall", resourceCulture);

	internal static string OffConsolePartialRestoreFailed => ResourceManager.GetString("OffConsolePartialRestoreFailed", resourceCulture);

	internal static string OffConsoleRestoreComplete => ResourceManager.GetString("OffConsoleRestoreComplete", resourceCulture);

	internal static string OffConsoleRestoreFailed => ResourceManager.GetString("OffConsoleRestoreFailed", resourceCulture);

	internal static string OffConsoleRestoreUnreadable => ResourceManager.GetString("OffConsoleRestoreUnreadable", resourceCulture);

	internal static string OffConsoleSnapshotUnreadable => ResourceManager.GetString("OffConsoleSnapshotUnreadable", resourceCulture);

	internal static string Office => ResourceManager.GetString("Office", resourceCulture);

	internal static string OfficialConsole => ResourceManager.GetString("OfficialConsole", resourceCulture);

	internal static string Ok => ResourceManager.GetString("Ok", resourceCulture);

	internal static string OpenMainUi => ResourceManager.GetString("OpenMainUi", resourceCulture);

	internal static string OverclockNeedsAdmin => ResourceManager.GetString("OverclockNeedsAdmin", resourceCulture);

	internal static string OverlayMonitor => ResourceManager.GetString("OverlayMonitor", resourceCulture);

	internal static string ParamsConfirmed => ResourceManager.GetString("ParamsConfirmed", resourceCulture);

	internal static string ParamsReverted => ResourceManager.GetString("ParamsReverted", resourceCulture);

	internal static string ParamsSavedToProfile => ResourceManager.GetString("ParamsSavedToProfile", resourceCulture);

	internal static string ParamsSaveFailed => ResourceManager.GetString("ParamsSaveFailed", resourceCulture);

	internal static string PowerPlan => ResourceManager.GetString("PowerPlan", resourceCulture);

	internal static string PowerPlanBalanced => ResourceManager.GetString("PowerPlanBalanced", resourceCulture);

	internal static string PowerPlanConfirmedTurboUnconfirmed => ResourceManager.GetString("PowerPlanConfirmedTurboUnconfirmed", resourceCulture);

	internal static string PowerPlanEnergySave => ResourceManager.GetString("PowerPlanEnergySave", resourceCulture);

	internal static string PowerPlanHighPerf => ResourceManager.GetString("PowerPlanHighPerf", resourceCulture);

	internal static string PowerPlanN => ResourceManager.GetString("PowerPlanN", resourceCulture);

	internal static string PowerPlanTurboConfirmed => ResourceManager.GetString("PowerPlanTurboConfirmed", resourceCulture);

	internal static string PowerPlanUltimate => ResourceManager.GetString("PowerPlanUltimate", resourceCulture);

	internal static string PowerPlanUnavailable => ResourceManager.GetString("PowerPlanUnavailable", resourceCulture);

	internal static string PowerPlanUnconfirmedNotSaved => ResourceManager.GetString("PowerPlanUnconfirmedNotSaved", resourceCulture);

	internal static string ProcessExited => ResourceManager.GetString("ProcessExited", resourceCulture);

	internal static string Pump => ResourceManager.GetString("Pump", resourceCulture);

	internal static string PumpSpeed => ResourceManager.GetString("PumpSpeed", resourceCulture);

	internal static string QuickSwitchesOn => ResourceManager.GetString("QuickSwitchesOn", resourceCulture);

	internal static string RandomColor => ResourceManager.GetString("RandomColor", resourceCulture);

	internal static string ReadOnlySuffix => ResourceManager.GetString("ReadOnlySuffix", resourceCulture);

	internal static string RestartAsAdmin => ResourceManager.GetString("RestartAsAdmin", resourceCulture);

	internal static string RestartIn5sForIgpu => ResourceManager.GetString("RestartIn5sForIgpu", resourceCulture);

	internal static string RestartToApply => ResourceManager.GetString("RestartToApply", resourceCulture);

	internal static string RestoreCurrentDefaults => ResourceManager.GetString("RestoreCurrentDefaults", resourceCulture);

	internal static string RestoreDefaultsPrompt => ResourceManager.GetString("RestoreDefaultsPrompt", resourceCulture);

	internal static string RestoredPreviousMode => ResourceManager.GetString("RestoredPreviousMode", resourceCulture);

	internal static string RestoreOfficialConsole => ResourceManager.GetString("RestoreOfficialConsole", resourceCulture);

	internal static string RestorePrompt => ResourceManager.GetString("RestorePrompt", resourceCulture);

	internal static string RestoreSent => ResourceManager.GetString("RestoreSent", resourceCulture);

	internal static string Restoring => ResourceManager.GetString("Restoring", resourceCulture);

	internal static string ReverseRotation => ResourceManager.GetString("ReverseRotation", resourceCulture);

	internal static string Save => ResourceManager.GetString("Save", resourceCulture);

	internal static string SaveFailed => ResourceManager.GetString("SaveFailed", resourceCulture);

	internal static string SaveUnconfirmedRetry => ResourceManager.GetString("SaveUnconfirmedRetry", resourceCulture);

	internal static string ScreenBlankDriverMissing => ResourceManager.GetString("ScreenBlankDriverMissing", resourceCulture);

	internal static string ScreenBlankBusyRestoring => ResourceManager.GetString("ScreenBlankBusyRestoring", resourceCulture);

	internal static string ScreenBlankStaleFailed => ResourceManager.GetString("ScreenBlankStaleFailed", resourceCulture);

	internal static string ScreenBlankFailed => ResourceManager.GetString("ScreenBlankFailed", resourceCulture);

	internal static string SelectColor => ResourceManager.GetString("SelectColor", resourceCulture);

	internal static string SelectCustomProfile => ResourceManager.GetString("SelectCustomProfile", resourceCulture);

	internal static string ServiceNotConnected => ResourceManager.GetString("ServiceNotConnected", resourceCulture);

	internal static string Settings => ResourceManager.GetString("Settings", resourceCulture);

	internal static string SilentMode => ResourceManager.GetString("SilentMode", resourceCulture);

	internal static string SingleColor => ResourceManager.GetString("SingleColor", resourceCulture);

	internal static string PresetColor => ResourceManager.GetString("PresetColor", resourceCulture);

	internal static string SleepSavedRetryOnReconnect => ResourceManager.GetString("SleepSavedRetryOnReconnect", resourceCulture);

	internal static string Smooth => ResourceManager.GetString("Smooth", resourceCulture);

	internal static string SomeKillFailed => ResourceManager.GetString("SomeKillFailed", resourceCulture);

	internal static string Speed => ResourceManager.GetString("Speed", resourceCulture);

	internal static string SpeedFast => ResourceManager.GetString("SpeedFast", resourceCulture);

	internal static string SpeedMedium => ResourceManager.GetString("SpeedMedium", resourceCulture);

	internal static string SpeedSlow => ResourceManager.GetString("SpeedSlow", resourceCulture);

	internal static string StartupTaskFailed => ResourceManager.GetString("StartupTaskFailed", resourceCulture);

	internal static string Style => ResourceManager.GetString("Style", resourceCulture);

	internal static string SwitchColor => ResourceManager.GetString("SwitchColor", resourceCulture);

	internal static string SwitchPending => ResourceManager.GetString("SwitchPending", resourceCulture);

	internal static string SwitchToIgpuMode => ResourceManager.GetString("SwitchToIgpuMode", resourceCulture);

	internal static string SwitchUnconfirmed => ResourceManager.GetString("SwitchUnconfirmed", resourceCulture);

	internal static string SystemSection => ResourceManager.GetString("SystemSection", resourceCulture);

	internal static string TempWallValue => ResourceManager.GetString("TempWallValue", resourceCulture);

	internal static string TestFeedback => ResourceManager.GetString("TestFeedback", resourceCulture);

	internal static string TrayActionFailed => ResourceManager.GetString("TrayActionFailed", resourceCulture);

	internal static string TurboBoostConfirmed => ResourceManager.GetString("TurboBoostConfirmed", resourceCulture);

	internal static string TurboBoostMode => ResourceManager.GetString("TurboBoostMode", resourceCulture);

	internal static string TurboBoostUnconfirmedNotSaved => ResourceManager.GetString("TurboBoostUnconfirmedNotSaved", resourceCulture);

	internal static string TurboMode0 => ResourceManager.GetString("TurboMode0", resourceCulture);

	internal static string TurboMode1 => ResourceManager.GetString("TurboMode1", resourceCulture);

	internal static string TurboMode2 => ResourceManager.GetString("TurboMode2", resourceCulture);

	internal static string TurboMode3 => ResourceManager.GetString("TurboMode3", resourceCulture);

	internal static string TurboMode4 => ResourceManager.GetString("TurboMode4", resourceCulture);

	internal static string TurboMode5 => ResourceManager.GetString("TurboMode5", resourceCulture);

	internal static string TurboMode6 => ResourceManager.GetString("TurboMode6", resourceCulture);

	internal static string UiAppearance => ResourceManager.GetString("UiAppearance", resourceCulture);

	internal static string UiSection => ResourceManager.GetString("UiSection", resourceCulture);

	internal static string Unknown => ResourceManager.GetString("Unknown", resourceCulture);

	internal static string UnknownReason => ResourceManager.GetString("UnknownReason", resourceCulture);

	internal static string UnnamedDevice => ResourceManager.GetString("UnnamedDevice", resourceCulture);

	internal static string Unreadable => ResourceManager.GetString("Unreadable", resourceCulture);

	internal static string Update => ResourceManager.GetString("Update", resourceCulture);

	internal static string UpdateAvailableTooltip => ResourceManager.GetString("UpdateAvailableTooltip", resourceCulture);

	internal static string VerticalZones => ResourceManager.GetString("VerticalZones", resourceCulture);

	internal static string WaterCoolerBox => ResourceManager.GetString("WaterCoolerBox", resourceCulture);

	internal static string WaterCoolingLighting => ResourceManager.GetString("WaterCoolingLighting", resourceCulture);

	internal static string WaveAngle => ResourceManager.GetString("WaveAngle", resourceCulture);

	internal static string Width => ResourceManager.GetString("Width", resourceCulture);

	internal static string ZoneColors => ResourceManager.GetString("ZoneColors", resourceCulture);

	internal static string ZoneCount => ResourceManager.GetString("ZoneCount", resourceCulture);

	internal static string DeepSleepResult(bool enabled) => ResourceManager.GetString(enabled ? "DeepSleepOn" : "DeepSleepOff", resourceCulture);


	internal static string AccessibleColorCalibration => ResourceManager.GetString("AccessibleColorCalibration", resourceCulture);

	internal static string IdleOff10Min => ResourceManager.GetString("IdleOff10Min", resourceCulture);

	internal static string IdleOff10Sec => ResourceManager.GetString("IdleOff10Sec", resourceCulture);

	internal static string IdleOff15Min => ResourceManager.GetString("IdleOff15Min", resourceCulture);

	internal static string IdleOff1Hour => ResourceManager.GetString("IdleOff1Hour", resourceCulture);

	internal static string IdleOff20Min => ResourceManager.GetString("IdleOff20Min", resourceCulture);

	internal static string IdleOff2Hour => ResourceManager.GetString("IdleOff2Hour", resourceCulture);

	internal static string IdleOff30Min => ResourceManager.GetString("IdleOff30Min", resourceCulture);

	internal static string IdleOff45Min => ResourceManager.GetString("IdleOff45Min", resourceCulture);

	/// <summary>⭐ 2026-10-19（宝龙达「灯光自动关闭时间」· 软件实现）：5 分钟选项 ✅。</summary>
	internal static string IdleOff5Min => ResourceManager.GetString("IdleOff5Min", resourceCulture);
	internal static string IdleOff15Sec => ResourceManager.GetString("IdleOff15Sec", resourceCulture);

	internal static string IdleOff20Sec => ResourceManager.GetString("IdleOff20Sec", resourceCulture);

	internal static string IdleOff30Sec => ResourceManager.GetString("IdleOff30Sec", resourceCulture);

	internal static string IdleOff45Sec => ResourceManager.GetString("IdleOff45Sec", resourceCulture);

	internal static string IdleOff1Min => ResourceManager.GetString("IdleOff1Min", resourceCulture);

	internal static string IdleOff2Min => ResourceManager.GetString("IdleOff2Min", resourceCulture);

	internal static string IdleOff3Hour => ResourceManager.GetString("IdleOff3Hour", resourceCulture);

	internal static string ThemeAccentColor => ResourceManager.GetString("ThemeAccentColor", resourceCulture);

	internal static string ThemeBackgroundColor => ResourceManager.GetString("ThemeBackgroundColor", resourceCulture);

	internal static string ThemeBackgroundImage => ResourceManager.GetString("ThemeBackgroundImage", resourceCulture);

	internal static string ThemeImageOpacity => ResourceManager.GetString("ThemeImageOpacity", resourceCulture);

	internal static string ThemeChoose => ResourceManager.GetString("ThemeChoose", resourceCulture);

	internal static string ThemeClear => ResourceManager.GetString("ThemeClear", resourceCulture);

	internal static string ThemeDefault => ResourceManager.GetString("ThemeDefault", resourceCulture);

	internal static string ThemeRestartToApply => ResourceManager.GetString("ThemeRestartToApply", resourceCulture);

	internal static string ThemePresetColors => ResourceManager.GetString("ThemePresetColors", resourceCulture);

	internal static string ThemeImageScrim => ResourceManager.GetString("ThemeImageScrim", resourceCulture);

	internal static string ThemeContentTransparent => ResourceManager.GetString("ThemeContentTransparent", resourceCulture);



	internal static string QuickAcRecovery => ResourceManager.GetString("QuickAcRecovery", resourceCulture);

	internal static string QuickBluetooth => ResourceManager.GetString("QuickBluetooth", resourceCulture);

	internal static string QuickCamera => ResourceManager.GetString("QuickCamera", resourceCulture);

	/// <summary>⭐ 2026-10-17（宝龙达 · 摄像头隐私开关）：⭐ 与控制台"摄像头"区分 ——
	/// 宝龙达下它写的是 **Windows 摄像头隐私授权**（ConsentStore），⛔ 不是 EC 级断电。</summary>
	internal static string QuickCameraPrivacy => ResourceManager.GetString("QuickCameraPrivacy", resourceCulture);

	/// <summary>⭐ 2026-10-17（宝龙达 · 风扇曲线）：⭐ 「启用软件闭环」复选框文案
	/// （宝龙达没有固件曲线表 ⇒ 这条曲线只能由本程序按温度下发）。</summary>
	internal static string FanCurveBaolongdaEnable => ResourceManager.GetString("FanCurveBaolongdaEnable", resourceCulture);

	/// <summary>⭐ 2026-10-19（本机：状态行必须跟随 store 的 Enabled）：⭐ 已保存并启用。</summary>
	internal static string FanCurveSavedAndEnabled => ResourceManager.GetString("FanCurveSavedAndEnabled", resourceCulture);

	/// <summary>⭐ 2026-10-19：⭐ 已保存但未启用（勾选左边开关才会生效）。</summary>
	internal static string FanCurveSavedNotEnabled => ResourceManager.GetString("FanCurveSavedNotEnabled", resourceCulture);

	/// <summary>⭐ 2026-10-19（本机：双风扇 0.85 联动开关 · 放在「风扇曲线」窗口）：
	/// 复选框文案「双风扇联动（共用热管）」。</summary>
	internal static string FanSyncSharedHeatPipe => ResourceManager.GetString("FanSyncSharedHeatPipe", resourceCulture);

	/// <summary>⭐ 2026-10-19：⭐ 双风扇联动的正面解释（tooltip）。</summary>
	internal static string FanSyncSharedHeatPipeTip => ResourceManager.GetString("FanSyncSharedHeatPipeTip", resourceCulture);

	internal static string QuickCopilot => ResourceManager.GetString("QuickCopilot", resourceCulture);

	internal static string QuickCpuAdvPerf => ResourceManager.GetString("QuickCpuAdvPerf", resourceCulture);
	internal static string QuickCpuAdvPerfTip => ResourceManager.GetString("QuickCpuAdvPerfTip", resourceCulture);

	internal static string QuickDarkTheme => ResourceManager.GetString("QuickDarkTheme", resourceCulture);

	internal static string QuickDeepSleep => ResourceManager.GetString("QuickDeepSleep", resourceCulture);

	internal static string QuickFnkey => ResourceManager.GetString("QuickFnkey", resourceCulture);

	internal static string QuickGameWhitelist => ResourceManager.GetString("QuickGameWhitelist", resourceCulture);

	internal static string QuickGroupInput => ResourceManager.GetString("QuickGroupInput", resourceCulture);

	internal static string QuickGroupKeyboard => ResourceManager.GetString("QuickGroupKeyboard", resourceCulture);

	internal static string QuickGroupPower => ResourceManager.GetString("QuickGroupPower", resourceCulture);

	internal static string QuickGroupSleep => ResourceManager.GetString("QuickGroupSleep", resourceCulture);

	internal static string QuickHighPerf => ResourceManager.GetString("QuickHighPerf", resourceCulture);

	internal static string QuickMicMute => ResourceManager.GetString("QuickMicMute", resourceCulture);

	internal static string QuickMicMuteTip => ResourceManager.GetString("QuickMicMuteTip", resourceCulture);

	internal static string QuickMicMuteUnavailable => ResourceManager.GetString("QuickMicMuteUnavailable", resourceCulture);

	internal static string QuickMonitorOff => ResourceManager.GetString("QuickMonitorOff", resourceCulture);

	internal static string QuickWindowsUpdate => ResourceManager.GetString("QuickWindowsUpdate", resourceCulture);

	internal static string QuickNumpad => ResourceManager.GetString("QuickNumpad", resourceCulture);

	internal static string QuickOsd => ResourceManager.GetString("QuickOsd", resourceCulture);

	internal static string QuickStartup => ResourceManager.GetString("QuickStartup", resourceCulture);

	internal static string QuickSleepAway => ResourceManager.GetString("QuickSleepAway", resourceCulture);

	internal static string QuickSleepDeep => ResourceManager.GetString("QuickSleepDeep", resourceCulture);

	internal static string QuickSleepHibernate => ResourceManager.GetString("QuickSleepHibernate", resourceCulture);

	internal static string QuickSleepNetOff => ResourceManager.GetString("QuickSleepNetOff", resourceCulture);

	internal static string QuickSleepRtcWake => ResourceManager.GetString("QuickSleepRtcWake", resourceCulture);

	internal static string QuickSleepSysReq => ResourceManager.GetString("QuickSleepSysReq", resourceCulture);

	internal static string QuickTaskbarAutohide => ResourceManager.GetString("QuickTaskbarAutohide", resourceCulture);

	internal static string QuickTileAdd => ResourceManager.GetString("QuickTileAdd", resourceCulture);

	internal static string QuickTileMicrophone => ResourceManager.GetString("QuickTileMicrophone", resourceCulture);

	internal static string QuickTilePickerEmpty => ResourceManager.GetString("QuickTilePickerEmpty", resourceCulture);

	internal static string QuickTilePickerFull => ResourceManager.GetString("QuickTilePickerFull", resourceCulture);

	internal static string QuickTilePickerHint => ResourceManager.GetString("QuickTilePickerHint", resourceCulture);

	internal static string QuickTilePickerMoveDown => ResourceManager.GetString("QuickTilePickerMoveDown", resourceCulture);

	internal static string QuickTilePickerMoveUp => ResourceManager.GetString("QuickTilePickerMoveUp", resourceCulture);

	internal static string QuickTilePickerTitle => ResourceManager.GetString("QuickTilePickerTitle", resourceCulture);

	internal static string QuickTileRowTitle => ResourceManager.GetString("QuickTileRowTitle", resourceCulture);

	internal static string QuickTileScreenOff => ResourceManager.GetString("QuickTileScreenOff", resourceCulture);

	internal static string QuickTileSwitchMissing => ResourceManager.GetString("QuickTileSwitchMissing", resourceCulture);

	internal static string QuickTouchpad => ResourceManager.GetString("QuickTouchpad", resourceCulture);

	internal static string QuickTouchpadToggle => ResourceManager.GetString("QuickTouchpadToggle", resourceCulture);

	internal static string QuickTransparency => ResourceManager.GetString("QuickTransparency", resourceCulture);

	internal static string QuickUsb => ResourceManager.GetString("QuickUsb", resourceCulture);

	internal static string QuickWinkey => ResourceManager.GetString("QuickWinkey", resourceCulture);


	internal static string UpdateAlreadyLatest => ResourceManager.GetString("UpdateAlreadyLatest", resourceCulture);

	internal static string UpdateCannotAutoInstall => ResourceManager.GetString("UpdateCannotAutoInstall", resourceCulture);

	internal static string UpdateCannotLaunchInstaller => ResourceManager.GetString("UpdateCannotLaunchInstaller", resourceCulture);

	internal static string UpdateCannotLaunchUpdater => ResourceManager.GetString("UpdateCannotLaunchUpdater", resourceCulture);

	internal static string UpdateChecking => ResourceManager.GetString("UpdateChecking", resourceCulture);

	internal static string UpdateConfirmInstaller => ResourceManager.GetString("UpdateConfirmInstaller", resourceCulture);

	internal static string UpdateConfirmSelf => ResourceManager.GetString("UpdateConfirmSelf", resourceCulture);

	internal static string UpdateDownloadFailedManual => ResourceManager.GetString("UpdateDownloadFailedManual", resourceCulture);

	internal static string UpdateDownloadInstall => ResourceManager.GetString("UpdateDownloadInstall", resourceCulture);

	internal static string UpdateExtractFailed => ResourceManager.GetString("UpdateExtractFailed", resourceCulture);

	internal static string UpdateFailed => ResourceManager.GetString("UpdateFailed", resourceCulture);

	internal static string UpdateFeedback => ResourceManager.GetString("UpdateFeedback", resourceCulture);

	internal static string UpdateFoundNew => ResourceManager.GetString("UpdateFoundNew", resourceCulture);

	internal static string UpdateInstallerLaunched => ResourceManager.GetString("UpdateInstallerLaunched", resourceCulture);

	internal static string UpdateInstallFailed => ResourceManager.GetString("UpdateInstallFailed", resourceCulture);

	internal static string UpdateInstallTitle => ResourceManager.GetString("UpdateInstallTitle", resourceCulture);

	internal static string UpdateLatestSuffix => ResourceManager.GetString("UpdateLatestSuffix", resourceCulture);

	internal static string UpdateNetdiskManual => ResourceManager.GetString("UpdateNetdiskManual", resourceCulture);

	internal static string UpdateNetworkError => ResourceManager.GetString("UpdateNetworkError", resourceCulture);

	internal static string UpdateNoNotes => ResourceManager.GetString("UpdateNoNotes", resourceCulture);

	internal static string UpdateOpenDownloadPage => ResourceManager.GetString("UpdateOpenDownloadPage", resourceCulture);

	internal static string UpdateReleaseSuffix => ResourceManager.GetString("UpdateReleaseSuffix", resourceCulture);

	internal static string UpdateSha256Auto => ResourceManager.GetString("UpdateSha256Auto", resourceCulture);

	internal static string UpdateSha256Verify => ResourceManager.GetString("UpdateSha256Verify", resourceCulture);

	internal static string UpdateUpdaterLaunched => ResourceManager.GetString("UpdateUpdaterLaunched", resourceCulture);

	internal static string UpdateVerifyFailed => ResourceManager.GetString("UpdateVerifyFailed", resourceCulture);

	internal static string UpdateVersionInfo => ResourceManager.GetString("UpdateVersionInfo", resourceCulture);

	internal static string UpdateWillOpenDownloadPage => ResourceManager.GetString("UpdateWillOpenDownloadPage", resourceCulture);
	internal static string DisplayEffect => ResourceManager.GetString("DisplayEffect", resourceCulture);

	internal static string DisplayEffectCinemaMode => ResourceManager.GetString("DisplayEffectCinemaMode", resourceCulture);

	internal static string DisplayEffectInternetMode => ResourceManager.GetString("DisplayEffectInternetMode", resourceCulture);

	internal static string DisplayEffectLowBlueMode => ResourceManager.GetString("DisplayEffectLowBlueMode", resourceCulture);

	internal static string DisplayEffectPhotoMode => ResourceManager.GetString("DisplayEffectPhotoMode", resourceCulture);

	internal static string DisplayEffectVideoMode => ResourceManager.GetString("DisplayEffectVideoMode", resourceCulture);

	internal static string DisplayEffectVibrantMode => ResourceManager.GetString("DisplayEffectVibrantMode", resourceCulture);

	internal static string SettingsZonePrivacy => ResourceManager.GetString("SettingsZonePrivacy", resourceCulture);

	internal static string UsageTelemetryToggle => ResourceManager.GetString("UsageTelemetryToggle", resourceCulture);

	internal static string UsageTelemetryTip => ResourceManager.GetString("UsageTelemetryTip", resourceCulture);

	internal static string FeedbackOpen => ResourceManager.GetString("FeedbackOpen", resourceCulture);

	internal static string FeedbackTitle => ResourceManager.GetString("FeedbackTitle", resourceCulture);

	internal static string FeedbackLead => ResourceManager.GetString("FeedbackLead", resourceCulture);

	internal static string FeedbackMessageLabel => ResourceManager.GetString("FeedbackMessageLabel", resourceCulture);

	internal static string FeedbackMessagePlaceholder => ResourceManager.GetString("FeedbackMessagePlaceholder", resourceCulture);

	internal static string FeedbackContactLabel => ResourceManager.GetString("FeedbackContactLabel", resourceCulture);

	internal static string FeedbackContactPlaceholder => ResourceManager.GetString("FeedbackContactPlaceholder", resourceCulture);

	internal static string FeedbackAttach => ResourceManager.GetString("FeedbackAttach", resourceCulture);

	internal static string FeedbackAttachTip => ResourceManager.GetString("FeedbackAttachTip", resourceCulture);

	internal static string FeedbackSend => ResourceManager.GetString("FeedbackSend", resourceCulture);

	internal static string PowerSourceBattery => ResourceManager.GetString("PowerSourceBattery", resourceCulture);
	internal static string PowerSourceBarrel => ResourceManager.GetString("PowerSourceBarrel", resourceCulture);
	internal static string PowerSourceBarrelWatts => ResourceManager.GetString("PowerSourceBarrelWatts", resourceCulture);
	internal static string PowerSourceTypeC => ResourceManager.GetString("PowerSourceTypeC", resourceCulture);

	internal static string PowerSourceTypeCWatts => ResourceManager.GetString("PowerSourceTypeCWatts", resourceCulture);
	internal static string PowerSourceBarrelAndTypeC => ResourceManager.GetString("PowerSourceBarrelAndTypeC", resourceCulture);
	internal static string PowerSourceExternal => ResourceManager.GetString("PowerSourceExternal", resourceCulture);
	internal static string BatteryStateCharging => ResourceManager.GetString("BatteryStateCharging", resourceCulture);
	internal static string BatteryStateChargingNoRate => ResourceManager.GetString("BatteryStateChargingNoRate", resourceCulture);
	internal static string BatteryStateDischarging => ResourceManager.GetString("BatteryStateDischarging", resourceCulture);
	internal static string BatteryStateDischargingNoRate => ResourceManager.GetString("BatteryStateDischargingNoRate", resourceCulture);
	internal static string BatteryStateFull => ResourceManager.GetString("BatteryStateFull", resourceCulture);
	internal static string BatteryStateHeldAtLimit => ResourceManager.GetString("BatteryStateHeldAtLimit", resourceCulture);
	internal static string BatteryStateHeldAtBaolongdaLimit => ResourceManager.GetString("BatteryStateHeldAtBaolongdaLimit", resourceCulture);
	internal static string BatteryLimitEnableCharge => ResourceManager.GetString("BatteryLimitEnableCharge", resourceCulture);
	internal static string BatteryLimitEnableChargeTip => ResourceManager.GetString("BatteryLimitEnableChargeTip", resourceCulture);
	internal static string BatteryLimitStartPercent => ResourceManager.GetString("BatteryLimitStartPercent", resourceCulture);
	internal static string BatteryLimitStopPercent => ResourceManager.GetString("BatteryLimitStopPercent", resourceCulture);
	internal static string BatteryLimitSaveThreshold => ResourceManager.GetString("BatteryLimitSaveThreshold", resourceCulture);
	internal static string BatteryLimitSocReading => ResourceManager.GetString("BatteryLimitSocReading", resourceCulture);
	internal static string BatteryLimitSocFormat => ResourceManager.GetString("BatteryLimitSocFormat", resourceCulture);
	internal static string BatteryLimitSocUnreadable => ResourceManager.GetString("BatteryLimitSocUnreadable", resourceCulture);
	internal static string BatteryLimitStatusReading => ResourceManager.GetString("BatteryLimitStatusReading", resourceCulture);
	internal static string BatteryLimitStatusUnreadable => ResourceManager.GetString("BatteryLimitStatusUnreadable", resourceCulture);
	internal static string BatteryLimitStatusActiveFormat => ResourceManager.GetString("BatteryLimitStatusActiveFormat", resourceCulture);
	internal static string BatteryLimitStatusInactive => ResourceManager.GetString("BatteryLimitStatusInactive", resourceCulture);
	internal static string BatteryLimitTitleActiveFormat => ResourceManager.GetString("BatteryLimitTitleActiveFormat", resourceCulture);
	internal static string BatteryLimitTitleInactive => ResourceManager.GetString("BatteryLimitTitleInactive", resourceCulture);
	internal static string BatteryLimitEnableFailed => ResourceManager.GetString("BatteryLimitEnableFailed", resourceCulture);
	internal static string BatteryLimitDischargeAutoRestored => ResourceManager.GetString("BatteryLimitDischargeAutoRestored", resourceCulture);

	internal static string BatteryLimitDischargeRestoreFailed => ResourceManager.GetString("BatteryLimitDischargeRestoreFailed", resourceCulture);
	internal static string BatteryLimitDisableFailed => ResourceManager.GetString("BatteryLimitDisableFailed", resourceCulture);
	internal static string BatteryLimitOperationFailed => ResourceManager.GetString("BatteryLimitOperationFailed", resourceCulture);
	internal static string BatteryLimitSaveFailed => ResourceManager.GetString("BatteryLimitSaveFailed", resourceCulture);
	internal static string BatteryLimitInvalidParams => ResourceManager.GetString("BatteryLimitInvalidParams", resourceCulture);
	internal static string ChargeSliderOffResetFailed => ResourceManager.GetString("ChargeSliderOffResetFailed", resourceCulture);
	internal static string PawnIODriver => ResourceManager.GetString("PawnIODriver", resourceCulture);
	internal static string PawnIODriverInstalledFormat => ResourceManager.GetString("PawnIODriverInstalledFormat", resourceCulture);
	internal static string PawnIODriverInstalled => ResourceManager.GetString("PawnIODriverInstalled", resourceCulture);
	internal static string PawnIODriverNotInstalled => ResourceManager.GetString("PawnIODriverNotInstalled", resourceCulture);
	internal static string PawnIODownloadInstall => ResourceManager.GetString("PawnIODownloadInstall", resourceCulture);
	internal static string PawnIOReinstall => ResourceManager.GetString("PawnIOReinstall", resourceCulture);
	internal static string PawnIOInstalling => ResourceManager.GetString("PawnIOInstalling", resourceCulture);
	internal static string PawnIOInstallFailed => ResourceManager.GetString("PawnIOInstallFailed", resourceCulture);
	internal static string PawnIODriverRestart => ResourceManager.GetString("PawnIODriverRestart", resourceCulture);
	internal static string PawnIOBaolongdaDependency => ResourceManager.GetString("PawnIOBaolongdaDependency", resourceCulture);

	internal static string FanBoostNeedsPawnIO => ResourceManager.GetString("FanBoostNeedsPawnIO", resourceCulture);

	internal static string FanBoostNeedsPawnIOHint => ResourceManager.GetString("FanBoostNeedsPawnIOHint", resourceCulture);
	internal static string BatteryLimitAllowInitialDischarge => ResourceManager.GetString("BatteryLimitAllowInitialDischarge", resourceCulture);
	internal static string BatteryLimitAllowInitialDischargeTip => ResourceManager.GetString("BatteryLimitAllowInitialDischargeTip", resourceCulture);
	internal static string BatteryLimitAboveSocBlockedFormat => ResourceManager.GetString("BatteryLimitAboveSocBlockedFormat", resourceCulture);
	internal static string BatteryStateIdle => ResourceManager.GetString("BatteryStateIdle", resourceCulture);
	internal static string BatteryAbnormalTag => ResourceManager.GetString("BatteryAbnormalTag", resourceCulture);
	internal static string BatteryCycleCountLine => ResourceManager.GetString("BatteryCycleCountLine", resourceCulture);
	internal static string BatteryCapacityLine => ResourceManager.GetString("BatteryCapacityLine", resourceCulture);
	internal static string BatteryLevelLine => ResourceManager.GetString("BatteryLevelLine", resourceCulture);
	internal static string BatteryVoltageLine => ResourceManager.GetString("BatteryVoltageLine", resourceCulture);
	internal static string PowerTipSource => ResourceManager.GetString("PowerTipSource", resourceCulture);
	internal static string PowerTipSourcePlain => ResourceManager.GetString("PowerTipSourcePlain", resourceCulture);
	internal static string PowerTipSourceUnknown => ResourceManager.GetString("PowerTipSourceUnknown", resourceCulture);
	internal static string PowerTipDualUnverified => ResourceManager.GetString("PowerTipDualUnverified", resourceCulture);
	internal static string PowerTipAdapter => ResourceManager.GetString("PowerTipAdapter", resourceCulture);
	internal static string PowerTipAdapterUnknown => ResourceManager.GetString("PowerTipAdapterUnknown", resourceCulture);

	internal static string FeedbackCancel => ResourceManager.GetString("FeedbackCancel", resourceCulture);

	internal static string FeedbackClose => ResourceManager.GetString("FeedbackClose", resourceCulture);

	internal static string FeedbackSending => ResourceManager.GetString("FeedbackSending", resourceCulture);

	internal static string FeedbackSent => ResourceManager.GetString("FeedbackSent", resourceCulture);

	internal static string FeedbackFailed => ResourceManager.GetString("FeedbackFailed", resourceCulture);

	internal static string FeedbackTooShort => ResourceManager.GetString("FeedbackTooShort", resourceCulture);

	internal static string FeedbackRateLimited => ResourceManager.GetString("FeedbackRateLimited", resourceCulture);

	internal static string FeedbackTooLarge => ResourceManager.GetString("FeedbackTooLarge", resourceCulture);

	internal static string FeedbackTimedOut => ResourceManager.GetString("FeedbackTimedOut", resourceCulture);

	internal static string BoostMode => ResourceManager.GetString("BoostMode", resourceCulture);

	internal static string CoreOffset => ResourceManager.GetString("CoreOffset", resourceCulture);

	internal static string FanSwitchDelay => ResourceManager.GetString("FanSwitchDelay", resourceCulture);

	internal static string GpuTgp => ResourceManager.GetString("GpuTgp", resourceCulture);

	/// <summary>⭐ 2026-10-19：⭐ 显卡功耗上限（本机 NVML 字段，与厂商 TGP 区分）。</summary>
	internal static string GpuPowerLimit => ResourceManager.GetString("GpuPowerLimit", resourceCulture);

	/// <summary>⭐ 2026-10-19：⭐ 「APU 防缩缸」开关文案（把处理器性能提升模式设成"高效、积极且有保障"）。</summary>
	internal static string ApuAntiDegrade => ResourceManager.GetString("ApuAntiDegrade", resourceCulture);

	internal static string MemoryOffset => ResourceManager.GetString("MemoryOffset", resourceCulture);

	internal static string ModeTuneFanBoost => ResourceManager.GetString("ModeTuneFanBoost", resourceCulture);

	internal static string ModeTunePowerMode => ResourceManager.GetString("ModeTunePowerMode", resourceCulture);

	internal static string ModeTuneRefresh => ResourceManager.GetString("ModeTuneRefresh", resourceCulture);

	internal static string PerfModeCustomized => ResourceManager.GetString("PerfModeCustomized", resourceCulture);

	internal static string PerfModeOutcome => ResourceManager.GetString("PerfModeOutcome", resourceCulture);

	internal static string PerfStepSwitch => ResourceManager.GetString("PerfStepSwitch", resourceCulture);

	internal static string EnabledLabel => ResourceManager.GetString("EnabledLabel", resourceCulture);

	internal static string GcuDisconnectedShort => ResourceManager.GetString("GcuDisconnectedShort", resourceCulture);

	internal static string ModeTuneApplying => ResourceManager.GetString("ModeTuneApplying", resourceCulture);

	internal static string ModeTuneOff => ResourceManager.GetString("ModeTuneOff", resourceCulture);

	internal static string ModeTuneOn => ResourceManager.GetString("ModeTuneOn", resourceCulture);

	internal static string ModeTunePowerBalanced => ResourceManager.GetString("ModeTunePowerBalanced", resourceCulture);

	internal static string ModeTunePowerEfficiency => ResourceManager.GetString("ModeTunePowerEfficiency", resourceCulture);

	internal static string ModeTunePowerPerformance => ResourceManager.GetString("ModeTunePowerPerformance", resourceCulture);

	internal static string ModeTuneUnchanged => ResourceManager.GetString("ModeTuneUnchanged", resourceCulture);

	internal static string OcNeedsAdmin => ResourceManager.GetString("OcNeedsAdmin", resourceCulture);

	internal static string PerfEditorTitle => ResourceManager.GetString("PerfEditorTitle", resourceCulture);

	internal static string PerfModeCreated => ResourceManager.GetString("PerfModeCreated", resourceCulture);

	internal static string PerfModeDelete => ResourceManager.GetString("PerfModeDelete", resourceCulture);

	internal static string PerfModeDeletePrompt => ResourceManager.GetString("PerfModeDeletePrompt", resourceCulture);

	internal static string PerfModeDeleted => ResourceManager.GetString("PerfModeDeleted", resourceCulture);

	internal static string PerfModeFanCurveNeedsSlot => ResourceManager.GetString("PerfModeFanCurveNeedsSlot", resourceCulture);

	internal static string PerfModeHintCustom => ResourceManager.GetString("PerfModeHintCustom", resourceCulture);

	internal static string PerfModeHintCustomUnassigned => ResourceManager.GetString("PerfModeHintCustomUnassigned", resourceCulture);

	internal static string PerfModeHintEmulated => ResourceManager.GetString("PerfModeHintEmulated", resourceCulture);

	/// <summary>⭐ 宝龙达（无 GCU）：设置保存到本机并立即应用（SMU / WMI 23），不写固件自定义档。</summary>
	internal static string PerfModeHintLocalApply => ResourceManager.GetString("PerfModeHintLocalApply", resourceCulture);

	internal static string PerfModeHintVendor => ResourceManager.GetString("PerfModeHintVendor", resourceCulture);

	internal static string PerfModeKeepOneCustom => ResourceManager.GetString("PerfModeKeepOneCustom", resourceCulture);

	internal static string PerfModeLabel => ResourceManager.GetString("PerfModeLabel", resourceCulture);

	internal static string PerfModeLimitReached => ResourceManager.GetString("PerfModeLimitReached", resourceCulture);

	internal static string PerfModeNameCancel => ResourceManager.GetString("PerfModeNameCancel", resourceCulture);

	internal static string PerfModeNameSave => ResourceManager.GetString("PerfModeNameSave", resourceCulture);

	internal static string PerfModeNameTooLong => ResourceManager.GetString("PerfModeNameTooLong", resourceCulture);

	internal static string PerfModeNew => ResourceManager.GetString("PerfModeNew", resourceCulture);

	internal static string PerfModeNoSlotSeed => ResourceManager.GetString("PerfModeNoSlotSeed", resourceCulture);

	/// <summary>⭐ 宝龙达：模式下拉切到某个自定义配置时，提示"这是本机配置"（无固件档可切）。</summary>
	internal static string PerfModeLocalProfileSwitched => ResourceManager.GetString("PerfModeLocalProfileSwitched", resourceCulture);

	internal static string PerfModeOcArmed => ResourceManager.GetString("PerfModeOcArmed", resourceCulture);

	internal static string PerfModeOutcomeFailedItems => ResourceManager.GetString("PerfModeOutcomeFailedItems", resourceCulture);

	// (b)（2026-10-09）：期限到仍没读到一致时的"可能没生效"文案 + 状态行末尾的重试判据。
	internal static string PerfModeOutcomeStale => ResourceManager.GetString("PerfModeOutcomeStale", resourceCulture);

	internal static string PerfModeStaleDetail => ResourceManager.GetString("PerfModeStaleDetail", resourceCulture);

	internal static string PerfModeRename => ResourceManager.GetString("PerfModeRename", resourceCulture);

	internal static string PerfModeRestore => ResourceManager.GetString("PerfModeRestore", resourceCulture);

	internal static string PerfModeRestoreDone => ResourceManager.GetString("PerfModeRestoreDone", resourceCulture);

	internal static string PerfModeRestoreFailed => ResourceManager.GetString("PerfModeRestoreFailed", resourceCulture);

	internal static string PerfModeRestorePrompt => ResourceManager.GetString("PerfModeRestorePrompt", resourceCulture);

	/// <summary>⭐ 30 系：SMU 功耗墙是运行时写入，重启才回固件默认（恢复出厂后的补充说明）。</summary>
	internal static string PerfModeRestoreSmuVolatileNote => ResourceManager.GetString("PerfModeRestoreSmuVolatileNote", resourceCulture);

	internal static string PerfModeSavedInactive => ResourceManager.GetString("PerfModeSavedInactive", resourceCulture);

	internal static string PerfModeSwitchFailed => ResourceManager.GetString("PerfModeSwitchFailed", resourceCulture);

	internal static string PerfModeSwitched => ResourceManager.GetString("PerfModeSwitched", resourceCulture);

	/// <summary>2026-10-09（面板统一「显式应用」）：还有没点【应用】的改动时的提示（切档/关窗时给出，不弹窗）。</summary>
	internal static string PerfModeUnappliedChanges => ResourceManager.GetString("PerfModeUnappliedChanges", resourceCulture);

	/// <summary>2026-10-09（灰框方案 C）：数值框右侧 −/+ 步进按钮的 ToolTip。</summary>
	internal static string SpinStepHint => ResourceManager.GetString("SpinStepHint", resourceCulture);

	internal static string ProfileNameLabel => ResourceManager.GetString("ProfileNameLabel", resourceCulture);

	internal static string ProfileNameNotConfirmed => ResourceManager.GetString("ProfileNameNotConfirmed", resourceCulture);

	internal static string ProfileNameSaved => ResourceManager.GetString("ProfileNameSaved", resourceCulture);

	internal Strings()
	{
	}	internal static string SleepAc => ResourceManager.GetString("SleepAc", resourceCulture);
	internal static string SleepDc => ResourceManager.GetString("SleepDc", resourceCulture);
	internal static string QuickSleepNetOffTip => ResourceManager.GetString("QuickSleepNetOffTip", resourceCulture);
	internal static string QuickSleepAwayTip => ResourceManager.GetString("QuickSleepAwayTip", resourceCulture);
	internal static string QuickSleepSysReqTip => ResourceManager.GetString("QuickSleepSysReqTip", resourceCulture);
	internal static string QuickSleepRtcWakeTip => ResourceManager.GetString("QuickSleepRtcWakeTip", resourceCulture);
	internal static string QuickSleepDeepTip => ResourceManager.GetString("QuickSleepDeepTip", resourceCulture);
	internal static string QuickSleepHibernateTip => ResourceManager.GetString("QuickSleepHibernateTip", resourceCulture);
	internal static string GpuRouteIgpu => ResourceManager.GetString("GpuRouteIgpu", resourceCulture);
	internal static string GpuRouteDirect => ResourceManager.GetString("GpuRouteDirect", resourceCulture);
	internal static string GpuRouteStandard => ResourceManager.GetString("GpuRouteStandard", resourceCulture);
	internal static string GpuRouteUnknownTag => ResourceManager.GetString("GpuRouteUnknownTag", resourceCulture);
	internal static string GpuRouteUnknown => ResourceManager.GetString("GpuRouteUnknown", resourceCulture);
	internal static string GpuRestartPendingTag => ResourceManager.GetString("GpuRestartPendingTag", resourceCulture);
	internal static string GpuIgpuNeedsStandard => ResourceManager.GetString("GpuIgpuNeedsStandard", resourceCulture);
	internal static string GpuRouteIgpuTip => ResourceManager.GetString("GpuRouteIgpuTip", resourceCulture);
	internal static string GpuRouteStandardTip => ResourceManager.GetString("GpuRouteStandardTip", resourceCulture);
	internal static string GpuRouteDirectTip => ResourceManager.GetString("GpuRouteDirectTip", resourceCulture);
	internal static string GpuPrefHighPerf => ResourceManager.GetString("GpuPrefHighPerf", resourceCulture);
	internal static string GpuPrefAuto => ResourceManager.GetString("GpuPrefAuto", resourceCulture);
	internal static string GpuPrefUnknown => ResourceManager.GetString("GpuPrefUnknown", resourceCulture);
	internal static string GpuPrefTip => ResourceManager.GetString("GpuPrefTip", resourceCulture);
	internal static string GpuRouteApplied => ResourceManager.GetString("GpuRouteApplied", resourceCulture);
	internal static string GpuRouteNotApplied => ResourceManager.GetString("GpuRouteNotApplied", resourceCulture);

	internal static string CpuTunePerCoreTitle => ResourceManager.GetString("CpuTunePerCoreTitle", resourceCulture);
	internal static string CpuTuneCoreLabel => ResourceManager.GetString("CpuTuneCoreLabel", resourceCulture);
	internal static string CpuTuneResetAllCores => ResourceManager.GetString("CpuTuneResetAllCores", resourceCulture);
	internal static string CpuTuneAutoApply => ResourceManager.GetString("CpuTuneAutoApply", resourceCulture);
	internal static string CpuTuneAutoApplyWarning => ResourceManager.GetString("CpuTuneAutoApplyWarning", resourceCulture);
	internal static string CpuTuneAutoApplyConfirm => ResourceManager.GetString("CpuTuneAutoApplyConfirm", resourceCulture);
	internal static string CpuTuneAutoApplyOn => ResourceManager.GetString("CpuTuneAutoApplyOn", resourceCulture);
	internal static string CpuTuneAutoApplyOff => ResourceManager.GetString("CpuTuneAutoApplyOff", resourceCulture);
	internal static string CpuTuneSaved => ResourceManager.GetString("CpuTuneSaved", resourceCulture);
	internal static string CpuTuneResetConfirm => ResourceManager.GetString("CpuTuneResetConfirm", resourceCulture);
	internal static string CpuTuneResetConfirmTitle => ResourceManager.GetString("CpuTuneResetConfirmTitle", resourceCulture);
	internal static string CpuTuneResetDone => ResourceManager.GetString("CpuTuneResetDone", resourceCulture);
	internal static string CpuTunePerCoreBlocked => ResourceManager.GetString("CpuTunePerCoreBlocked", resourceCulture);
	internal static string CpuTunePerCoreCodenameOnly => ResourceManager.GetString("CpuTunePerCoreCodenameOnly", resourceCulture);
	internal static string CpuTunePerCoreNotCurve => ResourceManager.GetString("CpuTunePerCoreNotCurve", resourceCulture);
	internal static string CpuTunePerCoreBaseline => ResourceManager.GetString("CpuTunePerCoreBaseline", resourceCulture);
	internal static string CpuTunePerCoreBaselineUnknown => ResourceManager.GetString("CpuTunePerCoreBaselineUnknown", resourceCulture);
	internal static string CpuTuneAutoApplyWarningTip => ResourceManager.GetString("CpuTuneAutoApplyWarningTip", resourceCulture);
	internal static string CpuTuneGuardSkipped => ResourceManager.GetString("CpuTuneGuardSkipped", resourceCulture);
	internal static string CpuTuneGuardSkippedTip => ResourceManager.GetString("CpuTuneGuardSkippedTip", resourceCulture);
	internal static string CpuTuneGuardSkipToast => ResourceManager.GetString("CpuTuneGuardSkipToast", resourceCulture);

	/// <summary>2026-10-10（用户反馈 ③）：显卡超频被「上次非正常关机 ⇒ 自动关闭」关掉时的提示（见 GpuOcShutdownGuard.ApplyIfUncleanShutdownAsync）。</summary>
	internal static string GpuOcGuardOffToast => ResourceManager.GetString("GpuOcGuardOffToast", resourceCulture);

	/// <summary>2026-10-09：自定义性能模式 GPU 核心偏移风险提示（无占位符，2026-10-09 改为「核心偏移过高，有损坏硬件的风险」，调用处不再 string.Format）。</summary>
	internal static string GpuCoreOffsetRisk => ResourceManager.GetString("GpuCoreOffsetRisk", resourceCulture);

	internal static string GpuOcNvapiExperimentHint => ResourceManager.GetString("GpuOcNvapiExperimentHint", resourceCulture);

	/// <summary>2026-10-09：自定义性能模式显存偏移风险提示（无占位符，2026-10-09 改为「显存偏移过高，有损坏硬件的风险」，调用处不再 string.Format）。</summary>
	internal static string VramOffsetRisk => ResourceManager.GetString("VramOffsetRisk", resourceCulture);

	/// <summary>2026-10-09（exportperm）：注册 SYSTEM 充电上限开机任务需要管理员权限时的如实提示。</summary>
	internal static string ChargeTaskElevationNotice => ResourceManager.GetString("ChargeTaskElevationNotice", resourceCulture);

	/// <summary>2026-10-09（exportperm）：设置里「设置备份」区标题及一键导出/导入那两颗按钮与提示文案。</summary>
	internal static string SettingsZoneBackup => ResourceManager.GetString("SettingsZoneBackup", resourceCulture);

	internal static string SettingsBackupExportButton => ResourceManager.GetString("SettingsBackupExportButton", resourceCulture);

	internal static string SettingsBackupImportButton => ResourceManager.GetString("SettingsBackupImportButton", resourceCulture);

	internal static string SettingsBackupExportTip => ResourceManager.GetString("SettingsBackupExportTip", resourceCulture);

	internal static string SettingsBackupImportTip => ResourceManager.GetString("SettingsBackupImportTip", resourceCulture);

	internal static string SettingsBackupHint => ResourceManager.GetString("SettingsBackupHint", resourceCulture);

	/// <summary>{0}=zip 路径 {1}=文件数 {2}=体积。</summary>
	internal static string SettingsBackupExportDone => ResourceManager.GetString("SettingsBackupExportDone", resourceCulture);

	internal static string SettingsBackupExportSkipped => ResourceManager.GetString("SettingsBackupExportSkipped", resourceCulture);

	/// <summary>{0}=失败原因。</summary>
	internal static string SettingsBackupExportFailed => ResourceManager.GetString("SettingsBackupExportFailed", resourceCulture);

	internal static string SettingsBackupImportConfirm => ResourceManager.GetString("SettingsBackupImportConfirm", resourceCulture);

	/// <summary>{0}=恢复文件数 {1}=导入前备份目录。</summary>
	internal static string SettingsBackupImportDone => ResourceManager.GetString("SettingsBackupImportDone", resourceCulture);

	internal static string SettingsBackupImportPartialFailed => ResourceManager.GetString("SettingsBackupImportPartialFailed", resourceCulture);

	/// <summary>{0}=校验失败原因。</summary>
	internal static string SettingsBackupImportInvalid => ResourceManager.GetString("SettingsBackupImportInvalid", resourceCulture);

	/// <summary>{0}=失败原因。</summary>
	internal static string SettingsBackupImportFailed => ResourceManager.GetString("SettingsBackupImportFailed", resourceCulture);

	/// <summary>2026-10-09（修「快捷开关设置失败」）：睡眠省电开关写失败 —— 该电源方案受系统保护或权限不足。
	/// {0}=设置名（QuickSleepNetOff/Away/SysReq/RtcWake/Deep/Hibernate），{1}=插电/离电（SleepAc/SleepDc）。</summary>
	internal static string QuickSleepProtected => ResourceManager.GetString("QuickSleepProtected", resourceCulture);

	/// <summary>2026-10-09（修「快捷开关设置失败」）：官方电源 API 写入后回读校验不一致（未生效）。
	/// {0}=设置名，{1}=插电/离电。</summary>
	internal static string QuickSleepVerifyFailed => ResourceManager.GetString("QuickSleepVerifyFailed", resourceCulture);

	/// <summary>2026-10-09（warmupreload 兜底）：软重载之后仍判"不支持"时的一次性提示正文
	/// （MessageBox 是/否 —— 选"是"立即重启 L-Mechrevo，与语言切换那条「重启应用」提示同一形态）。</summary>
	internal static string GcuWarmupRestartHint => ResourceManager.GetString("GcuWarmupRestartHint", resourceCulture);

	/// <summary>2026-10-09（warmupreload 兜底）：上面那条提示的标题。</summary>
	internal static string GcuWarmupRestartHintTitle => ResourceManager.GetString("GcuWarmupRestartHintTitle", resourceCulture);

	/// <summary>2026-10-09（dupfeedback）：第二个实例被单实例门挡下时，托盘气泡的标题。</summary>
	internal static string DuplicateInstanceTitle => ResourceManager.GetString("DuplicateInstanceTitle", resourceCulture);

	/// <summary>2026-10-09（dupfeedback）：第二个实例被单实例门挡下时，托盘气泡的正文。</summary>
	internal static string DuplicateInstanceNotice => ResourceManager.GetString("DuplicateInstanceNotice", resourceCulture);

	/// <summary>2026-10-09（net10runtime）：标准位置没检测到 .NET 10 桌面运行时时，一次性提示的标题。</summary>
	internal static string NetDesktopRuntimeNoticeTitle => ResourceManager.GetString("NetDesktopRuntimeNoticeTitle", resourceCulture);

	/// <summary>2026-10-09（net10runtime）：标准位置没检测到 .NET 10 桌面运行时时，一次性提示的正文
	/// （⚠️ 措辞按"本次仍能运行 ⇒ 用的是非标准位置的运行时"这个真实含义写，不说"你不能运行"）。</summary>
	internal static string NetDesktopRuntimeNotice => ResourceManager.GetString("NetDesktopRuntimeNotice", resourceCulture);

	/// <summary>2026-10-10 licence: 「关于 / 开源许可」窗口标题。</summary>
	internal static string AboutLicensesTitle => ResourceManager.GetString("AboutLicensesTitle", resourceCulture);

	/// <summary>2026-10-10 licence: 「关于 / 开源许可」窗口开头说明。</summary>
	internal static string AboutLicensesIntro => ResourceManager.GetString("AboutLicensesIntro", resourceCulture);

	/// <summary>2026-10-10 licence: 著作权人行 —— 需用户确认后定稿。</summary>
	internal static string AboutLicensesCopyright => ResourceManager.GetString("AboutLicensesCopyright", resourceCulture);

	/// <summary>2026-10-10 licence: GPLv3 §0/§5d 要求的无担保声明。</summary>
	internal static string AboutLicensesNoWarranty => ResourceManager.GetString("AboutLicensesNoWarranty", resourceCulture);

	/// <summary>2026-10-10 licence: 分组标题「我们参考/派生自的代码」。</summary>
	internal static string AboutLicensesDerivedHeading => ResourceManager.GetString("AboutLicensesDerivedHeading", resourceCulture);

	/// <summary>2026-10-12 署名：原项目 L-Mechrevo 由 LiangyuLu-lly 发布 + 本版维护者，含原项目地址。</summary>
	/// <summary>2026-10-18 鸣谢：分组标题「鸣谢（真机测试协助）」。</summary>
	/// <summary>2026-10-18 协议参考：JiaolongControl（MIT）。</summary>
	internal static string AboutLicensesUseJiaolongControl => ResourceManager.GetString("AboutLicensesUseJiaolongControl", resourceCulture);

	/// <summary>2026-10-18 协议参考：DOUZHANZHE-Control。</summary>
	internal static string AboutLicensesUseDouzhanzhe => ResourceManager.GetString("AboutLicensesUseDouzhanzhe", resourceCulture);

	/// <summary>2026-10-18 协议参考：充电阈值开源项目。</summary>
	internal static string AboutLicensesUseBatteryThreshold => ResourceManager.GetString("AboutLicensesUseBatteryThreshold", resourceCulture);

	internal static string AboutThanksHeading => ResourceManager.GetString("AboutThanksHeading", resourceCulture);

	/// <summary>2026-10-18 鸣谢：真机测试协助者名单正文。</summary>
	internal static string AboutThanksBody => ResourceManager.GetString("AboutThanksBody", resourceCulture);

	internal static string AboutLicensesOrigin => ResourceManager.GetString("AboutLicensesOrigin", resourceCulture);

	/// <summary>2026-10-10 licence: 分组标题「协议参考（未复制代码）」。</summary>
	internal static string AboutLicensesReferenceHeading => ResourceManager.GetString("AboutLicensesReferenceHeading", resourceCulture);

	/// <summary>2026-10-10 licence: 分组标题「以二进制形式随本程序分发」。</summary>
	internal static string AboutLicensesShippedHeading => ResourceManager.GetString("AboutLicensesShippedHeading", resourceCulture);

	/// <summary>2026-10-10 licence: G-Helper 的用途说明。</summary>
	internal static string AboutLicensesUseGHelper => ResourceManager.GetString("AboutLicensesUseGHelper", resourceCulture);

	/// <summary>2026-10-10 co-attribution: G-Helper 的 AMD SMU 命令层（app/Pawn/RyzenSmu.cs）用途说明。</summary>
	internal static string AboutLicensesUseGHelperSmu => ResourceManager.GetString("AboutLicensesUseGHelperSmu", resourceCulture);

	/// <summary>2026-10-10 licence: ZenStates-Core 的用途说明。</summary>
	internal static string AboutLicensesUseZenStatesCore => ResourceManager.GetString("AboutLicensesUseZenStatesCore", resourceCulture);

	/// <summary>2026-10-10 licence: SMUDebugTool 的用途说明。</summary>
	internal static string AboutLicensesUseSmudbg => ResourceManager.GetString("AboutLicensesUseSmudbg", resourceCulture);

	/// <summary>2026-10-10 licence: mechrevo-charge-limit（限充门控持久化）的用途说明。</summary>
	internal static string AboutLicensesUseMechrevoChargeLimit => ResourceManager.GetString("AboutLicensesUseMechrevoChargeLimit", resourceCulture);

	/// <summary>2026-10-11 licence: NullSignal（息屏参考实现）的用途说明。</summary>
	internal static string AboutLicensesUseNullSignal => ResourceManager.GetString("AboutLicensesUseNullSignal", resourceCulture);

	/// <summary>2026-10-11 licence: usbmmidd_v2（随包分发的虚拟显示器驱动）的用途说明。</summary>
	internal static string AboutLicensesUseUsbmmidd => ResourceManager.GetString("AboutLicensesUseUsbmmidd", resourceCulture);

	/// <summary>2026-10-10 licence: PawnIO.Modules RyzenSMU 模块的用途说明。</summary>
	internal static string AboutLicensesUsePawnIOModules => ResourceManager.GetString("AboutLicensesUsePawnIOModules", resourceCulture);

	/// <summary>2026-10-10 intel（⑦B）licence: PawnIO.Modules IntelMSR 模块（LMechrevo.IntelMSR.bin）的用途说明。</summary>
	internal static string AboutLicensesUsePawnIOIntelMsr => ResourceManager.GetString("AboutLicensesUsePawnIOIntelMsr", resourceCulture);

	/// <summary>2026-10-10 licence: ryzen_smu 的用途说明。</summary>
	internal static string AboutLicensesUseRyzenSmu => ResourceManager.GetString("AboutLicensesUseRyzenSmu", resourceCulture);

	/// <summary>2026-10-10 licence: RyzenAdj 的用途说明。</summary>
	internal static string AboutLicensesUseRyzenAdj => ResourceManager.GetString("AboutLicensesUseRyzenAdj", resourceCulture);

	/// <summary>2026-10-10 licence: UXTU 的用途说明。</summary>
	internal static string AboutLicensesUseUxtu => ResourceManager.GetString("AboutLicensesUseUxtu", resourceCulture);

	/// <summary>2026-10-10 licence: intel-undervolt 的用途说明。</summary>
	internal static string AboutLicensesUseIntelUndervolt => ResourceManager.GetString("AboutLicensesUseIntelUndervolt", resourceCulture);

	/// <summary>2026-10-10 licence: watercooler-manager 的用途说明。</summary>
	internal static string AboutLicensesUseWatercooler => ResourceManager.GetString("AboutLicensesUseWatercooler", resourceCulture);

	/// <summary>2026-10-10 licence: 「打开 LICENSES 文件夹」按钮。</summary>
	internal static string AboutLicensesOpenFolder => ResourceManager.GetString("AboutLicensesOpenFolder", resourceCulture);

	/// <summary>2026-10-10 licence: 找不到 LICENSES 文件夹时的提示，{0} = 备用说明。</summary>
	internal static string AboutLicensesFolderMissing => ResourceManager.GetString("AboutLicensesFolderMissing", resourceCulture);

	/// <summary>2026-10-10 licence: 关闭按钮。</summary>
	internal static string AboutLicensesClose => ResourceManager.GetString("AboutLicensesClose", resourceCulture);

	/// <summary>2026-10-15（C-1 老机型 MICommonInterface）：已连接老机型接口（仅内置性能档）。</summary>
	internal static string LegacyMifsConnected => ResourceManager.GetString("LegacyMifsConnected", resourceCulture);

	/// <summary>2026-10-15（非 GCU 后端）：后端已就位但本机机型不受支持（只读降级）时的**顶部状态**文案。
	/// ⚠️ 与 LegacyMifsConnected 互斥使用，见 SettingsForm.UpdateGcuStatus 的非 GCU 分支。</summary>
	internal static string LegacyMifsNotReady => ResourceManager.GetString("LegacyMifsNotReady", resourceCulture);

	/// <summary>2026-10-15（C-1 老机型 MICommonInterface）：未检测到老机型接口。</summary>
	internal static string LegacyMifsDisconnected => ResourceManager.GetString("LegacyMifsDisconnected", resourceCulture);

	/// <summary>2026-10-15（C-1 老机型 MICommonInterface）：本机使用老机型接口，仅支持三个内置性能档。</summary>
	internal static string LegacyMifsTip => ResourceManager.GetString("LegacyMifsTip", resourceCulture);

	internal static string GcuRemoveTitle => ResourceManager.GetString("GcuRemoveTitle", resourceCulture);
	internal static string GcuRemoveConfirmFormat => ResourceManager.GetString("GcuRemoveConfirmFormat", resourceCulture);
	internal static string GcuRemoveCancelled => ResourceManager.GetString("GcuRemoveCancelled", resourceCulture);
	internal static string GcuRemoveSuccess => ResourceManager.GetString("GcuRemoveSuccess", resourceCulture);
	internal static string GcuRemovePartial => ResourceManager.GetString("GcuRemovePartial", resourceCulture);
	internal static string GcuRemovePartialHint => ResourceManager.GetString("GcuRemovePartialHint", resourceCulture);
	internal static string GcuRemoveServiceOurs => ResourceManager.GetString("GcuRemoveServiceOurs", resourceCulture);
	internal static string GcuRemoveServiceForeign => ResourceManager.GetString("GcuRemoveServiceForeign", resourceCulture);
	internal static string GcuRemoveServiceUnknown => ResourceManager.GetString("GcuRemoveServiceUnknown", resourceCulture);
	internal static string GcuRemoveStopUnconfirmed => ResourceManager.GetString("GcuRemoveStopUnconfirmed", resourceCulture);
	internal static string GcuRemoveDeleteFailed => ResourceManager.GetString("GcuRemoveDeleteFailed", resourceCulture);
	internal static string GcuRemoveStillExists => ResourceManager.GetString("GcuRemoveStillExists", resourceCulture);
	internal static string GcuRemoveDirDeleted => ResourceManager.GetString("GcuRemoveDirDeleted", resourceCulture);
	internal static string GcuRemoveDirDeleteFailed => ResourceManager.GetString("GcuRemoveDirDeleteFailed", resourceCulture);
	internal static string GcuRemoveProcessesExited => ResourceManager.GetString("GcuRemoveProcessesExited", resourceCulture);
	internal static string GcuRemoveProcessesTimeout => ResourceManager.GetString("GcuRemoveProcessesTimeout", resourceCulture);
	internal static string GcuRemoveProcessForeign => ResourceManager.GetString("GcuRemoveProcessForeign", resourceCulture);
	internal static string GcuRemoveProcessKilled => ResourceManager.GetString("GcuRemoveProcessKilled", resourceCulture);
	internal static string GcuRemoveProcessExitTimeout => ResourceManager.GetString("GcuRemoveProcessExitTimeout", resourceCulture);
	internal static string GcuRemoveProcessKillFailed => ResourceManager.GetString("GcuRemoveProcessKillFailed", resourceCulture);
	internal static string GcuRemoveScStartFailed => ResourceManager.GetString("GcuRemoveScStartFailed", resourceCulture);
	internal static string GcuRemoveScTimeout => ResourceManager.GetString("GcuRemoveScTimeout", resourceCulture);
	internal static string GcuRemoveScException => ResourceManager.GetString("GcuRemoveScException", resourceCulture);
}
