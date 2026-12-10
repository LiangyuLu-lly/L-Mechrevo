using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using MechrevoLite.Helpers;
using MechrevoLite.Update;

namespace MechrevoLite.Display;

/// <summary>从厂商 ICC 云端按“面板 ID + 序列号/BIOS 序列号/MAC”匹配并下载 ICC。</summary>
public static class CloudIccFetcher
{
    private const string AistoneServer = "http://iccprofile.aistoneglobal.com:8001/api/iccprofile/";
    private const string AistoneServerAlt = "http://iccprofile1.aistoneglobal.com:3081/api/iccprofile/";
    private const string UniwillServer = "http://iccprofile.uniwill.com.tw/api/iccprofile/";
    private const string LmIccSignedUrl = "https://stats.l-mechrevo.cn/api/icc-signed.php";
    private const int MaxLmEnvelopeBytes = 1024 * 1024;
    private const long MaxLmIccBytes = 8 * 1024 * 1024;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    // 主站给 50 系的序列号包；tw 只覆盖 40 系；3081 两边都做兜底（慢，单次 10 秒上下）。
    private static readonly string[] ServersSerialFirst = { AistoneServer, AistoneServerAlt, UniwillServer };
    private static readonly string[] ServersMacFirstGen50 = { AistoneServerAlt, AistoneServer, UniwillServer };
    private static readonly string[] ServersMacFirstLegacy = { UniwillServer, AistoneServerAlt, AistoneServer };
    private static readonly string[] ServersFallback = { AistoneServer, AistoneServerAlt, UniwillServer };

    private static readonly string[] AllSuffixes = { "", ".zip", ".icm" };
    private static readonly string[] PlainSuffixOnly = { "" };

    // FromLocal=true 表示这次没联网，直接用了本机已有的文件（界面文案要据此区分，别写成“云端获取”）。
    public sealed record Result(bool Ok, string? FileName, string Detail, IReadOnlyList<string>? FileNames = null, bool FromLocal = false);

    private sealed record MonitorId(string Pnp, string Friendly, string Serial);

    private sealed record Hit(IReadOnlyList<string> FileNames, string Url, int Bytes);

    public static async Task<Result> FetchAsync(CancellationToken ct = default)
    {
        try
        {
            string biosSerial = ReadBiosSerial();
            List<MonitorId> monitors = ReadMonitorIds();
            List<string> macs = ReadMacAddresses();
            if (monitors.Count == 0)
            {
                return new Result(false, null, "云端获取校色失败：未读到面板 ID");
            }
            Logger.WriteError("[icc-cloud] monitors=" + monitors.Count + " macs=" + macs.Count);

            // 云端优先：点「云端获取」就真的联网问一次；本机文件只作为云端没命中时的兜底（见下方）。

            // 50 系优先序列号（aistone）；40 系/未知优先 MAC（uniwill）。
            bool gen50 = MechrevoLite.Program.hw?.DgpuGeneration
                == MechrevoLite.Gpu.DgpuGenerationKind.Gen50;
            // 逐个候选尝试；服务器响应慢时给整轮设上限，避免界面长时间无响应。
            using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            // 本机还有可用的兜底文件时，网络只给 15 秒：失败就立刻退回本机，别让人干等。
            bool hasLocalFallback = CollectGcuIccFiles(monitors, macs).Count > 0
                || CollectSpoolPanelIccFiles(monitors, macs).Count > 0;
            deadline.CancelAfter(TimeSpan.FromSeconds(hasLocalFallback ? 15 : 90));
            CancellationToken token = deadline.Token;

            // L-Mechrevo 的签名 ICC 云优先：命中就省掉厂商服务器的慢查询；
            // 没命中（或 6 秒内没回）再按原有顺序问厂商服务器。
            Hit? hit = null;
            using (CancellationTokenSource lmDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                lmDeadline.CancelAfter(TimeSpan.FromSeconds(6));
                try
                {
                    hit = await TryFetchLmAsync(monitors, macs, lmDeadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    Logger.WriteError("[icc-cloud] L-Mechrevo ICC 云超时");
                }
                catch (Exception ex)
                {
                    Logger.WriteError("[icc-cloud] L-Mechrevo ICC 云失败：" + ex.GetType().Name + " " + ex.Message);
                }
            }

            if (hit == null)
            {
                if (gen50)
                {
                    hit = await TryFetchAsync(
                        BuildSerialCandidates(monitors, biosSerial),
                        ServersSerialFirst,
                        token).ConfigureAwait(false);
                    if (hit == null)
                    {
                        hit = await TryFetchAsync(
                            BuildMacCandidates(monitors, macs),
                            ServersMacFirstGen50,
                            token).ConfigureAwait(false);
                    }
                }
                else
                {
                    hit = await TryFetchAsync(
                        BuildMacCandidates(monitors, macs),
                        ServersMacFirstLegacy,
                        token).ConfigureAwait(false);
                    if (hit == null)
                    {
                        hit = await TryFetchAsync(
                            BuildSerialCandidates(monitors, biosSerial),
                            ServersSerialFirst,
                            token).ConfigureAwait(false);
                    }
                }

                // 兜底：<pnp> / <友好名>，三个服务器都试。
                if (hit == null)
                {
                    hit = await TryFetchAsync(
                        BuildFallbackCandidates(monitors),
                        ServersFallback,
                        token).ConfigureAwait(false);
                }
            }

            if (hit != null)
            {
                Logger.WriteError("[icc-cloud] 命中 " + hit.Url + " files=" + hit.FileNames.Count);
                // 多文件包的默认项固定是 default.icc；单文件包只有屏幕厂商+序列号/MAC 那个文件。
                string primary = hit.FileNames.FirstOrDefault(IccHelper.IsDefaultIccName)
                    ?? hit.FileNames.FirstOrDefault()
                    ?? "";
                return new Result(true, primary, $"已从云端获取 {hit.FileNames.Count} 个 ICC：{hit.Url}（{hit.Bytes} 字节）", hit.FileNames);
            }

            // 云端没命中才退到本机，顺序：官方目录里已经下过的整包 → 程序目录自带的官方包 → Windows 颜色目录。
            Logger.WriteError("[icc-cloud] 未命中，尝试本机来源（monitors=" + monitors.Count + " macs=" + macs.Count + "）");

            // 以前从云端下过的整包还在官方目录里：多文件包（sRGB／DCIP3／AdobeRGB／Default）就靠这一步保底，
            // 断网时不必再下第二次。
            List<string> cachedFiles = IccHelper.ListOfficialIccFiles()
                .Where(file => File.Exists(Path.Combine(IccHelper.OfficialIccDir, Path.GetFileName(file))))
                .OrderBy(file => IccRank(file, monitors, macs))
                .ThenBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (cachedFiles.Count > 0)
            {
                Logger.WriteError("[icc-cloud] 改用官方目录里已有的 ICC " + string.Join(",", cachedFiles));
                return new Result(true, PickPrimary(cachedFiles),
                    "云端未命中，已使用本机官方目录里已有的校色文件（未联网）。", cachedFiles, true);
            }
            List<string> gcuImported = ImportLocalFiles(CollectGcuIccFiles(monitors, macs));
            if (gcuImported.Count > 0)
            {
                Logger.WriteError("[icc-cloud] 改用程序目录自带的官方 ICC " + string.Join(",", gcuImported));
                string gcuPrimary = PickPrimary(gcuImported);
                return new Result(true, gcuPrimary,
                    "云端未命中，已改用程序目录里自带的官方 ICC（未联网）。", gcuImported, true);
            }
            List<string> spoolImported = ImportLocalFiles(CollectSpoolPanelIccFiles(monitors, macs));
            if (spoolImported.Count > 0)
            {
                Logger.WriteError("[icc-cloud] 改用 Windows 颜色目录里的厂校色 " + string.Join(",", spoolImported));
                string spoolPrimary = PickPrimary(spoolImported);
                return new Result(true, spoolPrimary,
                    "云端未命中，已改用 Windows 颜色目录里与当前面板匹配的厂校色文件（未联网）。", spoolImported, true);
            }
            Logger.WriteError("[icc-cloud] 云端与本机都未命中");
            return new Result(false, null, "云端获取校色失败：未找到匹配当前面板的 ICC（云端、程序目录、Windows 颜色目录都没命中）");
        }
        catch (OperationCanceledException)
        {
            return new Result(false, null, ct.IsCancellationRequested
                ? "云端获取校色失败：已取消"
                : "云端获取校色失败：服务器响应超时");
        }
        catch (Exception ex)
        {
            return new Result(false, null, "云端获取校色失败：" + ex.GetType().Name);
        }
    }

    private static async Task<Hit?> TryFetchAsync(
        IReadOnlyList<string> candidates,
        IReadOnlyList<string> servers,
        CancellationToken ct)
    {
        foreach (string server in servers)
        {
            foreach (string name in candidates)
            {
                // 备用站只响应无后缀的单文件，其它后缀要么 404 要么长时间不回，不试。
                foreach (string suffix in string.Equals(server, AistoneServerAlt, StringComparison.OrdinalIgnoreCase)
                    ? PlainSuffixOnly
                    : AllSuffixes)
                {
                    ct.ThrowIfCancellationRequested();
                    string url = server + Uri.EscapeDataString(name + suffix);
                    try
                    {
                        byte[]? data = await TryGetBytesAsync(url, ct).ConfigureAwait(false);
                        if (data == null)
                        {
                            continue;
                        }
                        IReadOnlyList<string> imported = await TryImportAsync(data, name + suffix, ct).ConfigureAwait(false);
                        if (imported.Count > 0)
                        {
                            return new Hit(imported, url, data.Length);
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                    }
                }
            }
        }
        return null;
    }

    /// <summary>L-Mechrevo 签名 ICC 清单：验签后按 PnP/友好名/序列号/MAC 匹配并下载单个 ICC。</summary>
    private static async Task<Hit?> TryFetchLmAsync(
        IReadOnlyList<MonitorId> monitors,
        IReadOnlyList<string> macs,
        CancellationToken ct)
    {
        byte[]? envelope = await TryGetBytesAsync(LmIccSignedUrl, ct).ConfigureAwait(false);
        if (envelope == null || envelope.Length == 0 || envelope.Length > MaxLmEnvelopeBytes)
        {
            return null;
        }
        if (!TryReadLmManifest(envelope, out byte[] manifest, out string reason))
        {
            Logger.WriteError("[icc-cloud] L-Mechrevo ICC 清单验签失败：" + reason);
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(manifest);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("profiles", out JsonElement profiles)
                || profiles.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (JsonElement profile in profiles.EnumerateArray())
            {
                if (!LmMatches(profile, monitors, macs))
                {
                    continue;
                }
                if (!profile.TryGetProperty("download_url", out JsonElement urlElement)
                    || urlElement.ValueKind != JsonValueKind.String)
                {
                    continue;
                }
                string url = urlElement.GetString() ?? "";
                if (!IsAllowedLmIccUrl(url))
                {
                    continue;
                }
                string sha = profile.TryGetProperty("sha256", out JsonElement shaElement) ? shaElement.GetString() ?? "" : "";
                long size = profile.TryGetProperty("size", out JsonElement sizeElement) && sizeElement.TryGetInt64(out long parsedSize)
                    ? parsedSize
                    : 0;
                byte[]? data = await TryGetBytesAsync(url, ct).ConfigureAwait(false);
                if (data == null || data.Length == 0 || data.Length > MaxLmIccBytes)
                {
                    continue;
                }
                if (size > 0 && data.Length != size)
                {
                    Logger.WriteError("[icc-cloud] L-Mechrevo ICC 大小不符：" + data.Length + " != " + size);
                    continue;
                }
                string actual = Convert.ToHexString(SHA256.HashData(data));
                if (!string.Equals(actual, sha, StringComparison.OrdinalIgnoreCase))
                {
                    Logger.WriteError("[icc-cloud] L-Mechrevo ICC SHA-256 不符");
                    continue;
                }
                string fileName = profile.TryGetProperty("filename", out JsonElement fileElement)
                    ? fileElement.GetString() ?? ""
                    : "";
                if (string.IsNullOrWhiteSpace(fileName))
                {
                    fileName = Path.GetFileName(new Uri(url).LocalPath);
                }
                IReadOnlyList<string> imported = await TryImportAsync(data, fileName, ct).ConfigureAwait(false);
                if (imported.Count > 0)
                {
                    return new Hit(imported, url, data.Length);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.WriteError("[icc-cloud] L-Mechrevo ICC 清单解析失败：" + ex.GetType().Name + " " + ex.Message);
        }
        return null;
    }

    private static bool TryReadLmManifest(byte[] envelope, out byte[] manifest, out string reason)
    {
        manifest = Array.Empty<byte>();
        reason = "";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(envelope);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                reason = "envelope root is not an object";
                return false;
            }
            int schema = root.TryGetProperty("schema", out JsonElement schemaElement) && schemaElement.TryGetInt32(out int s) ? s : 0;
            if (schema != 1)
            {
                reason = "unsupported envelope schema " + schema;
                return false;
            }
            string alg = root.TryGetProperty("signature_alg", out JsonElement algElement) ? algElement.GetString() ?? "" : "";
            if (!string.Equals(alg, "ECDSA-P256-SHA256", StringComparison.Ordinal))
            {
                reason = "unsupported signature algorithm";
                return false;
            }
            string manifestB64 = root.TryGetProperty("manifest_b64", out JsonElement manifestElement) ? manifestElement.GetString() ?? "" : "";
            string signature = root.TryGetProperty("signature", out JsonElement signatureElement) ? signatureElement.GetString() ?? "" : "";
            string declaredSha = root.TryGetProperty("sha256", out JsonElement shaElement) ? shaElement.GetString() ?? "" : "";
            if (manifestB64.Length == 0 || signature.Length == 0 || declaredSha.Length != 64)
            {
                reason = "missing envelope fields";
                return false;
            }
            manifest = Convert.FromBase64String(manifestB64);
            string actualSha = Convert.ToHexString(SHA256.HashData(manifest));
            if (!string.Equals(actualSha, declaredSha, StringComparison.OrdinalIgnoreCase))
            {
                reason = "manifest sha256 mismatch";
                return false;
            }
            return ReleaseSignatureVerifier.VerifyBytes(manifest, signature, out reason);
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }
    }

    private static bool LmMatches(JsonElement profile, IReadOnlyList<MonitorId> monitors, IReadOnlyList<string> macs)
    {
        if (!profile.TryGetProperty("auto_match", out JsonElement auto) || auto.ValueKind != JsonValueKind.True)
        {
            return false;
        }
        List<string> pnp = ReadStringArray(profile, "pnp");
        List<string> friendly = ReadStringArray(profile, "friendly");
        List<string> serial = ReadStringArray(profile, "serial");
        List<string> macPatterns = ReadStringArray(profile, "mac");

        foreach (MonitorId monitor in monitors)
        {
            if (MatchAny(pnp, monitor.Pnp, contains: false, mac: false)
                || MatchAny(friendly, monitor.Friendly, contains: true, mac: false)
                || MatchAny(serial, monitor.Serial, contains: false, mac: false))
            {
                return true;
            }
        }
        foreach (string mac in macs)
        {
            if (MatchAny(macPatterns, mac, contains: false, mac: true))
            {
                return true;
            }
        }
        return false;
    }

    private static List<string> ReadStringArray(JsonElement profile, string name)
    {
        List<string> result = new();
        if (profile.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    string? value = item.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        result.Add(value.Trim());
                    }
                }
            }
        }
        return result;
    }

    private static bool MatchAny(IReadOnlyList<string> patterns, string value, bool contains, bool mac)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }
        string candidate = mac ? NormalizeMac(value) : value.Trim();
        foreach (string pattern in patterns)
        {
            string expected = mac ? NormalizeMac(pattern) : pattern.Trim();
            if (expected.Length == 0)
            {
                continue;
            }
            if (contains
                ? candidate.Contains(expected, StringComparison.OrdinalIgnoreCase)
                : candidate.StartsWith(expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string NormalizeMac(string value)
    {
        return value.Replace(":", "").Replace("-", "").Replace(".", "").Trim();
    }

    private static bool IsAllowedLmIccUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }
        return string.Equals(uri.Host, "stats.l-mechrevo.cn", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "l-mechrevo.cn", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>测试入口：只走 L-Mechrevo 签名 ICC 云，不自动应用；用于验证匹配/验签/下载/落地。</summary>
    internal static async Task<Result> FetchLmOnlyForTestAsync(
        string pnp,
        string friendly,
        string serial,
        string[] macs,
        CancellationToken ct = default)
    {
        List<MonitorId> monitors = new() { new MonitorId(pnp, friendly, serial) };
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        Hit? hit;
        try
        {
            hit = await TryFetchLmAsync(monitors, macs, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new Result(false, null, "L-Mechrevo ICC 云失败：" + ex.GetType().Name, null, false);
        }
        if (hit == null)
        {
            return new Result(false, null, "L-Mechrevo ICC 云：未匹配", null, false);
        }
        string primary = hit.FileNames.FirstOrDefault(IccHelper.IsDefaultIccName)
            ?? hit.FileNames.FirstOrDefault()
            ?? "";
        return new Result(true, primary, "L-Mechrevo ICC 云：" + hit.Url, hit.FileNames, false);
    }

    /// <summary>网络请求：直连失败（多为系统域名解析不到）时改用备用 DNS 解析出地址，再带 Host 头重试一次。</summary>
    private static async Task<byte[]?> TryGetBytesAsync(string url, CancellationToken ct)
    {
        bool timedOut = false;
        try
        {
            using HttpResponseMessage resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode
                ? await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)
                : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // 单次请求自身超时：不换路径重试，直接交给下一个候选，避免拖长总耗时。
            timedOut = true;
        }
        catch
        {
        }
        if (timedOut)
        {
            return null;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri))
        {
            return null;
        }
        string? ip = await ResolveHostAsync(uri.Host, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(ip))
        {
            return null;
        }
        try
        {
            UriBuilder builder = new(uri) { Host = ip };
            using HttpRequestMessage request = new(HttpMethod.Get, builder.Uri);
            request.Headers.Host = uri.IsDefaultPort ? uri.Host : uri.Host + ":" + uri.Port.ToString();
            using HttpResponseMessage resp = await Http.SendAsync(request, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode
                ? await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false)
                : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static readonly ConcurrentDictionary<string, string> ResolvedHosts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>先走系统解析；解析不到时用备用 DNS 查询一次 A 记录（结果按域名缓存）。</summary>
    private static async Task<string?> ResolveHostAsync(string host, CancellationToken ct)
    {
        if (ResolvedHosts.TryGetValue(host, out string cached))
        {
            return cached;
        }
        try
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
            foreach (IPAddress address in addresses)
            {
                if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    ResolvedHosts[host] = address.ToString();
                    return address.ToString();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
        }
        IPAddress? fallback = await DohResolver.ResolveAsync(host, ct).ConfigureAwait(false);
        if (fallback != null)
        {
            string text = fallback.ToString();
            Logger.WriteError("[icc-cloud] 系统域名解析失败，改用备用 DNS 解析 " + host + "=" + text);
            ResolvedHosts[host] = text;
            return text;
        }
        return null;
    }

    private static async Task<IReadOnlyList<string>> TryImportAsync(byte[] data, string safeName, CancellationToken ct)
    {
        List<string> imported = new();
        if (IsZip(data))
        {
            try
            {
                using MemoryStream zipStream = new(data);
                using ZipArchive archive = new(zipStream, ZipArchiveMode.Read);
                foreach (ZipArchiveEntry entry in archive.Entries
                    .Where(e => e.Name.EndsWith(".icm", StringComparison.OrdinalIgnoreCase)
                        || e.Name.EndsWith(".icc", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    byte[] icc;
                    await using (Stream stream = entry.Open())
                    {
                        using MemoryStream copy = new();
                        await stream.CopyToAsync(copy, ct).ConfigureAwait(false);
                        icc = copy.ToArray();
                    }
                    if (!IsIcc(icc))
                    {
                        continue;
                    }
                    string? name = await ImportAsync(icc, Path.GetFileNameWithoutExtension(entry.Name) + ".icm", ct).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(name) && !imported.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        imported.Add(name);
                    }
                }
                return imported;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return imported;
            }
        }
        if (!IsIcc(data))
        {
            return imported;
        }
        string? single = await ImportAsync(data, Path.GetFileNameWithoutExtension(safeName) + ".icm", ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(single))
        {
            imported.Add(single);
        }
        return imported;
    }

    private static async Task<string?> ImportAsync(byte[] data, string fileName, CancellationToken ct)
    {
        // 保留云端原始文件名；不能再用 lm-cloud-<hash> 临时名导入，否则下拉框会显示随机名。
        string safe = Path.GetFileName(fileName ?? "");
        if (string.IsNullOrWhiteSpace(safe))
        {
            safe = "cloud.icm";
        }
        if (!safe.EndsWith(".icm", StringComparison.OrdinalIgnoreCase)
            && !safe.EndsWith(".icc", StringComparison.OrdinalIgnoreCase))
        {
            safe += ".icm";
        }
        string dir = Path.Combine(Path.GetTempPath(), "lm-icc-" + Guid.NewGuid().ToString("N"));
        string temp = Path.Combine(dir, safe);
        try
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(temp, data, ct).ConfigureAwait(false);
            return IccHelper.ImportOfficialIcc(temp);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static bool IsIcc(byte[] data)
    {
        return data.Length >= 40 && data[36] == (byte)'a' && data[37] == (byte)'c'
            && data[38] == (byte)'s' && data[39] == (byte)'p';
    }

    private static bool IsZip(byte[] data)
    {
        return data.Length >= 4 && data[0] == 0x50 && data[1] == 0x4B;
    }

    private static List<string> BuildSerialCandidates(IReadOnlyList<MonitorId> monitors, string biosSerial)
    {
        HashSet<string> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (MonitorId monitor in monitors)
        {
            if (string.IsNullOrWhiteSpace(monitor.Pnp))
            {
                continue;
            }
            if (!string.IsNullOrWhiteSpace(monitor.Serial))
            {
                result.Add(monitor.Pnp + "_" + monitor.Serial);
            }
            if (!string.IsNullOrWhiteSpace(biosSerial))
            {
                result.Add(monitor.Pnp + "_" + biosSerial);
            }
        }
        return result.ToList();
    }

    private static List<string> BuildMacCandidates(IReadOnlyList<MonitorId> monitors, IReadOnlyList<string> macs)
    {
        HashSet<string> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (MonitorId monitor in monitors)
        {
            if (string.IsNullOrWhiteSpace(monitor.Pnp))
            {
                continue;
            }
            foreach (string mac in macs)
            {
                if (!string.IsNullOrWhiteSpace(mac))
                {
                    result.Add(monitor.Pnp + "_" + mac);
                }
            }
        }
        return result.ToList();
    }

    private static List<string> BuildFallbackCandidates(IReadOnlyList<MonitorId> monitors)
    {
        HashSet<string> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (MonitorId monitor in monitors)
        {
            if (!string.IsNullOrWhiteSpace(monitor.Pnp))
            {
                result.Add(monitor.Pnp);
            }
            if (!string.IsNullOrWhiteSpace(monitor.Friendly))
            {
                result.Add(monitor.Friendly);
            }
        }
        return result.ToList();
    }

    private static string ReadBiosSerial()
    {
        try
        {
            using ManagementObjectSearcher searcher = new("SELECT SerialNumber FROM Win32_BIOS");
            foreach (ManagementObject obj in searcher.Get())
            {
                string value = obj["SerialNumber"]?.ToString()?.Trim() ?? "";
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
        }
        catch { }
        return "";
    }

    private const string SpoolColorDir = @"C:\Windows\System32\spool\drivers\color";

    /// <summary>程序目录里自带的官方 ICC（GCU\ICCProfile）：官方包里既有面板校色，也有 sRGB／P3／AdobeRGB 参考档。</summary>
    private static List<string> CollectGcuIccFiles(IReadOnlyList<MonitorId> monitors, IReadOnlyList<string> macs)
    {
        List<string> dirs = new();
        string gcuRoot = Path.Combine(AppContext.BaseDirectory, "GCU");
        try
        {
            if (Directory.Exists(gcuRoot))
            {
                foreach (string dir in Directory.EnumerateDirectories(gcuRoot, "ICCProfile", SearchOption.AllDirectories))
                {
                    dirs.Add(dir);
                }
            }
        }
        catch { }
        return CollectRecognizedIccFiles(dirs, monitors, macs, allowStandard: true);
    }

    /// <summary>
    /// Windows 颜色目录里的厂校色，只当云端未命中时的兜底。
    /// <para>这个目录是所有色彩关联的落脚点，我们应用校色时也会往里面放副本，所以不能把它当“官方来源”整体搬走；
    /// 这里只认与本机面板 ID 对应的那一个文件，标准档（sRGB／P3／AdobeRGB）一律不收。</para>
    /// </summary>
    private static List<string> CollectSpoolPanelIccFiles(IReadOnlyList<MonitorId> monitors, IReadOnlyList<string> macs)
    {
        return CollectRecognizedIccFiles(new List<string> { SpoolColorDir }, monitors, macs, allowStandard: false);
    }

    /// <summary>把找到的本机文件复制进官方 ICC 目录，返回去重后的文件名。</summary>
    private static List<string> ImportLocalFiles(IEnumerable<string> files)
    {
        List<string> imported = new();
        foreach (string file in files)
        {
            string? name = IccHelper.ImportOfficialIcc(file);
            if (!string.IsNullOrWhiteSpace(name) && !imported.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                imported.Add(name);
            }
        }
        return imported;
    }

    private static List<string> CollectRecognizedIccFiles(IReadOnlyList<string> dirs, IReadOnlyList<MonitorId> monitors, IReadOnlyList<string> macs, bool allowStandard)
    {

        List<string> result = new();
        foreach (string dir in dirs)
        {
            List<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*.ic*", SearchOption.TopDirectoryOnly).ToList();
            }
            catch
            {
                continue;
            }
            foreach (string file in files)
            {
                string name = Path.GetFileNameWithoutExtension(file);
                bool recognized = allowStandard && IccHelper.StandardLevelFor(file) > 0;
                if (!recognized)
                {
                    // 多文件 ICC 包整包用标准名（sRGB／DCIP3／AdobeRGB／Default），
                    // 这类机器本机就只有这些文件：Default 是包里的默认校色，必须收。
                    recognized = IccHelper.IsDefaultIccName(file);
                }
                if (!recognized)
                {
                    // 面板 ID（如 BOE0CBE）相同就算这块屏的校色文件。
                    // 不能再要求 MAC 也匹配：换主板 / 换网卡后 MAC 会变，
                    // 旧 MAC 命名的那个文件反而是这块面板真正的校色。
                    recognized = monitors.Any(m => !string.IsNullOrWhiteSpace(m.Pnp)
                        && name.StartsWith(m.Pnp, StringComparison.OrdinalIgnoreCase));
                }
                if (!recognized)
                {
                    continue;
                }
                try
                {
                    FileInfo info = new(file);
                    if (info.Length < 1024)
                    {
                        continue;
                    }
                    byte[] head = new byte[40];
                    using (FileStream stream = File.OpenRead(file))
                    {
                        if (stream.Read(head, 0, 40) < 40)
                        {
                            continue;
                        }
                    }
                    if (head[36] != (byte)'a' || head[37] != (byte)'c'
                        || head[38] != (byte)'s' || head[39] != (byte)'p')
                    {
                        continue;
                    }
                }
                catch
                {
                    continue;
                }
                if (!result.Contains(file, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(file);
                }
            }
        }
        // 名字以当前 MAC 结尾的排前面（同一块面板下多份校色时，优先用与本机网卡对得上的那份），
        // 其余按文件名排，保证每次结果顺序稳定。
        // 排序：面板匹配且与本机 MAC 对得上 > 面板匹配 > 整包默认项（Default）> 其它。
        return result
            .OrderBy(file => IccRank(file, monitors, macs))
            .ThenBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>本机文件的优先级：0=面板+本机 MAC、1=面板同名、2=整包默认项、3=其它。</summary>
    private static int IccRank(string file, IReadOnlyList<MonitorId> monitors, IReadOnlyList<string> macs)
    {
        string stem = Path.GetFileNameWithoutExtension(file);
        bool panel = monitors.Any(m => !string.IsNullOrWhiteSpace(m.Pnp)
            && stem.StartsWith(m.Pnp, StringComparison.OrdinalIgnoreCase));
        if (panel)
        {
            bool macHit = macs.Any(mac => !string.IsNullOrWhiteSpace(mac)
                && stem.EndsWith("_" + mac, StringComparison.OrdinalIgnoreCase));
            return macHit ? 0 : 1;
        }
        return IccHelper.IsDefaultIccName(file) ? 2 : 3;
    }

    /// <summary>本机兜底时选主用文件：优先面板校色，其次整包默认项，最后第一个。</summary>
    private static string PickPrimary(IReadOnlyList<string> files)
    {
        return files.FirstOrDefault(file => !IccHelper.IsDefaultIccName(file) && IccHelper.StandardLevelFor(file) == 0)
            ?? files.FirstOrDefault(IccHelper.IsDefaultIccName)
            ?? files.FirstOrDefault()
            ?? "";
    }

    private static List<MonitorId> ReadMonitorIds()
    {
        List<MonitorId> ids = new();
        try
        {
            using ManagementObjectSearcher searcher = new(
                @"root\wmi",
                "SELECT InstanceName, UserFriendlyName, ManufacturerName, ProductCodeID, SerialNumberID FROM WmiMonitorID");
            foreach (ManagementObject obj in searcher.Get())
            {
                string instance = obj["InstanceName"]?.ToString() ?? "";
                string pnp = "";
                int start = instance.IndexOf("DISPLAY\\", StringComparison.OrdinalIgnoreCase);
                if (start >= 0)
                {
                    string rest = instance[(start + "DISPLAY\\".Length)..];
                    int slash = rest.IndexOf('\\');
                    if (slash > 0) pnp = rest[..slash];
                }
                if (string.IsNullOrWhiteSpace(pnp))
                {
                    string mfg = DecodeMonitorString(obj["ManufacturerName"]);
                    string code = DecodeMonitorString(obj["ProductCodeID"]);
                    pnp = (mfg + code).Trim();
                }
                string friendly = DecodeMonitorString(obj["UserFriendlyName"]);
                string serial = DecodeMonitorString(obj["SerialNumberID"]);
                if (string.Equals(serial, "0", StringComparison.OrdinalIgnoreCase))
                {
                    serial = "";
                }
                if (!string.IsNullOrWhiteSpace(pnp) || !string.IsNullOrWhiteSpace(friendly))
                {
                    ids.Add(new MonitorId(pnp, friendly, serial));
                }
            }
        }
        catch { }
        return ids
            .GroupBy(m => m.Pnp + "|" + m.Friendly + "|" + m.Serial, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
    }

    private static string DecodeMonitorString(object? raw)
    {
        try
        {
            if (raw is ushort[] values)
            {
                return new string(values.Where(v => v > 0).Select(v => (char)v).ToArray()).Trim('\0', ' ');
            }
            if (raw is byte[] bytes)
            {
                return System.Text.Encoding.ASCII.GetString(bytes).Trim('\0', ' ');
            }
        }
        catch { }
        return "";
    }

    private static readonly string[] VirtualNicKeywords =
    {
        "Virtual", "VMware", "Hyper-V", "TAP", "Loopback", "Pseudo", "Bluetooth", "Wi-Fi Direct",
        "WAN Miniport", "Npcap", "VPN"
    };

    /// <summary>本机网卡 MAC：物理有线优先、无线其次，虚拟网卡放最后，避免候选顺序被打乱。</summary>
    private static List<string> ReadMacAddresses()
    {
        List<string> wired = new();
        List<string> wireless = new();
        List<string> virtualNics = new();
        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                    nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211)
                {
                    continue;
                }
                string mac = nic.GetPhysicalAddress().ToString();
                if (string.IsNullOrWhiteSpace(mac))
                {
                    continue;
                }
                mac = mac.ToUpperInvariant();
                string text = nic.Name + " " + nic.Description;
                bool isVirtual = VirtualNicKeywords.Any(k => text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
                List<string> target = isVirtual
                    ? virtualNics
                    : nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ? wired : wireless;
                if (!target.Contains(mac, StringComparer.OrdinalIgnoreCase))
                {
                    target.Add(mac);
                }
            }
        }
        catch { }
        return wired.Concat(wireless).Concat(virtualNics).ToList();
    }
}
