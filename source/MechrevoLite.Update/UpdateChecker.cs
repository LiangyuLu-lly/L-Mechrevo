using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace MechrevoLite.Update;

internal static class UpdateChecker
{
	internal const string DefaultBaseUrl = "https://stats.l-mechrevo.cn";

	internal const string BetaChannel = "beta";

	internal static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(6L);

	internal static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(6);

	internal const long MaxPackageBytes = 419430400L;

	private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

	private static UpdateInfo? cached;

	internal static Func<string, Task<string>>? HttpGetOverride { get; set; }

	internal static string? BaseUrlOverride { get; set; }

	internal static string BaseUrl => NormalizeBaseUrl(BaseUrlOverride ?? AppConfig.GetString("update_base_url") ?? "https://stats.l-mechrevo.cn");

	internal static bool AutoCheckEnabled => AppConfig.Get("check_updates", 1) != 0;

	internal static UpdateInfo? Cached => cached;
	internal static event Action<bool>? UpdateAvailabilityChanged;
	internal static bool HasAvailableUpdate => cached?.UpdateAvailable == true;

	internal static void ResetCache()
	{
		cached = null;
		AppConfig.Set("update_last_check", 0);
		AppConfig.Flush();
		UpdateAvailabilityChanged?.Invoke(false);
	}

	internal static bool ShouldAutoCheck(DateTime nowUtc, DateTime lastCheckUtc)
	{
		return nowUtc - lastCheckUtc >= AutoCheckInterval;
	}

	internal static bool ShouldAutoCheckNow(DateTime nowUtc)
	{
		return ShouldAutoCheck(nowUtc, DateTimeOffset.FromUnixTimeSeconds(AppConfig.Get("update_last_check", 0)).UtcDateTime);
	}

	internal static string BuildCheckUrl(string baseUrl, string version, string channel = "beta")
	{
		string value = NormalizeBaseUrl(baseUrl);
		return $"{value}/api/update_check.php?version={Uri.EscapeDataString(version)}&channel={Uri.EscapeDataString(channel)}";
	}

	internal const string GitHubOwner = "LiangyuLu-lly";
	internal const string GitHubRepo = "L-Mechrevo";
	internal const string ForkOwner = "xmsjx";
	internal const string ForkRepo = "L-Mechrevo-Next";
	internal static readonly string GitHubReleasesApi = "https://api.github.com/repos/" + GitHubOwner + "/" + GitHubRepo + "/releases?per_page=30";
	internal static readonly string ForkReleasesApi = "https://api.github.com/repos/" + ForkOwner + "/" + ForkRepo + "/releases?per_page=30";

	/// <summary>从 GitHub Releases 读取最新应用包（排除 GCU 服务包等非应用发布）。</summary>
	internal static async Task<UpdateInfo?> CheckSourcesAsync(bool force = false, string? versionOverride = null)
	{
		EnsureSourceConfig();
		// 配置文件里指定了自定义服务器就只用它（界面不显示，改配置文件即可）。
		string? configuredBase = AppConfig.GetString("update_base_url");
		bool hasCustomServer = !string.IsNullOrWhiteSpace(configuredBase)
			&& !string.Equals(NormalizeBaseUrl(configuredBase), DefaultBaseUrl, StringComparison.OrdinalIgnoreCase);
		if (hasCustomServer)
		{
			UpdateInfo? customInfo = await CheckAsync(force, versionOverride).ConfigureAwait(false);
			if (customInfo == null) Logger.WriteLine("自定义更新服务器检查失败，未切换到其他更新源");
			if (customInfo != null) UpdateAvailabilityChanged?.Invoke(customInfo.UpdateAvailable);
			return customInfo;
		}
		bool checkDue = force || ShouldAutoCheckNow(DateTime.UtcNow);
		UpdateInfo? primary = await CheckGitHubAsync(force, versionOverride).ConfigureAwait(false);
		if (primary?.UpdateAvailable == true)
		{
			UpdateAvailabilityChanged?.Invoke(true);
			return primary;
		}
		if (!checkDue && primary != null)
		{
			UpdateAvailabilityChanged?.Invoke(false);
			return primary;
		}
		UpdateInfo? secondary = await CheckForkAsync(force: true, versionOverride).ConfigureAwait(false);
		UpdateInfo? result = secondary?.UpdateAvailable == true ? secondary : primary ?? secondary;
		if (result != null) UpdateAvailabilityChanged?.Invoke(result.UpdateAvailable);
		Logger.WriteLine("更新检查：主源=" + (primary?.LatestVersion ?? "(无)") + " 副源=" + (secondary?.LatestVersion ?? "(无)") + " ⇒ 采用=" + (result?.LatestVersion ?? "(无)"));
		return result;
	}

	internal static Task<UpdateInfo?> CheckGitHubAsync(bool force = false, string? versionOverride = null)
		=> CheckGitHubReleasesAsync(PrimaryReleasesApi, "主源", force, versionOverride, useCache: true);

	/// <summary>副源：本版发布仓库。</summary>
	private static Task<UpdateInfo?> CheckForkAsync(bool force, string? versionOverride)
		=> CheckGitHubReleasesAsync(SecondaryReleasesApi, "副源", force, versionOverride, useCache: false);

	/// <summary>首次运行把主副源地址写进配置文件，之后改配置文件即可（界面不显示）。</summary>
	private static void EnsureSourceConfig()
	{
		bool changed = false;
		if (string.IsNullOrWhiteSpace(AppConfig.GetString("update_source_primary")))
		{
			AppConfig.Set("update_source_primary", "https://github.com/" + GitHubOwner + "/" + GitHubRepo + "/releases");
			changed = true;
		}
		if (string.IsNullOrWhiteSpace(AppConfig.GetString("update_source_secondary")))
		{
			AppConfig.Set("update_source_secondary", "https://github.com/" + ForkOwner + "/" + ForkRepo + "/releases");
			changed = true;
		}
		if (changed) AppConfig.Flush();
	}

	/// <summary>主源地址：配置文件可改，默认原项目 Releases。</summary>
	internal static string PrimaryReleasesApi
		=> ResolveReleasesApi(AppConfig.GetString("update_source_primary"), GitHubReleasesApi);

	/// <summary>副源地址：配置文件可改，默认本版仓库 Releases。</summary>
	internal static string SecondaryReleasesApi
		=> ResolveReleasesApi(AppConfig.GetString("update_source_secondary"), ForkReleasesApi);

	/// <summary>把配置文件里的仓库地址（或 API 地址）统一成 releases API。</summary>
	private static string ResolveReleasesApi(string? configured, string fallback)
	{
		if (string.IsNullOrWhiteSpace(configured)) return fallback;
		string value = configured.Trim().TrimEnd('/');
		if (value.Contains("api.github.com", StringComparison.OrdinalIgnoreCase))
		{
			return value.Contains('?', StringComparison.Ordinal) ? value : value + "?per_page=30";
		}
		int idx = value.IndexOf("github.com/", StringComparison.OrdinalIgnoreCase);
		if (idx < 0) return fallback;
		string tail = value[(idx + "github.com/".Length)..].TrimEnd('/');
		if (tail.EndsWith("/releases", StringComparison.OrdinalIgnoreCase)) tail = tail[..^"/releases".Length];
		return tail.Length == 0 ? fallback : "https://api.github.com/repos/" + tail + "/releases?per_page=30";
	}

	private static async Task<UpdateInfo?> CheckGitHubReleasesAsync(string apiUrl, string source, bool force, string? versionOverride, bool useCache)
	{
		await Gate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (useCache && !force && cached != null)
			{
				return cached;
			}
			if (useCache && !force && !ShouldAutoCheckNow(DateTime.UtcNow))
			{
				return cached;
			}
			string version = versionOverride ?? Program.ReleaseVersion;
			string json;
			try
			{
				using HttpRequestMessage request = new(HttpMethod.Get, apiUrl);
				request.Headers.UserAgent.ParseAdd("L-Mechrevo/" + Program.ReleaseLabel);
				request.Headers.Accept.ParseAdd("application/vnd.github+json");
				using HttpResponseMessage response = await UpdateHttp.Check.SendAsync(request).ConfigureAwait(continueOnCapturedContext: false);
				response.EnsureSuccessStatusCode();
				json = await response.Content.ReadAsStringAsync().ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (Exception ex)
			{
				Logger.WriteLine(source + "更新检测失败（静默跳过）：" + ex.GetType().Name + " " + ex.Message);
				return null;
			}
			UpdateInfo? info;
			try { info = ParseGitHubReleases(json, version); }
			catch (Exception ex)
			{
				Logger.WriteLine(source + "更新检测响应无法解析（静默跳过）：" + ex.GetType().Name);
				return null;
			}
			if (info == null)
			{
				Logger.WriteLine(source + "更新检测失败：没有可用的应用 Release");
				return null;
			}
			if (useCache)
			{
				cached = info;
				AppConfig.Set("update_last_check", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			}
			Logger.WriteLine(source + $"更新检测：本机={info.CurrentVersion} 最新={info.LatestVersion ?? "(无)"} 有更新={info.UpdateAvailable} 资产={info.FileName ?? "(无)"}");
			return info;
		}
		finally
		{
			Gate.Release();
		}
	}

	/// <summary>取 -beta 后的发布版本号；以后主版本号可移除，不再依赖 0.293.x。</summary>
	private static string BetaVersion(string? version)
	{
		if (string.IsNullOrWhiteSpace(version)) return "";
		string text = version.Trim().TrimStart('v', 'V');
		int idx = text.IndexOf("-beta", StringComparison.OrdinalIgnoreCase);
		if (idx >= 0) return text[(idx + 5)..];
		// 以后 tag 可以只写 beta23.6.9，不再带 0.293.x 主版本。
		if (text.StartsWith("beta", StringComparison.OrdinalIgnoreCase)) return text[4..];
		return "";
	}

	private static bool IsNewerGitHub(string? candidate, string? current)
	{
		string candidateBeta = BetaVersion(candidate);
		string currentBeta = BetaVersion(current);
		// beta 包之间只看 beta 后面的版本，避免被 0.293.6.9 这类主版本号绑死。
		if (candidateBeta.Length > 0 && currentBeta.Length > 0)
		{
			return UpdateVersion.Compare(candidateBeta, currentBeta) > 0;
		}
		return UpdateVersion.Compare(candidate, current) > 0;
	}

	private static DateTime ReleasePublishedAt(JObject release)
	{
		string? text = Clean(release.Value<string>("published_at"))
			?? Clean(release.Value<string>("created_at"));
		return DateTime.TryParse(text, out DateTime value) ? value : DateTime.MinValue;
	}

	private static JObject? FindExternalGcuAsset(JArray releases)
	{
		foreach (JToken token in releases)
		{
			if (token is not JObject release) continue;
			if (release.Value<bool?>("draft") == true) continue;
			JArray? assets = release["assets"] as JArray;
			if (assets == null) continue;
			foreach (JToken assetToken in assets)
			{
				if (assetToken is not JObject asset) continue;
				string? name = Clean(asset.Value<string>("name"));
				if (name == null) continue;
				if (name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase)
					&& name.Contains("gcu", StringComparison.OrdinalIgnoreCase))
				{
					return asset;
				}
			}
		}
		return null;
	}

	private static UpdateInfo? ParseGitHubReleases(string? json, string currentVersion)
	{
		if (string.IsNullOrWhiteSpace(json)) return null;
		JArray releases;
		try { releases = JArray.Parse(json); }
		catch { return null; }
		JObject? newest = null;
		string newestVersion = "";
		DateTime newestPublished = DateTime.MinValue;
		foreach (JToken token in releases)
		{
			if (token is not JObject release) continue;
			if (release.Value<bool?>("draft") == true) continue;
			string? tag = Clean(release.Value<string>("tag_name"));
			if (string.IsNullOrWhiteSpace(tag)) continue;
			string normalized = tag!.TrimStart('v', 'V');
			if (!UpdatePolicy.IsSaneVersion(normalized)) continue;
			JArray? assets = release["assets"] as JArray;
			// 更新包发布不一定附带 setup（只有 DLL 更新时也应可检测）；只要资产里
			// 有可用的 update.zip/7z 或 setup.exe 就纳入候选。
			bool hasUsableAsset = assets?.OfType<JObject>().Any(a =>
			{
				string? name = Clean(a.Value<string>("name"));
				if (name == null) return false;
				bool isUpdate = name.Contains("update", StringComparison.OrdinalIgnoreCase)
					&& (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
						|| name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase));
				bool isSetup = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
					&& name.Contains("setup", StringComparison.OrdinalIgnoreCase);
				return isUpdate || isSetup;
			}) == true;
			if (!hasUsableAsset) continue;
			// 按发布时间取最新 Release，不再按版本号挑“最高版本”。
			DateTime published = ReleasePublishedAt(release);
			if (newest == null || published > newestPublished)
			{
				newest = release;
				newestVersion = normalized;
				newestPublished = published;
			}
		}
		if (newest == null) return null;
		string? chosenTag = Clean(newest.Value<string>("tag_name"));
		string latest = chosenTag?.TrimStart('v', 'V') ?? newestVersion;
		JArray? allAssets = newest["assets"] as JArray;
		JObject? updateAsset = allAssets?.OfType<JObject>().FirstOrDefault(a =>
		{
			string? name = Clean(a.Value<string>("name"));
			return name != null
				&& name.Contains("update", StringComparison.OrdinalIgnoreCase)
				&& (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
					|| name.EndsWith(".7z", StringComparison.OrdinalIgnoreCase));
		});
		JObject? setupAsset = allAssets?.OfType<JObject>().FirstOrDefault(a =>
		{
			string? name = Clean(a.Value<string>("name"));
			return name != null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
				&& name.Contains("setup", StringComparison.OrdinalIgnoreCase);
		});
		// 优先更新包；没有更新包才回退安装包。
		JObject? chosenAsset = updateAsset ?? setupAsset;
		string? setupName = Clean(setupAsset?.Value<string>("name"));
		string? setupUrl = Clean(setupAsset?.Value<string>("browser_download_url"));
		long? setupSize = setupAsset?.Value<long?>("size");
		string? setupSha = null;
		string? setupDigest = Clean(setupAsset?.Value<string>("digest"));
		if (setupDigest != null && setupDigest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
		{
			setupSha = setupDigest.Substring(7);
		}
		string? downloadUrl = Clean(chosenAsset?.Value<string>("browser_download_url"));
		string? digest = Clean(chosenAsset?.Value<string>("digest"));
		string? sha256 = null;
		if (digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
		{
			sha256 = digest.Substring(7);
		}
		long? size = chosenAsset?.Value<long?>("size");
		string? chosenName = Clean(chosenAsset?.Value<string>("name"));
		// NoGCU setup 发布时，GCU 厂商组件单独挂在 GitHub 的 gcu-service-unmodified
		// Release（GCU.7z）；只在本次资产是 setup.exe 时把它带下去，由安装器解压安装。
		string? externalGcuName = null;
		string? externalGcuUrl = null;
		long? externalGcuSize = null;
		string? externalGcuSha256 = null;
		if (chosenName != null && chosenName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
		{
			JObject? gcuAsset = FindExternalGcuAsset(releases);
			if (gcuAsset != null)
			{
				externalGcuName = Clean(gcuAsset.Value<string>("name"));
				externalGcuUrl = Clean(gcuAsset.Value<string>("browser_download_url"));
				externalGcuSize = gcuAsset.Value<long?>("size");
				string? gcuDigest = Clean(gcuAsset.Value<string>("digest"));
				if (gcuDigest != null && gcuDigest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
				{
					externalGcuSha256 = gcuDigest.Substring(7);
				}
			}
		}
		string? page = Clean(newest.Value<string>("html_url"));
		string? notes = Clean(newest.Value<string>("body"));
		string? date = Clean(newest.Value<string>("published_at"));
		bool available = IsNewerGitHub(latest, currentVersion);
		return new UpdateInfo(currentVersion, latest, "github", false, available, date, notes,
			chosenName, size, sha256, downloadUrl, page, null,
			externalGcuName, externalGcuUrl, externalGcuSize, externalGcuSha256,
			setupName, setupUrl, setupSize, setupSha);
	}

	internal static async Task<UpdateInfo?> CheckAsync(bool force = false, string? versionOverride = null)
	{
		await Gate.WaitAsync().ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			if (!force && (object)cached != null)
			{
				return cached;
			}
			if (!force && !ShouldAutoCheckNow(DateTime.UtcNow))
			{
				return cached;
			}
			string version = versionOverride ?? Program.ReleaseVersion;
			string text = BuildCheckUrl(BaseUrl, version);
			string json;
			try
			{
				string text2 = ((HttpGetOverride == null) ? (await GetCheckJsonAsync(text).ConfigureAwait(continueOnCapturedContext: false)) : (await HttpGetOverride(text).ConfigureAwait(continueOnCapturedContext: false)));
				json = text2;
			}
			catch (Exception ex)
			{
				Logger.WriteLine("更新检测失败（静默跳过）：" + ex.GetType().Name + " " + ex.Message);
				return null;
			}
			UpdateInfo updateInfo = ParseResponse(json);
			if ((object)updateInfo == null)
			{
				Logger.WriteLine("更新检测失败（静默跳过）：响应无法解析");
				return null;
			}
			updateInfo = updateInfo with
			{
				CurrentVersion = version
			};
			if (updateInfo.UpdateAvailable && !UpdateVersion.IsNewer(updateInfo.LatestVersion, updateInfo.CurrentVersion))
			{
				Logger.WriteLine($"更新检测：服务端报有更新，但 {updateInfo.LatestVersion} 并不比本机 {updateInfo.CurrentVersion} 新，按无更新处理");
				updateInfo = updateInfo with
				{
					UpdateAvailable = false
				};
			}
			cached = updateInfo;
			AppConfig.Set("update_last_check", (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
			Logger.WriteLine($"更新检测：本机={updateInfo.CurrentVersion} 服务端={updateInfo.LatestVersion ?? "(无)"} (服务端上报 current_version={updateInfo.ServerCurrentVersion ?? "(无)"}) 有更新={updateInfo.UpdateAvailable} 通道={updateInfo.Channel}{(updateInfo.ChannelFallback ? "(回退)" : "")}");
			return updateInfo;
		}
		finally
		{
			Gate.Release();
		}
	}

	private static async Task<string> GetCheckJsonAsync(string url)
	{
		using HttpResponseMessage response = await UpdateHttp.Check.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(continueOnCapturedContext: false);
		if (UpdateHttp.IsRedirect(response.StatusCode))
		{
			throw new HttpRequestException(UpdateHttp.RedirectRefusedReason(response.StatusCode));
		}
		response.EnsureSuccessStatusCode();
		return await response.Content.ReadAsStringAsync().ConfigureAwait(continueOnCapturedContext: false);
	}

	internal static string NormalizeBaseUrl(string? raw)
	{
		string text = (raw ?? "").Trim().TrimEnd('/');
		if (text.Length == 0)
		{
			return "https://stats.l-mechrevo.cn";
		}
		if (Uri.TryCreate(text, UriKind.Absolute, out Uri result) && (result.Scheme == Uri.UriSchemeHttps || (result.Scheme == Uri.UriSchemeHttp && result.IsLoopback)))
		{
			return text;
		}
		Logger.WriteLine("更新基址不合法（" + ((text.Length == 0) ? "(空)" : text) + "），已回退到默认基址 https://stats.l-mechrevo.cn");
		return "https://stats.l-mechrevo.cn";
	}

	internal static UpdateInfo? ParseResponse(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return null;
		}
		JObject jObject;
		try
		{
			jObject = JObject.Parse(json);
		}
		catch
		{
			return null;
		}
		JToken? jToken = jObject["ok"];
		if (jToken != null && jToken.Type == JTokenType.Boolean && !jObject.Value<bool>("ok"))
		{
			return null;
		}
		if (!(jObject["data"] is JObject jObject2))
		{
			return null;
		}
		string text = Clean(jObject2.Value<string>("current_version"));
		string text2 = Clean(jObject2.Value<string>("latest_version"));
		if (text2 != null && !UpdatePolicy.IsSaneVersion(text2))
		{
			Logger.WriteLine("更新检测：服务端 latest_version 不合法（" + text2 + "），拒绝该响应");
			return null;
		}
		string text3 = Clean(jObject2.Value<string>("download_url"));
		if (text3 != null && (!Uri.TryCreate(text3, UriKind.Absolute, out Uri result) || !UpdatePolicy.IsAcceptableDownloadUri(result)))
		{
			Logger.WriteLine("更新检测：download_url 不是 HTTPS 地址（" + text3 + "），拒绝该响应");
			return null;
		}
		bool updateAvailable = jObject2.Value<bool?>("update_available") == true;
		if (text2 == null)
		{
			updateAvailable = false;
		}
		long? size = jObject2.Value<long?>("size");
		if (size.HasValue)
		{
			long valueOrDefault = size.GetValueOrDefault();
			if (!UpdatePolicy.IsAcceptablePackageSize(valueOrDefault))
			{
				Logger.WriteLine($"更新检测：size 不在允许范围（{valueOrDefault}），拒绝该响应");
				return null;
			}
		}
		return new UpdateInfo(text ?? "", text2, Clean(jObject2.Value<string>("channel")) ?? "", jObject2.Value<bool?>("channel_fallback") == true, updateAvailable, Clean(jObject2.Value<string>("release_date")), Clean(jObject2.Value<string>("notes")), Clean(jObject2.Value<string>("filename")), size, Clean(jObject2.Value<string>("sha256")), text3, Clean(jObject2.Value<string>("download_page")), text);
	}

	private static string? Clean(string? value)
	{
		if (!string.IsNullOrWhiteSpace(value))
		{
			return value.Trim();
		}
		return null;
	}
}
