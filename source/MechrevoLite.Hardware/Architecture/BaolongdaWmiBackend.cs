using System.Collections.Generic;

namespace MechrevoLite.Hardware.Architecture;

/// <summary>宝龙达 WMI 后端：Logo 走功能号 15 的开关通道；没有灯带通道。</summary>
internal sealed class BaolongdaWmiBackend : IBackendModule
{
	public BackendKind Kind => BackendKind.BaolongdaWmi;

	public string DisplayName => "BaolongdaWMI";

	public BackendFeatureDeclaration Declare(MachineFacts facts, FeatureProbe probe)
	{
		// Logo：本地证据 ⇒ 独立 USB Logo；MBlogoSupport ⇒ 与灯带同一路；能力位/状态上报 ⇒ 独立 Logo。
		FeatureDeclaration logo = probe.EcLogoEvidence == true
			? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.LocalHid, "本地独立 Logo 证据", new[] { "usb:IteLightingLocal.HasUsbLogo" })
			: probe.LightbarMbLogoSupport == true
				? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "与灯带同一路的 Logo", new[] { "gcu:MBlogoSupport" })
				: probe.LogoLightCapability || probe.LogoLightSeen
					? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "独立 Logo（能力位或状态上报）", new[] { "registry:Capabilities.LogoLight", "gcu:LogoLightStatusSeen" })
					: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "Logo 证据未采集", new string[0]);
		// 灯带：本地证据优先（ITE/EC 灯带字节），其次能力位；都没有才 Unknown。
		FeatureDeclaration lightbar = probe.EcLightbarEvidence == true
			? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.LocalHid, "本地灯带证据", new[] { "usb:IteLightingLocal.HasLightbar" })
			: probe.LightbarCapability || probe.LightbarSeen || probe.LightbarMbLogoSupport == true
				? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "能力位或状态上报灯带", new[] { "registry:Capabilities.Lightbar", "gcu:LightbarStatusSeen" })
				: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "灯带证据未采集，回退旧判据", new string[0]);
		FeatureDeclaration localDimming = new FeatureDeclaration(FeatureAvailability.Unsupported,
			BackendChannel.None, "协议没有分区背光功能号", new string[0]);
		FeatureDeclaration lcdOverdrive = new FeatureDeclaration(FeatureAvailability.Unsupported,
			BackendChannel.None, "协议没有 LCD Overdrive 功能号", new string[0]);
		// 色彩增强走 Windows 本地 gamma/矩阵（与后端无关），校色走 Windows 颜色管理的本地 ICC。
		FeatureDeclaration displayEffect = new FeatureDeclaration(FeatureAvailability.Supported,
			BackendChannel.Local, "本地软件色彩增强（Win32 gamma/矩阵）", new[] { "win32:gamma" });
        // 校色：厂商侧没有联网校色通道，但本地那条路（Windows 颜色管理 + 自定义 ICC 文件）与后端无关，
        // 自定义校色不需要任何厂商命令 ⇒ 声明为本地通道，界面不封死。
        FeatureDeclaration colorCalibration = new FeatureDeclaration(FeatureAvailability.Supported,
            BackendChannel.Local, "本地 ICC 校色（Windows 颜色管理）", new[] { "win32:icm" });
        // T14 模具的实际灯光配置（本机实机）：单色白光键盘、无 Logo 灯、无灯带、无铰链灯、无同步灯。
        // ⛔ 不按能力位猜：能力位是出厂默认值，在这支模具上并不可信。
        bool t14Mold = MechrevoLite.Hardware.T14Mold.IsMold(out string _);
        if (t14Mold)
        {
            logo = new FeatureDeclaration(FeatureAvailability.Unsupported, BackendChannel.None,
                "该模具无 Logo 灯", new string[0]);
            lightbar = new FeatureDeclaration(FeatureAvailability.Unsupported, BackendChannel.None,
                "该模具无灯带", new string[0]);
        }
        // 风扇曲线走的是「0xB20 掩码 + 0xC83C/0xC83D 目标 + 功能号 13 读回」这条软件闭环，
        // 与功能号 20/21 无关；该模具上这套写入已实测被 EC 接受（掩码与目标回读一致）⇒ 放开。
        FeatureDeclaration fanCurve = new FeatureDeclaration(FeatureAvailability.Supported,
            BackendChannel.WmiMailbox, "宝龙达软件闭环风扇曲线", new[] { "wmi:Baolongda.FanCurve" });
		// 强冷：这一支后端统一声明为可用，个别模具没有这条通道的，在机型声明表里写 none 拦掉（模具差异不写在代码里）。
		FeatureDeclaration fanBoost = new FeatureDeclaration(FeatureAvailability.Supported,
			BackendChannel.Ec, "宝龙达本地 EC 强冷（目标 + 掩码）", new[] { "ec:FanTargets+0xB20" });
		FeatureDeclaration chargeLimit = new FeatureDeclaration(FeatureAvailability.Supported,
			BackendChannel.WmiMailbox, "宝龙达限充通道", new[] { "wmi:Baolongda.ChargeLimit" });
		FeatureDeclaration performanceMode = new FeatureDeclaration(FeatureAvailability.Supported,
			BackendChannel.WmiMailbox, "宝龙达性能档通道", new[] { "wmi:Baolongda.OperatingMode" });
		FeatureDeclaration refreshRate = new FeatureDeclaration(FeatureAvailability.Supported,
			BackendChannel.Local, "Windows 显示通道", new[] { "win32:EnumDisplaySettings" });
		// 宝龙达模具没有 GCU（无 GCUService/GCUBridge，也没有 GCU 载荷可写），
		// 「GCU 模式 / EC 模式」对本模具不是一个选项 ⇒ 由后端判据直接声明不支持，界面不再自己判。
		FeatureDeclaration controlModeSwitch = new FeatureDeclaration(FeatureAvailability.Unsupported,
			BackendChannel.None, "宝龙达模具没有 GCU 服务", new[] { "wmi:Baolongda.NoGcu" });

        // 显卡三项与性能档四项：能力位上报了就按上报判，没上报保持 Unknown（⛔ 不写 Unsupported）。
        FeatureDeclaration gpuMode4 = probe.GpuModeCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "能力位上报显卡模式", new[] { "registry:Capabilities.DgpuDirect" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报显卡模式", new string[0]);
        FeatureDeclaration gpuHotSwap4 = probe.GpuHotSwapCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "能力位上报免重启热切换", new[] { "registry:Capabilities.GpuHotSwap" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报免重启热切换", new string[0]);
        FeatureDeclaration igpuOnly4 = probe.IgpuOnlyCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "能力位上报仅集显输出", new[] { "registry:Capabilities.IgpuOnly" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报仅集显输出", new string[0]);
        FeatureDeclaration perfTuning4 = probe.PerfTuningCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "能力位上报 CPU 调优/风扇设置", new[] { "registry:Capabilities.CpuPerformanceTuning+FanSettings" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报 CPU 调优/风扇设置", new string[0]);
        FeatureDeclaration perfProfile4 = probe.ProfileAvailableCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "能力位上报自定义档", new[] { "registry:Capabilities.ProfileAvailable" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报自定义档", new string[0]);
        FeatureDeclaration turboMode4 = probe.TurboModeCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "能力位上报涡轮档", new[] { "registry:Capabilities.TurboMode" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报涡轮档", new string[0]);
        FeatureDeclaration silentTurbo4 = probe.SilentTurboAvailability switch
        {
            MechrevoLite.Hardware.FeatureAvailability.Supported => new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "能力位三态=支持", new[] { "registry:Capabilities.SilentTurboAvailability" }),
            MechrevoLite.Hardware.FeatureAvailability.Unsupported => new FeatureDeclaration(FeatureAvailability.Unsupported, BackendChannel.None, "能力位三态=不支持", new string[0]),
            _ => new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位三态未采集", new string[0])
        };

        // 键盘/铰链/同步灯：能力位或本地通道上报了才 Supported，没上报保持 Unknown。
        // 键盘灯：本地 USB/EC 证据优先（单键 RGB 常走本地 HID），其次能力位，都没有才 Unknown。
        FeatureDeclaration keyboardLight4 = probe.EcKeyboardEvidence == true
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.LocalHid, "本地 USB/EC 键盘灯证据", new[] { "usb:IteLightingLocal.HasKeyboard" })
            : probe.KeyboardCapability
                ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.
WmiMailbox
, "能力位上报键盘灯", new[] { "registry:Capabilities.Keyboard" })
                : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "键盘灯证据未采集", new string[0]);
        FeatureDeclaration hingeLight4 = probe.HingeCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "能力位上报铰链灯", new[] { "registry:Capabilities.HingeLight" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报铰链灯", new string[0]);
        if (t14Mold)
        {
            // 该模具只有一把单色白光键盘（亮度档），其它灯光一律没有。
            keyboardLight4 = new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox,
                "单色白光键盘（亮度档）", new[] { "wmi:Baolongda.KeyboardBrightness" });
            hingeLight4 = new FeatureDeclaration(FeatureAvailability.Unsupported, BackendChannel.None,
                "该模具无铰链灯", new string[0]);
        }
        FeatureDeclaration syncLight4 = probe.SyncCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.WmiMailbox, "能力位上报同步灯", new[] { "registry:Capabilities.SyncLight" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报同步灯", new string[0]);
		return new BackendFeatureDeclaration(Kind,
			new Dictionary<FeatureId, FeatureDeclaration>
			{
				[FeatureId.LogoLight] = logo,
				[FeatureId.Lightbar] = lightbar,
				[FeatureId.LocalDimming] = localDimming,
				[FeatureId.LcdOverdrive] = lcdOverdrive,
				[FeatureId.DisplayEffect] = displayEffect,
				[FeatureId.ColorCalibration] = colorCalibration,
				[FeatureId.FanCurve] = fanCurve,
				[FeatureId.FanBoost] = fanBoost,
				[FeatureId.ChargeLimit] = chargeLimit,
				[FeatureId.PerformanceMode] = performanceMode,
				[FeatureId.RefreshRate] = refreshRate,
        [FeatureId.ControlModeSwitch] = controlModeSwitch,
        [FeatureId.GpuModeSwitch] = gpuMode4,
        [FeatureId.GpuHotSwap] = gpuHotSwap4,
        [FeatureId.IgpuOnly] = igpuOnly4,
        [FeatureId.PerformanceProfile] = perfProfile4,
        [FeatureId.TurboMode] = turboMode4,
        [FeatureId.SilentTurbo] = silentTurbo4,
        [FeatureId.PerfTuning] = perfTuning4,
        [FeatureId.KeyboardLight] = keyboardLight4,
        [FeatureId.HingeLight] = hingeLight4,
        [FeatureId.SyncLight] = syncLight4
			});
	}
}
