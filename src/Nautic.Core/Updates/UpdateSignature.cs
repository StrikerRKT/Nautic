using System.Security.Cryptography;
using System.Text;

namespace Nautic.Core.Updates;

public static class UpdateSignature
{
    public const string PayloadHeader = "nautic-release-v1";
    public const string ManifestPayloadHeader = "nautic-manifest-v1";
    public const string SignatureHeader = "nautic-sig-v1";
    public const string AlgorithmName = "ecdsa-p256-sha256-p1363";
    public const string NistP256CurveOid = "1.2.840.10045.3.1.7";
    private const int P256SignatureLength = 64;

    public static byte[] BuildCanonicalPayload(SemanticVersion version, string rid, string zipFileName, string sha256Hex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rid);
        ArgumentException.ThrowIfNullOrWhiteSpace(zipFileName);
        if (!IsValidSha256Hex(sha256Hex))
        {
            throw new ArgumentException("Expected a 64-character hexadecimal SHA-256 digest.", nameof(sha256Hex));
        }

        string normalizedHash = sha256Hex.ToLowerInvariant();
        string text = $"{PayloadHeader}\nversion={version}\nrid={rid}\nfile={zipFileName}\nsha256={normalizedHash}\n";
        return Encoding.UTF8.GetBytes(text);
    }

    public static byte[] BuildCanonicalManifestPayload(UpdateManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var sb = new StringBuilder();
        sb.Append(ManifestPayloadHeader).Append('\n');
        sb.Append("format=").Append(manifest.Format).Append('\n');
        sb.Append("version=").Append(manifest.Version).Append('\n');
        sb.Append("rid=").Append(manifest.Rid).Append('\n');
        foreach (ManifestFileEntry entry in manifest.Files.OrderBy(static f => f.Path, StringComparer.Ordinal))
        {
            sb.Append(entry.Path).Append('|').Append(entry.Size).Append('|').Append(entry.Sha256.ToLowerInvariant()).Append('\n');
        }

        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    public static SignatureVerificationResult Verify(
        string signatureText,
        SemanticVersion version,
        string rid,
        string zipFileName,
        string sha256Hex,
        IReadOnlyList<TrustedReleaseKey> trustedKeys)
    {
        if (!IsValidSha256Hex(sha256Hex))
        {
            return SignatureVerificationResult.Fail("Computed SHA-256 digest is invalid.");
        }

        byte[] payload = BuildCanonicalPayload(version, rid, zipFileName, sha256Hex);
        return VerifyCanonicalBytes(signatureText, version, payload, trustedKeys);
    }

    public static SignatureVerificationResult VerifyManifest(UpdateManifest manifest, IReadOnlyList<TrustedReleaseKey> trustedKeys)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (string.IsNullOrWhiteSpace(manifest.Signature))
        {
            return SignatureVerificationResult.Fail("Manifest is not signed.");
        }

        return SemanticVersion.TryParse(manifest.Version, out SemanticVersion version)
            ? VerifyCanonicalBytes(manifest.Signature, version, BuildCanonicalManifestPayload(manifest), trustedKeys)
            : SignatureVerificationResult.Fail("Manifest version is invalid.");
    }

    internal static string FormatSignatureDocument(string keyId, byte[] signature) =>
        $"{SignatureHeader}\nkey-id={keyId}\nalg={AlgorithmName}\nsig={Convert.ToBase64String(signature)}\n";

    private static SignatureVerificationResult VerifyCanonicalBytes(
        string signatureText,
        SemanticVersion version,
        byte[] payload,
        IReadOnlyList<TrustedReleaseKey> trustedKeys)
    {
        if (trustedKeys is null || trustedKeys.Count == 0)
        {
            return SignatureVerificationResult.Fail("No trusted release keys are configured.");
        }

        if (UpdateFeedConfig.HasDuplicateKeyIds(trustedKeys))
        {
            return SignatureVerificationResult.Fail("Trusted key configuration contains duplicate or invalid key identifiers.");
        }

        if (!TryParseSignatureDocument(signatureText, out string keyId, out byte[] sigBytes, out string? parseError))
        {
            return SignatureVerificationResult.Fail(parseError!);
        }

        TrustedReleaseKey? key = null;
        for (int i = 0; i < trustedKeys.Count; i++)
        {
            if (string.Equals(trustedKeys[i].KeyId, keyId, StringComparison.Ordinal))
            {
                key = trustedKeys[i];
                break;
            }
        }

        if (key is null)
        {
            return SignatureVerificationResult.Fail($"Untrusted signing key identifier '{keyId}'.");
        }

        if (key.LastVersion is { } last && version > last)
        {
            return SignatureVerificationResult.Fail($"Signing key '{keyId}' was replaced and cannot sign version {version}.");
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(key.SubjectPublicKeyInfoPem);
            if (!IsNistP256Key(ecdsa))
            {
                return SignatureVerificationResult.Fail("Trusted key is not a NIST P-256 (OID 1.2.840.10045.3.1.7) public key.");
            }

            bool valid = ecdsa.VerifyData(payload, sigBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return valid
                ? SignatureVerificationResult.Success(key.KeyId)
                : SignatureVerificationResult.Fail("ECDSA P-256 signature verification failed.");
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException or FormatException)
        {
            return SignatureVerificationResult.Fail($"Signature verification error: {ex.Message}");
        }
    }

    public static bool IsNistP256Key(ECDsa ecdsa)
    {
        ArgumentNullException.ThrowIfNull(ecdsa);
        if (ecdsa.KeySize != 256)
        {
            return false;
        }

        ECParameters parameters = ecdsa.ExportParameters(includePrivateParameters: false);
        return parameters.Curve.IsNamed
            && string.Equals(parameters.Curve.Oid?.Value, NistP256CurveOid, StringComparison.Ordinal);
    }

    public static bool TryParseSignatureDocument(string? text, out string keyId, out byte[] signatureBytes, out string? error)
    {
        keyId = string.Empty;
        signatureBytes = [];
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Signature file is empty.";
            return false;
        }

        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length != 4 || !string.Equals(lines[0], SignatureHeader, StringComparison.Ordinal))
        {
            error = "Unsupported signature file format.";
            return false;
        }

        string? parsedKey = null;
        string? parsedAlg = null;
        string? parsedSig = null;

        for (int i = 1; i < lines.Length; i++)
        {
            int eq = lines[i].IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0 || eq == lines[i].Length - 1)
            {
                error = "Malformed field in signature file.";
                return false;
            }

            string name = lines[i][..eq];
            string value = lines[i][(eq + 1)..];
            switch (name)
            {
                case "key-id":
                    if (parsedKey is not null)
                    {
                        error = "Duplicate key-id field in signature file.";
                        return false;
                    }

                    parsedKey = value;
                    break;
                case "alg":
                    if (parsedAlg is not null)
                    {
                        error = "Duplicate alg field in signature file.";
                        return false;
                    }

                    parsedAlg = value;
                    break;
                case "sig":
                    if (parsedSig is not null)
                    {
                        error = "Duplicate sig field in signature file.";
                        return false;
                    }

                    parsedSig = value;
                    break;
                default:
                    error = $"Unexpected field '{name}' in signature file.";
                    return false;
            }
        }

        if (string.IsNullOrWhiteSpace(parsedKey) || !string.Equals(parsedAlg, AlgorithmName, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(parsedSig))
        {
            error = "Incomplete or unsupported signature metadata.";
            return false;
        }

        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(parsedSig);
        }
        catch (FormatException)
        {
            error = "Signature value is not valid Base64.";
            return false;
        }

        if (raw.Length != P256SignatureLength)
        {
            error = $"Unexpected signature length ({raw.Length} bytes).";
            return false;
        }

        keyId = parsedKey;
        signatureBytes = raw;
        return true;
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return ComputeSha256Hex(stream);
    }

    public static string ComputeSha256Hex(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }

    public static bool IsValidSha256Hex(string? hex)
    {
        if (hex is not { Length: 64 })
        {
            return false;
        }

        for (int i = 0; i < hex.Length; i++)
        {
            if (!Uri.IsHexDigit(hex[i]))
            {
                return false;
            }
        }

        return true;
    }
}

public sealed record SignatureVerificationResult(bool IsValid, string? KeyId, string? Error)
{
    public static SignatureVerificationResult Success(string keyId) => new(true, keyId, null);

    public static SignatureVerificationResult Fail(string error) => new(false, null, error);
}
