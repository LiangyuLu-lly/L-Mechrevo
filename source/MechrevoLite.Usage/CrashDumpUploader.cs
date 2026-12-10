using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace MechrevoLite.Usage;

/// <summary>
/// 崩溃转储上传：只在用户显式开启 crash_dump_upload 时运行。
/// 转储可能包含内存片段，因此默认关闭，且单次最多上传 2 个、128 MiB。
/// </summary>
internal static class CrashDumpUploader
{
    private const string Endpoint = "https://stats.l-mechrevo.cn/api/crash-dump.php";
    private const string AppName = "L-Mechrevo.exe";
    private const long MaxDumpBytes = 128L * 1024 * 1024;
    private const int MaxUploadsPerRun = 2;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static int _started;

    internal static string StatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MechrevoLite", "crashdump-uploaded.json");

    internal static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                int uploaded = await UploadPendingAsync().ConfigureAwait(false);
                if (uploaded > 0)
                {
                    Logger.WriteLine("[crashdump] 已上传 " + uploaded + " 个崩溃转储");
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[crashdump] 上传任务失败：" + ex.GetType().Name + " " + ex.Message);
            }
        });
    }

    internal static async Task<int> UploadPendingAsync()
    {
        if (AppConfig.Get("crash_dump_upload", 0) != 1)
        {
            return 0;
        }
        List<FileInfo> candidates = CollectCandidates();
        if (candidates.Count == 0)
        {
            return 0;
        }
        HashSet<string> uploaded = LoadState();
        int count = 0;
        foreach (FileInfo file in candidates)
        {
            if (count >= MaxUploadsPerRun)
            {
                break;
            }
            if (file.Length <= 0 || file.Length > MaxDumpBytes
                || DateTime.UtcNow - file.LastWriteTimeUtc < TimeSpan.FromSeconds(60))
            {
                continue;
            }
            string sha;
            try
            {
                using FileStream stream = new(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                sha = Convert.ToHexString(SHA256.HashData(stream));
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[crashdump] 读取失败 " + file.Name + "：" + ex.Message);
                continue;
            }
            if (uploaded.Contains(sha))
            {
                continue;
            }
            if (await TryUploadAsync(file, sha).ConfigureAwait(false))
            {
                uploaded.Add(sha);
                count++;
                SaveState(uploaded);
            }
        }
        return count;
    }

    private static List<FileInfo> CollectCandidates()
    {
        List<FileInfo> result = new();
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in EnumerateFolders())
        {
            if (!seen.Add(folder) || !Directory.Exists(folder))
            {
                continue;
            }
            try
            {
                foreach (string path in Directory.EnumerateFiles(folder, "*.dmp", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(path);
                    bool ours = name.Contains("L-Mechrevo", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("MechrevoLite", StringComparison.OrdinalIgnoreCase)
                        || folder.Contains("MechrevoLite", StringComparison.OrdinalIgnoreCase);
                    if (!ours)
                    {
                        continue;
                    }
                    FileInfo info = new(path);
                    if (info.Length > 0 && info.Length <= MaxDumpBytes)
                    {
                        result.Add(info);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[crashdump] 扫描失败 " + folder + "：" + ex.Message);
            }
        }
        result.Sort((a, b) => b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc));
        return result;
    }

    private static IEnumerable<string> EnumerateFolders()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "MechrevoLite", "CrashDumps");
        yield return Path.Combine(local, "CrashDumps");
        string wer = ReadWerFolder();
        if (!string.IsNullOrWhiteSpace(wer))
        {
            yield return wer;
        }
    }

    private static string ReadWerFolder()
    {
        try
        {
            using RegistryKey key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\" + AppName);
            return key?.GetValue("DumpFolder")?.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static async Task<bool> TryUploadAsync(FileInfo file, string sha)
    {
        try
        {
            using FileStream stream = new(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using MultipartFormDataContent form = new();
            form.Add(new StringContent(UsageTelemetry.InstallId()), "install_id");
            form.Add(new StringContent(MechrevoLite.Program.ReleaseVersion ?? ""), "version");
            form.Add(new StringContent(sha), "sha256");
            form.Add(new StringContent(file.Name), "filename");
            form.Add(new StringContent(file.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)), "size");
            HttpContent content = new StreamContent(stream);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(content, "file", file.Name);

            using HttpResponseMessage resp = await Http.PostAsync(Endpoint, form).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                Logger.WriteLine("[crashdump] 上传失败 HTTP " + (int)resp.StatusCode + " " + file.Name);
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[crashdump] 上传异常 " + file.Name + "：" + ex.GetType().Name + " " + ex.Message);
            return false;
        }
    }

    private static HashSet<string> LoadState()
    {
        HashSet<string> result = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(StatePath))
            {
                return result;
            }
            string[]? values = JsonSerializer.Deserialize<string[]>(File.ReadAllText(StatePath));
            if (values != null)
            {
                foreach (string value in values)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        result.Add(value);
                    }
                }
            }
        }
        catch
        {
        }
        return result;
    }

    private static void SaveState(HashSet<string> values)
    {
        try
        {
            string directory = Path.GetDirectoryName(StatePath) ?? ".";
            Directory.CreateDirectory(directory);
            string[] keep = new string[Math.Min(values.Count, 128)];
            int index = 0;
            foreach (string value in values)
            {
                if (index >= keep.Length)
                {
                    break;
                }
                keep[index++] = value;
            }
            string temp = StatePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(keep));
            File.Move(temp, StatePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[crashdump] 保存上传状态失败：" + ex.Message);
        }
    }
}
