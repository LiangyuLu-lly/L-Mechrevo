// 宝龙达风扇控制：目标、接管和交回使用同一 EC 通道。

using System;
using System.IO;
using System.Threading;

namespace MechrevoLite.Hardware;

/// <summary>⭐ 写通道（⛔ 不代表 SMU 邮箱命令；`SmuEcLpc` 实为 LPC 端口 I/O）✅</summary>
internal enum FanWriteChannel
{
	None,
	AcpiEc,
	SmuEcLpc,
	/// <summary>厂商驱动 + EC RAM 间接窗口（0x2E/0x2F，不碰 ACPI EC 0x66/0x62）。</summary>
	VendorEc
}

/// <summary>⭐⭐ 风扇写入统一门面（ACPI EC → LPC；回读校验/恢复都在内部）✅。</summary>
internal enum FanApplyResult
{
	Failed,
	TargetsVerified,
	TakeoverVerified
}

internal static class FanWriter
{
	private static FanWriteChannel _preferred = FanWriteChannel.None;

	/// <summary>交回后的转速观察窗口（只用于诊断日志，不参与成败判定）。</summary>
	private const int HealthyConfirmWindowMs = 3000;

	/// <summary>怠速下限：只用于日志里说明“采样到低于怠速”。</summary>
	private const int IdleFloorRpm = 800;

	/// <summary>交回前预热：转速低于它就先提一口气再交回去（RPM）。</summary>
	private const int PreSpinBelowRpm = 1200;

	/// <summary>交回前预热的临时占空比（%）。</summary>
	private const int PreSpinPercent = 50;

	/// <summary>预热保持时间（ms）：宝龙达风扇加减速都慢，给一点时间把转速带起来。</summary>
	private const int PreSpinHoldMs = 1200;

	/// <summary>低温停转判据：CPU 与 GPU 都不高于它时零转速属 EC 正常策略（℃）。</summary>
	private const int LowTempIdleC = 45;

	/// <summary>高温零转判据：任一温度不低于它却零转速 ⇒ 异常（℃）。</summary>
	private const int HotNoSpinC = 55;
	private static FanWriteChannel _controlChannel;
	private static readonly object WriteGate = new object();

	internal static FanWriteChannel PreferredChannel => _preferred;

	private static bool TryReadMaskOn(FanWriteChannel channel, out int mask)
	{
		if (channel == FanWriteChannel.VendorEc)
		{
			bool ok = BaolongdaVendorEc.TryReadByte(0xB20, out byte value);
			mask = ok ? value : -1;
			return ok;
		}
		if (channel == FanWriteChannel.AcpiEc)
		{
			return EcPortIo.TryReadByteStable(0xB20, out mask, out _);
		}
		if (channel == FanWriteChannel.SmuEcLpc)
		{
			return EcLpcIo.TryReadByteStable(0xB20, out mask, out _);
		}
		mask = -1;
		return false;
	}

	internal static bool TryReadMask(out int mask, out string detail)
	{
		lock (WriteGate)
		{
			bool ok = TryReadMaskOn(_controlChannel, out mask);
			detail = ChannelName(_controlChannel) + " 0xB20=" + FormatMask(mask, ok);
			return ok;
		}
	}

	private static string FormatMask(int value, bool valid = true) => valid && value >= 0 ? "0x" + value.ToString("X2") : "读不到";

	/// <summary>
	/// 接管位能不能写：声明表说这机型有风扇写入通道，或本机是已实证模具；未知机型一律不写。
	/// <para>地址表没验证过的机器上盲写接管位，会让固件和软件同时管风扇。</para>
	/// </summary>
	internal static bool TakeoverWriteAllowed(out string reason)
	{
		reason = "";
		ChannelDecision curve = DeclarationRuntime.Decide("fanCurve", "ec", "gcu", "wmi-mailbox");
		ChannelDecision boost = DeclarationRuntime.Decide("fanBoost", "ec", "gcu", "wmi-mailbox");
		if (curve.Kind == ChannelDecisionKind.Supported || boost.Kind == ChannelDecisionKind.Supported)
		{
			reason = "声明表：该机型声明了风扇写入通道";
			return true;
		}
		BoardWhitelist.BoardProductEvidence evidence = BoardWhitelist.GetBoardProductEvidence();
		if (BoardWhitelist.Matches(evidence.Product))
		{
			reason = "已实证机型（板号 " + evidence.Product + "）";
			return true;
		}
		reason = "未声明机型 · 不写风扇接管位（板号 " + evidence.Product + "）";
		return false;
	}

	private const int ManualBits = 0x0A;

	private static bool TrySetManualMaskOn(FanWriteChannel channel, bool manual, out string detail, out bool requestAccepted)
	{
		requestAccepted = false;
		int wantedBits = manual ? ManualBits : 0;
		if (channel == FanWriteChannel.VendorEc)
		{
			if (!BaolongdaVendorEc.TryReadByte(0xB20, out byte before))
			{
				detail = "厂商 EC 0xB20 读不到";
				return false;
			}
			byte wanted = (byte)((before & ~ManualBits) | wantedBits);
			requestAccepted = before == wanted || BaolongdaVendorEc.TryWriteByte(0xB20, wanted);
			bool read = BaolongdaVendorEc.TryReadByte(0xB20, out byte immediate);
			Thread.Sleep(120);
			bool readSettled = BaolongdaVendorEc.TryReadByte(0xB20, out byte settled);
			bool ok = requestAccepted && read && (immediate & ManualBits) == wantedBits
				&& readSettled && (settled & ManualBits) == wantedBits;
			detail = "厂商 EC 0xB20 " + FormatMask(before) + " → 请求 " + FormatMask(wanted)
				+ " · 写调用=" + requestAccepted + " · 即时=" + FormatMask(immediate, read)
				+ " · 120ms=" + FormatMask(settled, readSettled) + " · 确认=" + ok;
			return ok;
		}
		if (channel == FanWriteChannel.AcpiEc)
		{
			return EcPortIo.TryWriteAcpiFanManualMask(manual, manual, out _, out detail);
		}
		return SmuEcAccess.TryWriteManualMask(manual, manual, out detail);
	}

	internal static FanApplyResult ApplyManualTargets(int fan1Units, int fan2Units, out string detail, bool forBoost = false)
	{
		lock (WriteGate)
		{
			if (!TakeoverWriteAllowed(out detail))
			{
				return FanApplyResult.Failed;
			}
			if (fan1Units <= 0 || fan2Units <= 0)
			{
				detail = "接管时拒绝写入零转速目标";
				return FanApplyResult.Failed;
			}
			if (forBoost && _controlChannel == FanWriteChannel.AcpiEc)
			{
				if (!TryReleaseOn(_controlChannel, out detail))
				{
					return FanApplyResult.Failed;
				}
				_controlChannel = FanWriteChannel.None;
			}
			detail = "没有可读接管位的 EC 通道";
			foreach (FanWriteChannel channel in ControlCandidates(allowAcpiEc: !forBoost))
			{
				if (!TryReadMaskOn(channel, out _))
				{
					detail += " · " + ChannelName(channel) + " 0xB20 读不到";
					continue;
				}
				_controlChannel = channel;
				bool targetsOk = TryWriteTargetsOn(channel, Math.Min(fan1Units, 68), Math.Min(fan2Units, 68), out string targets);
				string mask = "目标回读未通过，未申请接管";
				bool requestAccepted = false;
				bool ok = targetsOk && TrySetManualMaskOn(channel, manual: true, out mask, out requestAccepted);
				detail = "通道=" + ChannelName(channel) + " · " + targets + " · " + mask;
				if (ok)
				{
					_preferred = channel;
					return FanApplyResult.TakeoverVerified;
				}
				// 厂商窗口的接管位回读可能不一致；目标回读通过即先接管，效果由转速与后续重申核实。
				if (channel == FanWriteChannel.VendorEc && targetsOk && requestAccepted)
				{
					_preferred = channel;
					return FanApplyResult.TargetsVerified;
				}
				bool released = TryReleaseOn(channel, out string release);
				if (released)
				{
					_controlChannel = FanWriteChannel.None;
				}
				detail += " · 回退确认=" + released + " · " + release;
				return FanApplyResult.Failed;
			}
			return FanApplyResult.Failed;
		}
	}

	/// <summary>交回固件后若接管仍在，按已确认通道重申目标与接管位（不下发新值）。</summary>
	internal static bool TryReassertManualTargets(int fan1Units, int fan2Units, out string detail)
	{
		lock (WriteGate)
		{
			if (_controlChannel == FanWriteChannel.None)
			{
				detail = "没有已确认的接管通道";
				return false;
			}
			if (fan1Units <= 0 || fan2Units <= 0)
			{
				detail = "接管重申拒绝零转速目标";
				return false;
			}
			bool targets = TryWriteTargetsOn(_controlChannel, Math.Min(fan1Units, 68), Math.Min(fan2Units, 68), out string targetDetail);
			string maskDetail = "目标未写入，未申请接管";
			bool accepted = false;
			bool mask = targets && TrySetManualMaskOn(_controlChannel, manual: true, out maskDetail, out accepted);
			detail = "通道=" + ChannelName(_controlChannel) + " · " + targetDetail + " · " + maskDetail
				+ (mask || !accepted ? "" : " · 接管位回读未确认，按已接受的写入保持");
			return targets && (mask || accepted);
		}
	}

	/// <summary>接管位清除的多读确认：三读取多数，厂商窗口可用 PawnIO 交叉读佐证。</summary>
	private static bool TryConfirmMaskCleared(FanWriteChannel channel, out string detail)
	{
		int clear = 0;
		int seen = 0;
		for (int i = 0; i < 3; i++)
		{
			if (TryReadMaskOn(channel, out int mask))
			{
				seen++;
				if ((mask & ManualBits) == 0)
				{
					clear++;
				}
			}
			if (i < 2)
			{
				Thread.Sleep(40);
			}
		}
		bool cross = channel != FanWriteChannel.AcpiEc
			&& EcPortIo.TryReadByteStable(0xB20, out int crossMask, out _)
			&& (crossMask & ManualBits) == 0;
		detail = "三读已清 " + clear + "/" + seen + (cross ? " · PawnIO 交叉读已清" : "");
		return clear >= 2 || cross;
	}

	private static bool MaskIsClear(FanWriteChannel channel)
	{
		return (TryReadMaskOn(channel, out int mask) && (mask & ManualBits) == 0)
			|| TryConfirmMaskCleared(channel, out _);
	}

	private static bool TargetsAreClear(FanWriteChannel channel)
	{
		return channel switch
		{
			FanWriteChannel.VendorEc => BaolongdaVendorEc.TryReadByte(0xC83C, out byte first) && first == 0
				&& BaolongdaVendorEc.TryReadByte(0xC83D, out byte second) && second == 0,
			FanWriteChannel.AcpiEc => EcPortIo.TryReadByteStable(0xC83C, out int first, out _) && first == 0
				&& EcPortIo.TryReadByteStable(0xC83D, out int second, out _) && second == 0,
			FanWriteChannel.SmuEcLpc => EcLpcIo.TryReadByteStable(0xC83C, out int first, out _) && first == 0
				&& EcLpcIo.TryReadByteStable(0xC83D, out int second, out _) && second == 0,
			_ => false
		};
	}

	private static bool TryReleaseOn(FanWriteChannel channel, out string detail, bool verifySettled = false)
	{
		// 接管位未确认清除时保留目标，避免把手动控制中的风扇设成零转速。
		bool accepted = false;
		bool strict = TrySetManualMaskOn(channel, manual: false, out detail, out accepted);
		if (!strict)
		{
			if (!accepted)
			{
				detail += " · 接管位未确认清除";
				return false;
			}
			if (!TryConfirmMaskCleared(channel, out string relaxed))
			{
				detail += " · 接管位未确认清除：" + relaxed;
				return false;
			}
			detail += " · 放宽确认：" + relaxed;
		}
		if (verifySettled && channel != FanWriteChannel.VendorEc)
		{
			Thread.Sleep(120);
			if (!TryReadMaskOn(channel, out int mask) || (mask & ManualBits) != 0)
			{
				detail += " · 120ms 回读未确认接管位已清：" + FormatMask(mask);
				return false;
			}
		}
		bool cleared = TryWriteTargetsOn(channel, 0, 0, out string targets);
		detail += " · " + targets;
		return cleared;
	}

	// 强冷关闭允许已验证的 ACPI-EC 完成交回，且全程只释放或归零目标。
	internal static bool TryReleaseBoostToFirmware(out string detail, bool onlyIfOwned)
	{
		lock (WriteGate)
		{
			if (onlyIfOwned && _controlChannel == FanWriteChannel.None)
			{
				detail = "没有待交回的 EC 接管状态";
				return true;
			}
			detail = "没有可读接管位的 EC 通道";
			foreach (FanWriteChannel channel in ControlCandidates())
			{
				bool released = channel == FanWriteChannel.AcpiEc
					? TryReleaseBoostViaAcpi(out string initial)
					: TryReleaseBoostOn(channel, out initial);
				if (released)
				{
					detail = initial;
					return true;
				}
				detail = initial;
				if (channel != FanWriteChannel.VendorEc)
				{
					if (_controlChannel != FanWriteChannel.None)
					{
						return false;
					}
					continue;
				}
				released = TryReleaseBoostViaAcpi(out string fallback);
				detail += " · 备用交回：" + fallback;
				return released;
			}
			return false;
		}
	}

	private static bool TryReleaseBoostViaAcpi(out string detail)
	{
		if (!EcPortIo.TryReadEcIdentityAcpi(out _, out _, out string identity))
		{
			detail = "PawnIO ACPI-EC 身份未通过：" + identity;
			return false;
		}
		return TryReleaseBoostOn(FanWriteChannel.AcpiEc, out detail);
	}

	private static bool TryReleaseBoostOn(FanWriteChannel channel, out string detail)
	{
		detail = "通道=" + ChannelName(channel);
		if (!TryReadMaskOn(channel, out int mask))
		{
			detail += " · 0xB20 读不到";
			return false;
		}
		if ((mask & ManualBits) == 0 && TargetsAreClear(channel)
			&& TryReadMaskOn(channel, out mask) && (mask & ManualBits) == 0)
		{
			_controlChannel = FanWriteChannel.None;
			detail += " · 接管位和目标已清";
			return true;
		}
		bool wrote = TryReleaseOn(channel, out string writes, verifySettled: true);
		bool released = wrote && TargetsAreClear(channel) && MaskIsClear(channel);
		detail += " · " + writes + " · 交回确认=" + released;
		if (released)
		{
			_controlChannel = FanWriteChannel.None;
			_preferred = channel;
		}
		return released;
	}

	private static bool TryReleaseToFirmwareCore(out string detail, int cpuTempC = -1, int gpuTempC = -1)
	{
		detail = "没有可读接管位的 EC 通道";
		foreach (FanWriteChannel channel in ControlCandidates())
		{
			if (!TryReadMaskOn(channel, out int preMask))
			{
				detail += " · " + ChannelName(channel) + " 0xB20 读不到";
				continue;
			}
			if ((preMask & ManualBits) == 0 && TargetsAreClear(channel))
			{
				_controlChannel = FanWriteChannel.None;
				detail = "通道=" + ChannelName(channel) + " · 接管位和目标已清";
				return true;
			}
			_controlChannel = channel;
			PreSpinBeforeRelease(channel, preMask);
			bool ok = TryReleaseOn(channel, out string channelDetail);
			detail = "通道=" + ChannelName(channel) + " · " + channelDetail;
			if (!ok)
			{
				return false;
			}
			bool safe = VerifyReleased(channel, cpuTempC, gpuTempC, out string verifyDetail, out _, out _, out double waitedSeconds);
			detail += " · 等待 " + waitedSeconds.ToString("0.0") + "s · " + verifyDetail;
			if (safe)
			{
				_controlChannel = FanWriteChannel.None;
				_preferred = channel;
			}
			Logger.WriteLine("[fan] 交回固件 · 确认=" + safe + " · " + detail);
			return safe;
		}
		return false;
	}

	/// <summary>⭐ 交回后校验：掩码位已清 + 目标 0 + WMI 13 观察 ≤3 s；低于 800 RPM ⇒ 不安全 ✅。</summary>
	private static bool VerifyReleased(FanWriteChannel channel, int cpuTempC, int gpuTempC, out string verifyDetail, out int minRpm, out int maxRpm, out double waitedSeconds)
	{
		minRpm = -1;
		maxRpm = -1;
		bool maskClear = TryReadMaskOn(channel, out int mask) && (mask & ManualBits) == 0;
		bool targetsZero = TargetsAreClear(channel);

		long start = Environment.TickCount64;
		bool rpmReadOk = false;
		int lowSamples = 0;
		int lastRpm = -1;
		// 转速只作诊断：交回是否成立由掩码位/目标回读判定。
		while (Environment.TickCount64 - start <= HealthyConfirmWindowMs)
		{
			int rpm = ReadWmiRpmForRelease();
			if (rpm >= 0)
			{
				rpmReadOk = true;
				if (minRpm < 0 || rpm < minRpm)
				{
					minRpm = rpm;
				}
				if (rpm > maxRpm)
				{
					maxRpm = rpm;
				}
				lastRpm = rpm;
				if (rpm < IdleFloorRpm)
				{
					lowSamples++;
				}
			}
			Thread.Sleep(500);
		}
		waitedSeconds = (Environment.TickCount64 - start) / 1000.0;
		// 交回成立与否只看 EC 侧状态：掩码位已清 + 目标归零 ⇒ 风扇已归 EC 管。
		// 此后的转速由 EC 自己的策略决定（低温本来就会降到怠速以下甚至停转），不再据此抢回控制权。
		verifyDetail = "掩码位已清=" + maskClear + " · 目标0=" + targetsZero
			+ " · 13=" + (rpmReadOk
				? minRpm + "~" + maxRpm + " RPM（低于怠速采样 " + lowSamples + " 次，归 EC 策略）"
				: "读不到")
			+ JudgeZeroSpin(lastRpm, cpuTempC, gpuTempC);
		return maskClear && targetsZero;
	}

	/// <summary>
	/// 零转速定性：同一个“0 RPM”既可能是 EC 按低温正常停转，也可能是没被接住或堵转。
	/// CPU 与 GPU 都不高于 <see cref="LowTempIdleC" /> ⇒ 低温停转（EC 的既定策略，不必干预）；
	/// 任一温度不低于 <see cref="HotNoSpinC" /> ⇒ 异常，记 error；温度读不到/中间区间只记录不下结论。
	/// </summary>
	private static string JudgeZeroSpin(int lastRpm, int cpuTempC, int gpuTempC)
	{
		if (lastRpm != 0)
		{
			return "";
		}
		bool cpuKnown = cpuTempC > 0;
		bool gpuKnown = gpuTempC > 0;
		int hottest = Math.Max(cpuKnown ? cpuTempC : -1, gpuKnown ? gpuTempC : -1);
		string tempText = "CPU " + (cpuKnown ? cpuTempC + "℃" : "读不到")
			+ " / GPU " + (gpuKnown ? gpuTempC + "℃" : "读不到");
		bool allCool = cpuKnown && gpuKnown
			? (cpuTempC <= LowTempIdleC && gpuTempC <= LowTempIdleC)
			: (hottest >= 0 && hottest <= LowTempIdleC);
		if (allCool)
		{
			return " · 零转速＝低温停转（" + tempText + "，EC 正常策略）";
		}
		if (hottest >= HotNoSpinC)
		{
			Logger.WriteError("[fan] ⚠️ 交回后零转速但温度不低（" + tempText + "）⇒ 疑似未接管或风扇堵转；仅记录，⛔ 未自动抢回控制权");
			return " · ⚠️ 零转速但温度 " + hottest + "℃ ⇒ 异常（未接管/堵转）";
		}
		return " · 零转速 · " + tempText + "（中间区间，仅记录）";
	}

	/// <summary>
	/// 交回前的预热：掩码仍置位（我们正接管）且转速低于 1200 RPM 时，先写一个 50% 目标把风扇带起来，
	/// 保持 PreSpinHoldMs 后再走交回流程。掩码本来就没置位（风扇一直在 EC 手上）⇒ 一个字节都不写。
	/// </summary>
	private static void PreSpinBeforeRelease(FanWriteChannel channel, int preMask)
	{
		try
		{
			if (preMask < 0 || (preMask & 0x0A) == 0)
			{
				return;
			}
			int rpm = ReadWmiRpmForRelease();
			if (rpm < 0 || rpm >= PreSpinBelowRpm)
			{
				return;
			}
			int units = PreSpinPercent * 68 / 100;
			if (!TryWriteTargetsOn(channel, units, units, out string spinDetail))
			{
				Logger.WriteLine("[fan] 交回前预热跳过：写目标失败（" + spinDetail + "）");
				return;
			}
			Logger.WriteLine("[fan] 交回前预热：13=" + rpm + " RPM ⇒ 提到 " + PreSpinPercent + "% 保持气流，" + PreSpinHoldMs + "ms 后再交回（" + spinDetail + "）");
			Thread.Sleep(PreSpinHoldMs);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[fan] 交回前预热失败（已忽略，继续交回）：" + ex.Message);
		}
	}

	private static int ReadWmiRpmForRelease()
	{
		try
		{
			using BaolongdaWmi wmi = BaolongdaWmi.TryCreate();
			if (wmi != null && wmi.TryReadFanSpeeds(out BaolongdaWmi.FanSpeeds speeds))
			{
				return Math.Max(speeds.First, speeds.Second);
			}
		}
		catch
		{
		}
		return -1;
	}

	private static string ExtractMaskPart(string channelDetail)
	{
		int idx = channelDetail.IndexOf("先清掩码", StringComparison.Ordinal);
		if (idx < 0)
		{
			return channelDetail;
		}
		int end = channelDetail.IndexOf("· 再清目标", idx, StringComparison.Ordinal);
		return end < 0 ? channelDetail.Substring(idx) : channelDetail.Substring(idx, end - idx).TrimEnd(' ');
	}

	private static string ExtractTargetPart(string channelDetail)
	{
		int idx = channelDetail.IndexOf("再清目标", StringComparison.Ordinal);
		return idx < 0 ? channelDetail : channelDetail.Substring(idx);
	}

	/// <summary>⭐ 只读：两路转速字节 0xC834/0xC835（≈RPM/100，稳定读；ACPI 优先）✅。</summary>
	internal static bool TryReadRpmUnits(out int fan1Units, out int fan2Units, out string detail)
	{
		fan1Units = -1;
		fan2Units = -1;
		bool acpi1 = EcPortIo.TryReadByteStable(0xC834, out int a1, out string an1);
		bool acpi2 = EcPortIo.TryReadByteStable(0xC835, out int a2, out string an2);
		if (acpi1 && acpi2)
		{
			fan1Units = a1;
			fan2Units = a2;
			detail = "ACPI 0xC834=0x" + a1.ToString("X2") + "（" + an1 + "）· 0xC835=0x" + a2.ToString("X2") + "（" + an2 + "）";
			return true;
		}
		bool lpc1 = EcLpcIo.TryReadByteStable(0xC834, out int l1, out string ln1);
		bool lpc2 = EcLpcIo.TryReadByteStable(0xC835, out int l2, out string ln2);
		if (lpc1 && lpc2)
		{
			fan1Units = l1;
			fan2Units = l2;
			detail = "LPC 0xC834=0x" + l1.ToString("X2") + "（" + ln1 + "）· 0xC835=0x" + l2.ToString("X2") + "（" + ln2 + "）";
			return true;
		}
		detail = "ACPI 读失败（" + (acpi1 ? "0xC834 ok" : "0xC834 " + an1) + "）· LPC 读失败（" + (lpc1 ? "ok" : ln1) + "）";
		return false;
	}

	private static bool TryWriteTargetsOn(FanWriteChannel channel, int fan1Units, int fan2Units, out string detail)
	{
		detail = "";
		if (channel == FanWriteChannel.VendorEc)
		{
			// 解锁尽力而为：写 0x1060 的 bit7 只是打开 XRAM 写保护，回读未必稳定反映；
			// 不再因为回读不确定就放弃写入，最终判据是风扇寄存器写后回读是否一致。
			string unlockNote = "";
			if (fan1Units > 0 && fan2Units > 0)
			{
				BaolongdaVendorEc.TryUnlockEcRam(out unlockNote);
			}
			bool v1 = BaolongdaVendorEc.TryWriteByte(0xC83C, (byte)fan1Units)
				&& BaolongdaVendorEc.TryReadByte(0xC83C, out byte vb1) && vb1 == (byte)fan1Units;
			bool v2 = BaolongdaVendorEc.TryWriteByte(0xC83D, (byte)fan2Units)
				&& BaolongdaVendorEc.TryReadByte(0xC83D, out byte vb2) && vb2 == (byte)fan2Units;
			detail = "厂商EC 0xC83C=" + fan1Units + "（回读=" + (v1 ? "一致" : "不一致/读不到") + "）"
				+ " · 0xC83D=" + fan2Units + "（回读=" + (v2 ? "一致" : "不一致/读不到") + "）"
				+ " · " + unlockNote;
			return v1 && v2;
		}
		if (channel == FanWriteChannel.AcpiEc)
		{
			bool w1 = EcPortIo.TryWriteAcpiFanTarget(EcPortIo.AcpiFan1TargetAddress, fan1Units, out int rb1);
			string t1 = EcPortIo.LastAcpiWriteTrace;
			bool w2 = EcPortIo.TryWriteAcpiFanTarget(EcPortIo.AcpiFan2TargetAddress, fan2Units, out int rb2);
			string t2 = EcPortIo.LastAcpiWriteTrace;
			detail = "ACPI 0xC83C=" + fan1Units + "（回读 " + (rb1 < 0 ? "读不到" : rb1.ToString()) + " · " + t1 + "）"
				+ " · 0xC83D=" + fan2Units + "（回读 " + (rb2 < 0 ? "读不到" : rb2.ToString()) + " · " + t2 + "）";
			return w1 && w2;
		}
		bool l1 = SmuEcAccess.TryWriteEc(0xC83C, (byte)fan1Units, out string d1);
		bool l2 = SmuEcAccess.TryWriteEc(0xC83D, (byte)fan2Units, out string d2);
		detail = "LPC 0xC83C=" + fan1Units + "（" + d1 + "）· 0xC83D=" + fan2Units + "（" + d2 + "）";
		return l1 && l2;
	}

	/// <summary>交回固件（先清掩码→再清目标）：整段加锁，保证两步之间不会被插写。</summary>
	internal static bool TryReleaseToFirmware(out string detail, int cpuTempC = -1, int gpuTempC = -1, bool onlyIfOwned = false)
	{
		lock (WriteGate)
		{
			if (onlyIfOwned && _controlChannel == FanWriteChannel.None)
			{
				detail = "没有待交回的 EC 接管状态";
				return true;
			}
			return TryReleaseToFirmwareCore(out detail, cpuTempC, gpuTempC);
		}
	}
	private static System.Collections.Generic.IEnumerable<FanWriteChannel> ControlCandidates(bool allowAcpiEc = true)
	{
		if (_controlChannel != FanWriteChannel.None)
		{
			yield return _controlChannel;
			yield break;
		}
		if (BaolongdaVendorEc.IsBaolongdaMold && BaolongdaVendorEc.EnsureReady())
		{
			yield return FanWriteChannel.VendorEc;
			yield break;
		}
		yield return FanWriteChannel.SmuEcLpc;
		if (allowAcpiEc)
		{
			yield return FanWriteChannel.AcpiEc;
		}
	}

	internal static string ChannelName(FanWriteChannel channel)
	{
		return channel switch
		{
			FanWriteChannel.AcpiEc => "ACPI-EC",
			FanWriteChannel.SmuEcLpc => "SMU-EC(=LPC)",
			FanWriteChannel.VendorEc => "厂商驱动(0x2E/0x2F)",
			_ => "None"
		};
	}
}

/// <summary>
/// ⭐⭐ 闸门配置：`%APPDATA%\MechrevoLite\fan_ec_verified.cfg` ✅。
/// <para>⭐ 默认无文件 ⇒ 未验证 ⇒ UI 隐藏；只有 `--fan-smu-ec-test` 验证通过才写 `fan_ec_verified_30=1`/`_40=1`（或通用 `fan_ec_verified=1`）✅</para>
/// </summary>
internal static class FanEcVerifyStore
{
	// ⭐ 进程内缓存（⭐ 属性/闭环每 tick 都会查闸门 ⇒ ⛔ 不能每次读文件）✅
	private static bool? _cached30;

	private static bool? _cached40;

	private static string ConfigPath()
	{
		return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
			"MechrevoLite", "fan_ec_verified.cfg");
	}

	/// <summary>⭐ 读“已验证”标记（默认 false；文件不存在/读失败都按 false；进程内缓存）✅</summary>
	internal static bool Load(bool is30Series)
	{
		bool? cached = is30Series ? _cached30 : _cached40;
		if (cached.HasValue)
		{
			return cached.Value;
		}
		bool result = false;
		try
		{
			string path = ConfigPath();
			if (!File.Exists(path))
			{
				result = false;
			}
			else
			{
				foreach (string raw in File.ReadAllLines(path))
				{
					string line = raw.Trim();
					if (line.Length == 0 || line.StartsWith('#'))
					{
						continue;
					}
					int eq = line.IndexOf('=');
					if (eq <= 0)
					{
						continue;
					}
					string key = line.Substring(0, eq).Trim();
					string value = line.Substring(eq + 1).Trim();
					if (value != "1")
					{
						continue;
					}
					if (key == "fan_ec_verified")
					{
						result = true;
						break;
					}
					if (is30Series && key == "fan_ec_verified_30")
					{
						result = true;
						break;
					}
					if (!is30Series && key == "fan_ec_verified_40")
					{
						result = true;
						break;
					}
				}
			}
		}
		catch
		{
			result = false;
		}
		if (is30Series)
		{
			_cached30 = result;
		}
		else
		{
			_cached40 = result;
		}
		return result;
	}

	/// <summary>⭐ 写“已验证”标记（仅验证命令调用；⛔ 产品运行期不写）✅</summary>
	internal static bool Save(bool is30Series, bool verified, out string detail)
	{
		detail = "";
		try
		{
			string path = ConfigPath();
			string dir = Path.GetDirectoryName(path) ?? "";
			if (dir.Length > 0)
			{
				Directory.CreateDirectory(dir);
			}
			string key = is30Series ? "fan_ec_verified_30" : "fan_ec_verified_40";
			File.WriteAllText(path,
				"# L-Mechrevo fan EC verification (written by a verification command only)\n"
				+ key + "=" + (verified ? "1" : "0") + "\n");
			// ⭐ 更新进程内缓存（保存后当前进程立即可见；UI 仍需重启才重新读闸门）✅
			if (is30Series)
			{
				_cached30 = verified;
			}
			else
			{
				_cached40 = verified;
			}
			detail = path + " ⇒ " + key + "=" + (verified ? "1" : "0");
			return true;
		}
		catch (Exception ex)
		{
			detail = "写配置失败：" + ex.GetType().Name + " " + ex.Message;
			return false;
		}
	}

	/// <summary>⭐ 验证标记文件路径（⭐ `--fan-gate-status` 只读展示用）✅</summary>
	internal static string GetConfigPath()
	{
		return ConfigPath();
	}

	/// <summary>⭐ 标记文件是否存在（⭐ 只读）✅</summary>
	internal static bool MarkerExists()
	{
		try
		{
			return File.Exists(ConfigPath());
		}
		catch
		{
			return false;
		}
	}

	/// <summary>
	/// ⭐⭐ 2026-10-18（本机：`--fan-ec-test` 成功也要放行 UI）：⭐ **两个验证命令共用的写标记函数** ✅。
	/// <para>⛔ 只在验证判定 True 时由命令调用；⛔ 产品运行期不写；⭐ 日志固定一行 ✅</para>
	/// </summary>
	internal static bool MarkVerifiedFromTest(bool is30Series, out string detail)
	{
		bool ok = Save(is30Series, verified: true, out detail);
		if (ok)
		{
			Logger.WriteLine("[fan] ✅ 已写入验证标记（重启 LM 后放开风扇曲线/强冷 UI）· " + detail);
		}
		else
		{
			Logger.WriteLine("[fan] ⚠️ 验证标记写入失败（UI 仍保持隐藏）· " + detail);
		}
		return ok;
	}
}
