using System;

namespace MechrevoLite.Hardware;

/// <summary>
/// 同方机型 A 面 Logo 通道判定：先排除与键盘 PWM 共用寄存器的机型，再看固件能力位与项目码。
/// <para>0x7AB bit0 = 固件自报的 A-Logo 能力位；项目码 25/26 属同一系列，两者任一成立即认为有。</para>
/// <para>0x78C bit0 = 单色白键盘、0x766 bit2 = 单区键盘：这两类机型的 0x769-0x76B 接的是键盘 PWM，
/// 没有独立 A 面 Logo，写进去只会改到键盘灯，因此一律排除。</para>
/// </summary>
internal static class EcLogoCapability
{
    private const int ProjectIdAddress = 0x740;

    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(10);
    private static readonly object Gate = new();
    private static DateTime _checkedAt = DateTime.MinValue;
    private static bool _supported;
    private static string _detail = "未采集";

    /// <summary>本机是否有独立 A 面 EC Logo（10 秒缓存：界面线程会反复问）。</summary>
    internal static bool Supported
    {
        get { Resolve(); lock (Gate) { return _supported; } }
    }

    /// <summary>判定明细，写进声明来源与日志。</summary>
    internal static string Detail
    {
        get { Resolve(); lock (Gate) { return _detail; } }
    }

    internal static void Invalidate()
    {
        lock (Gate) { _checkedAt = DateTime.MinValue; }
    }

    private static void Resolve()
    {
        lock (Gate)
        {
            if (DateTime.UtcNow - _checkedAt < CacheFor)
            {
                return;
            }
            _checkedAt = DateTime.UtcNow;
            _supported = Evaluate(out _detail);
            Logger.WriteErrorIfChanged("ec-logo-capability", "[ec-logo] 通道判定：" + _detail);
        }
    }

    private static bool Evaluate(out string detail)
    {
        // 只在同方模具上判定：非同方模具的灯光是固定声明，不走这套能力位判断。
        if (!MachineIdentity.Collect().TongfangFamily)
        {
            detail = "非同方模具 ⇒ 跳过判定（按声明固定）";
            return false;
        }

        // 地址与写入侧共用：声明表可覆盖 0x7AB/0x78C，判定不能各留一份常量。
        int modeIndexAddress = EcLogoLight.ModeIndexAddress;
        int whiteAddress = EcLogoLight.BacklightWhiteAddress;

        if (!AcpiDriverEc.TryReadByte(whiteAddress, out byte white)
            || !AcpiDriverEc.TryReadByte(modeIndexAddress, out byte mode))
        {
            detail = "0x78C/0x7AB 读不到 ⇒ 不表态";
            return false;
        }

        if ((white & 0x01) != 0)
        {
            detail = "0x78C bit0=1（单色白键盘共用通道）⇒ 无独立 A 面 Logo";
            return false;
        }

        if (NucKeyboardLighting.IsSingleZone())
        {
            detail = "0x766 bit2=1（单区键盘共用通道）⇒ 无独立 A 面 Logo";
            return false;
        }

        // 只读事实优先：项目码不受本程序写入影响。
        if (AcpiDriverEc.TryReadByte(ProjectIdAddress, out byte project) && (project == 25 || project == 26))
        {
            detail = "项目码=" + project + " ⇒ 有";
            return true;
        }

        // 0x7AB bit0 是使能位，我们点亮时就会置 1：本进程写过之后它不再算能力证据。
        if (!EcLogoLight.OwnWriteDone && (mode & 0x01) != 0)
        {
            detail = "0x7AB bit0=1（写入前读到的使能态）⇒ 有";
            return true;
        }

        detail = "0x7AB bit0=0 且项目码不在 25/26 ⇒ 无";
        return false;
    }
}
