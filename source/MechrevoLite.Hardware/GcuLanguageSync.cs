using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MechrevoLite.Hardware;

internal static class GcuLanguageSync
{
    internal static void Request(MechrevoHw? hw, string? language)
    {
        try
        {
            if (hw == null || !hw.IsGcuConnected || hw.UsesBaolongda)
            {
                return;
            }
            string code = language ?? MechrevoLite.AppConfig.GetString("language") ?? "zh-CN";
            string gcuLang = code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-cn" : "en-us";
            SyncOemRegistryLanguage(gcuLang);
            _ = Task.Run(async () =>
            {
                try
                {
                    await hw.Publish("Languages/Control", new Dictionary<string, object>
                    {
                        ["Action"] = "SET",
                        ["Lang"] = gcuLang
                    }).ConfigureAwait(false);
                    Logger.WriteLine("[gcu-lang] 已同步 GCU 悬浮窗语言：" + gcuLang);
                }
                catch (Exception ex)
                {
                    Logger.WriteLine("[gcu-lang] 同步失败：" + ex.GetType().Name + " " + ex.Message);
                }
            });
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[gcu-lang] 同步异常：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private static void SyncOemRegistryLanguage(string gcuLang)
    {
        try
        {
            using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(
                @"SOFTWARE\OEM\GamingCenter2", writable: true);
            key?.SetValue("Language", gcuLang);
            using Microsoft.Win32.RegistryKey tp = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(
                @"SOFTWARE\OEM\GamingCenter2\TpDetect", writable: true);
            tp?.SetValue("Language", gcuLang);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[gcu-lang] OEM 注册表语言写入失败：" + ex.Message);
        }
    }
}
