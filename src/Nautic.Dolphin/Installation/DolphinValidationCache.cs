using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nautic.Dolphin.Processes;
using Nautic.Dolphin.Tools;
using Nautic.Core.Storage;

namespace Nautic.Dolphin.Installation;

public sealed record DolphinIdentity(
    [property: JsonPropertyName("dolphin")] string ExecutablePath,
    [property: JsonPropertyName("dolphinLength")] long ExecutableLength,
    [property: JsonPropertyName("dolphinLastWriteUtcTicks")] long ExecutableLastWriteUtcTicks,
    [property: JsonPropertyName("dolphinFileVersion")] string? ExecutableFileVersion,
    [property: JsonPropertyName("dolphinTool")] string ToolPath,
    [property: JsonPropertyName("dolphinToolLength")] long ToolLength,
    [property: JsonPropertyName("dolphinToolLastWriteUtcTicks")] long ToolLastWriteUtcTicks)
{
    public static DolphinIdentity? Read(DolphinInstallation installation)
    {
        ArgumentNullException.ThrowIfNull(installation);
        string exe = Path.GetFullPath(installation.ExecutablePath);
        string tool = Path.GetFullPath(installation.DolphinToolPath);
        if (FileStamp.Of(exe) is not { } e || FileStamp.Of(tool) is not { } t)
        {
            return null;
        }

        return new DolphinIdentity(exe, e.Length, e.LastWriteUtcTicks, FileVersion(exe), tool, t.Length, t.LastWriteUtcTicks);
    }

    public string? DifferenceFrom(DolphinIdentity stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        if (!string.Equals(ExecutablePath, stored.ExecutablePath, StringComparison.OrdinalIgnoreCase))
        {
            return "another Dolphin.exe path";
        }

        if (ExecutableLength != stored.ExecutableLength || ExecutableLastWriteUtcTicks != stored.ExecutableLastWriteUtcTicks
            || !string.Equals(ExecutableFileVersion ?? string.Empty, stored.ExecutableFileVersion ?? string.Empty, StringComparison.Ordinal))
        {
            return "Dolphin.exe changed (size, date or version)";
        }

        if (!string.Equals(ToolPath, stored.ToolPath, StringComparison.OrdinalIgnoreCase))
        {
            return "another DolphinTool.exe path";
        }

        return ToolLength != stored.ToolLength || ToolLastWriteUtcTicks != stored.ToolLastWriteUtcTicks
            ? "DolphinTool.exe changed (size or date)"
            : null;
    }

    private static string? FileVersion(string path)
    {
        try
        {
            string? version = FileVersionInfo.GetVersionInfo(path).FileVersion;
            return string.IsNullOrWhiteSpace(version) ? null : version.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

public enum DolphinValidationSource
{
    Probed,

    Memory,

    File,
}

public sealed record DolphinValidation(DolphinCapabilities Capabilities, DolphinValidationSource Source, string? Reason = null, string? Warning = null)
{
    public string Describe() => Source switch
    {
        DolphinValidationSource.Memory => "Dolphin validation: reused (same installation, this process).",
        DolphinValidationSource.File => "Dolphin validation: reused from cache\\dolphin.json (same installation).",
        _ => $"Dolphin validation: probed (3 processes); {Reason}." + (Warning is null ? string.Empty : " " + Warning),
    };
}

public sealed class DolphinValidationCache : IDisposable
{
    public const int FormatVersion = 1;

    private static readonly ConcurrentDictionary<string, DolphinValidationCache> Shared = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Entry? _memory;

    public DolphinValidationCache(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        File = Path.GetFullPath(file);
    }

    public string File { get; }

    public static DolphinValidationCache For(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        return Shared.GetOrAdd(Path.GetFullPath(file), f => new DolphinValidationCache(f));
    }

    public async Task<DolphinValidation> GetAsync(DolphinInstallation installation, IProcessRunner runner, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installation);
        ArgumentNullException.ThrowIfNull(runner);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var before = DolphinIdentity.Read(installation);
            string reason;
            if (before is null)
            {
                reason = "Dolphin.exe or DolphinTool.exe is missing";
            }
            else if (_memory is { } memory && before.DifferenceFrom(memory.Identity) is null)
            {
                return new DolphinValidation(DolphinVersionProbe.Interpret(memory.Answers), DolphinValidationSource.Memory);
            }
            else
            {
                (var stored, reason) = Load(before);
                if (stored is not null)
                {
                    _memory = stored;
                    return new DolphinValidation(DolphinVersionProbe.Interpret(stored.Answers), DolphinValidationSource.File);
                }
            }

            var answers = await new DolphinVersionProbe(runner).AskAsync(installation, cancellationToken).ConfigureAwait(false);
            var capabilities = DolphinVersionProbe.Interpret(answers);
            if (!answers.IsComplete)
            {
                return new DolphinValidation(capabilities, DolphinValidationSource.Probed, reason + "; answers incomplete or not recognised, not kept");
            }

            var after = DolphinIdentity.Read(installation);
            if (before is null || after is null || after.DifferenceFrom(before) is not null)
            {
                return new DolphinValidation(capabilities, DolphinValidationSource.Probed, reason + "; the installation changed during the check, not kept");
            }

            var entry = new Entry(FormatVersion, before, answers, DateTime.UtcNow);
            _memory = entry;
            return new DolphinValidation(capabilities, DolphinValidationSource.Probed, reason, Save(entry));
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private (Entry? Entry, string Reason) Load(DolphinIdentity identity)
    {
        Entry? entry;
        try
        {
            if (!System.IO.File.Exists(File))
            {
                return (null, "no cache entry");
            }

            using var document = JsonDocument.Parse(System.IO.File.ReadAllText(File));
            if (!document.RootElement.TryGetProperty("format", out var format) || !format.TryGetInt32(out int version) || version != FormatVersion)
            {
                return (null, "cache format not supported");
            }

            entry = document.RootElement.Deserialize<Entry>(Options);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (null, "cache file unreadable");
        }

        if (entry?.Identity is null || entry.Answers is null || !entry.Answers.IsComplete)
        {
            return (null, "cache file incomplete");
        }

        return identity.DifferenceFrom(entry.Identity) is { } difference ? (null, difference) : (entry, string.Empty);
    }

    private string? Save(Entry entry)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            AtomicFile.Write(File, temp => System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(entry, Options)));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Warning: Dolphin validation not saved ({ex.Message}); the next start checks Dolphin again.";
        }
    }

    private sealed record Entry(
        [property: JsonPropertyName("format")] int Format,
        [property: JsonPropertyName("installation")] DolphinIdentity Identity,
        [property: JsonPropertyName("answers")] DolphinProbeAnswers Answers,
        [property: JsonPropertyName("checkedUtc")] DateTime CheckedUtc);
}
