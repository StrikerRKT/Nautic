using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;

namespace Nautic.Core.Updates;

public enum UpdateCheckStatus
{
    NotConfigured,
    Skipped,
    UpToDate,
    Dismissed,
    UpdateAvailable,
    RateLimited,
    Failed,
}

public sealed record ReleaseInfo(
    SemanticVersion Version,
    string TagName,
    Uri ZipDownloadUrl,
    string ZipFileName,
    long ZipSize,
    string? ExpectedGitHubSha256,
    Uri SignatureDownloadUrl,
    string SignatureFileName,
    long SignatureSize,
    Uri? ReleaseNotesUrl);

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    ReleaseInfo? Release,
    UpdateCheckState UpdatedState,
    string? Error = null);

public readonly record struct DownloadProgress(long BytesRead, long? TotalBytes)
{
    public double? Fraction => TotalBytes is > 0 ? Math.Clamp((double)BytesRead / TotalBytes.Value, 0.0, 1.0) : null;
}

public sealed class GitHubReleaseClient : IDisposable
{
    private readonly UpdateFeedConfig config;
    private readonly HttpClient http;
    private readonly bool ownsClient;
    private readonly TimeProvider time;

    public GitHubReleaseClient(UpdateFeedConfig config, HttpMessageHandler? handler = null, TimeProvider? timeProvider = null)
    {
        this.config = config ?? throw new ArgumentNullException(nameof(config));
        time = timeProvider ?? TimeProvider.System;
        if (handler is not null)
        {
            http = new HttpClient(handler, disposeHandler: false);
            ownsClient = true;
        }
        else
        {
            var sockets = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                ConnectTimeout = UpdateFeedConfig.MetadataTimeout,
                SslOptions = { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 },
            };
            http = new HttpClient(sockets, disposeHandler: true);
            ownsClient = true;
        }

        http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public void Dispose()
    {
        if (ownsClient)
        {
            http.Dispose();
        }
    }

    public async Task<UpdateCheckResult> CheckLatestAsync(
        SemanticVersion currentVersion,
        UpdateCheckState state,
        bool forceCheck,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!config.IsConfigured)
        {
            return new UpdateCheckResult(UpdateCheckStatus.NotConfigured, null, state, "Update origin is not configured.");
        }

        DateTimeOffset now = time.GetUtcNow();
        if (!forceCheck)
        {
            if (state.RateLimitResetUtc is { } reset && reset > now)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Skipped, null, state);
            }

            if (state.LastCheckedUtc is { } last && now - last < UpdateFeedConfig.AutomaticCheckInterval)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Skipped, null, state);
            }
        }

        var endpoint = new Uri(
            config.EffectiveApiBaseUri,
            $"repos/{Uri.EscapeDataString(config.RepositoryOwner)}/{Uri.EscapeDataString(config.RepositoryName)}/releases/latest");

        if (!config.IsAuthorizedApiEndpoint(endpoint))
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, state, "Update endpoint is not authorized.");
        }

        string? etagToSend = null;
        if (!forceCheck && !string.IsNullOrWhiteSpace(state.ETag))
        {
            bool hasUnreconstructibleNewer = SemanticVersion.TryParse(state.LastKnownVersion, out SemanticVersion known)
                && known > currentVersion
                && (state.PendingRelease is null || !state.PendingRelease.TryToRelease(config, out _));
            if (!hasUnreconstructibleNewer)
            {
                etagToSend = state.ETag;
            }
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(UpdateFeedConfig.MetadataTimeout);

        try
        {
            using HttpResponseMessage response = await SendApiRequestAsync(
                endpoint,
                currentVersion,
                etagToSend,
                timeoutCts.Token).ConfigureAwait(false);

            DateTimeOffset? rateLimitReset = ParseRateLimitReset(response, now);
            string? responseEtag = response.Headers.ETag?.Tag;

            UpdateCheckState preservedPairState = state with
            {
                LastCheckedUtc = now,
                RateLimitResetUtc = rateLimitReset,
            };

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                if (state.PendingRelease is not null
                    && state.PendingRelease.TryToRelease(config, out ReleaseInfo? pending)
                    && pending is not null
                    && pending.Version > currentVersion)
                {
                    UpdateCheckState keptState = preservedPairState with { ETag = responseEtag ?? state.ETag };
                    if (!forceCheck
                        && SemanticVersion.TryParse(state.DismissedVersion, out SemanticVersion dismissedVer)
                        && pending.Version <= dismissedVer)
                    {
                        return new UpdateCheckResult(UpdateCheckStatus.Dismissed, pending, keptState);
                    }

                    return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, pending, keptState);
                }

                return new UpdateCheckResult(
                    UpdateCheckStatus.UpToDate,
                    null,
                    preservedPairState with { ETag = responseEtag ?? state.ETag, PendingRelease = null });
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.UpToDate,
                    null,
                    preservedPairState with { ETag = responseEtag, PendingRelease = null });
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                DateTimeOffset backoff = rateLimitReset ?? now.AddHours(1);
                return new UpdateCheckResult(
                    UpdateCheckStatus.RateLimited,
                    null,
                    preservedPairState with { RateLimitResetUtc = backoff },
                    $"GitHub API rate limit reached (HTTP {(int)response.StatusCode}).");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Failed,
                    null,
                    preservedPairState,
                    $"Unexpected response from GitHub Releases (HTTP {(int)response.StatusCode}).");
            }

            string json = await ReadBoundedStringAsync(response, 1024 * 1024, timeoutCts.Token).ConfigureAwait(false);
            if (!TryParseRelease(json, currentVersion, out ReleaseInfo? release, out bool upToDate, out string? parseError))
            {
                return upToDate
                    ? new UpdateCheckResult(
                        UpdateCheckStatus.UpToDate,
                        null,
                        preservedPairState with { ETag = responseEtag, PendingRelease = null })
                    : new UpdateCheckResult(UpdateCheckStatus.Failed, null, preservedPairState, parseError);
            }

            UpdateCheckState acceptedState = preservedPairState with
            {
                ETag = responseEtag,
                LastKnownVersion = release!.Version.ToString(),
                PendingRelease = CachedReleaseOffer.FromRelease(release),
            };
            if (!forceCheck
                && SemanticVersion.TryParse(state.DismissedVersion, out SemanticVersion dismissed)
                && release.Version <= dismissed)
            {
                return new UpdateCheckResult(UpdateCheckStatus.Dismissed, release, acceptedState);
            }

            return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, release, acceptedState);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, state, "Timed out while checking for updates.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, null, state, ex.Message);
        }
    }

    public async Task<long> DownloadAssetAsync(
        Uri initialAssetUrl,
        string tagName,
        string expectedFileName,
        SemanticVersion currentVersion,
        string destinationPath,
        long maxBytes,
        IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken,
        Func<Stream>? openExclusiveDestination = null)
    {
        ArgumentNullException.ThrowIfNull(initialAssetUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        if (!config.IsConfigured)
        {
            throw new InvalidOperationException("Update origin is not configured.");
        }

        if (!config.IsAuthorizedReleaseAssetUrl(initialAssetUrl, tagName, expectedFileName))
        {
            throw new InvalidOperationException($"Download URL '{initialAssetUrl}' does not belong to the official repository/tag/asset.");
        }

        using var globalCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        globalCts.CancelAfter(UpdateFeedConfig.MaxDownloadDuration);

        using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(globalCts.Token);
        connectCts.CancelAfter(UpdateFeedConfig.MetadataTimeout);

        HttpResponseMessage response;
        try
        {
            response = await SendAssetRequestWithValidatedRedirectsAsync(
                initialAssetUrl,
                tagName,
                expectedFileName,
                currentVersion,
                connectCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("Timed out while connecting to the download server.");
        }

        using HttpResponseMessage ownedResponse = response;
        if (!ownedResponse.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Download failed with HTTP {(int)ownedResponse.StatusCode}.");
        }

        long? totalBytes = ownedResponse.Content.Headers.ContentLength;
        if (totalBytes is { } declared && (declared < 0 || declared > maxBytes))
        {
            throw new InvalidOperationException($"Download size ({declared} bytes) exceeds the allowed limit ({maxBytes} bytes).");
        }

        if (openExclusiveDestination is null && Path.GetDirectoryName(destinationPath) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }

        await using Stream source = await ownedResponse.Content.ReadAsStreamAsync(globalCts.Token).ConfigureAwait(false);
        await using Stream target = openExclusiveDestination?.Invoke()
            ?? new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long written = 0;
        progress?.Report(new DownloadProgress(0, totalBytes));

        while (true)
        {
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(globalCts.Token);
            readCts.CancelAfter(UpdateFeedConfig.DownloadInactivityTimeout);

            int read;
            try
            {
                read = await source.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    globalCts.IsCancellationRequested
                        ? "Download exceeded the maximum allowed duration."
                        : "Download timed out due to inactivity.");
            }

            if (read == 0)
            {
                break;
            }

            written += read;
            if (written > maxBytes)
            {
                throw new InvalidOperationException($"Downloaded data exceeded the allowed limit ({maxBytes} bytes).");
            }

            await target.WriteAsync(buffer.AsMemory(0, read), globalCts.Token).ConfigureAwait(false);
            progress?.Report(new DownloadProgress(written, totalBytes));
        }

        if (totalBytes is { } expected && written != expected)
        {
            throw new IOException($"Downloaded file is incomplete ({written} of {expected} bytes).");
        }

        await target.FlushAsync(globalCts.Token).ConfigureAwait(false);
        return written;
    }

    private async Task<HttpResponseMessage> SendApiRequestAsync(
        Uri endpoint,
        SemanticVersion currentVersion,
        string? etag,
        CancellationToken cancellationToken)
    {
        Uri current = endpoint;
        for (int hop = 0; hop <= UpdateFeedConfig.MaxRedirects; hop++)
        {
            if (!config.IsAuthorizedApiEndpoint(current))
            {
                throw new InvalidOperationException($"API redirect target '{current}' is not authorized.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Nautic", currentVersion.ToString()));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
            if (!string.IsNullOrWhiteSpace(etag))
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            }

            HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode))
            {
                return response;
            }

            Uri? location = response.Headers.Location;
            response.Dispose();
            if (location is null)
            {
                throw new HttpRequestException("Redirect response did not include a Location header.");
            }

            current = location.IsAbsoluteUri ? location : new Uri(current, location);
        }

        throw new HttpRequestException($"Exceeded maximum redirect count ({UpdateFeedConfig.MaxRedirects}).");
    }

    private async Task<HttpResponseMessage> SendAssetRequestWithValidatedRedirectsAsync(
        Uri startAssetUri,
        string tagName,
        string expectedFileName,
        SemanticVersion currentVersion,
        CancellationToken cancellationToken)
    {
        Uri current = startAssetUri;
        for (int hop = 0; hop <= UpdateFeedConfig.MaxRedirects; hop++)
        {
            if (hop > 0 && !config.IsAuthorizedAssetRedirectUrl(current, tagName, expectedFileName))
            {
                throw new InvalidOperationException($"Redirect target '{current}' is not an authorized release asset or CDN URL.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Nautic", currentVersion.ToString()));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));

            HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!IsRedirect(response.StatusCode))
            {
                return response;
            }

            Uri? location = response.Headers.Location;
            response.Dispose();
            if (location is null)
            {
                throw new HttpRequestException("Redirect response did not include a Location header.");
            }

            current = location.IsAbsoluteUri ? location : new Uri(current, location);
        }

        throw new HttpRequestException($"Exceeded maximum redirect count ({UpdateFeedConfig.MaxRedirects}).");
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static DateTimeOffset? ParseRateLimitReset(HttpResponseMessage response, DateTimeOffset now)
    {
        DateTimeOffset maxAllowed = now.AddDays(1);
        if (response.Headers.RetryAfter is { Delta: { } delta } && delta > TimeSpan.Zero)
        {
            DateTimeOffset candidate = delta > TimeSpan.FromDays(1) ? maxAllowed : now.Add(delta);
            return candidate;
        }

        if (response.Headers.TryGetValues("X-RateLimit-Remaining", out IEnumerable<string>? remValues)
            && int.TryParse(remValues.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int remaining)
            && remaining <= 0
            && response.Headers.TryGetValues("X-RateLimit-Reset", out IEnumerable<string>? resetValues)
            && long.TryParse(resetValues.FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long epoch))
        {
            long minEpoch = now.ToUnixTimeSeconds();
            long maxEpoch = maxAllowed.ToUnixTimeSeconds();
            if (epoch >= minEpoch && epoch <= maxEpoch)
            {
                return DateTimeOffset.FromUnixTimeSeconds(epoch);
            }

            return now.AddHours(1);
        }

        return null;
    }

    private static async Task<string> ReadBoundedStringAsync(HttpResponseMessage response, int maxBytes, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is > 0 and var declared && declared > maxBytes)
        {
            throw new InvalidOperationException("GitHub metadata response exceeds size limit.");
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                throw new InvalidOperationException("GitHub metadata response exceeds size limit.");
            }

            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private bool TryParseRelease(string json, SemanticVersion currentVersion, out ReleaseInfo? release, out bool upToDate, out string? error)
    {
        release = null;
        upToDate = false;
        error = null;

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            error = "Release metadata is not a JSON object.";
            return false;
        }

        if (!TryGetStrictBool(root, "draft", out bool isDraft)
            || !TryGetStrictBool(root, "prerelease", out bool isPrerelease))
        {
            error = "Release metadata is missing valid boolean 'draft' or 'prerelease' fields.";
            return false;
        }

        if (isDraft || isPrerelease)
        {
            upToDate = true;
            return false;
        }

        string? tagName = GetString(root, "tag_name");
        if (string.IsNullOrWhiteSpace(tagName) || !SemanticVersion.TryParse(tagName, out SemanticVersion candidate))
        {
            error = $"Release tag '{tagName}' is not a valid stable semantic version.";
            return false;
        }

        if (candidate <= currentVersion)
        {
            upToDate = true;
            return false;
        }

        string expectedZip = UpdateFeedConfig.ExpectedZipName(candidate);
        string expectedSig = UpdateFeedConfig.ExpectedSignatureName(candidate);

        Uri? zipUrl = null;
        long zipSize = 0;
        string? zipDigest = null;
        Uri? sigUrl = null;
        long sigSize = 0;

        if (!root.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
        {
            error = "Release metadata does not list downloadable assets.";
            return false;
        }

        foreach (JsonElement asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? name = GetString(asset, "name");
            string? urlText = GetString(asset, "browser_download_url");
            long size = GetInt64(asset, "size");
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            if (string.Equals(name, expectedZip, StringComparison.Ordinal))
            {
                if (zipUrl is not null)
                {
                    error = $"Release metadata contains duplicate '{expectedZip}' assets.";
                    return false;
                }

                if (!Uri.TryCreate(urlText, UriKind.Absolute, out Uri? assetUri)
                    || !config.IsAuthorizedReleaseAssetUrl(assetUri, tagName, expectedZip))
                {
                    error = $"Release archive URL '{urlText}' does not match the official repository/tag/asset.";
                    return false;
                }

                if (size <= 0 || size > UpdateFeedConfig.MaxZipBytes)
                {
                    error = $"Release archive size ({size} bytes) is out of range.";
                    return false;
                }

                zipUrl = assetUri;
                zipSize = size;
                zipDigest = ParseGitHubSha256Digest(GetString(asset, "digest"));
            }
            else if (string.Equals(name, expectedSig, StringComparison.Ordinal))
            {
                if (sigUrl is not null)
                {
                    error = $"Release metadata contains duplicate '{expectedSig}' assets.";
                    return false;
                }

                if (!Uri.TryCreate(urlText, UriKind.Absolute, out Uri? assetUri)
                    || !config.IsAuthorizedReleaseAssetUrl(assetUri, tagName, expectedSig))
                {
                    error = $"Release signature URL '{urlText}' does not match the official repository/tag/asset.";
                    return false;
                }

                if (size <= 0 || size > UpdateFeedConfig.MaxSignatureBytes)
                {
                    error = $"Release signature size ({size} bytes) is out of range.";
                    return false;
                }

                sigUrl = assetUri;
                sigSize = size;
            }
        }

        if (zipUrl is null)
        {
            error = $"Release {candidate} does not contain '{expectedZip}'.";
            return false;
        }

        if (sigUrl is null)
        {
            error = $"Release {candidate} does not contain required signature '{expectedSig}'.";
            return false;
        }

        Uri? notesUrl = null;
        string? htmlUrlText = GetString(root, "html_url");
        if (Uri.TryCreate(htmlUrlText, UriKind.Absolute, out Uri? parsedNotes)
            && config.IsAuthorizedReleaseNotesUrl(parsedNotes))
        {
            notesUrl = parsedNotes;
        }

        release = new ReleaseInfo(
            candidate,
            tagName,
            zipUrl,
            expectedZip,
            zipSize,
            zipDigest,
            sigUrl,
            expectedSig,
            sigSize,
            notesUrl);
        return true;
    }

    private static string? ParseGitHubSha256Digest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
        {
            return null;
        }

        const string prefix = "sha256:";
        if (!digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string hex = digest[prefix.Length..].Trim();
        return UpdateSignature.IsValidSha256Hex(hex) ? hex.ToLowerInvariant() : null;
    }

    private static bool TryGetStrictBool(JsonElement obj, string name, out bool value)
    {
        value = false;
        if (!obj.TryGetProperty(name, out JsonElement prop))
        {
            return false;
        }

        if (prop.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }

        if (prop.ValueKind == JsonValueKind.False)
        {
            value = false;
            return true;
        }

        return false;
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;

    private static long GetInt64(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out long v) ? v : 0;
}
