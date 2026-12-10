using MechrevoLite.Hardware;

namespace L_Mechrevo.WpfP0.Services;

/// <summary>
/// 键盘灯「走 HID 单键帧流」还是「走后端固件/EC 通道」的判据。
/// <para>⚠️ 原先这段判断写在窗口里（<c>OriginalStyleWindow.IsHidKeyboard</c>），属于
/// UI 直连硬件；收口到服务层后窗口只做一次转发，判据只有这一处。</para>
/// <para>⭐ 判据顺序：EC 模式以实际探测为准 → 宝龙达/无界 APU/GCU 分区键盘一律非 HID →
/// HID 不可用或亮度未生效时回落 GCU 固件面板 → 其余按 HID 单键处理。</para>
/// </summary>
internal static class KeyboardChannelPolicy
{
    internal static bool IsHidKeyboard(MechrevoHw? hw)
    {
        try
        {
            bool perkeyForced = string.Equals(
                (MechrevoLite.AppConfig.GetString("kbd_kind_override") ?? "auto").Trim().ToLowerInvariant(),
                "perkey",
                StringComparison.Ordinal);

            if (GcuEcKeyboard.Active)
            {
                // EC 模式：以实际探测为准，不用注册表 KeyboardType / GCU 回退策略。
                if (GcuEcKeyboard.IsHid)
                {
                    return true;
                }
                // 纠偏显式指定单键 RGB 且 HID 控制器在线时，以实际设备为准。
                return perkeyForced && WpfBackend.rgb is { IsConnected: true };
            }
            if (hw == null
                || hw.UsesBaolongda
                || WpfBackend.MachineIsBaolongda
                || hw.WujieSmuApu
                || WpfBackend.MachineIsWujieSmuApu
                || (hw.Capabilities != null && KeyboardFirmwareEffects.IsGcuZoneKeyboardPath(hw.Capabilities.KeyboardType)))
            {
                return false;
            }
            // 用户纠偏优先：显式指定为单键 RGB 且控制器在线时，不再被后面的回落策略拦回。
            // 只认 perkey —— single/four 是固件分区键盘，不走 HID 单键帧流。
            if (perkeyForced && WpfBackend.rgb is { IsConnected: true })
            {
                return true;
            }
            if (WpfBackend.MachineIsNucUmiFamily)
            {
                // NUC/UMI：只有 HID 控制器在线才走 HID；否则是 EC 单区/无键盘。
                return WpfBackend.rgb?.IsConnected == true;
            }
            // 与原版 ShouldUseGcuKeyboardFallback 一致：HID 不可用/亮度未生效时回 GCU 固件面板。
            KeyboardRgb? rgb = WpfBackend.rgb;
            if (rgb != null
                && KeyboardLightPathPolicy.ShouldUseGcuKeyboardFallback(
                    rgb.ControllerAvailability,
                    rgb.IsConnected,
                    WpfBackend.Service != null && hw.IsConnected,
                    hidBrightnessTookEffect: true))
            {
                return false;
            }
            return true;
        }
        catch
        {
            // 能力读取异常 ⇒ 按「非 HID」处理，不伪造 HID 能力。
            return false;
        }
    }
}
