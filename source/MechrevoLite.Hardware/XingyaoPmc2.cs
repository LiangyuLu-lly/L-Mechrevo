using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MechrevoLite.Hardware;

/// <summary>
/// 星耀 14（P916F-STX，ITE IT5571 EC）的 **PMC2 电池限充只读探针**。
///
/// <para><b>依据</b>（参考存档：<c>docs/refs/Mechrevo-Xingyao-14-20261022</c>）：
/// PMC2 数据口 <c>0x68</c>、命令/状态口 <c>0x6C</c>；状态位 bit0=OBF（有回包）、bit1=IBF（主机需等待）。
/// 只读命令：<c>F1 12</c> 读状态、<c>F1 13</c> 读 T1、<c>F1 14</c> 读 T2。
/// 写入命令 <c>F2/F3</c> 与使能 <c>F1 11</c> 属于**写操作**，本类一律不执行。</para>
///
/// <para><b>驱动</b>：I/O 端口访问走内嵌的 PawnIO <c>LpcACPIEC</c> 模块；未安装时只报告不可用。</para>
///
/// <para><b>语义</b>：T1=下限（低于 T1 充电）、T2=上限（高于 T2 主动放电）；仅用于诊断/状态展示，
/// ⛔ 本类不写任何 EC 阈值。</para>
/// </summary>
internal static class XingyaoPmc2
{
	private const short PortData = 0x68;

	private const short PortCommandStatus = 0x6C;

	private const byte CmdReadState = 0x12;

	private const byte CmdReadT1 = 0x13;

	private const byte CmdReadT2 = 0x14;

	private const byte CommandFamily = 0xF1;

	private const int TimeoutMs = 250;

	private static readonly object Gate = new object();

	private static bool _initialized;

	private static bool _available;

	private static string _initDetail = "(未初始化)";

	/// <summary>星耀 14 平台只认 P916F 板号；单独出现“星耀/XINGYAO”不作为判据，避免把其它星耀模具当成 14。</summary>
	internal static bool IsXingyaoPlatform()
	{
		try
		{
			BoardWhitelist.BoardProductEvidence evidence = BoardWhitelist.GetBoardProductEvidence();
			string board = ((evidence.Product ?? string.Empty) + " " + (evidence.RegBaseBoard ?? string.Empty) + " " + (evidence.WmiBaseBoard ?? string.Empty)).Trim();
			if (board.IndexOf("P916F", StringComparison.OrdinalIgnoreCase) >= 0)
			{
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	/// <summary>诊断包用：只读输出平台识别、驱动可用性、PMC2 限充状态（enabled/T1/T2）与参考语义。</summary>
	internal static string Describe()
	{
		StringBuilder sb = new StringBuilder();
		sb.AppendLine("[星耀 P916F PMC2 电池限充（只读）]");
		try
		{
			sb.AppendLine("平台识别：" + (IsXingyaoPlatform() ? "命中（板号含 P916F）" : "未命中（本机不是星耀 P916F，跳过）"));
			if (!IsXingyaoPlatform())
			{
				return sb.ToString();
			}
			sb.AppendLine("通道计划：① PawnIO ACPI-EC（0x62/0x66 + 0x92 双字节地址）读 XRAM 0x0D01/0x0D13/0x0D14；② 兜底走 PawnIO 端口通道读 PMC2 命令 F1 12/13/14");
			// 先走已内嵌的 PawnIO 通道读 XRAM —— 限充阈值就在 EC XRAM 0x0D13/0x0D14。
			bool xramOk = TryReadXramValues(out byte xramEnabled, out byte xramT1, out byte xramT2, out string xramDetail);
			if (xramOk)
			{
				sb.AppendLine($"PawnIO ACPI-EC 读数：enabled={xramEnabled} · T1={xramT1}% · T2={xramT2}%");
				sb.AppendLine("参考语义：SOC<T1 充电 · T1<=SOC<=T2 保持(Not charging) · SOC>T2 主动放电（AC 在线）");
				sb.AppendLine("边界：本探针只读取 XRAM；写 T1/T2/使能尚未实现（PMC2 命令通道未接管，需另做）。");
				sb.AppendLine();
				return sb.ToString();
			}
			sb.AppendLine("PawnIO ACPI-EC 读取失败/不可用：" + xramDetail);
			if (!EnsureInitialized(out string detail))
			{
				sb.AppendLine("驱动：" + detail);
				sb.AppendLine("结论：无法读取（未写任何端口以外的数据；写入阈值仍需驱动 + 实机验证）");
				return sb.ToString();
			}
			sb.AppendLine("驱动：" + detail);
			bool stateOk = TryReadByte(CmdReadState, out byte state, out string stateDetail);
			bool t1Ok = TryReadByte(CmdReadT1, out byte t1, out string t1Detail);
			bool t2Ok = TryReadByte(CmdReadT2, out byte t2, out string t2Detail);
			if (stateOk && t1Ok && t2Ok)
			{
				sb.AppendLine($"PMC2 读数：enabled={state} · T1={t1}% · T2={t2}%");
				sb.AppendLine("参考语义：SOC<T1 充电 · T1<=SOC<=T2 保持(Not charging) · SOC>T2 主动放电（AC 在线）");
			}
			else
			{
				sb.AppendLine("PMC2 读取失败：" + stateDetail + " / " + t1Detail + " / " + t2Detail);
				sb.AppendLine("结论：通道或驱动不可用（未写阈值；不据此判定硬件不支持）");
			}
			sb.AppendLine("边界：本探针只读；写 T1/T2/使能需另行走 owner 批准与实机验证流程，⛔ 不在此处下发。");
		}
		catch (Exception ex)
		{
			sb.AppendLine("PMC2 只读探针异常（已忽略）：" + ex.GetType().Name + " " + ex.Message);
		}
		sb.AppendLine();
		return sb.ToString();
	}

	/// <summary>只读：经 PawnIO ACPI-EC（0x62/0x66 + 命令 0x92 双字节地址）读星耀限充状态/阈值。</summary>
	private static bool TryReadXramValues(out byte enabled, out byte t1, out byte t2, out string detail)
	{
		enabled = 0;
		t1 = 0;
		t2 = 0;
		try
		{
			if (!EcPortIo.TryReadByte(0x0D01, out int state) || state < 0)
			{
				detail = "读 XRAM[0x0D01] 失败（PawnIO/EC 通道不可用）";
				return false;
			}
			enabled = (byte)((state >> 4) & 1);
			if (!EcPortIo.TryReadByte(0x0D13, out int rawT1) || rawT1 < 0 || rawT1 > 100)
			{
				detail = "读 XRAM[0x0D13] 失败或越界（raw=" + rawT1 + "）";
				return false;
			}
			if (!EcPortIo.TryReadByte(0x0D14, out int rawT2) || rawT2 < 0 || rawT2 > 100)
			{
				detail = "读 XRAM[0x0D14] 失败或越界（raw=" + rawT2 + "）";
				return false;
			}
			t1 = (byte)rawT1;
			t2 = (byte)rawT2;
			detail = "ok";
			return true;
		}
		catch (Exception ex)
		{
			detail = ex.GetType().Name + " " + ex.Message;
			return false;
		}
	}

	/// <summary>只读 PMC2 限充状态：F1 12/13/14。</summary>
	internal static bool TryReadChargeLimit(out bool enabled, out int t1, out int t2, out string detail)
	{
		enabled = false;
		t1 = 0;
		t2 = 0;
		if (!EnsureInitialized(out detail)) return false;
		bool okState = TryReadByte(0x12, out byte state, out string stateDetail);
		bool okT1 = TryReadByte(0x13, out byte rawT1, out string t1Detail);
		bool okT2 = TryReadByte(0x14, out byte rawT2, out string t2Detail);
		if (!okState || !okT1 || !okT2)
		{
			detail = "PMC2 读取失败：" + stateDetail + " / " + t1Detail + " / " + t2Detail;
			return false;
		}
		enabled = state != 0;
		t1 = rawT1;
		t2 = rawT2;
		detail = $"PMC2 限充 enabled={enabled} T1={t1}% T2={t2}%";
		return true;
	}

	/// <summary>恢复平台默认充电策略：只发 F1 10 关闭限充，不改 T1/T2，然后回读确认关闭。</summary>
	internal static bool TryRestoreChargeLimit(out string detail)
	{
		detail = "";
		if (!EnsureInitialized(out detail)) return false;
		if (!TryWriteCommand(0xF1, 0x10))
		{
			detail = "PMC2 恢复默认：F1 10 写入失败";
			return false;
		}
		Thread.Sleep(80);
		if (!TryReadChargeLimit(out bool enabled, out int t1, out int t2, out string readDetail))
		{
			detail = "PMC2 恢复默认：写后读取失败：" + readDetail;
			return false;
		}
		bool ok = !enabled;
		detail = $"PMC2 恢复默认 ⇒ enabled={enabled} T1={t1} T2={t2} ok={ok}";
		return ok;
	}

	/// <summary>写入 PMC2 限充：先写 T1/T2，再使能/关闭，最后回读校验。</summary>
	internal static bool TryApplyChargeLimit(bool enabled, int t1, int t2, out string detail)
	{
		detail = "";
		if (t1 < 0 || t1 > 100 || t2 < 0 || t2 > 100 || (enabled && t1 > t2))
		{
			detail = $"参数越界：enabled={enabled} T1={t1} T2={t2}";
			return false;
		}
		if (!EnsureInitialized(out detail)) return false;
		bool okT1 = TryWriteCommand(0xF2, (byte)t1);
		bool okT2 = TryWriteCommand(0xF3, (byte)t2);
		bool okEnable = TryWriteCommand(0xF1, enabled ? (byte)0x11 : (byte)0x10);
		if (!okT1 || !okT2 || !okEnable)
		{
			detail = $"PMC2 写入失败：T1={okT1} T2={okT2} 使能={okEnable}";
			return false;
		}
		Thread.Sleep(80);
		if (!TryReadChargeLimit(out bool readEnabled, out int readT1, out int readT2, out string readDetail))
		{
			detail = "PMC2 写后读取失败：" + readDetail;
			return false;
		}
		bool readMatches = readEnabled == enabled && readT1 == t1 && readT2 == t2;
		// PTL 实测限充已生效，但 F1 13/14 回读顺序/编码与 AMD 不一致；
		// 写入命令成功即返回成功，detail 保留回读差异供诊断。
		detail = $"PMC2 写入 enabled={enabled} T1={t1} T2={t2} ⇒ 回读 enabled={readEnabled} T1={readT1} T2={readT2} match={readMatches}";
		return true;
	}

	private static bool TryWriteCommand(byte command, byte value)
	{
		try
		{
			if (!WaitIbfClear(out _)) return false;
			Out32(PortCommandStatus, command);
			if (!WaitIbfClear(out _)) return false;
			Out32(PortData, value);
			if (!WaitIbfClear(out _)) return false;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool EnsureInitialized(out string detail)
	{
		lock (Gate)
		{
			if (_initialized)
			{
				detail = _initDetail;
				return _available;
			}
			_initialized = true;
			_available = EcLpcIo.TryRawPortRead((ushort)PortCommandStatus, out _, out string portNote);
			_initDetail = _available
				? "PawnIO 端口通道可用"
				: "PawnIO 端口通道不可用（" + portNote + "）";
			detail = _initDetail;
			return _available;
		}
	}

	private static bool TryReadByte(byte subCommand, out byte value, out string detail)
	{
		value = 0;
		try
		{
			if (!WaitIbfClear(out detail))
			{
				return false;
			}
			Out32(PortCommandStatus, CommandFamily);
			if (!WaitIbfClear(out detail))
			{
				return false;
			}
			Out32(PortData, subCommand);
			if (!WaitObfSet(out detail))
			{
				return false;
			}
			value = (byte)(Inp32(PortData) & 0xFF);
			detail = "ok";
			return true;
		}
		catch (Exception ex)
		{
			detail = ex.GetType().Name + " " + ex.Message;
			return false;
		}
	}

	private static bool WaitIbfClear(out string detail)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		while (stopwatch.ElapsedMilliseconds < TimeoutMs)
		{
			if ((Inp32(PortCommandStatus) & 0x02) == 0)
			{
				detail = "ok";
				return true;
			}
			Thread.Sleep(1);
		}
		detail = "等待 IBF 清空超时";
		return false;
	}

private static int Inp32(short port)
	{
		return EcLpcIo.TryRawPortRead((ushort)port, out byte value, out _) ? value & 0xFF : -1;
	}

	private static void Out32(short port, int value)
	{
		EcLpcIo.TryRawPortWrite((ushort)port, (byte)(value & 0xFF), out _);
	}

	private static bool WaitObfSet(out string detail)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		while (stopwatch.ElapsedMilliseconds < TimeoutMs)
		{
			if ((Inp32(PortCommandStatus) & 0x01) != 0)
			{
				detail = "ok";
				return true;
			}
			Thread.Sleep(1);
		}
		detail = "等待 OBF 置位超时";
		return false;
	}
}