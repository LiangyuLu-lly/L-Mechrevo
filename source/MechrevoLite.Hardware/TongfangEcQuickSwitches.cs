using System;
using System.Threading;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace MechrevoLite.Hardware;

// 机型适配参考：OpenRevo (https://github.com/faintonce/open-revo, GPL-3.0)。

/// <summary>
/// 同方 EC 通用快捷开关位：Fn 锁、摄像头、Win 键锁、关机 USB 给电、来电自启、强冷。
/// <para>这套地址表同方机器和 NUC/UMI 是同一套（不是 NUC 独有），区别只在「这块 EC 是不是同方那一支」。</para>
/// <para>宝龙达那支 EC 地址表不同，同一位不是同一个功能 ⇒ 走各自的厂商通道或声明为 none。</para>
/// </summary>
internal static class TongfangEcQuickSwitches
{
    // 地址默认值就是同方 EC 那套；机型声明里给了地址（quickSwitch 通道的 params）就用声明表的值。
    private static int FnLockAddress => DeclarationRuntime.RegisterAddress("quickSwitch", "fnLock", 1870);      // 0x74E bit4
    private static int CameraCutoffAddress => DeclarationRuntime.RegisterAddress("quickSwitch", "camera", 1831); // 0x727 bit3
    private static int WinKeyStatusAddress => DeclarationRuntime.RegisterAddress("quickSwitch", "winkey", 1896); // 0x768 bit0
    private static int TriggerAddress => DeclarationRuntime.RegisterAddress("quickSwitch", "trigger", 1895);     // 0x767 bit0
    private static int AcRecoveryAddress => DeclarationRuntime.RegisterAddress("quickSwitch", "acRecovery", 1830); // 0x726 bit3
    private static int CopilotAddress => DeclarationRuntime.RegisterAddress("quickSwitch", "copilot", 1832);     // 0x728 bit2
    private static int FanBoostAddress => DeclarationRuntime.RegisterAddress("quickSwitch", "fanBoost", 1873);   // 0x751

    private const int FnLockBit = 0x10;
    private const int CameraCutoffBit = 0x08;
    private const int WinKeyBit = 0x01;
    private const int UsbChargeLevelBit = 0x10;   // 0x767 bit4 关机 USB 给电（常驻电平）
    private const int AcRecoveryBit = 0x08;
    private const int CopilotBit = 0x04;
    private const int FanBoostBit = 0x40;

    /// <summary>诊断用：这个开关实际走哪条通道、哪个地址（同方 EC 的那套位）。</summary>
    internal static string DescribeChannel(string key)
    {
        return key switch
        {
            "fnkey" => "同方 EC 0x" + FnLockAddress.ToString("X") + " bit4",
            "winkey" => "同方 EC 0x" + WinKeyStatusAddress.ToString("X") + " bit0",
            "camera" => "同方 EC 0x" + CameraCutoffAddress.ToString("X") + " bit3",
            "usb" => "同方 EC 0x" + TriggerAddress.ToString("X") + " bit4",
            "acrecovery" => "同方 EC 0x" + AcRecoveryAddress.ToString("X") + " bit3",
            "fanboost" => "同方 EC 0x" + FanBoostAddress.ToString("X") + " bit6",
            _ => "同方 EC（未登记位）",
        };
    }

    /// <summary>声明表指定「关机 USB 给电」走本地 EC 通道（未声明 ⇒ 沿用原有通道）。</summary>
    internal static bool UsesEcUsbCharge => DeclarationRuntime.Flag("usbCharge", "ec");

    /// <summary>
    /// 关机 USB 给电的判据状态：这一位重启就丢，所以「想不想开」只能由软件记忆（持久化配置）回答；
    /// EC 里的 bit4 只是这次开机会话里有没有真的落下，用来确认和回读，不能当唯一来源。
    /// </summary>
    internal static bool TryGetUsbChargeMemory(out bool on)
    {
        on = AppConfig.Get("usb_charge", 0) != 0;
        return true;
    }

    /// <summary>读回 bit4 电平（确认用）；读不到返回 false。</summary>
    internal static bool TryReadUsbCharging(out bool on)
    {
        on = false;
        if (!EcTriggerByte.TryRead(out byte value))
        {
            return false;
        }
        on = (value & UsbChargeLevelBit) != 0;
        return true;
    }

    /// <summary>
    /// 开机按保存的配置把关机 USB 给电重下发一次。
    /// 这一位是常驻电平、开机后会被清掉，不重下发就会「上次设的开、这次开机就没了」。
    /// 同方与 NUC/UMI 都走这一位；GCU 在管这条设置的机型交给 GCU，这里不动。
    /// </summary>
    internal static bool ApplyPersistedUsbCharge(MechrevoHw hw)
    {
        if (!string.IsNullOrWhiteSpace(GcuIdentity.Variant))
        {
            return false;
        }
        if (AppConfig.Get("usb_charge", 0) == 0)
        {
            // 保存的是关：不动硬件，避免把固件自己的默认值改掉。
            return false;
        }
        bool ok = TrySetUsbChargingLevel(true, out bool confirmed);
        if (confirmed)
        {
            hw.QuickSwitches["usb"] = true;
        }
        Logger.WriteLine($"[usb] 开机重下发关机 USB 给电 ⇒ 写={ok} 确认={confirmed}");
        return confirmed;
    }

    /// <summary>
    /// 电平写 bit4：写目标值后回读确认，状态可以直接读出来。
    /// 写这一位有可能被固件顺带清掉来电自启（1830 bit3），按写前的值恢复。
    /// </summary>
    internal static bool TrySetUsbChargingLevel(bool on, out bool confirmed)
    {
        confirmed = false;
        if (!Allowed("usbCharge"))
        {
            return false;
        }
        bool acBefore = TryRead(AcRecoveryAddress, out int acOld) && (acOld & AcRecoveryBit) != 0;
        // 走统一入口，只改 bit4，键盘灯锁存/风扇表/彩虹位原样保留。
        bool ok = on
            ? EcTriggerByte.TryApply(UsbChargeLevelBit, 0, ownUsbPulse: true)
            : EcTriggerByte.TryApply(0, UsbChargeLevelBit, ownUsbPulse: true);
        if (!ok)
        {
            return false;
        }
        if (TryRead(AcRecoveryAddress, out int acAfter) && (acAfter & AcRecoveryBit) == 0 && acBefore)
        {
            TryWrite(AcRecoveryAddress, acAfter | AcRecoveryBit);
        }
        if (EcTriggerByte.TryRead(out byte after))
        {
            confirmed = ((after & UsbChargeLevelBit) != 0) == on;
            return confirmed;
        }
        return false;
    }

    internal static bool TryReadFnLock(out bool on)
    {
        on = false;
        if (!TryRead(FnLockAddress, out int current))
        {
            return false;
        }
        on = (current & FnLockBit) != 0;
        return true;
    }

    internal static bool TrySetFnLock(bool on, out bool confirmed)
    {
        confirmed = false;
        if (!Allowed("fnkey"))
        {
            return false;
        }
        if (DeclarationRuntime.FeatureBlocked("quickSwitch", "ec"))
        {
            return false;
        }
        if (!TryRead(FnLockAddress, out int current))
        {
            return false;
        }
        int target = on ? (current | FnLockBit) : (current & ~FnLockBit);
        if (!TryWrite(FnLockAddress, target))
        {
            return false;
        }
        confirmed = TryRead(FnLockAddress, out int after) && ((after & FnLockBit) != 0) == on;
        if (confirmed)
        {
            // 这一位重启会被固件清掉，用户想开/想关只能软件记忆。
            AppConfig.Set("fn_lock", on ? 1 : 0);
        }
        return confirmed;
    }

    /// <summary>Fn 锁的持久意图（EC 里那一位重启就丢，这里才是真相）。</summary>
    internal static bool TryGetFnLockMemory(out bool on)
    {
        on = AppConfig.Get("fn_lock", 0) != 0;
        return true;
    }

    /// <summary>
    /// 开机按保存的配置把 Fn 锁重下发一次；保存的是关就完全不动硬件，避免改掉固件默认值。
    /// </summary>
    internal static bool ApplyPersistedFnLock(MechrevoHw hw)
    {
        if (AppConfig.Get("fn_lock", 0) == 0)
        {
            return false;
        }
        if (!TrySetFnLock(on: true, out bool confirmed))
        {
            return false;
        }
        if (confirmed)
        {
            hw.QuickSwitches["fnkey"] = true;
        }
        Logger.WriteLine($"[fnkey] 开机重下发 Fn 锁 ⇒ 确认={confirmed}");
        return confirmed;
    }

    /// <summary>on=true 表示摄像头启用；EC bit3=1 表示物理断电。</summary>
    internal static bool TrySetCamera(bool on, out bool confirmed)
    {
        confirmed = false;
        if (!Allowed("camera"))
        {
            return false;
        }
        if (!TryRead(CameraCutoffAddress, out int current))
        {
            return false;
        }
        int target = on ? (current & ~CameraCutoffBit) : (current | CameraCutoffBit);
        if (!TryWrite(CameraCutoffAddress, target))
        {
            return false;
        }
        confirmed = TryRead(CameraCutoffAddress, out int after) && ((after & CameraCutoffBit) == 0) == on;
        return confirmed;
    }

    internal static bool TryReadWinKeyLock(out bool on)
    {
        on = false;
        if (!TryRead(WinKeyStatusAddress, out int status))
        {
            return false;
        }
        on = (status & WinKeyBit) != 0;
        return true;
    }

    internal static bool TrySetWinKeyLock(bool on, out bool confirmed)
    {
        confirmed = false;
        if (!Allowed("winkey"))
        {
            return false;
        }
        if (DeclarationRuntime.FeatureBlocked("quickSwitch", "ec"))
        {
            return false;
        }
        if (!TryRead(WinKeyStatusAddress, out int status))
        {
            return false;
        }
        if (((status & WinKeyBit) != 0) == on)
        {
            confirmed = true;
            return true;
        }
        // bit0 是快捷开关的翻转位：走统一入口，只改这一位，其余位原样保留。
        if (!EcTriggerByte.TryApply(EcTriggerByte.QuickSwitchLatch, 0, ownQuickSwitch: true))
        {
            return false;
        }
        // 触发位写入成功即视为已下发；状态位可能滞后，不再阻塞 600ms 等待。
        confirmed = TryRead(WinKeyStatusAddress, out int now) && ((now & WinKeyBit) != 0) == on;
        return true;
    }

    internal static bool TrySetTouchpad(bool on, out bool confirmed)
    {
        confirmed = false;
        // ① 合成 Win+Ctrl+F24（由 Windows 的 Precision Touchpad 状态机执行开关）→ ② Windows 设置同款 API。
        // ⛔ 触摸板开关不写 EC：0x7A6 bit3 不是开关位（开机就是 0x29，触摸板照样能用），
        // 读改写它会改掉固件刚写好的位，Fn 组合会被判成别的功能（实测表现为麦克风静音）。
        bool known = ReadPtpRegistry(out bool ptpNow);
        if (known && ptpNow == on)
        {
            confirmed = true;
            Logger.WriteLine($"[touchpad] 已是目标状态 PTP={on} · 不下发");
            return true;
        }
        if (known)
        {
            SendTouchpadHotkey();
            for (int waited = 80; waited <= 800; waited += 80)
            {
                Thread.Sleep(80);
                if (ReadPtpRegistry(out bool ptpAfter) && ptpAfter == on)
                {
                    confirmed = true;
                    Logger.WriteLine($"[touchpad] Win+Ctrl+F24 ⇒ PTP={on}（{waited}ms）· 不写 EC");
                    return true;
                }
            }
            Logger.WriteLine("[touchpad] Win+Ctrl+F24 未生效（PTP 未翻转）⇒ 退回 Windows 设置 API");
        }
        WritePtpRegistry(on);
        bool systemOk = TrySystemTouchpad(on, out string systemDetail);
        if (systemOk)
        {
            confirmed = ReadPtpRegistry(out bool ptpOn) ? ptpOn == on : true;
            Logger.WriteLine($"[touchpad] Windows API PTP={confirmed}（{systemDetail}）· 不写 EC");
            return confirmed;
        }
        // ⛔ 不再写 EC 兜底：触摸板没有 EC 开关位，写下去只会串掉固件位。
        Logger.WriteError($"[touchpad] 两路都不可用（{systemDetail}）· 不写 EC，放弃本次下发");
        return false;
    }

    /// <summary>
    /// 合成 <c>Win + Ctrl + F24</c>。
    /// <para>官方控制台 <c>DeviceSwitchItem.TriggerTouchpad()</c> 就是发这个组合（同方机器通用），
    /// 触摸板开关由 Windows 处理，结果会写回 <c>PTP Status\Enabled</c>，我们据此回读确认。</para>
    /// <para>⚠️ 只调 Windows 公开 API，⛔ 不碰 EC、⛔ 不碰厂商寄存器。</para>
    /// </summary>
    private static void SendTouchpadHotkey()
    {
        const byte VkLWin = 0x5B;
        const byte VkLCtrl = 0xA2;
        const byte VkF24 = 0x87;
        const uint KeyUp = 0x0002;
        keybd_event(VkLWin, 0, 0, UIntPtr.Zero);
        keybd_event(VkLCtrl, 0, 0, UIntPtr.Zero);
        keybd_event(VkF24, 0, 0, UIntPtr.Zero);
        keybd_event(VkF24, 0, KeyUp, UIntPtr.Zero);
        keybd_event(VkLCtrl, 0, KeyUp, UIntPtr.Zero);
        keybd_event(VkLWin, 0, KeyUp, UIntPtr.Zero);
    }

    [DllImport("user32.dll", SetLastError = false)]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

    internal static bool TrySetAcRecovery(bool on, out bool confirmed)
    {
        confirmed = false;
        if (!Allowed("acRecovery"))
        {
            return false;
        }
        if (DeclarationRuntime.FeatureBlocked("acRecovery", "ec"))
        {
            return false;
        }
        if (!TryRead(AcRecoveryAddress, out int current))
        {
            return false;
        }
        int target = on ? (current | AcRecoveryBit) : (current & ~AcRecoveryBit);
        if (!TryWrite(AcRecoveryAddress, target))
        {
            return false;
        }
        confirmed = TryRead(AcRecoveryAddress, out int after) && ((after & AcRecoveryBit) != 0) == on;
        if (confirmed)
        {
            RememberAcRecovery(on);
        }
        return confirmed;
    }

    /// <summary>来电自启的持久意图（这一位开机后被固件清掉，以软件记忆为准）。</summary>
    internal static bool TryGetAcRecoveryMemory(out bool on)
    {
        on = AppConfig.Get("ac_recovery", 0) != 0;
        return true;
    }

    private static void RememberAcRecovery(bool on)
    {
        AppConfig.Set("ac_recovery", on ? 1 : 0);
        AppConfig.Flush();
    }

    /// <summary>
    /// 开机按记忆把来电自启重下发一次：读当前字节 → 只改 bit3 → 写回 → 回读确认。
    /// 与关机 USB 给电同一套路（那一位也是开机就没了，只能靠软件记忆）。
    /// </summary>
    internal static bool ApplyPersistedAcRecovery(MechrevoHw hw)
    {
        // 与 USB 给电 / Fn 锁同一套路：只有记忆是「开」才碰硬件，没记忆过的机器一行都不写。
        if (!Allowed("acRecovery") || DeclarationRuntime.FeatureBlocked("acRecovery", "ec"))
        {
            return false;
        }
        TryGetAcRecoveryMemory(out bool want);
        if (!want)
        {
            return false;
        }
        if (!TryRead(AcRecoveryAddress, out int current))
        {
            Logger.WriteLine($"[acrecovery] 开机重下发：跳过（EC 0x{AcRecoveryAddress:X} 读不到）");
            return false;
        }
        int target = current | AcRecoveryBit;
        if (target == current)
        {
            hw.QuickSwitches["acrecovery"] = true;
            Logger.WriteLine($"[acrecovery] 开机重下发：EC 已是开(0x{current:X2}) ⇒ 不写");
            return true;
        }
        bool written = TryWrite(AcRecoveryAddress, target);
        bool confirmed = written && TryRead(AcRecoveryAddress, out int after) && (after & AcRecoveryBit) != 0;
        if (confirmed)
        {
            hw.QuickSwitches["acrecovery"] = true;
        }
        Logger.WriteLine($"[acrecovery] 开机重下发：0x{current:X2}⇒0x{target:X2} · 写={written} 确认={confirmed}");
        return confirmed;
    }

    /// <summary>Copilot 键锁：读改写 0x728 bit2，只动这一位。</summary>
    internal static bool TrySetCopilot(bool on, out bool confirmed)
    {
        confirmed = false;
        if (!TryRead(CopilotAddress, out int current))
        {
            return false;
        }
        int target = on ? (current | CopilotBit) : (current & ~CopilotBit);
        if (!TryWrite(CopilotAddress, target))
        {
            return false;
        }
        confirmed = TryRead(CopilotAddress, out int after) && ((after & CopilotBit) != 0) == on;
        return confirmed;
    }

    internal static bool TrySetFanBoost(bool on, out bool confirmed)
    {
        confirmed = false;
        if (!Allowed("fanBoost"))
        {
            return false;
        }
        // 声明 blocked=1 的机型没有独立强冷位（0x751 那一位是档位字节），必须整条拒绝，否则会顺手改档位。
        if (DeclarationRuntime.Flag("fanBoost", "blocked"))
        {
            Logger.WriteErrorIfChanged("fan-boost-blocked", "[fan-boost] 该机型没有独立强冷位，拒绝写入（未碰 0x751）");
            return false;
        }
        if (DeclarationRuntime.FeatureBlocked("fanBoost", "ec", "gcu"))
        {
            return false;
        }
        // NUC/UMI 30 官方 SetEcFanBoost：开写 0x40，关写 0x00；
        // 保留同字节其它位，避免踩到 Q-Key/其它 clamp 状态。
        if (!TryRead(FanBoostAddress, out int current))
        {
            return false;
        }
        int target = on ? (current | 0x40) : (current & ~0x40);
        if (!TryWrite(FanBoostAddress, target))
        {
            return false;
        }
        confirmed = TryRead(FanBoostAddress, out int after) && ((after & 0x40) != 0) == on;
        return confirmed;
    }

    private const string SystemTouchpadTool = @"C:\Windows\System32\SystemSettingsAdminFlows.exe";

    private static bool TrySystemTouchpad(bool on, out string detail)
    {
        detail = "";
        try
        {
            if (!File.Exists(SystemTouchpadTool))
            {
                detail = "SystemSettingsAdminFlows 不存在";
                return false;
            }
            ProcessStartInfo psi = new(SystemTouchpadTool, "EnableTouchpad " + (on ? "1" : "0"))
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using (Process? process = Process.Start(psi))
            {
                if (process == null)
                {
                    detail = "启动失败";
                    return false;
                }
                process.WaitForExit(2000);
            }
            if (on)
            {
                // 从设备管理器 PnP 禁用状态恢复；只做 enable，不做 disable（禁用由 Windows 输入子系统负责）。
                foreach (string deviceId in new[] { @"HID\UNIW0001&Col01", @"HID\UNIW0001&Col02" })
                {
                    ProcessStartInfo pnputil = new("pnputil", "/enable-device /deviceid \"" + deviceId + "\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using Process? p = Process.Start(pnputil);
                    p?.WaitForExit(1500);
                }
            }
            detail = "已调用 Windows EnableTouchpad";
            return true;
        }
        catch (Exception ex)
        {
            detail = ex.GetType().Name;
            return false;
        }
    }

    private static void WritePtpRegistry(bool on)
    {
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status", writable: true);
            key?.SetValue("Enabled", on ? 1 : 0, Microsoft.Win32.RegistryValueKind.DWord);
        }
        catch
        {
        }
    }

    private static bool ReadPtpRegistry(out bool on)
    {
        on = true;
        try
        {
            using Microsoft.Win32.RegistryKey? key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status");
            object? value = key?.GetValue("Enabled");
            if (value is int i)
            {
                on = i != 0;
                return true;
            }
        }
        catch
        {
        }
        return false;
    }

    internal static bool TryReadFanBoostFromDriver(out bool on) => TryReadDriverBit(FanBoostAddress, FanBoostBit, out on);

    internal static bool TryReadCopilotFromDriver(out bool on) => TryReadDriverBit(CopilotAddress, CopilotBit, out on);

    internal static bool TryReadAcRecoveryFromDriver(out bool on) => TryReadDriverBit(AcRecoveryAddress, AcRecoveryBit, out on);

    private static bool TryReadDriverBit(int address, int mask, out bool on)
    {
        bool read = AcpiDriverEc.TryReadByte(address, out byte value);
        on = read && (value & mask) != 0;
        return read;
    }

    internal static void Sync(MechrevoHw hw)
    {
        if (TryRead(FnLockAddress, out int fn))
        {
            hw.QuickSwitches["fnkey"] = (fn & FnLockBit) != 0;
        }
        if (CameraPnpControl.TryGetEnabled(out bool cameraEnabled, out _))
        {
            hw.QuickSwitches["webcam"] = cameraEnabled;
        }
        else if (TryRead(CameraCutoffAddress, out int cam))
        {
            hw.QuickSwitches["webcam"] = (cam & CameraCutoffBit) == 0;
        }
        if (TryRead(WinKeyStatusAddress, out int win))
        {
            hw.QuickSwitches["winkey"] = (win & WinKeyBit) != 0;
        }
        // 触摸板状态：本机有厂商通道（功能号 12）时以它为准（见 BaolongdaStateSnapshot），
        // 否则只认 Windows PTP；0x7A6 bit3 不是触摸板开关位（见 TrySetTouchpad 注释）。
        if (!hw.UsesBaolongda && ReadPtpRegistry(out bool ptpEnabled))
        {
            hw.QuickSwitches["touchpad"] = ptpEnabled;
        }
        if (TryRead(AcRecoveryAddress, out int ac))
        {
            hw.QuickSwitches["acrecovery"] = (ac & AcRecoveryBit) != 0;
        }
        if (TryRead(FanBoostAddress, out int fb))
        {
            hw.QuickSwitches["fanboost"] = (fb & FanBoostBit) != 0;
        }
        // USB 供电没有常驻状态位，只能回读上次成功下发的持久化值。
        hw.QuickSwitches["usb"] = AppConfig.Get("usb_charge", 0) != 0;
    }

    private static bool TryRead(int address, out int value)
    {
        if (AcpiDriverEc.TryReadByte(address, out byte b))
        {
            value = b;
            return true;
        }
        if (EcPortIo.TryReadByteStable(address, out int legacy, out _))
        {
            value = legacy;
            return true;
        }
        value = -1;
        return false;
    }

    /// <summary>这个开关在本机是否允许写：声明为 none 或未适配机型一律不允许。</summary>
    private static bool Allowed(string feature)
    {
        // 未适配机型：EC 位一律不写（摄像头有 Windows PnP 主通道，入口照旧可用）。
        if (DeclarationRuntime.ConservativeMode)
        {
            Logger.WriteLineIfChanged("quick-conservative-" + feature,
                "[quick] 未适配机型 ⇒ 不写同方 EC 位（" + feature + "）");
            return false;
        }
        if (DeclarationRuntime.FeatureBlocked(feature, "ec", "gcu", "wmi-mailbox", "mqtt"))
        {
            Logger.WriteLineIfChanged("quick-allowed-" + feature,
                "[quick] " + feature + " 声明为不可用 ⇒ 拒绝执行（同方 EC 位未写）");
            return false;
        }
        return true;
    }

    private static bool TryWrite(int address, int value)
    {
        // 这支模具的 EC 地址表与同方不同：同一个地址不是同一个功能 ⇒ 一律不写（读写都不落位）。
        if (MechrevoLite.Hardware.T14Mold.IsMold(out string _))
        {
            Logger.WriteLineIfChanged("t14-quickswitch-write-blocked",
                "[quick] 该机型 EC 地址表与同方不同 ⇒ 拒绝写 0x" + address.ToString("X"));
            return false;
        }
        return AcpiDriverEc.TryWriteByte(address, value) || EcPortIo.TryWriteByte(address, value);
    }
}
