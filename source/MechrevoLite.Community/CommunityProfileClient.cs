using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MechrevoLite.Community;

internal sealed record CommunityProfileSummary(
    string Id,
    string Name,
    string Model,
    string Kind,
    int SchemaVersion,
    string Sha256,
    string CreatedAt,
    int Downloads,
    string DownloadUrl)
{
    internal string Display => string.IsNullOrWhiteSpace(Model) ? Name : Name + " · " + Model;
}

internal sealed record CommunityCurvePoint(int Temp, int Duty);

internal sealed record CommunityFanCurve(
    string Id,
    string Name,
    string Model,
    string Sha256,
    byte[] CpuTemps,
    byte[] CpuDuties,
    byte[] GpuTemps,
    byte[] GpuDuties);

/// <summary>
/// 社区风扇曲线：只读取审核通过的 16 点 fan-curve，校验结构和 SHA-256 后交给界面预览。
/// 这里不做任何自动下发，用户必须在风扇曲线窗口里核对并点“应用”。
/// </summary>
internal static class CommunityProfileClient
{
    private const string ListUrl = "https://stats.l-mechrevo.cn/api/profiles.php";
    private const string AllowedHost = "stats.l-mechrevo.cn";
    private const string AllowedPath = "/api/profiles.php";
    private const int MaxListBytes = 512 * 1024;
    private const int MaxProfileBytes = 64 * 1024;
    private const int PointCount = 16;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    internal static async Task<List<CommunityProfileSummary>> FetchAsync(CancellationToken ct)
    {
        using HttpResponseMessage resp = await Http.GetAsync(ListUrl, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("HTTP " + (int)resp.StatusCode);
        }
        byte[] raw = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (raw.Length == 0 || raw.Length > MaxListBytes)
        {
            throw new InvalidOperationException("清单大小异常：" + raw.Length);
        }

        using JsonDocument doc = JsonDocument.Parse(raw);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("ok", out JsonElement ok)
            || ok.ValueKind != JsonValueKind.True
            || !doc.RootElement.TryGetProperty("data", out JsonElement data)
            || !data.TryGetProperty("profiles", out JsonElement profiles)
            || profiles.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("清单格式不正确");
        }

        List<CommunityProfileSummary> result = new();
        foreach (JsonElement item in profiles.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            string id = ReadString(item, "id");
            string name = ReadString(item, "name");
            string kind = ReadString(item, "kind");
            string sha = ReadString(item, "sha256");
            string url = ReadString(item, "download_url");
            int schema = item.TryGetProperty("schema_version", out JsonElement schemaElement) && schemaElement.TryGetInt32(out int parsedSchema)
                ? parsedSchema
                : 0;
            if (!IsId(id) || name.Length == 0 || kind != "fan-curve" || schema != 1 || sha.Length != 64 || !IsAllowedUrl(url))
            {
                continue;
            }
            int downloads = item.TryGetProperty("downloads", out JsonElement downloadsElement) && downloadsElement.TryGetInt32(out int parsedDownloads)
                ? parsedDownloads
                : 0;
            result.Add(new CommunityProfileSummary(
                id, name, ReadString(item, "model"), kind, schema, sha.ToUpperInvariant(),
                ReadString(item, "created_at"), downloads, url));
        }
        return result;
    }

    internal static async Task<CommunityFanCurve> DownloadAsync(CommunityProfileSummary profile, CancellationToken ct)
    {
        if (!IsAllowedUrl(profile.DownloadUrl))
        {
            throw new InvalidOperationException("下载地址不在允许范围内");
        }
        using HttpResponseMessage resp = await Http.GetAsync(profile.DownloadUrl, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException("HTTP " + (int)resp.StatusCode);
        }
        byte[] raw = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (raw.Length == 0 || raw.Length > MaxProfileBytes)
        {
            throw new InvalidOperationException("配置大小异常：" + raw.Length);
        }
        string actual = Convert.ToHexString(SHA256.HashData(raw));
        if (!string.Equals(actual, profile.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("配置 SHA-256 与清单不一致");
        }
        if (!TryParseFanCurve(raw, profile.Id, out CommunityFanCurve curve, out string reason))
        {
            throw new InvalidOperationException(reason);
        }
        return curve;
    }

    internal static bool TryParseFanCurve(byte[] raw, string expectedId, out CommunityFanCurve curve, out string reason)
    {
        curve = null!;
        reason = "";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(raw);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                reason = "配置不是 JSON 对象";
                return false;
            }
            int schema = root.TryGetProperty("schema", out JsonElement schemaElement) && schemaElement.TryGetInt32(out int parsedSchema)
                ? parsedSchema
                : 0;
            if (schema != 1)
            {
                reason = "不支持的 schema " + schema;
                return false;
            }
            if (ReadString(root, "kind") != "fan-curve")
            {
                reason = "只支持 16 点风扇曲线";
                return false;
            }
            string name = ReadString(root, "name");
            if (name.Length == 0 || name.Length > 80)
            {
                reason = "配置名称无效";
                return false;
            }
            if (!TryParseChannel(root, "cpu", out byte[] cpuTemps, out byte[] cpuDuties, out reason)
                || !TryParseChannel(root, "gpu", out byte[] gpuTemps, out byte[] gpuDuties, out reason))
            {
                return false;
            }
            curve = new CommunityFanCurve(expectedId, name, ReadString(root, "model"),
                Convert.ToHexString(SHA256.HashData(raw)), cpuTemps, cpuDuties, gpuTemps, gpuDuties);
            return true;
        }
        catch (Exception ex)
        {
            reason = "配置解析失败：" + ex.Message;
            return false;
        }
    }

    internal static bool TryParseChannel(JsonElement root, string property, out byte[] temps, out byte[] duties, out string reason)
    {
        temps = new byte[PointCount];
        duties = new byte[PointCount];
        reason = "";
        if (!root.TryGetProperty(property, out JsonElement channel) || channel.ValueKind != JsonValueKind.Array)
        {
            reason = property + " 缺少点位";
            return false;
        }
        if (channel.GetArrayLength() != PointCount)
        {
            reason = property + " 必须是 16 点";
            return false;
        }
        int index = 0;
        int enabled = 0;
        int lastTemp = -1;
        foreach (JsonElement point in channel.EnumerateArray())
        {
            if (point.ValueKind != JsonValueKind.Object
                || !point.TryGetProperty("temp", out JsonElement tempElement)
                || !point.TryGetProperty("duty", out JsonElement dutyElement)
                || !tempElement.TryGetInt32(out int temp)
                || !dutyElement.TryGetInt32(out int duty))
            {
                reason = property + " 点位必须包含整数 temp/duty";
                return false;
            }
            bool disabled = temp == 255 && duty == 255;
            if ((temp == 255) != (duty == 255))
            {
                reason = property + " 禁用点必须是 255/255";
                return false;
            }
            if (!disabled && (temp < 0 || temp > 120 || duty < 0 || duty > 100))
            {
                reason = property + " 点位超出范围";
                return false;
            }
            if (temp < lastTemp)
            {
                reason = property + " 温度必须非递减";
                return false;
            }
            lastTemp = temp;
            temps[index] = disabled ? (byte)255 : (byte)temp;
            duties[index] = disabled ? (byte)0 : (byte)duty;
            if (!disabled)
            {
                enabled++;
            }
            index++;
        }
        if (enabled < 2)
        {
            reason = property + " 至少需要 2 个有效点";
            return false;
        }
        return true;
    }

    internal static bool IsAllowedUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out Uri uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, AllowedHost, StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.AbsolutePath, AllowedPath, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsId(string value)
    {
        if (value.Length != 16)
        {
            return false;
        }
        foreach (char c in value)
        {
            if (!char.IsAsciiHexDigitLower(c))
            {
                return false;
            }
        }
        return true;
    }

    private static string ReadString(JsonElement element, string property)
    {
        return element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? "").Trim()
            : "";
    }
}
