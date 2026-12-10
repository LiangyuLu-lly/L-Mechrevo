using System;
using MechrevoLite;
using MechrevoLite.Hardware;
using MechrevoLite.Properties;

namespace L_Mechrevo.WpfP0.Services;

/// <summary>灯光效果目录（通道效果表 / 颜色数 / 可见 HID 效果），与旧 UI 同序同文案。</summary>
internal static class LightingCatalog
{
    internal static readonly (string Effect, string Name)[] LightbarEffects =
    {
        ("Single", Strings.EffectSingle),
        ("Breathing", Strings.EffectBreathing),
        ("Wave", Strings.EffectWave),
        ("Impact", Strings.EffectImpact),
        ("Raindrop", Strings.EffectMeteor)
    };

    internal static readonly (string Effect, string Name)[] LogoEffects =
    {
        ("Single", Strings.EffectSingle),
        ("Breathing", Strings.EffectBreathing),
        ("Mix", Strings.EffectMix)
    };

    internal static readonly (string Effect, string Name)[] LogoEffectsGen40 =
    {
        ("Single", Strings.EffectSingle),
        ("ColorMarquee", Strings.EffectRainbow),
        ("Breathing", Strings.EffectBreathing),
        ("Wave", Strings.EffectWave),
        ("Impact", Strings.EffectImpact),
        ("Raindrop", Strings.EffectMeteor)
    };

    /// <summary>EC 通道的 Logo 效果表：只有固定色 / 7 色呼吸 / 硬件彩虹能被寄存器表达。</summary>
    internal static readonly (string Effect, string Name)[] LogoEffectsEc =
    {
        ("Single", Strings.EffectSingle),
        ("Breathing", Strings.EffectBreathing),
        ("Rainbow", Strings.EffectRainbow)
    };

    internal static readonly (string Effect, string Name)[] HingeEffects =
    {
        ("Single", Strings.EffectSingle),
        ("Breathing", Strings.EffectBreathing),
        ("Wave", Strings.EffectWave),
        ("Impact", Strings.EffectImpact),
        ("Raindrop", Strings.EffectMeteor)
    };

    internal static readonly (string Effect, string Name)[] SyncEffects =
    {
        ("Single", Strings.EffectSingle),
        ("Breathing", Strings.EffectBreathing),
        ("Wave", Strings.EffectWave),
        ("Dawn", Strings.LightEffectDawn)
    };

    internal static readonly (int Mode, string Name)[] HidEffects =
    {
        (1, Strings.EffectFlowRainbow),
        (9, Strings.EffectStatic),
        (0, Strings.EffectBreathing),
        (2, Strings.EffectBlink),
        (3, Strings.EffectReactive),
        (4, Strings.EffectRainbowWheel),
        (5, Strings.EffectLightning),
        (6, Strings.EffectFlame),
        (7, Strings.EffectRaindrop),
        (8, Strings.EffectMatrix)
    };

    internal static readonly (int Mode, string Name)[] HidSingleZoneEffects =
    {
        (9, Strings.EffectStatic),
        (0, Strings.EffectBreathing)
    };

    internal static int LightEffectColorMode(string effect)
    {
        if (effect == "Single" || effect == "Raindrop")
        {
            return 1;
        }
        if (effect == "Mix")
        {
            return 1;
        }
        if (effect == "Rainbow")
        {
            return 7;
        }
        if (effect == "Breathing" || effect == "Impact" || effect == "ColorMarquee")
        {
            return 7;
        }
        return 0;
    }

    /// <summary>
    /// 当前机型的 Logo 效果表：按**灯光形态**选，不再按 GPU 代际。
    /// <para>字母形（USB lettering）⇒ 6 项（单色/彩虹/呼吸/波浪/冲击/星雨）；
    /// 图标形 ⇒ 原有的 3 项（单色/呼吸/混合）。</para>
    /// <para>形态判不出来（没有 7001 设备）时回退到旧判据，行为与改前一致。</para>
    /// </summary>
    internal static (string Effect, string Name)[] CurrentLogoEffects()
    {
        MechrevoHw? hw = WpfBackend.Hw;
        if (WpfBackend.LogoLightOnEcChannel)
        {
            // 走 EC 时不按形态给 6 项：EC 写别的效果名和写固定色是同一组寄存器值，
            // 列表里留着这些项，换效果看上去就是没反应。
            return LogoEffectsEc;
        }
        MechrevoLite.Hardware.LogoLightKind kind = MechrevoLite.Hardware.LogoLightDetector.Detect(hw);
        if (kind == MechrevoLite.Hardware.LogoLightKind.Lettering)
        {
            return LogoEffectsGen40;
        }
        if (kind == MechrevoLite.Hardware.LogoLightKind.Icon)
        {
            return LogoEffects;
        }
        // 旧判据（仅形态未知时使用）：40 系与 30 系同方机型曾按官方控制台给 6 项。
        bool gen40;
        if (hw != null)
        {
            gen40 = !hw.UsesBaolongda && (hw.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen40
                || hw.DgpuGeneration == MechrevoLite.Gpu.DgpuGenerationKind.Gen30);
        }
        else
        {
            gen40 = !BaolongdaBackend.IsBaolongdaModelWhitelisted(out _)
                && string.Equals(AppConfig.GetString("dgpu_generation", null), "Gen40", StringComparison.OrdinalIgnoreCase);
        }
        return gen40 ? LogoEffectsGen40 : LogoEffects;
    }

    internal static (int Mode, string Name)[] VisibleHidEffects(int keyboardType)
    {
        return KeyboardFirmwareEffects.IsSingleZoneRgb(keyboardType) ? HidSingleZoneEffects : HidEffects;
    }

    internal static readonly (string Label, int Mins, int IdleSeconds)[] LightingCloseTimerOptions =
    {
        (Strings.Off, 0, 0),
        (Strings.IdleOff10Sec, 0, 10),
        (Strings.IdleOff15Sec, 0, 15),
        (Strings.IdleOff20Sec, 0, 20),
        (Strings.IdleOff30Sec, 0, 30),
        (Strings.IdleOff45Sec, 0, 45),
        (Strings.IdleOff1Min, 1, 60),
        (Strings.IdleOff2Min, 2, 120),
        (Strings.IdleOff5Min, 5, 300),
        (Strings.IdleOff10Min, 10, 600),
        (Strings.IdleOff15Min, 15, 900),
        (Strings.IdleOff20Min, 20, 1200),
        (Strings.IdleOff30Min, 30, 1800),
        (Strings.IdleOff45Min, 45, 2700),
        (Strings.IdleOff1Hour, 60, 3600),
        (Strings.IdleOff2Hour, 120, 7200),
        (Strings.IdleOff3Hour, 180, 10800)
    };

    internal static readonly (string Label, int Seconds)[] KeyboardAutoOffOptions =
    {
        (Strings.Off, 0),
        (Strings.IdleOff10Sec, 10),
        (Strings.IdleOff15Sec, 15),
        (Strings.IdleOff20Sec, 20),
        (Strings.IdleOff30Sec, 30),
        (Strings.IdleOff45Sec, 45),
        (Strings.IdleOff1Min, 60),
        (Strings.IdleOff2Min, 120),
        (Strings.IdleOff5Min, 300),
        (Strings.IdleOff10Min, 600),
        (Strings.IdleOff15Min, 900),
        (Strings.IdleOff20Min, 1200),
        (Strings.IdleOff30Min, 1800),
        (Strings.IdleOff45Min, 2700),
        (Strings.IdleOff1Hour, 3600),
        (Strings.IdleOff2Hour, 7200),
        (Strings.IdleOff3Hour, 10800)
    };
}
