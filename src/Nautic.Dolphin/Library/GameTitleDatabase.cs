using System.Collections.Concurrent;
using Nautic.Dolphin.Installation;

namespace Nautic.Dolphin.Library;

public sealed class GameTitleDatabase
{
    public const long MaxFileBytes = 8 * 1024 * 1024;

    private const string Fallback = "en";
    private static readonly ConcurrentDictionary<string, (FileStamp? Stamp, IReadOnlyDictionary<string, string> Titles)> Files = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _sysDirectory;

    public GameTitleDatabase(string sysDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sysDirectory);
        _sysDirectory = sysDirectory;
    }

    public static GameTitleDatabase For(DolphinInstallation installation)
    {
        ArgumentNullException.ThrowIfNull(installation);
        return new GameTitleDatabase(Path.Combine(Path.GetDirectoryName(installation.ExecutablePath)!, "Sys"));
    }

    public string? Find(string? gameId, string language)
    {
        if (gameId is not { Length: >= 4 } || string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        string id = gameId.Trim().ToUpperInvariant();
        string lang = language.Trim().ToLowerInvariant();
        return (lang != Fallback && Titles(lang).TryGetValue(id, out string? local) ? local : null)
            ?? (Titles(Fallback).TryGetValue(id, out string? english) ? english : null);
    }

    public static IReadOnlyDictionary<string, string> Parse(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var titles = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string line in lines)
        {
            int equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals < 0)
            {
                continue;
            }

            string key = line[..equals].Trim().TrimStart('﻿').ToUpperInvariant();
            string value = line[(equals + 1)..].Trim();
            if (key.Length >= 4 && value.Length > 0)
            {
                titles.TryAdd(key, value);
            }
        }

        return titles;
    }

    private IReadOnlyDictionary<string, string> Titles(string language)
    {
        if (language.Any(c => !char.IsAsciiLetter(c) && c != '_'))
        {
            return Empty;
        }

        string file = Path.Combine(_sysDirectory, $"wiitdb-{language}.txt");
        var stamp = FileStamp.Of(file);
        if (Files.TryGetValue(file, out var known) && known.Stamp == stamp)
        {
            return known.Titles;
        }

        if (Read(file, stamp) is not { } titles)
        {
            return Empty;
        }

        Files[file] = (stamp, titles);
        return titles;
    }

    private static IReadOnlyDictionary<string, string>? Read(string file, FileStamp? stamp)
    {
        if (stamp is not { Length: > 0 and <= MaxFileBytes })
        {
            return Empty;
        }

        try
        {
            return Parse(File.ReadLines(file, System.Text.Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();
}
