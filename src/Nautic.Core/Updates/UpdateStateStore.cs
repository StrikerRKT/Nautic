using System.Text.Json;
using System.Text.Json.Serialization;
using Nautic.Core.Storage;

namespace Nautic.Core.Updates;

public sealed record CachedReleaseOffer
{
    [JsonPropertyName("version")]
    public string Version { get; init; } = string.Empty;

    [JsonPropertyName("tagName")]
    public string TagName { get; init; } = string.Empty;

    [JsonPropertyName("zipDownloadUrl")]
    public string ZipDownloadUrl { get; init; } = string.Empty;

    [JsonPropertyName("zipFileName")]
    public string ZipFileName { get; init; } = string.Empty;

    [JsonPropertyName("zipSize")]
    public long ZipSize { get; init; }

    [JsonPropertyName("expectedGitHubSha256")]
    public string? ExpectedGitHubSha256 { get; init; }

    [JsonPropertyName("signatureDownloadUrl")]
    public string SignatureDownloadUrl { get; init; } = string.Empty;

    [JsonPropertyName("signatureFileName")]
    public string SignatureFileName { get; init; } = string.Empty;

    [JsonPropertyName("signatureSize")]
    public long SignatureSize { get; init; }

    [JsonPropertyName("releaseNotesUrl")]
    public string? ReleaseNotesUrl { get; init; }

    public static CachedReleaseOffer FromRelease(ReleaseInfo release) => new()
    {
        Version = release.Version.ToString(),
        TagName = release.TagName,
        ZipDownloadUrl = release.ZipDownloadUrl.AbsoluteUri,
        ZipFileName = release.ZipFileName,
        ZipSize = release.ZipSize,
        ExpectedGitHubSha256 = release.ExpectedGitHubSha256,
        SignatureDownloadUrl = release.SignatureDownloadUrl.AbsoluteUri,
        SignatureFileName = release.SignatureFileName,
        SignatureSize = release.SignatureSize,
        ReleaseNotesUrl = release.ReleaseNotesUrl?.AbsoluteUri,
    };

    public bool TryToRelease(UpdateFeedConfig config, out ReleaseInfo? release)
    {
        release = null;
        if (!SemanticVersion.TryParse(Version, out SemanticVersion ver))
        {
            return false;
        }

        string expectedZip = UpdateFeedConfig.ExpectedZipName(ver);
        string expectedSig = UpdateFeedConfig.ExpectedSignatureName(ver);
        if (!string.Equals(ZipFileName, expectedZip, StringComparison.Ordinal)
            || !string.Equals(SignatureFileName, expectedSig, StringComparison.Ordinal))
        {
            return false;
        }

        if (!Uri.TryCreate(ZipDownloadUrl, UriKind.Absolute, out Uri? zipUri)
            || !config.IsAuthorizedReleaseAssetUrl(zipUri, TagName, expectedZip)
            || !Uri.TryCreate(SignatureDownloadUrl, UriKind.Absolute, out Uri? sigUri)
            || !config.IsAuthorizedReleaseAssetUrl(sigUri, TagName, expectedSig))
        {
            return false;
        }

        if (ZipSize <= 0 || ZipSize > UpdateFeedConfig.MaxZipBytes
            || SignatureSize <= 0 || SignatureSize > UpdateFeedConfig.MaxSignatureBytes)
        {
            return false;
        }

        Uri? notesUri = null;
        if (!string.IsNullOrWhiteSpace(ReleaseNotesUrl)
            && Uri.TryCreate(ReleaseNotesUrl, UriKind.Absolute, out Uri? parsedNotes)
            && config.IsAuthorizedReleaseNotesUrl(parsedNotes))
        {
            notesUri = parsedNotes;
        }

        release = new ReleaseInfo(
            ver,
            TagName,
            zipUri,
            ZipFileName,
            ZipSize,
            ExpectedGitHubSha256,
            sigUri,
            SignatureFileName,
            SignatureSize,
            notesUri);
        return true;
    }
}

public sealed record UpdateCheckState
{
    [JsonPropertyName("lastCheckedUtc")]
    public DateTimeOffset? LastCheckedUtc { get; init; }

    [JsonPropertyName("etag")]
    public string? ETag { get; init; }

    [JsonPropertyName("dismissedVersion")]
    public string? DismissedVersion { get; init; }

    [JsonPropertyName("rateLimitResetUtc")]
    public DateTimeOffset? RateLimitResetUtc { get; init; }

    [JsonPropertyName("lastKnownVersion")]
    public string? LastKnownVersion { get; init; }

    [JsonPropertyName("pendingRelease")]
    public CachedReleaseOffer? PendingRelease { get; init; }

    public static UpdateCheckState Empty { get; } = new();
}

public sealed class UpdateStateStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string FilePath { get; } = path ?? throw new ArgumentNullException(nameof(path));

    public UpdateCheckState Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return UpdateCheckState.Empty;
            }

            string json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<UpdateCheckState>(json, JsonOptions) ?? UpdateCheckState.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return UpdateCheckState.Empty;
        }
    }

    public void Save(UpdateCheckState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        try
        {
            string json = JsonSerializer.Serialize(state, JsonOptions);
            AtomicFile.WriteAllText(FilePath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
