namespace Nautic.Core.Updates;

public sealed record TrustedReleaseKey(string KeyId, string SubjectPublicKeyInfoPem, SemanticVersion? LastVersion = null);

public sealed record UpdateFeedConfig(
    string RepositoryOwner,
    string RepositoryName,
    IReadOnlyList<TrustedReleaseKey> TrustedKeys)
{
    public const string RuntimeId = "win-x64";
    public const long MaxZipBytes = 64L * 1024 * 1024;
    public const long MaxSignatureBytes = 4096;
    public const long MaxUncompressedBytes = 128L * 1024 * 1024;
    public const int MaxZipEntries = 200;
    public const int MaxRedirects = 5;

    public static readonly TimeSpan AutomaticCheckInterval = TimeSpan.FromHours(24);
    public static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan DownloadInactivityTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxDownloadDuration = TimeSpan.FromMinutes(10);

    public static readonly IReadOnlySet<string> AllowedCdnHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
    };

    public static UpdateFeedConfig Official { get; } = new("StrikerRKT", "Nautic",
    [
        new("nautic-1", "-----BEGIN PUBLIC KEY-----\nMFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEipYjRjZ+bLuFikvSQWuf/t0XRYWb\nbqZtTkQ8QVVNJrykBHbIb5P20Y7yzHheLaewUBOP2zq6GVFWaliPFFc03Q==\n-----END PUBLIC KEY-----"),
        new("nautic-2", "-----BEGIN PUBLIC KEY-----\nMFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEQx4XNBPiqK1L3dIlHBCauBW+NpOb\nxdOj8LsG6Q5yLfutGGPJGxGXKDCj3XGympRxo+qRMbnkkL6U1ig3gj1skQ==\n-----END PUBLIC KEY-----"),
    ]);

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(RepositoryOwner)
        && !string.IsNullOrWhiteSpace(RepositoryName)
        && TrustedKeys is { Count: > 0 }
        && !HasDuplicateKeyIds(TrustedKeys);

    public static bool HasDuplicateKeyIds(IReadOnlyList<TrustedReleaseKey> keys)
    {
        if (keys is null || keys.Count == 0)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < keys.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(keys[i].KeyId) || !seen.Add(keys[i].KeyId))
            {
                return true;
            }
        }

        return false;
    }

    public Uri EffectiveApiBaseUri { get; } = new("https://api.github.com/");

    public static string ExpectedZipName(SemanticVersion version) => $"Nautic-{version}-{RuntimeId}.zip";

    public static string ExpectedSignatureName(SemanticVersion version) => $"Nautic-{version}-{RuntimeId}.zip.sig";

    public bool IsAuthorizedApiEndpoint(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            && uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.Equals($"/repos/{RepositoryOwner}/{RepositoryName}/releases/latest", StringComparison.OrdinalIgnoreCase);
    }

    public bool IsAuthorizedReleaseAssetUrl(Uri uri, string tagName, string expectedFileName)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!IsConfigured || string.IsNullOrWhiteSpace(tagName) || string.IsNullOrWhiteSpace(expectedFileName))
        {
            return false;
        }

        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string actualPath = Uri.UnescapeDataString(uri.AbsolutePath);
        string[] segments = actualPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length != 6)
        {
            return false;
        }

        return string.Equals(segments[0], RepositoryOwner, StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[1], RepositoryName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[2], "releases", StringComparison.Ordinal)
            && string.Equals(segments[3], "download", StringComparison.Ordinal)
            && string.Equals(segments[4], tagName, StringComparison.Ordinal)
            && string.Equals(segments[5], expectedFileName, StringComparison.Ordinal);
    }

    public bool IsAuthorizedAssetRedirectUrl(Uri uri, string tagName, string expectedFileName)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!IsConfigured)
        {
            return false;
        }
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return IsAuthorizedReleaseAssetUrl(uri, tagName, expectedFileName);
        }

        return AllowedCdnHosts.Contains(uri.Host);
    }

    public bool IsAuthorizedReleaseNotesUrl(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!IsConfigured)
        {
            return false;
        }

        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string prefix = $"/{RepositoryOwner}/{RepositoryName}/releases/tag/";
        return Uri.UnescapeDataString(uri.AbsolutePath).StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public static UpdateFeedConfig ResolveCurrent()
    {
        return Official;
    }
}
