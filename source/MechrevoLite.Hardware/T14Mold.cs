using System;
using Microsoft.Win32;

namespace MechrevoLite.Hardware;

/// <summary>
/// T14 模具的只读判据。
/// <para>这支模具不止一个品牌在用（板号/型号字样各不相同），但 BIOS 由同一套命名给出
/// （<c>T140*</c> / <c>T141*</c>）—— 所以板号/型号认不出来时，BIOS 还能兜一层。</para>
/// <para>只读：读注册表 <c>BIOSVersion</c> 与既有的板号取证，不写任何寄存器、不加锁。</para>
/// </summary>
internal static class T14Mold
{
	private static readonly object BiosLock = new object();

	private static string _bios;
	private static string _biosSource;

	/// <summary>BIOS 版本（注册表只读，进程内缓存一次）；读不到返回空串。</summary>
	internal static string Bios(out string source)
	{
		lock (BiosLock)
		{
			if (_bios == null)
			{
				string value = string.Empty;
				string from = "unknown";
				try
				{
					using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
					if (key?.GetValue("BIOSVersion") is string text && text.Trim().Length > 0)
					{
						value = text.Trim();
						from = "reg.BIOSVersion";
					}
				}
				catch
				{
				}
				_bios = value;
				_biosSource = from;
			}
			source = _biosSource ?? "unknown";
			return _bios;
		}
	}

	/// <summary>BIOS 前缀是不是这支模具（T140 / T141）。</summary>
	internal static bool MatchesBios(out string note)
	{
		string bios = Bios(out string source);
		if (bios.Length == 0)
		{
			note = "BIOS 版本读不到（" + source + "）";
			return false;
		}
		if (bios.StartsWith("T140", StringComparison.OrdinalIgnoreCase)
			|| bios.StartsWith("T141", StringComparison.OrdinalIgnoreCase))
		{
			note = "BIOS「" + bios + "」属于 T14 模具（来源=" + source + "）";
			return true;
		}
		note = "BIOS「" + bios + "」不是 T140/T141（来源=" + source + "）";
		return false;
	}

	/// <summary>
	/// 综合判定（运行期用）：按 板号(注册表) → 板号(WMI) → 系统型号(注册表) → 系统型号(WMI) 逐个试，
	/// 都不命中再看 BIOS 前缀；<paramref name="note" /> 给出最终依据。
	/// </summary>
	internal static bool IsMold(out string note)
	{
		BoardWhitelist.BoardProductEvidence e = BoardWhitelist.GetBoardProductEvidence();
		string[] values = new string[4] { e.RegBaseBoard, e.WmiBaseBoard, e.RegSystemProduct, e.WmiModel };
		string[] sources = new string[4] { "reg.BaseBoardProduct", "wmi.BaseBoard.Product", "reg.SystemProductName", "wmi.ComputerSystem.Model" };
		note = "四个来源都没有 T14 特征";
		for (int i = 0; i < values.Length; i++)
		{
			string v = values[i] ?? string.Empty;
			if (BoardWhitelist.MatchesT14(v))
			{
				note = "「" + v + "」命中 T14 模具（来源=" + sources[i] + "）";
				return true;
			}
			if (v.Length > 0)
			{
				note = "「" + v + "」（来源=" + sources[i] + "）不是 T14 模具";
			}
		}
		// 这支模具不止一个品牌在用，板号/型号字样认不出来时用 BIOS 兜底。
		if (MatchesBios(out string biosNote))
		{
			note = biosNote;
			return true;
		}
		note = "板号/型号四个来源都没有 T14 特征；" + biosNote;
		return false;
	}

	/// <summary>综合判定：板号 / 型号字样命中，或 BIOS 前缀命中。</summary>
	internal static bool IsMold(string board, string model, out string note)
	{
		if (BoardWhitelist.MatchesT14(board))
		{
			note = "板号「" + board + "」命中 T14 模具";
			return true;
		}
		if (BoardWhitelist.MatchesT14(model))
		{
			note = "型号「" + model + "」命中 T14 模具";
			return true;
		}
		return MatchesBios(out note);
	}
}
