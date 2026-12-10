using System;
using System.Runtime.InteropServices;

namespace MechrevoLite.Hardware;

/// <summary>
/// 2026-10-22（无界白键盘 · EC 直控）：白色背光键盘在 EC 的 H2RAM 0x78C 上。
/// <para>实测（Fn 亮度键循环 0x01 → 0x21 → 0x41 → 0x01，视觉为“关/暗/亮”）：</para>
/// <list type="bullet">
/// <item>bit5~7 = 亮度档：<c>0=关、1=暗、2=亮</c>（只有两档亮度）；</item>
/// <item>bit4 = 写入时置 1 的“亮度更新”标记（写完由固件自清）；</item>
/// <item>低 5 位保留（bit0 常为 1）。</item>
/// </list>
/// <para>⚠️ 只走 <c>\\.\ACPIDriver</c>（H2RAM 0x700~0x7FF），读-改-写保留其它位；不碰别的寄存器。</para>
/// <para>⚠️ 仅当机型是「无界 + GCU 不报键盘通道（solution=UNKNOWN）」时才由上层调用。</para>
/// </summary>
internal static class EcKeyboardLight
{
	/// <summary>键盘背光寄存器（H2RAM）。</summary>
	internal const int Register = 0x78C;

	private const uint IoctlEcRead = 2621482120u;

	private const uint IoctlEcWrite = 2621482124u;

	private const string DevicePath = "\\\\.\\ACPIDriver";

	/// <summary>bit1 = 电源禁用：1=关、0=开。关灯只置这一位，其它位保留。</summary>
	private const byte PowerDisableBit = 0x02;

	/// <summary>bit0 = 灯使能：开灯时必须置 1。</summary>
	private const byte EnableBit = 0x01;

	/// <summary>bit4 = 软件接管位：不置这一位时，固件忽略外部写进来的亮度/开关。</summary>
	private const byte SoftwareTakeoverBit = 0x10;

	/// <summary>亮度在 bit5~6：1=暗（0x20）、2=亮（0x40）。</summary>
	private const int BrightnessShift = 5;

	/// <summary>触发字节：写完 0x78C 后必须给它一个 0x20 脉冲，固件才真正刷新背光。</summary>
	private const int TriggerRegister = 0x767;

	private const byte TriggerPulse = 0x20;

	/// <summary>模式/灯效索引寄存器（部分机型用它承载背光档位）。</summary>
	private const int ModeIndexRegister = 0x7AB;

	internal const int MaxBrightnessLevel = 2;

	/// <summary>对外暴露的亮度档数（白光键盘两档）。</summary>
	internal static int DeclaredLevels => MaxBrightnessLevel;

	/// <summary>声明表要求隐藏亮度调节时返回 true（该机型亮度写不动）。</summary>
	internal static bool BrightnessHidden => DeclarationRuntime.Flag("keyboardBacklight", "hideBrightness");

	/// <summary>机型可能同时出白光键盘与单区 RGB 两个版本：白光只是「可能」，运行时再看 0x766 bit2。</summary>
	/// <para>bit2=1 是本机有单区键盘能力 ⇒ 走单区通道，不能因为声明了白光就按两档白光键盘处理。</para>
	/// <para>不拿 0x78C 的白光位当判据：灯灭时那一位本来就是 0，会在打开界面时反复切换模式。</para>
	private static long _singleZoneCheckedTicks;

	private static bool _singleZoneCached;

	/// <summary>0x766 bit2（单区键盘能力位）带 5 秒缓存：界面线程会反复问，不能每次都碰 EC。</summary>
	private static bool SingleZoneCached()
	{
		long now = Environment.TickCount64;
		if (now - _singleZoneCheckedTicks < 5000)
		{
			return _singleZoneCached;
		}

		_singleZoneCached = NucKeyboardLighting.IsSingleZone();
		_singleZoneCheckedTicks = now;
		return _singleZoneCached;
	}

	/// <summary>白光键盘：声明 whiteOnly 且本机没有单区键盘能力。</summary>
	/// <summary>设置里的键盘灯类型纠偏（auto/white/single/four/perkey），auto = 不干预自动判断。</summary>
	internal static string ForcedKindName
	{
		get
		{
			try
			{
				return (MechrevoLite.AppConfig.GetString("kbd_kind_override") ?? "auto").Trim().ToLowerInvariant();
			}
			catch
			{
				return "auto";
			}
		}
	}

	/// <summary>纠偏选了具体类型时以它为准，否则按声明 + 0x766 bit2 判。</summary>
	internal static bool IsWhiteOnly
	{
		get
		{
			string forced = ForcedKindName;
			if (forced == "white")
			{
				return true;
			}

			if (forced is "single" or "four" or "perkey")
			{
				return false;
			}

			return DeclarationRuntime.Flag("keyboardBacklight", "whiteOnly") && !SingleZoneCached();
		}
	}

	/// <summary>厂商信箱驱动的白光键盘（只有亮度档，没有颜色/灯效/速度）。</summary>
	internal static bool IsWmiWhite => DeclarationRuntime.Flag("keyboardBacklight", "wmiWhite");

	/// <summary>声明表给的亮度档数（声明没写就返回 0，由调用方决定兜底）。</summary>
	internal static int DeclaredLevelsFromManifest
	{
		get
		{
			string text = (DeclarationRuntime.Param("keyboardBacklight", "levels") ?? string.Empty).Trim();
			return int.TryParse(text, out int levels) && levels > 0 ? levels : 0;
		}
	}

	/// <summary>写入后是否给触发字节发脉冲（声明 latch=0 表示该机型不发）。</summary>
	internal static bool LatchEnabled => !string.Equals(
		(DeclarationRuntime.Param("keyboardBacklight", "latch") ?? "").Trim(), "0", StringComparison.Ordinal);

	/// <summary>亮度键由固件自己写 EC（声明 hotkey=0）：软件只读档位显示，不再回写。</summary>
	internal static bool HotkeyByFirmware => string.Equals(
		(DeclarationRuntime.Param("keyboardBacklight", "hotkey") ?? "").Trim(), "0", StringComparison.Ordinal);

	private static readonly object Gate = new object();

	[DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
	private static extern nint CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool CloseHandle(nint handle);

	[DllImport("kernel32.dll", SetLastError = true)]
	private static extern bool DeviceIoControl(nint handle, uint code, nint inBuffer, int inSize, nint outBuffer, int outSize, out int returned, nint overlapped);

	/// <summary>通道是否可用（能按读写方式打开 \\.\ACPIDriver）。只读探测，不写寄存器。</summary>
	internal static bool IsChannelAvailable()
	{
		try
		{
			nint handle = CreateFile(DevicePath, 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
			if (handle == new IntPtr(-1))
			{
				return false;
			}
			CloseHandle(handle);
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool _whiteBitLogged;

	/// <summary>把 0x78C 的读数记一次，供区分白光/单区机型用；⛔ 不参与任何判定。</summary>
	private static void LogWhiteBitOnce()
	{
		if (_whiteBitLogged)
		{
			return;
		}
		int value = ReadRegister();
		if (value < 0)
		{
			return;
		}
		_whiteBitLogged = true;
		Logger.WriteErrorIfChanged("kbd-white-bit", "[kbd-white] 0x78C=0x" + value.ToString("X2")
			+ "（bit0=" + (((value & 0x01) != 0) ? "1" : "0") + " · bit4=" + (((value & 0x10) != 0) ? "1" : "0") + "）");
	}

	private static bool _triggerCleared;

	/// <summary>
	/// 触发字节（0x767）上如果还留着 bit5，固件会认为这次提交没被消化，之后新写入不再驱动灯。
	/// 每进程只清一次：清掉后软件写入才能重新生效。
	/// </summary>
	private static void ClearStrayTriggerOnce(nint handle)
	{
		if (_triggerCleared)
		{
			return;
		}
		_triggerCleared = true;
		int current = Read(handle, TriggerRegister);
		if (current < 0 || (current & TriggerPulse) == 0)
		{
			return;
		}
		bool ok = Write(handle, TriggerRegister, (byte)(current & ~TriggerPulse));
		Logger.WriteError("[kbd-ec] 0x767 残留 bit5（0x" + current.ToString("X2") + "）⇒ "
			+ (ok ? "已清除，软件写入恢复" : "清除失败"));
	}

	/// <summary>只读当前寄存器值；读不到返回 -1。</summary>
	internal static int ReadRegister()
	{
		lock (Gate)
		{
			nint handle = CreateFile(DevicePath, 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
			if (handle == new IntPtr(-1))
			{
				return -1;
			}
			try
			{
				return Read(handle, Register);
			}
			finally
			{
				CloseHandle(handle);
			}
		}
	}

	/// <summary>读当前状态（开/关 + 亮度档 0~2）。</summary>
	internal static bool TryGet(out bool on, out int brightnessLevel)
	{
		on = false;
		brightnessLevel = -1;
		int value = ReadRegister();
		if (value < 0)
		{
			return false;
		}
		brightnessLevel = (value >> BrightnessShift) & 0x07;
		// bit1=1 表示电源禁用；亮度位不能单独当开关。
		on = (value & PowerDisableBit) == 0 && brightnessLevel > 0;
		return true;
	}

	/// <summary>开/关灯：关=亮度码 0；开=恢复到上次亮度（原来是关则用最亮档）。</summary>
	internal static bool TrySetPower(bool on)
	{
		return TryApply(on, null);
	}

	/// <summary>设亮度档：0=关、1=暗、2=亮（实测只有两档亮度）。</summary>
	internal static bool TrySetBrightness(int level0to2)
	{
		if (level0to2 < 0 || level0to2 > MaxBrightnessLevel)
		{
			return false;
		}
		return TryApply(level0to2 > 0, level0to2);
	}

	/// <summary>同时设开/关与亮度（读-改-写）；只改 bit4~7。</summary>
	internal static bool TryApply(bool? on, int? brightnessLevel0to2)
	{
		if (brightnessLevel0to2.HasValue && (brightnessLevel0to2.Value < 0 || brightnessLevel0to2.Value > MaxBrightnessLevel))
		{
			return false;
		}
		// 白光键盘下发开关：默认放行（开机重放即靠这条）；写 1 可整条暂停，用于判定功能行错位是否和这条写入有关。
		// AppConfig 的 wujie_skip_white_light=0 可立刻恢复下发。
		if (IsWhiteOnly && MechrevoLite.AppConfig.Get("wujie_skip_white_light", 0) != 0)
		{
			Logger.WriteErrorIfChanged("kbd-ec-skip-white",
			"[kbd-ec] 白光键盘：调试开关已跳过 0x78C 下发（wujie_skip_white_light=0 恢复）");
			return true;
		}
		LogWhiteBitOnce();
		lock (Gate)
		{
			nint handle = CreateFile(DevicePath, 3221225472u, 3u, IntPtr.Zero, 3u, 0u, IntPtr.Zero);
			if (handle == new IntPtr(-1))
			{
				Logger.WriteError("[kbd-ec] 键盘背光：\\\\.\\ACPIDriver 打不开（UWACPIDriver 未装/未运行或权限不足）");
				return false;
			}
			try
			{
				ClearStrayTriggerOnce(handle);
				int before = Read(handle, Register);
				if (before < 0)
				{
					Logger.WriteError("[kbd-ec] 键盘背光：读 0x78C 失败（EC 通道不通）");
					return false;
				}
				int currentLevel = (before >> BrightnessShift) & 0x03;
				int targetLevel = currentLevel;
				if (on.HasValue)
				{
					if (on.Value)
					{
						targetLevel = (currentLevel > 0) ? currentLevel : MaxBrightnessLevel;
					}
					else
					{
						targetLevel = 0;
					}
				}
				if (brightnessLevel0to2.HasValue)
				{
					targetLevel = brightnessLevel0to2.Value;
				}
				if (targetLevel > MaxBrightnessLevel)
				{
					targetLevel = MaxBrightnessLevel;
				}
		// 低 4 位作基底并清 bit1；开灯 = 基底 + bit4 提交位 + 档位位，关灯 = 基底只置 bit1；⛔ 不写触发字节。
				// 机型声明 `keyboardBacklight.params.scheme` = "pf"：
				// 亮度 = 档位位（从 bit5 起）+ bit4 提交位，电源只动 bit1，bit0 及其它低位保持原样。
				// 只写档位位不置 bit4，固件不会把新档位应用到灯上（回读一致但灯不变）。
				string declaredScheme = (DeclarationRuntime.Param("keyboardBacklight", "scheme") ?? "").Trim().ToLowerInvariant();
				if (declaredScheme == "pf")
				{
					bool pfWantOn = targetLevel > 0;
					// 位运算同原厂控制台：置提交位、清档位位、再写档位。
					// 关灯不置 bit1：本机固件自己关灯写 0x01（只清档位位），保持一条写法。
					int pfValue = ((before | SoftwareTakeoverBit) & 0x1F & ~PowerDisableBit)
						| ((targetLevel & 0x03) << BrightnessShift);
					bool pfWritten = Write(handle, Register, (byte)pfValue);
					if (LatchEnabled)
					{
						PulseTrigger(handle);
					}
					System.Threading.Thread.Sleep(10);
					int pfAfter = Read(handle, Register);
					int pfLevel = (pfAfter < 0) ? (-1) : ((pfAfter >> BrightnessShift) & 0x03);
					bool pfPowerOn = pfAfter >= 0 && (pfAfter & PowerDisableBit) == 0;
					bool pfOk = pfWritten && (pfWantOn ? (pfLevel == targetLevel && pfPowerOn) : !pfPowerOn);
					Logger.WriteError("[kbd-ec] 键盘背光：0x78C 0x" + before.ToString("X2") + " -> 0x" + pfValue.ToString("X2")
						+ "（" + DescribeLevel(targetLevel) + " · pf）"
						+ " ⇒ " + (pfOk ? "回读一致" : ("未确认（写=" + (pfWritten ? "成功" : "失败") + " · 回读档=" + (pfLevel < 0 ? "读不到" : pfLevel.ToString()) + "）")));
					if (targetLevel == 0)
					{
						NucKeyboardLighting.StopCarousel();
					}
					return pfOk;
				}
				// 位域写法：bit4 提交位、档位在 bit5~7（1→0x20、2→0x40），⛔ 不写触发字节。
				int value = (targetLevel > 0)
					? ((before & ~PowerDisableBit & ~0xE0) | SoftwareTakeoverBit | ((targetLevel & 0x07) << BrightnessShift))
					: (before | PowerDisableBit);
				bool written = Write(handle, Register, (byte)value);
				System.Threading.Thread.Sleep(10);
				int after = Read(handle, Register);
				int afterLevel = (after < 0) ? (-1) : ((after >> BrightnessShift) & 0x03);
				bool afterPowerOn = after >= 0 && (after & PowerDisableBit) == 0;
				bool wantPowerOn = targetLevel > 0;
				// 开灯要“档位对得上 + 电源未禁”；关灯只看“电源禁用位是否置上”，亮度位保留不算失败。
				bool ok = written && (wantPowerOn ? (afterLevel == targetLevel && afterPowerOn) : !afterPowerOn);
				Logger.WriteError("[kbd-ec] 键盘背光：0x78C 0x" + before.ToString("X2") + " -> 0x" + value.ToString("X2")
					+ "（" + DescribeLevel(targetLevel) + "）"
					+ " ⇒ " + (ok ? "回读一致" : ("未确认（写=" + (written ? "成功" : "失败") + " · 回读档=" + (afterLevel < 0 ? "读不到" : afterLevel.ToString()) + "）")));
				if (targetLevel == 0 && ok)
				{
					// 关灯成功 ⇒ 让 EC 单区轮播停下，否则软件循环会继续写 RGB/锁存把灯点回来。
					NucKeyboardLighting.StopCarousel();
				}
				return ok;
			}
			finally
			{
				CloseHandle(handle);
			}
		}
	}

	/// <summary>给触发字节一个 0x20 脉冲（写一次即由固件自清）。</summary>
	private static void PulseTrigger(nint handle)
	{
		int current = Read(handle, TriggerRegister);
		if (current < 0)
		{
			return;
		}
		int target = current | TriggerPulse;
		bool written = Write(handle, TriggerRegister, (byte)target);
		// 固件清这一位很慢（实测 0.17~0.65 秒），只看 10ms 会把正常接收误判成被拒，
		// 所以先看 10ms，再看 300ms，仍没清才说没被吃掉。
		System.Threading.Thread.Sleep(10);
		int after = Read(handle, TriggerRegister);
		if (after >= 0 && (after & TriggerPulse) != 0)
		{
			System.Threading.Thread.Sleep(300);
			after = Read(handle, TriggerRegister);
		}
		Logger.WriteError("[kbd-ec] 0x767 脉冲 0x" + current.ToString("X2") + " -> 0x" + target.ToString("X2")
			+ " 写入=" + written + " · 回读=" + (after < 0 ? "读不到" : "0x" + after.ToString("X2"))
			+ (after >= 0 && (after & TriggerPulse) == 0 ? "（固件已清 · 已接收）" : "（bit5 未清 · 未被吃掉）"));
	}

	private static string DescribeLevel(int level)
	{
		return level switch
		{
			0 => "关",
			1 => "暗",
			2 => "亮",
			_ => level.ToString()
		};
	}

	private static int Read(nint handle, int address)
	{
		nint inBuf = Marshal.AllocHGlobal(4);
		nint outBuf = Marshal.AllocHGlobal(16);
		try
		{
			Marshal.WriteInt32(inBuf, 0, address);
			int returned;
			return (DeviceIoControl(handle, IoctlEcRead, inBuf, 4, outBuf, 16, out returned, IntPtr.Zero) && returned > 0) ? Marshal.ReadByte(outBuf) : (-1);
		}
		finally
		{
			Marshal.FreeHGlobal(inBuf);
			Marshal.FreeHGlobal(outBuf);
		}
	}

	private static bool Write(nint handle, int address, byte value)
	{
		nint inBuf = Marshal.AllocHGlobal(8);
		nint outBuf = Marshal.AllocHGlobal(16);
		try
		{
			Marshal.WriteInt32(inBuf, 0, address);
			Marshal.WriteByte(inBuf, 4, value);
			int returned;
			return DeviceIoControl(handle, IoctlEcWrite, inBuf, 5, outBuf, 16, out returned, IntPtr.Zero);
		}
		finally
		{
			Marshal.FreeHGlobal(inBuf);
			Marshal.FreeHGlobal(outBuf);
		}
	}
}
