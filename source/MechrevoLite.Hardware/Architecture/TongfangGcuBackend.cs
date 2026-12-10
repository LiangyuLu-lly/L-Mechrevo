using System.Collections.Generic;

namespace MechrevoLite.Hardware.Architecture;

/// <summary>同方 GCU 后端：Logo/灯带由 GCU 状态包或已缓存能力位证明。</summary>
internal sealed class TongfangGcuBackend : IBackendModule
{
	public BackendKind Kind => BackendKind.TongfangGcu;

	public string DisplayName => "TongfangGCU";

	public BackendFeatureDeclaration Declare(MachineFacts facts, FeatureProbe probe)
	{
		FeatureDeclaration logo;
		int logoOverride = IteLightingLocal.LogoChannelOverride;
		if (logoOverride == 1)
		{
			logo = new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.LocalHid,
				"用户指定 USB Logo 通道", new[] { "settings:logo_channel=usb" });
		}
		else if (logoOverride == 2)
		{
			logo = new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Ec,
				"用户指定 A 面 EC Logo", new[] { "settings:logo_channel=ec" });
		}
		else if (GcuEcExperimental.Enabled
			&& string.Equals(DeclarationRuntime.ChannelOf("logoLight"), "ec", System.StringComparison.Ordinal)
			&& EcLogoCapability.Supported)
		{
			// 声明表把 logoLight 绑到 ec，且本机正跑 EC 模式、硬件也认这个通道 ⇒ 走 A 面 EC 通道（0x7AB/0x78C/0x7C5）。
			logo = new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Ec,
				"声明 logoLight=ec（EC 模式 · " + EcLogoCapability.Detail + "）",
				new[] { "manifest:logoLight=ec", "mode:ec", "ec:ALogo" });
		}
		else if (!probe.GcuConnected)
		{
			logo = new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
				"GCU 未连接", new string[0]);
		}
		else
		{
    // 同方两类 Logo：USB lettering/旧 Logo 通道属独立灯；MBALogo 属 A 面 EC Logo（与灯带同一路）。
    if (probe.IteCapability is { } gcuIteLogo && (gcuIteLogo.LetteringLogo || gcuIteLogo.Logo))
    {
        logo = gcuIteLogo.LetteringLogo
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.LocalHid,
                "独立 USB Logo（字母形）", new[] { "usb:IteCapability.LetteringLogo" })
            : new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.LocalHid,
                "独立 USB Logo（旧通道）", new[] { "usb:IteCapability.Logo" });
    }
    else if (probe.MbaLogoSupport == true)
    {
        logo = new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
            "A 面 EC Logo（与灯带同一路）", new[] { "registry:OEM.GamingCenter2.Support.MBALogo" });
    }
    else
    {
			List<string> sources = new List<string>();
			if (probe.LogoLightCapability)
			{
				sources.Add("registry:Capabilities.LogoLight");
			}
			if (probe.LogoLightSeen)
			{
				sources.Add("gcu:LogoLightStatusSeen");
			}
			if (probe.LightbarMbLogoSupport == true)
			{
				sources.Add("gcu:LightbarMbLogoSupport");
			}
			logo = sources.Count > 0
				? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
				(probe.LightbarMbLogoSupport == true ? "与灯带同一路的 Logo" : "独立 Logo（GCU 上报）"), sources.ToArray())
				: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
					"GCU 已连接但未上报 Logo 证据", new string[0]);
    }
		}

		FeatureDeclaration lightbar;
		if (!probe.GcuConnected)
		{
			lightbar = new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
				"GCU 未连接", new string[0]);
		}
		else
		{
			List<string> sources = new List<string>();
			if (probe.LightbarCapability)
			{
				sources.Add("registry:Capabilities.Lightbar");
			}
			if (probe.LightbarSeen)
			{
				sources.Add("gcu:LightbarStatusSeen");
			}
			lightbar = sources.Count > 0
				? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
					"GCU 上报灯带证据", sources.ToArray())
				: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
					"GCU 已连接但未上报灯带证据", new string[0]);
		}

		FeatureDeclaration hinge = probe.GcuConnected && probe.HingeCapability
			? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
				"GCU 上报铰链灯能力", new[] { "gcu:HingeSupport", "gcu:LightbarStatusType", "bios:ProjectId" })
			: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
				probe.GcuConnected ? "GCU 未上报铰链灯能力" : "GCU 未连接", new string[0]);
		FeatureDeclaration sync = probe.GcuConnected && probe.SyncCapability
			? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
				"GCU 上报同步灯带能力", new[] { "gcu:SyncStatusType", "gcu:LightbarStatusType", "bios:ProjectId" })
			: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
				probe.GcuConnected ? "GCU 未上报同步灯带能力" : "GCU 未连接", new string[0]);

    // 键盘灯：本地 USB/EC 证据优先（单键 RGB 走本地 HID），其次 GCU 能力位。
    FeatureDeclaration keyboard = probe.EcKeyboardEvidence == true
        ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.LocalHid,
            "本地 USB/EC 键盘灯证据", new[] { "usb:IteLightingLocal.HasKeyboard" })
        : probe.GcuConnected && probe.KeyboardCapability
			? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
				"GCU 键盘通道可用", new[] { "registry:Capabilities.Keyboard" })
			: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
				probe.GcuConnected ? "GCU 未上报键盘能力" : "GCU 未连接", new string[0]);

		FeatureDeclaration localDimming;
		if (!probe.GcuConnected)
		{
			localDimming = new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
				"GCU 未连接", new string[0]);
		}
		else if (probe.LocalDimmingSupport == false && !probe.LocalDimmingCapability)
		{
			localDimming = new FeatureDeclaration(FeatureAvailability.Unsupported, BackendChannel.None,
				"GCU 明确不支持分区背光", new string[0]);
		}
		else
		{
			List<string> sources = new List<string>();
			if (probe.LocalDimmingSupport == true)
			{
				sources.Add("gcu:LocalDimmingSupport");
			}
			if (probe.LocalDimmingCapability && probe.LocalDimmingSupport != false)
			{
				sources.Add("registry:Capabilities.LocalDimming");
			}
			localDimming = sources.Count > 0
				? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
					"GCU 上报分区背光能力", sources.ToArray())
				: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
					"GCU 未上报分区背光能力", new string[0]);
		}

		FeatureDeclaration lcdOverdrive;
		if (!probe.GcuConnected)
		{
			lcdOverdrive = new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
				"GCU 未连接", new string[0]);
		}
		else if (probe.LcdOverdriveSupport == false)
		{
			lcdOverdrive = new FeatureDeclaration(FeatureAvailability.Unsupported, BackendChannel.None,
				"GCU 明确不支持 LCD Overdrive", new string[0]);
		}
		else
		{
			List<string> sources = new List<string>();
			if (probe.LcdOverdriveSupport == true)
			{
				sources.Add("gcu:LcdOverdriveSupport");
			}
			if (probe.LcdOverdriveCapability)
			{
				sources.Add("registry:Capabilities.LcdOverdrive");
			}
			if (probe.LcdOverdriveSeen)
			{
				sources.Add("gcu:LcdOverdriveStatusSeen");
			}
			lcdOverdrive = sources.Count > 0
				? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
					"GCU 上报 LCD Overdrive 能力", sources.ToArray())
				: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
					"GCU 未上报 LCD Overdrive 能力", new string[0]);
		}
		FeatureDeclaration displayEffect = probe.GcuConnected && probe.DisplayEffectProfile
			? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
				"GCU 提供显示效果 Profile", new[] { "gcu:DisplayEffectProfiles" })
			// 没有 GCU 档位表时走 Windows 本地 gamma/矩阵色彩增强，功能仍然可用。
			: new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Local,
				probe.GcuConnected ? "GCU 未提供档位表，走本地软件色彩增强" : "GCU 未连接，走本地软件色彩增强", new[] { "win32:gamma" });
		FeatureDeclaration colorCalibration;
		if (!probe.GcuConnected)
		{
			// 没有 GCU 也还能用 Windows 颜色管理的本地 ICC 校色。
			colorCalibration = new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Local,
				"GCU 未连接，走本地 ICC 校色", new[] { "win:icc" });
		}
		else
		{
			List<string> sources = new List<string>();
			if (probe.ColorCalibrationCapability)
			{
				sources.Add("registry:Capabilities.ColorCalibration");
			}
			if (probe.ColorCalibrationSeen)
			{
				sources.Add("gcu:ColorCalibrationSeen");
			}
			colorCalibration = sources.Count > 0
				? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
					"GCU 上报校色能力", sources.ToArray())
				: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
					"GCU 未上报校色能力", new string[0]);
		}

		FeatureDeclaration refreshRate = new FeatureDeclaration(FeatureAvailability.Supported,
			BackendChannel.Local, "Windows 显示通道", new[] { "win32:EnumDisplaySettings" });
		FeatureDeclaration fanCurve = probe.GcuConnected
			? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
				"GCU 风扇曲线通道", new[] { "gcu:FanCurve" })
			: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
				"GCU 未连接", new string[0]);
		FeatureDeclaration fanBoost = probe.GcuConnected
			? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
				"GCU 强冷通道", new[] { "gcu:FanBoost" })
			: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
				"GCU 未连接", new string[0]);
		FeatureDeclaration chargeLimit = probe.GcuConnected
			? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu,
				"GCU 限充通道", new[] { "gcu:ChargeLimit" })
			: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
				"GCU 未连接", new string[0]);
		FeatureDeclaration performanceMode = new FeatureDeclaration(FeatureAvailability.Supported,
			BackendChannel.Gcu, "GCU 性能档通道", new[] { "gcu:OperatingMode" });


        // 显卡模式三项：能力位上报了就按上报判，没上报保持 Unknown（⛔ 不写 Unsupported）。
        FeatureDeclaration gpuMode = probe.GpuModeCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu, "能力位上报显卡模式", new[] { "registry:Capabilities.DgpuDirect" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报显卡模式", new string[0]);
        FeatureDeclaration gpuHotSwap = probe.GpuHotSwapCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu, "能力位上报免重启热切换", new[] { "registry:Capabilities.GpuHotSwap" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报免重启热切换", new string[0]);
        FeatureDeclaration igpuOnly = probe.IgpuOnlyCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu, "能力位上报仅集显输出", new[] { "registry:Capabilities.IgpuOnly" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报仅集显输出", new string[0]);

        // 性能档三项：能力位上报了就按上报判，没上报保持 Unknown（⛔ 不写 Unsupported）。
        FeatureDeclaration perfTuning = probe.PerfTuningCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu, "能力位上报 CPU 调优/风扇设置", new[] { "registry:Capabilities.CpuPerformanceTuning+FanSettings" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报 CPU 调优/风扇设置", new string[0]);
        FeatureDeclaration perfProfile = probe.ProfileAvailableCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu, "能力位上报自定义档", new[] { "registry:Capabilities.ProfileAvailable" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报自定义档", new string[0]);
        FeatureDeclaration turboMode = probe.TurboModeCapability
            ? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu, "能力位上报涡轮档", new[] { "registry:Capabilities.TurboMode" })
            : new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位未上报涡轮档", new string[0]);
        FeatureDeclaration silentTurbo = probe.SilentTurboAvailability switch
        {
            MechrevoLite.Hardware.FeatureAvailability.Supported => new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Gcu, "能力位三态=支持", new[] { "registry:Capabilities.SilentTurboAvailability" }),
            MechrevoLite.Hardware.FeatureAvailability.Unsupported => new FeatureDeclaration(FeatureAvailability.Unsupported, BackendChannel.None, "能力位三态=不支持", new string[0]),
            _ => new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None, "能力位三态未采集", new string[0])
        };
		return new BackendFeatureDeclaration(Kind,
			new Dictionary<FeatureId, FeatureDeclaration>
			{
				[FeatureId.LogoLight] = logo,
				[FeatureId.Lightbar] = lightbar,
				[FeatureId.HingeLight] = hinge,
				[FeatureId.SyncLight] = sync,
				[FeatureId.KeyboardLight] = keyboard,
				[FeatureId.LocalDimming] = localDimming,
				[FeatureId.LcdOverdrive] = lcdOverdrive,
				[FeatureId.DisplayEffect] = displayEffect,
				[FeatureId.ColorCalibration] = colorCalibration,
				[FeatureId.FanCurve] = fanCurve,
				[FeatureId.FanBoost] = fanBoost,
				[FeatureId.ChargeLimit] = chargeLimit,
				[FeatureId.PerformanceMode] = performanceMode,
				[FeatureId.RefreshRate] = refreshRate,
        [FeatureId.GpuModeSwitch] = gpuMode,
        [FeatureId.GpuHotSwap] = gpuHotSwap,
        [FeatureId.IgpuOnly] = igpuOnly,
        [FeatureId.PerformanceProfile] = perfProfile,
        [FeatureId.TurboMode] = turboMode,
        [FeatureId.SilentTurbo] = silentTurbo,
        [FeatureId.PerfTuning] = perfTuning
			});
	}
}
