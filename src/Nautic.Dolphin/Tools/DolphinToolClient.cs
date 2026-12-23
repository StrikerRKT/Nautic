using System.Text.Json;
using Nautic.Core.Library;
using Nautic.Dolphin.Installation;
using Nautic.Dolphin.Processes;

namespace Nautic.Dolphin.Tools;

public sealed record HeaderResult(DiscHeader? Header, bool NotADisc = false);

public sealed record BannerResult(byte[]? Banner, bool NoBanner = false);

public sealed class DolphinToolClient(DolphinInstallation installation, IProcessRunner runner)
{
    public const string OpeningBanner = "opening.bnr";

    public const int MaxBannerBytes = 64 * 1024;

    public const int MaxParallel = 4;

    private const string NothingExtracted = "No file/folder was extracted";

    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ExtractTimeout = TimeSpan.FromSeconds(60);

    public int HeaderAttempts { get; init; } = 3;

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(250);

    public FileStamp Identity => installation.DolphinToolStamp;

    public async Task<HeaderResult> ReadHeaderAsync(string gamePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gamePath);
        for (int attempt = 1; attempt <= HeaderAttempts; attempt++)
        {
            var result = await runner.RunAsync(
                new ProcessRequest(installation.DolphinToolPath, ["header", "-i", gamePath, "-j"], HeaderTimeout),
                cancellationToken).ConfigureAwait(false);
            if (result.Succeeded && ParseHeaderJson(result.StandardOutput) is { } header)
            {
                return new HeaderResult(header);
            }

            if (result.Succeeded && IsEmptyObject(result.StandardOutput))
            {
                return new HeaderResult(null, NotADisc: true);
            }

            if (attempt < HeaderAttempts)
            {
                await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        return new HeaderResult(null);
    }

    public async Task<BannerResult> ExtractOpeningBannerAsync(string gamePath, string scratchRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gamePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(scratchRoot);
        string scratch = Path.Combine(scratchRoot, "bnr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            var result = await runner.RunAsync(
                new ProcessRequest(installation.DolphinToolPath, ["extract", "-i", gamePath, "-o", scratch, "-s", OpeningBanner, "-q"], ExtractTimeout),
                cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                bool nothing = !result.TimedOut && (result.StandardError + result.StandardOutput).Contains(NothingExtracted, StringComparison.Ordinal);
                return new BannerResult(null, NoBanner: nothing);
            }

            string? file = Directory.EnumerateFiles(scratch, OpeningBanner, SearchOption.AllDirectories).FirstOrDefault();
            if (file is null || new FileInfo(file).Length is 0 or > MaxBannerBytes)
            {
                return new BannerResult(null, NoBanner: true);
            }

            return new BannerResult(await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            TryDelete(scratch);
        }
    }

    public static DiscHeader? ParseHeaderJson(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || (!root.TryGetProperty("game_id", out _) && !root.TryGetProperty("internal_name", out _)))
            {
                return null;
            }

            return new DiscHeader(
                GetString(root, "game_id"),
                GetString(root, "internal_name"),
                root.TryGetProperty("revision", out var revision) && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt32(out int rev) ? rev : 0,
                GetString(root, "region"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsEmptyObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && !document.RootElement.EnumerateObject().Any();
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
