using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nautic.Core.Storage;

namespace Nautic.Core.Updates;

public sealed record ManifestFileEntry(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("sha256")] string Sha256,
    [property: JsonPropertyName("size")] long Size);

public sealed record UpdateManifest(
    [property: JsonPropertyName("format")] int Format,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("rid")] string Rid,
    [property: JsonPropertyName("files")] IReadOnlyList<ManifestFileEntry> Files,
    [property: JsonPropertyName("signature")] string? Signature = null)
{
    public const int CurrentFormat = 1;
    public const string RelativePath = "System/manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "COM\u00B9", "COM\u00B2", "COM\u00B3",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "LPT\u00B9", "LPT\u00B2", "LPT\u00B3",
    };

    public static readonly IReadOnlyList<string> EssentialFiles =
    [
        "Nautic.exe",
        "Nautic Settings.exe",
        "System/Nautic Updater.exe",
        "System/Nautic.dll",
    ];

    public static bool ValidateRelativeSegments(string? relativePath, out string[] segments)
    {
        segments = [];
        if (string.IsNullOrEmpty(relativePath) || relativePath.Length > 200)
        {
            return false;
        }

        if (relativePath.Contains('\\', StringComparison.Ordinal)
            || relativePath.StartsWith('/')
            || relativePath.EndsWith('/')
            || relativePath.Contains("//", StringComparison.Ordinal)
            || relativePath.Contains(':', StringComparison.Ordinal))
        {
            return false;
        }

        segments = relativePath.Split('/');
        for (int i = 0; i < segments.Length; i++)
        {
            string seg = segments[i];
            if (string.IsNullOrEmpty(seg)
                || seg is "." or ".."
                || seg.EndsWith(' ')
                || seg.EndsWith('.')
                || seg.StartsWith(' '))
            {
                return false;
            }

            foreach (char c in seg)
            {
                if (char.IsControl(c) || c is '<' or '>' or '"' or '|' or '?' or '*')
                {
                    return false;
                }
            }

            string stem = seg.Contains('.', StringComparison.Ordinal) ? seg[..seg.IndexOf('.', StringComparison.Ordinal)] : seg;
            if (ReservedWindowsNames.Contains(stem))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsAllowedProductPath(string? relativePath, bool allowManifestItself = false)
    {
        if (!ValidateRelativeSegments(relativePath, out string[] segments))
        {
            return false;
        }

        if (string.Equals(relativePath, RelativePath, StringComparison.OrdinalIgnoreCase))
        {
            return allowManifestItself && string.Equals(relativePath, RelativePath, StringComparison.Ordinal);
        }

        if (segments.Length == 1)
        {
            return string.Equals(relativePath, "Nautic.exe", StringComparison.Ordinal)
                || string.Equals(relativePath, "Nautic Settings.exe", StringComparison.Ordinal);
        }

        if (!string.Equals(segments[0], "System", StringComparison.Ordinal))
        {
            return false;
        }

        if (segments[1].StartsWith(".nautic-update", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static bool IsAllowedProductDirectory(string? relativeDir)
    {
        if (!ValidateRelativeSegments(relativeDir, out string[] segments))
        {
            return false;
        }

        if (!string.Equals(segments[0], "System", StringComparison.Ordinal))
        {
            return false;
        }

        if (segments.Length >= 2 && segments[1].StartsWith(".nautic-update", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return true;
    }

    public static bool TryConfinePath(string baseDirectory, string relativePath, bool allowManifestItself, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(baseDirectory) || !IsAllowedProductPath(relativePath, allowManifestItself))
        {
            return false;
        }

        string root = System.IO.Path.GetFullPath(baseDirectory).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        string prefix = root + System.IO.Path.DirectorySeparatorChar;
        string combined = System.IO.Path.GetFullPath(ToFullPath(root, relativePath));
        if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        fullPath = combined;
        return true;
    }

    public static bool TryParseBytes(ReadOnlySpan<byte> utf8Bytes, out UpdateManifest? manifest, out string? error)
    {
        manifest = null;
        error = null;
        try
        {
            if (utf8Bytes.IsEmpty || utf8Bytes.Length > 1024 * 1024)
            {
                error = "Manifest file is empty or exceeds size limit.";
                return false;
            }

            UpdateManifest? parsed = JsonSerializer.Deserialize<UpdateManifest>(utf8Bytes, JsonOptions);
            if (parsed is null)
            {
                error = "Manifest file is empty.";
                return false;
            }

            if (!ValidateStructure(parsed, out error))
            {
                return false;
            }

            manifest = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Manifest could not be parsed: {ex.Message}";
            return false;
        }
    }

    public static bool TryLoad(string path, out UpdateManifest? manifest, out string? error)
    {
        manifest = null;
        error = null;
        try
        {
            if (!File.Exists(path))
            {
                error = "Manifest file was not found.";
                return false;
            }

            byte[] bytes = File.ReadAllBytes(path);
            return TryParseBytes(bytes, out manifest, out error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"Manifest could not be read: {ex.Message}";
            return false;
        }
    }

    public static bool ValidateStructure(UpdateManifest manifest, out string? error)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (manifest.Format != CurrentFormat)
        {
            error = $"Unsupported manifest format {manifest.Format}.";
            return false;
        }

        if (!SemanticVersion.TryParse(manifest.Version, out _))
        {
            error = $"Invalid manifest version '{manifest.Version}'.";
            return false;
        }

        if (!string.Equals(manifest.Rid, UpdateFeedConfig.RuntimeId, StringComparison.Ordinal))
        {
            error = $"Incompatible manifest architecture '{manifest.Rid}'.";
            return false;
        }

        if (manifest.Files is null || manifest.Files.Count == 0 || manifest.Files.Count > UpdateFeedConfig.MaxZipEntries)
        {
            error = "Manifest file list is empty or exceeds safety limits.";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ManifestFileEntry entry in manifest.Files)
        {
            if (entry is null || !IsAllowedProductPath(entry.Path, allowManifestItself: false))
            {
                error = $"Manifest contains an unauthorized path '{entry?.Path}'.";
                return false;
            }

            if (!seen.Add(entry.Path))
            {
                error = $"Manifest contains a duplicate path '{entry.Path}'.";
                return false;
            }

            if (!UpdateSignature.IsValidSha256Hex(entry.Sha256) || entry.Size < 0 || entry.Size > UpdateFeedConfig.MaxZipBytes)
            {
                error = $"Manifest entry '{entry.Path}' has invalid integrity metadata.";
                return false;
            }
        }

        error = null;
        return true;
    }

    public byte[] GetCanonicalFileBytes()
    {
        var normalized = this with
        {
            Files = Files.OrderBy(static f => f.Path, StringComparer.Ordinal)
                .Select(static f => f with { Sha256 = f.Sha256.ToLowerInvariant() }).ToArray(),
        };

        if (UpdateSignature.TryParseSignatureDocument(Signature, out string keyId, out byte[] signature, out _))
        {
            normalized = normalized with
            {
                Signature = UpdateSignature.FormatSignatureDocument(keyId, signature),
            };
        }

        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(normalized, JsonOptions) + "\n");
    }

    public ManifestFileEntry GetManifestFileEntry()
    {
        byte[] bytes = GetCanonicalFileBytes();
        return new(RelativePath, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length);
    }

    public bool IsAuthenticatedFor(SemanticVersion version, IReadOnlyList<TrustedReleaseKey> keys) =>
        ValidateStructure(this, out _)
        && string.Equals(Version, version.ToString(), StringComparison.Ordinal)
        && UpdateSignature.VerifyManifest(this, keys).IsValid;

    public static void Save(string path, UpdateManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        string json = Encoding.UTF8.GetString(manifest.GetCanonicalFileBytes());
        AtomicFile.WriteAllText(path, json);
    }

    public static string ToFullPath(string baseDirectory, string relativePath) =>
        System.IO.Path.Combine(baseDirectory, relativePath.Replace('/', System.IO.Path.DirectorySeparatorChar));
}
