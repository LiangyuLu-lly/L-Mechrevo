using System;

namespace MechrevoLite.Hardware;

/// <summary>Logo 灯的硬件形态。</summary>
internal enum LogoLightKind
{
	/// <summary>判不出来（非同方模具 / 没有 7001 设备 / 能力字节读不到）。调用方回退旧判据。</summary>
	Unknown = 0,

	/// <summary>字母形（USB lettering 流灯 Logo）。</summary>
	Lettering = 1,

	/// <summary>图标形（原 Logo 通道）。</summary>
	Icon = 2
}

/// <summary>
/// Logo 灯光形态判定，只在同方模具上做：非同方模具的灯光是固定声明，跳过这些判断。
/// <para>判据顺序：① ITE 0xA2 能力字节里的 lettering 位；② 拿不到能力字节时按显卡代际参考
/// （40 系及以前 = 字母形，50 系 = 图标形）；③ 都判不出来返回 <see cref="LogoLightKind.Unknown"/>，
/// 由调用方回退到原有判据，保证探测失败时行为与改前一致。</para>
/// </summary>
internal static class LogoLightDetector
{
	internal static LogoLightKind Detect(MechrevoHw? hw)
	{
		try
		{
			// 已有能力字节就直接判：这条路不采机型事实，界面刷新时不会反复跑 WMI/注册表采集。
			IteLightingCapability? capability = hw?.IteCapability;
			if (capability != null)
			{
				LogoLightKind kind = capability.Value.LetteringLogo ? LogoLightKind.Lettering : LogoLightKind.Icon;
				Logger.WriteLineIfChanged("logo-kind", "[logo] 形态判定：" + Describe(kind) + " · " + capability.Value.Describe());
				return kind;
			}

			// 没有能力字节才需要机型事实：先确认是同方模具，再按代际参考。
			MachineIdentity identity = MachineIdentity.Collect();
			if (!identity.TongfangFamily)
			{
				Logger.WriteLineIfChanged("logo-kind", "[logo] 形态判定跳过：非同方模具，灯光按声明固定处理");
				return LogoLightKind.Unknown;
			}

			// 代际只作参考提示，不下结论：同代机型里两种形态都出现过，判错会把效果表也带错。
			LogoLightKind hint = HintByGeneration(identity.GpuGeneration);
			Logger.WriteLineIfChanged("logo-kind",
				hint == LogoLightKind.Unknown
					? "[logo] 形态判定：无 7001 能力字节、代际未知 ⇒ 未知（沿用旧判据）"
					: "[logo] 形态判定：无 7001 能力字节 ⇒ 未知（代际 " + identity.GpuGeneration
						+ " 参考为" + Describe(hint) + "，不作判据；沿用旧判据）");
			return LogoLightKind.Unknown;
		}
		catch (Exception ex)
		{
			Logger.WriteLineIfChanged("logo-kind", "[logo] 形态判定失败：" + ex.GetType().Name + " ⇒ 未知（沿用旧判据）");
			return LogoLightKind.Unknown;
		}
	}

	/// <summary>
	/// 代际参考（仅供日志与默认勾选，<b>不参与形态判定</b>）：实测 40 系见到字母形、50 系见到图标形，
	/// 但同代机型里两种形态都出现过，40 系以前也可能有图标形，所以这里只给提示。
	/// </summary>
	internal static LogoLightKind HintByGeneration(string? generation)
	{
		if (string.IsNullOrWhiteSpace(generation))
		{
			return LogoLightKind.Unknown;
		}
		string text = generation.Trim();
		if (text.StartsWith("Gen", StringComparison.OrdinalIgnoreCase))
		{
			text = text.Substring(3);
		}
		if (!int.TryParse(text, out int series))
		{
			return LogoLightKind.Unknown;
		}
		if (series >= 50)
		{
			return LogoLightKind.Icon;
		}
		return series >= 30 ? LogoLightKind.Lettering : LogoLightKind.Unknown;
	}

	internal static string Describe(LogoLightKind kind)
	{
		return kind switch
		{
			LogoLightKind.Lettering => "字母形（lettering）",
			LogoLightKind.Icon => "图标形（原通道）",
			_ => "未知"
		};
	}
}
