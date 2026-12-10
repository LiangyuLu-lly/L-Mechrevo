using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Newtonsoft.Json.Linq;

namespace MechrevoLite.Update;

/// <summary>
/// Verifies the ECDSA P-256 signature of the custom update manifest. GitHub
/// Releases do not carry this signature; callers treat a missing signature as
/// legacy/GitHub and keep the existing SHA-256/size checks.
/// </summary>
internal static class ReleaseSignatureVerifier
{
	private const string PublicKeyPem = @"-----BEGIN PUBLIC KEY-----
MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAErN5ByzlJWlPHCm7+UrZuw1WMHNR7
jqId95HwqaaEg6R+T6IDxAge+URTxYfKLreTrAz9ZYcOO40q8JEwACpjTw==
-----END PUBLIC KEY-----";

	internal static bool Verify(JObject data, out string reason)
	{
		reason = "";
		string? signature = data.Value<string>("signature");
		if (string.IsNullOrWhiteSpace(signature))
		{
			// GitHub Releases and older custom servers have no signature.
			return true;
		}

		string signatureAlg = data.Value<string>("signature_alg") ?? "";
		if (!string.Equals(signatureAlg, "ECDSA-P256-SHA256", StringComparison.Ordinal))
		{
			reason = "unsupported signature algorithm";
			return false;
		}

		string? latest = data.Value<string>("latest_version");
		string? releaseDate = data.Value<string>("release_date");
		string? filename = data.Value<string>("filename");
		string? downloadUrl = data.Value<string>("download_url");
		string? sha256 = data.Value<string>("sha256");
		long? size = data.Value<long?>("size");
		if (latest == null || releaseDate == null || filename == null
			|| downloadUrl == null || sha256 == null || !size.HasValue)
		{
			reason = "missing signed fields";
			return false;
		}

		var payload = new SortedDictionary<string, object>(StringComparer.Ordinal)
		{
			["schema"] = 1,
			["channel"] = data.Value<string>("channel") ?? "beta",
			["latest"] = latest,
			["release_date"] = releaseDate,
			["filename"] = filename,
			["size"] = size.Value,
			["sha256"] = sha256.ToUpperInvariant(),
			["download_url"] = downloadUrl,
			["min_version"] = data.Value<string>("min_version") ?? "",
			["rollout"] = data.Value<int?>("rollout") ?? 100,
			// The displayed force may be raised for a below-minimum client; the
			// signature covers the release's configured force instead.
			["force"] = data.Value<bool?>("signed_force") ?? data.Value<bool?>("force") ?? false
		};

		var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
		byte[] message = JsonSerializer.SerializeToUtf8Bytes(payload, options);
		return VerifyBytes(message, signature, out reason);
	}

	/// <summary>Verifies a raw payload (e.g. the model-registry JSON bytes) with the same key.</summary>
	internal static bool VerifyBytes(byte[] data, string signatureBase64, out string reason)
	{
		reason = "";
		if (data == null || data.Length == 0)
		{
			reason = "empty payload";
			return false;
		}
		if (string.IsNullOrWhiteSpace(signatureBase64))
		{
			reason = "missing signature";
			return false;
		}
		byte[] signatureBytes;
		try
		{
			signatureBytes = Convert.FromBase64String(signatureBase64);
		}
		catch (FormatException)
		{
			reason = "signature is not base64";
			return false;
		}

		using ECDsa ecdsa = ECDsa.Create();
		ecdsa.ImportFromPem(PublicKeyPem);
		bool ok = ecdsa.VerifyData(data, signatureBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
		if (!ok)
		{
			reason = "signature mismatch";
		}
		return ok;
	}
}
