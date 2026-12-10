using System;
using System.Threading.Tasks;
using MechrevoLite;
using MechrevoLite.Contracts;
using MechrevoLite.Hardware;
using MechrevoLite.Hardware.Architecture;
using L_Mechrevo.WpfP0.Resources;

namespace L_Mechrevo.WpfP0.Services;

/// <summary>
/// 开机灯光重放：把本机**磁盘上记得的**「效果 + 开关 + 亮度」重新下发一次。
/// <para>⭐ 固件重启会把自己的默认灯效盖回来（与用户上次的选择无关）⇒ 只能由本机记住并重放。</para>
/// <para>⛔ 用户从未在本机保存过灯光（磁盘无标记/无 .cfg）⇒ 什么都不下发，硬件状态可能来自官方控制台。</para>
/// <para>⭐ 跳过规则（本机 2026-11-19 要求）：能力位**自动判定不支持**的通道、以及用户在设置里**强制隐藏**的通道，
/// 既不记忆也不重放 —— 否则会给不存在的灯带/Logo 发帧，或者把用户故意藏起来的通道又点亮。</para>
/// </summary>
internal static class LightingStartupRestore
{
    private const string KeyboardTopic = "Keyboard/Ctrl";
    private const string LightbarTopic = "HidLightbar/Ctrl";
    private const string LogoTopic = "HidLightbar_Logo/Ctrl";
    private const string HingeTopic = "HidLightbar_Hinge/Ctrl";
    private const string SyncTopic = "HidLightbar_Sync/Ctrl";

    /// <summary>设置页里「灯带 / Logo」行的显示方式键（auto/show/hide）。</summary>
    internal const string StripUiKey = "light_strip_ui";
    internal const string LogoUiKey = "light_logo_ui";

    internal static async Task RunOnceAsync(MechrevoHw? hw)
    {
        try
        {
            if (hw == null)
            {
                Logger.WriteLine("[light-restore] 后端未就绪 ⇒ 跳过灯光重放");
                return;
            }
            if (!LightingSettingsStore.HasPersistedLightingIntent())
            {
                Logger.WriteLine("[light-restore] 磁盘上没有本机灯光设置 ⇒ 不覆盖固件状态");
                return;
            }
            if (WpfBackend.IsLightingTemporarilySuspended)
            {
                Logger.WriteLine("[light-restore] 灯光临时挂起中 ⇒ 本次不重放");
                return;
            }
            if (IsLightOffOnBatteryNow())
            {
                // 实测反馈：离电自动关灯之后再重启，灯应该保持熄灭（插电/唤醒由电源事件恢复）。
                Logger.WriteError("[light-restore] 离电自动关灯生效中 ⇒ 本次不点亮（保持熄灭）");
                return;
            }
            bool hidKeyboard = KeyboardChannelPolicy.IsHidKeyboard(hw);
            if (hidKeyboard)
            {
                // 设备一就绪就重放，不再固定干等 5 秒：每 200ms 试一次连接，最多 5 秒兜底。
                for (int attempt = 0; attempt < 25; attempt++)
                {
                    if (WpfBackend.TryEnsureHidKeyboardReady())
                    {
                        break;
                    }
                    await Task.Delay(200).ConfigureAwait(false);
                }
            }
            else
            {
                // EC 单区只需等灯控初始化。
                await Task.Delay(3000).ConfigureAwait(false);
            }
            await RestoreKeyboardAsync(hw).ConfigureAwait(false);
            await RestoreChannelAsync(hw, LightbarTopic, FeatureId.Lightbar, StripUiKey, WpfStrings.LightChannelLightbar).ConfigureAwait(false);
            await RestoreChannelAsync(hw, LogoTopic, FeatureId.LogoLight, LogoUiKey, WpfStrings.LightChannelLogo).ConfigureAwait(false);
            await RestoreChannelAsync(hw, HingeTopic, FeatureId.HingeLight, null, WpfStrings.LightChannelHinge).ConfigureAwait(false);
            await RestoreChannelAsync(hw, SyncTopic, FeatureId.SyncLight, null, WpfStrings.LightChannelSync).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.WriteError("[light-restore] 灯光重放异常：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    /// <summary>离电自动关灯是否正在生效（设置开 + 当前吃电池）。</summary>
    private static bool IsLightOffOnBatteryNow()
    {
        if (!MechrevoLite.AppConfig.Is("lighting_off_on_battery"))
        {
            return false;
        }
        try
        {
            return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus
                != System.Windows.Forms.PowerLineStatus.Online;
        }
        catch
        {
            return false;
        }
    }

    internal static bool HasExplicitKeyboardPowerIntent()
        => LightingSettingsStore.TryLoad(KeyboardTopic, out LightChannelSettings saved) && saved.PowerExplicit;

    internal static Task RestoreKeyboardAfterFirmwareWelcomeAsync(MechrevoHw hw)
        => RestoreKeyboardAsync(hw, reconnectHidAfterPower: true);

    internal static async Task RestoreKeyboardAsync(MechrevoHw hw, bool reconnectHidAfterPower = false)
    {
        if (!LightingSettingsStore.TryLoad(KeyboardTopic, out LightChannelSettings saved))
        {
            Logger.WriteLine("[light-restore] 键盘：本机没有保存过键盘灯设置 ⇒ 不覆盖固件状态");
            return;
        }
        if (!saved.PowerExplicit)
        {
            Logger.WriteLine("[light-restore] 键盘：没有保存过开关状态 ⇒ 不覆盖固件状态");
            return;
        }
        if (MechrevoLite.Hardware.EcKeyboardLight.IsWhiteOnly)
        {
            // 白光键盘只有 1~2 档亮度，不能拿单区/RGB 那套（效果 + 0~4 档 + 颜色）去重放，
            // 否则会把颜色通道和亮度字节一起写坏，白光反而点不亮。
            int whiteLevel = Math.Clamp(saved.Light <= 0 ? 2 : saved.Light, 1, 2);
            bool whiteOk = MechrevoLite.Hardware.EcKeyboardLight.TryApply(saved.PowerOn, whiteLevel);
            Logger.WriteError("[light-restore] 白光键盘按保存设置重放" + (whiteOk ? "成功" : "失败（不重试）")
                + "（档位=" + whiteLevel + " 电源=" + (saved.PowerOn ? "开" : "关") + "）");
            return;
        }
        if (KeyboardChannelPolicy.IsHidKeyboard(hw))
        {
            // ⭐ 只发帧不会把背光点起来：固件键盘电源还关着的时候，灯要等手动拨一次开关才亮。
            //    重放前按保存态先补一次电源，走与手动开关同一条路；NUC/UMI 键盘链路不动。
            if (hw.IsNucUmiFamily != true)
            {
                bool powerOk = false;
                bool powerAttempted = false;
                if (WpfBackend.Service is { } kbdSvc)
                {
                    powerAttempted = true;
                    try
                    {
                        powerOk = await kbdSvc.SetKeyboardPower(saved.PowerOn).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Logger.WriteError("[light-restore] 键盘电源恢复异常：" + ex.GetType().Name + " " + ex.Message);
                    }
                }
                Logger.WriteError("[light-restore] 键盘电源按保存状态恢复 on=" + saved.PowerOn + " ⇒ "
                    + (!powerAttempted ? "未下发（键盘服务不可用）" : powerOk ? "已下发" : "未确认"));
            }
            if (saved.PowerOn && reconnectHidAfterPower && WpfBackend.rgb is { IsConnected: true } keyboard)
            {
                try
                {
                    bool reconnected = keyboard.ReconnectForResumeReplay(resumeMode: false);
                    Logger.WriteError("[firmware-welcome] 电源恢复后重新打开 HID 键盘 ⇒ " + (reconnected ? "OK" : "FAIL"));
                }
                catch (Exception ex)
                {
                    Logger.WriteError("[firmware-welcome] HID 重连异常：" + ex.GetType().Name + "（继续重放保存设置）");
                }
            }
            bool hidOk = WpfBackend.ReapplySavedKeyboardRgb(saved.PowerOn, saved.Effect, saved.Light, saved.BrightnessPct);
            Logger.WriteError("[light-restore] 单键 RGB 按保存设置重放" + (hidOk ? "成功" : "失败（不重试）")
                + "（效果=" + saved.Effect + " 亮度=" + saved.RestoreBrightnessPercent + "%"
                + (saved.BrightnessPct >= 0 ? "·精确值" : "·档位折算")
                + " 电源=" + (saved.PowerOn ? "开" : "关") + "）");
            return;
        }
        // ⭐ 固件重启后「读回来的开关态」不可信（常常恒 false）⇒ 按保存态**无条件重发一次**；
        //   不再像旧版那样 hw.KeyboardPower == saved.PowerOn 就跳过（实测反馈的「点了没反应/效果丢失」就出在这）。
        bool ok;
        // ⭐ EC 单区键盘：关灯要连同颜色通道一起清，只写亮度字节会留下“灯还亮着”的颜色。
        //   开机时灯控还没初始化完（Active 可能还是 false），这里先按单区判据把通道路径定下来，
        //   保证记住的是“关”时启动也真的把灯关掉。
        bool singleZoneKeyboard = NucKeyboardLighting.IsSingleZone();
        if (singleZoneKeyboard && !GcuEcKeyboard.Active)
        {
            GcuEcKeyboard.MarkActive();
        }
        if (GcuEcKeyboard.Active)
        {
            ok = GcuEcKeyboard.ApplyFromSettings(saved.Effect, saved.PowerOn, WpfBackend.MapPercentToLevel(saved.RestoreBrightnessPercent));
        }
        else if (EcKeyboardLight.IsChannelAvailable())
        {
            ok = EcKeyboardLight.TrySetPower(saved.PowerOn);
        }
        else
        {
            MechrevoService? service = WpfBackend.Service;
            ok = service != null && await service.SetKeyboardPower(saved.PowerOn).ConfigureAwait(false);
            if (ok && saved.PowerOn && service != null)
            {
                try
                {
                    await service.SetKeyboardEffect(saved.Effect, saved.Light, saved.Speed, "None", (System.Drawing.Color?)null, true).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("[light-restore] 键盘效果下发异常（已吞掉）：" + ex.GetType().Name);
                }
            }
        }
        Logger.WriteError("[light-restore] 键盘灯按保存设置重放" + (ok ? "成功" : "失败（不重试）")
            + "（效果=" + saved.Effect + " 亮度=" + saved.Light + " 电源=" + (saved.PowerOn ? "开" : "关") + "）");
    }

    /// <summary>灯带/Logo/铰链/同步：先过滤（不支持 / 用户隐藏 / 无保存 / 未显式），再按通道下发。</summary>
    private static async Task RestoreChannelAsync(MechrevoHw hw, string topic, FeatureId feature, string? uiModeKey, string label)
    {
        BackendChannel channel = FeatureGate.Get(feature, hw).Channel;
        if (channel == BackendChannel.None)
        {
            Logger.WriteLine("[light-restore] " + label + "：能力位自动判定不支持（" + feature + " ⇒ channel=None）⇒ 跳过记忆与重放");
            return;
        }
        if (uiModeKey != null)
        {
            string mode = MechrevoLite.AppConfig.GetString(uiModeKey) ?? "auto";
            if (string.Equals(mode, "hide", StringComparison.OrdinalIgnoreCase))
            {
                Logger.WriteLine("[light-restore] " + label + "：用户在设置里强制隐藏（" + uiModeKey + "=hide）⇒ 跳过记忆与重放");
                return;
            }
        }
        if (!LightingSettingsStore.TryLoad(topic, out LightChannelSettings saved))
        {
            Logger.WriteLine("[light-restore] " + label + "：本机没有保存过该通道 ⇒ 不动固件状态");
            return;
        }
        if (!saved.PowerExplicit)
        {
            Logger.WriteLine("[light-restore] " + label + "：没有保存过开关状态 ⇒ 不动固件状态");
            return;
        }
        bool ok = await ApplyChannelAsync(hw, topic, channel, saved, label).ConfigureAwait(false);
        Logger.WriteError("[light-restore] " + label + " 按保存设置重放" + (ok ? "成功" : "失败（不重试）")
            + "（效果=" + saved.Effect + " 亮度=" + saved.Light + " 电源=" + (saved.PowerOn ? "开" : "关") + "）");
    }

    /// <summary>本地 HID 通道失败时把原因写进日志（成功只留主日志，保持精简）。</summary>
    private static void LogLocalDetail(string label, bool ok, string detail)
    {
        if (!ok && !string.IsNullOrEmpty(detail))
        {
            Logger.WriteLine("[light-restore] " + label + " 本地通道失败原因：" + detail);
        }
    }

    private static async Task<bool> ApplyChannelAsync(MechrevoHw hw, string topic, BackendChannel channel, LightChannelSettings saved, string label)
    {
        try
        {
            if (hw.IsNucUmiFamily && string.Equals(topic, LightbarTopic, StringComparison.Ordinal))
            {
                // UMI 灯带：本机 EC/固件写 + 回读，先开关再效果（与 BackendProbe 同一顺序）。
                bool powerOk = UmiLightbar.SetPower(saved.PowerOn);
                if (powerOk && saved.PowerOn)
                {
                    UmiLightbar.SetEffect(saved.Effect, System.Drawing.Color.FromArgb(saved.ColorArgb), saved.Light);
                }
                return powerOk;
            }
            if (channel == BackendChannel.Ec && string.Equals(topic, LogoTopic, StringComparison.Ordinal))
            {
                bool ecOk = EcLogoLight.TryApply(saved.Effect, saved.PowerOn, saved.Light, saved.Speed, saved.ColorArgb,
                    out string ecDetail, IteLightingLocal.LogoChannelOverride == 3);
                LogLocalDetail(label, ecOk, ecDetail);
                return ecOk;
            }
            if (channel == BackendChannel.LocalHid)
            {
                int colorArgb = saved.ColorArgb;
                if (string.Equals(topic, LightbarTopic, StringComparison.Ordinal))
                {
                    bool barOk = IteLightingLocal.TryApplyLightbar(saved.Effect, saved.PowerOn, saved.Light, saved.Speed, colorArgb, out string barDetail);
                    LogLocalDetail(label, barOk, barDetail);
                    return barOk;
                }
                if (string.Equals(topic, LogoTopic, StringComparison.Ordinal))
                {
                    bool logoOk = IteLightingLocal.TryApplyLogo(saved.Effect, saved.PowerOn, saved.Light, saved.Speed, colorArgb, out string logoDetail);
                    LogLocalDetail(label, logoOk, logoDetail);
                    return logoOk;
                }
                if (string.Equals(topic, HingeTopic, StringComparison.Ordinal))
                {
                    bool hingeOk = IteLightingLocal.TryApplyHinge(saved.Effect, saved.PowerOn, saved.Light, saved.Speed, colorArgb, out string hingeDetail);
                    LogLocalDetail(label, hingeOk, hingeDetail);
                    return hingeOk;
                }
                Logger.WriteLine("[light-restore] " + label + "：本地通道没有同步灯下发入口 ⇒ 跳过");
                return false;
            }
            MechrevoService? service = WpfBackend.Service;
            if (service == null)
            {
                return false;
            }
            bool ok = await service.SetLightPower(topic, saved.PowerOn).ConfigureAwait(false);
            if (!ok || !saved.PowerOn)
            {
                return ok;
            }
            System.Drawing.Color? color = System.Drawing.Color.FromArgb(saved.ColorArgb);
            return await service.SetLightEffect(topic, saved.Effect, saved.Light, saved.Speed, "None", color, true).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[light-restore] " + label + " 下发异常：" + ex.GetType().Name + " " + ex.Message);
            return false;
        }
    }
}