using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace MechrevoLite.Hardware;

/// <summary>
/// 同方 ITE 灯带 / 铰链 / Logo 的本地 HID 通道。
/// EC 模式（GCU 离线）下不经过 GCUService，直接按设备报文下发。
/// 报文长度固定 9 字节（report id 0 + 8 字节负载）。
/// </summary>
internal static class IteLightingLocal
{
    private const ushort IteVid = 0x048D;
    private const ushort LightbarPid = 0x7001;
    private const ushort HingePid = 0x7000;
    private const ushort LightbarUsage = 2;

    private const byte ControlLightbar = 34;
    private const byte ControlHinge = 33;
    private const byte ControlLogo = 35;
    private const byte BlankLightbar = 2;
    private const byte BlankHinge = 1;
    private const byte BlankLogo = 3;

    private static readonly byte[] SpeedMap = { 10, 7, 5, 3, 1 };
    private static readonly byte[] BrightnessMap = { 0, 25, 50, 75, 100 };
    private static readonly object Gate = new();
    private static bool? _hasLightbar;
    private static bool? _hasHinge;
    private static bool? _hasUsbLogo;

    internal static bool HasUsbLightbar => HasUsbDevice(LightbarPid, LightbarUsage);
    internal static bool HasUsbLogo
    {
        get
        {
            lock (Gate)
            {
                return _hasUsbLogo ??= HasUsbLightbar || HasUsbDevice(HingePid, 0);
            }
        }
    }
    internal static bool HasLightbar => _hasLightbar ??= HasUsbLightbar || EcDirectLightbarSupported;
    internal static bool HasHinge => _hasHinge ??= HasUsbDevice(HingePid, 0);

    /// <summary>
    /// 独立 Logo 通道的证据：能力字节里有 Logo 位，或存在 7000 设备（Logo 控制口与它共用）。
    /// <para>灯带 7001 本身不算证据——灯带在而 Logo 不在的机型很常见。</para>
    /// </summary>
    internal static bool HasLogoChannel => IteCapabilityProbe.Current?.AnyLogo == true || HasHinge;

    /// <summary>
    /// 用户对 Logo 通道的显式指定：0 = 按证据（默认），1 = 强制 USB 通道，2 = 强制 A 面 EC 直写。
    /// <para>没装官方控制台、注册表也没有值的机型，判定只能是「不知道」，此时由用户指定。</para>
    /// </summary>
    internal static int LogoChannelOverride => AppConfig.Get("logo_channel", 0);

    /// <summary>读取已缓存的 USB Logo 证据；未采集过返回 false，不触发 HID 枚举。</summary>
    internal static bool TryGetUsbLogoCached(out bool value)
    {
        bool? cached = _hasUsbLogo;
        value = cached == true;
        return cached.HasValue;
    }

    /// <summary>读取已缓存的灯带证据；未采集过返回 false，不触发 HID/EC 访问。</summary>
    internal static bool TryGetLightbarCached(out bool value)
    {
        bool? cached = _hasLightbar;
        value = cached == true;
        return cached.HasValue;
    }

    /// <summary>重新枚举 USB Logo 设备并写入缓存。</summary>
    internal static bool RefreshFromHid()
    {
        bool value = HasUsbLightbar || HasUsbDevice(HingePid, 0);
        lock (Gate)
        {
            _hasUsbLogo = value;
        }
        return value;
    }

    /// <summary>启动时把灯带 / Logo / 铰链证据缓存填满一次，之后门控只读缓存。</summary>
    internal static void PrimeCaches()
    {
        try
        {
            _ = HasLightbar;
            _ = HasUsbLogo;
            _ = HasHinge;
            _ = ReadCapabilityByte();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[ite] 灯光证据预采集失败：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private static readonly object CapGate = new();
    private static byte? _capability;
    private static bool _capabilityProbed;

    /// <summary>
    /// ITE 7001 的能力字节：写 [0,0xA2,...] 再读回 byte[2]，决定灯带 / 铰链 / Logo 是否具备。
    /// 没有 7001 设备或读写失败返回 null；进程内只查一次。
    /// </summary>
    internal static byte? ReadCapabilityByte()
    {
        lock (CapGate)
        {
            if (_capabilityProbed)
            {
                return _capability;
            }
            _capabilityProbed = true;
            try
            {
                using HidDeviceWin? device = FindDevice(LightbarPid, LightbarUsage);
                if (device == null || !device.Open())
                {
                    _capability = null;
                    return null;
                }
                if (!device.SetFeature(new byte[] { 0, 0xA2, 0, 0, 0, 0, 0, 0, 0 }))
                {
                    _capability = null;
                    return null;
                }
                System.Threading.Thread.Sleep(1);
                byte[] buffer = new byte[9];
                _capability = device.GetFeature(buffer) ? buffer[2] : (byte?)null;
                if (_capability != null)
                {
                    Logger.WriteLine("[ite] 能力字节回读：0x" + _capability.Value.ToString("X2"));
                }
                return _capability;
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[ite] 能力字节读取失败：" + ex.GetType().Name + " " + ex.Message);
                _capability = null;
                return null;
            }
        }
    }

    internal static void ResetCapabilityCache()
    {
        lock (CapGate)
        {
            _capability = null;
            _capabilityProbed = false;
        }
    }

    /// <summary>无 USB 灯带时，按 OpenRevo 回退到主板 EC 灯带（支持位 1893 bit6 / 1934 bit4）。</summary>
    internal static bool EcDirectLightbarSupported
    {
        get
        {
            try
            {
                bool byte1 = AcpiDriverEc.TryReadByte(1893, out byte support1) && (support1 & 0x40) != 0;
                bool byte3 = AcpiDriverEc.TryReadByte(1934, out byte support3) && (support3 & 0x10) != 0;
                return byte1 || byte3;
            }
            catch
            {
                return false;
            }
        }
    }

    internal static void Invalidate()
    {
        lock (Gate)
        {
            _hasLightbar = null;
            _hasHinge = null;
            _hasUsbLogo = null;
        }
        IteCapabilityProbe.Invalidate();
    }

    /// <summary>灯带：topic = HidLightbar/Ctrl。</summary>
    internal static bool TryApplyLightbar(string effect, bool on, int brightness, int speed, int colorArgb, out string detail)
    {
        if (HasUsbDevice(LightbarPid, LightbarUsage))
        {
            return TryApply(LightbarPid, LightbarUsage, ControlLightbar, BlankLightbar, effect, on, brightness, speed, colorArgb, out detail);
        }
        if (EcDirectLightbarSupported)
        {
            detail = "EC direct lightbar effect=" + effect + " light=" + brightness;
            return UmiLightbar.SetEffect(effect, Color.FromArgb(colorArgb), brightness);
        }
        detail = "无 USB 7001/EC 灯带";
        return false;
    }

    /// <summary>铰链：topic = HidLightbar_Hinge/Ctrl。</summary>
    internal static bool TryApplyHinge(string effect, bool on, int brightness, int speed, int colorArgb, out string detail)
        => TryApply(HingePid, 0, ControlHinge, BlankHinge, effect, on, brightness, speed, colorArgb, out detail);

    /// <summary>Logo：USB 7001 的 lettering 通道；没有 7001 时回退 7000。</summary>
    /// <param name="save">固件保存位：0 = 只进内存（默认），1 = 写进固件，退出软件后仍保持。</param>
    internal static bool TryApplyLogo(string effect, bool on, int brightness, int speed, int colorArgb, out string detail, int save = 0)
    {
        if (HasUsbDevice(LightbarPid, LightbarUsage))
        {
            return TryApply(LightbarPid, LightbarUsage, ControlLogo, BlankLogo,
                effect, on, brightness, speed, colorArgb, out detail, save);
        }
        if (HasUsbDevice(HingePid, 0))
        {
            return TryApply(HingePid, 0, ControlLogo, BlankLogo,
                effect, on, brightness, speed, colorArgb, out detail, save);
        }
        detail = "无 USB 7001/7000 Logo 通道";
        return false;
    }

    private static bool TryApply(ushort pid, ushort usage, byte control, byte blank,
        string effect, bool on, int brightness, int speed, int colorArgb, out string detail, int save = 0)
    {
        detail = "";
        int effectId = MapEffect(effect);
        int light = Math.Clamp(brightness, 0, 4);
        int speedIndex = Math.Clamp(speed, 0, 4);
        // 字母形 Logo 的效果号与灯带/铰链不同，只对 Logo 通道套用这套映射。
        bool lettering = control == ControlLogo;
        byte mappedEffect = MapActualEffect(effectId, lettering);
        // 圈选：硬件自己循环出色的效果不写色包（写色包会把循环停掉）。
        bool circular = lettering
            ? effectId == 20 || mappedEffect is 3 or 4 or 9
            : effectId == 20 || mappedEffect is 3 or 4 or 14;
        try
        {
            using HidDeviceWin? dev = FindDevice(pid, usage);
            if (dev == null)
            {
                detail = "未找到 ITE 设备 PID=0x" + pid.ToString("X4");
                return false;
            }
            if (!dev.Open())
            {
                detail = "ITE 设备打不开（PID=0x" + pid.ToString("X4") + "，可能被占用）";
                return false;
            }
            if (!on || light <= 0)
            {
                byte[] off = { 0, 8, control, 255, 1, 50, 0, 0, 0 };
                bool offOk = dev.SetFeature(off);
                detail = "OFF ⇒ " + (offOk ? "OK" : "FAIL");
                Logger.WriteError("[ite-light] " + detail);
                return offOk;
            }

            byte lightValue = BrightnessMap[light];
            byte speedValue = SpeedMap[speedIndex];
            Color color = Color.FromArgb(colorArgb);
            int r = color.R, g = color.G, b = color.B;
            if (pid == HingePid)
            {
                // 7000 铰链先唤醒 MCU。
                dev.SetFeature(new byte[] { 0, 8, 1, 0, 0, 0, 0, 0, 0 });
            }
            if (!circular)
            {
                byte[] colorPacket = { 0, 20, blank, 1, (byte)r, (byte)g, (byte)b, 0, 0 };
                dev.SetFeature(colorPacket);
                System.Threading.Thread.Sleep(15);
            }
            // 第 8 字节是方向位（字母形 Logo 固定 1），第 9 字节是固件保存位：默认 0 只进内存。
            byte[] packet =
            {
                0, 8, control, mappedEffect, speedValue, lightValue,
                circular ? (byte)8 : (byte)1,
                lettering ? (byte)1 : (byte)(mappedEffect == 3 ? 1 : 0),
                (byte)Math.Clamp(save, 0, 1)
            };
            bool ok = dev.SetFeature(packet);
            if (mappedEffect == 1)
            {
                System.Threading.Thread.Sleep(100);
                dev.SetFeature(packet);
            }
            detail = "effect=" + effect + "/" + mappedEffect + " light=" + lightValue
                + " speed=" + speedValue + " circular=" + circular + " ⇒ " + (ok ? "OK" : "FAIL");
            Logger.WriteError("[ite-light] " + detail);
            return ok;
        }
        catch (Exception ex)
        {
            detail = ex.GetType().Name + " " + ex.Message;
            return false;
        }
    }

    private static bool HasUsbDevice(ushort pid, ushort usage)
    {
        using HidDeviceWin? device = FindDevice(pid, usage);
        return device != null;
    }

    private static HidDeviceWin? FindDevice(ushort pid, ushort usage)
    {
        try
        {
            foreach (HidDeviceWin device in HidDeviceWin.Enumerate(IteVid))
            {
                if (device.ProductID != pid || (usage != 0 && device.Usage != usage))
                {
                    device.Dispose();
                    continue;
                }
                return device;
            }
        }
        catch
        {
        }
        return null;
    }

    private static int MapEffect(string effect)
    {
        return effect switch
        {
            "Single" => 1,
            "Breathing" => 2,
            "Wave" => 3,
            "Impact" => 4,
            "Meteor" or "Raindrop" => 10,
            "ColorMarquee" or "Marquee" => 9,
            "Rainbow" => 20,
            _ => 1
        };
    }

    private static byte MapActualEffect(int effect, bool lettering)
    {
        if (!lettering)
        {
            return effect switch
            {
                20 => 2,
                13 or 4 => 4,
                12 or 6 => 6,
                10 => 6,
                9 => 3,
                14 => 3,
                _ => (byte)Math.Clamp(effect, 0, 255)
            };
        }
        return effect switch
        {
            20 => 2,
            13 or 4 => 4,
            12 or 10 or 6 => 6,
            9 => 9,
            _ => (byte)Math.Clamp(effect, 0, 255)
        };
    }
}
