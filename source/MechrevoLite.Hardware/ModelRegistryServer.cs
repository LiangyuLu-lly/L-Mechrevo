using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MechrevoLite.Update;

namespace MechrevoLite.Hardware;

/// <summary>
/// Downloads the signed model-registry envelope, verifies it with the release
/// public key, and caches it for the next startup. The embedded registry remains
/// the fallback; a bad or unsigned cache is ignored.
/// </summary>
internal static class ModelRegistryServer
{
	private const string Url = "https://stats.l-mechrevo.cn/api/model-registry-signed.php";
	private const string SignatureAlg = "ECDSA-P256-SHA256";
	private const int MaxEnvelopeBytes = 1024 * 1024;

	private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
	private static int _started;

	internal static string CachePath
	{
		get
		{
			string? custom = Environment.GetEnvironmentVariable("LM_MODEL_REGISTRY_CACHE");
			if (!string.IsNullOrWhiteSpace(custom))
			{
				return custom.Trim();
			}
			return Path.Combine(
				Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
				"MechrevoLite",
				"model-registry.signed.json");
		}
	}

	internal static void RefreshInBackground()
	{
		if (Interlocked.Exchange(ref _started, 1) != 0)
		{
			return;
		}
		_ = Task.Run(async () =>
		{
			try
			{
				await RefreshAsync(CancellationToken.None).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				Logger.WriteLine("[model-registry] 后台刷新异常：" + ex.Message);
			}
		});
	}

	internal static async Task<bool> RefreshAsync(CancellationToken token)
	{
		using HttpResponseMessage response = await Http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
		if (!response.IsSuccessStatusCode)
		{
			Logger.WriteLine("[model-registry] 刷新失败：HTTP " + (int)response.StatusCode);
			return false;
		}
		byte[] envelope = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
		if (envelope.Length == 0 || envelope.Length > MaxEnvelopeBytes)
		{
			Logger.WriteLine("[model-registry] 刷新失败：envelope 大小异常 " + envelope.Length);
			return false;
		}
		if (!TryExtractVerifiedRegistry(envelope, out byte[] registry, out string reason))
		{
			Logger.WriteLine("[model-registry] 刷新失败：验签未通过（" + reason + "）");
			return false;
		}

		string json = Encoding.UTF8.GetString(registry);
		_ = ModelRegistryData.Parse(json);
		string? dir = Path.GetDirectoryName(CachePath);
		if (!string.IsNullOrEmpty(dir))
		{
			Directory.CreateDirectory(dir);
		}
		string tmp = CachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
		File.WriteAllBytes(tmp, envelope);
		File.Move(tmp, CachePath, overwrite: true);
		Logger.WriteLine("[model-registry] 已缓存服务器声明表：" + CachePath + " · " + registry.Length + " B");
		return true;
	}

	internal static ModelRegistryData? TryLoadCached()
	{
		try
		{
			if (!File.Exists(CachePath))
			{
				return null;
			}
			byte[] envelope = File.ReadAllBytes(CachePath);
			if (!TryExtractVerifiedRegistry(envelope, out byte[] registry, out string reason))
			{
				Logger.WriteLine("[model-registry] 缓存验签失败，回退内置表（" + reason + "）");
				return null;
			}
			return ModelRegistryData.Parse(Encoding.UTF8.GetString(registry));
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[model-registry] 读取缓存失败，回退内置表：" + ex.Message);
			return null;
		}
	}

	private static bool TryExtractVerifiedRegistry(byte[] envelope, out byte[] registry, out string reason)
	{
		registry = Array.Empty<byte>();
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
			if (schema != 2)
			{
				reason = "unsupported envelope schema " + schema;
				return false;
			}
			string alg = root.TryGetProperty("signature_alg", out JsonElement algElement) ? algElement.GetString() ?? "" : "";
			if (!string.Equals(alg, SignatureAlg, StringComparison.Ordinal))
			{
				reason = "unsupported signature algorithm";
				return false;
			}
			string registryB64 = root.TryGetProperty("registry_b64", out JsonElement registryElement) ? registryElement.GetString() ?? "" : "";
			string signature = root.TryGetProperty("signature", out JsonElement signatureElement) ? signatureElement.GetString() ?? "" : "";
			string declaredSha = root.TryGetProperty("sha256", out JsonElement shaElement) ? shaElement.GetString() ?? "" : "";
			if (registryB64.Length == 0 || signature.Length == 0 || declaredSha.Length != 64)
			{
				reason = "missing envelope fields";
				return false;
			}

			registry = Convert.FromBase64String(registryB64);
			string actualSha = Convert.ToHexString(SHA256.HashData(registry));
			if (!string.Equals(actualSha, declaredSha, StringComparison.OrdinalIgnoreCase))
			{
				reason = "registry sha256 mismatch";
				return false;
			}
			return ReleaseSignatureVerifier.VerifyBytes(registry, signature, out reason);
		}
		catch (Exception ex)
		{
			reason = ex.Message;
			return false;
		}
	}
}
