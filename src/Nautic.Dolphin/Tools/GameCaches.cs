using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nautic.Core.Library;
using Nautic.Dolphin.Installation;
using Nautic.Core.Storage;

namespace Nautic.Dolphin.Tools;

public sealed class HeaderCache
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private readonly string _file;
    private readonly Dictionary<string, Entry> _entries;
    private readonly HashSet<string> _removed = new(StringComparer.OrdinalIgnoreCase);
    private bool _dirty;

    private HeaderCache(string file, Dictionary<string, Entry> entries, bool dirty = false, bool loadedFromFile = false)
    {
        _file = file;
        _entries = entries;
        _dirty = dirty;
        LoadedFromFile = loadedFromFile;
    }

    public int Count => _entries.Count;

    public bool LoadedFromFile { get; }

    public bool HasChanges => _dirty;

    public static HeaderCache Empty(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        return new HeaderCache(file, new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase), dirty: true);
    }

    public static HeaderCache Load(string file)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        try
        {
            var entries = File.Exists(file)
                ? JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(file), Options)
                : null;
            return new HeaderCache(file, new Dictionary<string, Entry>(entries ?? [], StringComparer.OrdinalIgnoreCase), loadedFromFile: entries is not null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new HeaderCache(file, new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase), dirty: ex is JsonException);
        }
    }

    public DiscHeader? TryGet(string gamePath, FileStamp stamp) =>
        _entries.TryGetValue(Key(gamePath), out var entry) && entry.Stamp == stamp ? entry.Header : null;

    public DiscHeader? TryGetStale(string gamePath) =>
        _entries.TryGetValue(Key(gamePath), out var entry) ? entry.Header : null;

    public void Set(string gamePath, FileStamp stamp, DiscHeader header) => Put(gamePath, new Entry(stamp, header));

    public bool IsKnownNotADisc(string gamePath, FileStamp stamp, FileStamp tool) =>
        _entries.TryGetValue(Key(gamePath), out var entry) && entry.Stamp == stamp && entry.Header is null && entry.NotADiscBy == tool;

    public void SetNotADisc(string gamePath, FileStamp stamp, FileStamp tool) => Put(gamePath, new Entry(stamp, null, tool));

    public int RemoveVanished(IEnumerable<string> completeFolders, bool recursive, IReadOnlySet<string> listedFiles)
    {
        ArgumentNullException.ThrowIfNull(completeFolders);
        ArgumentNullException.ThrowIfNull(listedFiles);
        var roots = completeFolders.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).ToList();
        var gone = _entries.Keys.Where(path =>
            !listedFiles.Contains(path)
            && roots.Any(root => Inside(path, root, recursive))
            && !File.Exists(path)).ToList();
        foreach (string path in gone)
        {
            _entries.Remove(path);
            _removed.Add(path);
        }

        _dirty |= gone.Count > 0;
        return gone.Count;

        static bool Inside(string path, string root, bool recursive)
        {
            string? parent = Path.GetDirectoryName(path);
            if (parent is null)
            {
                return false;
            }

            return string.Equals(Path.TrimEndingDirectorySeparator(parent), root, StringComparison.OrdinalIgnoreCase)
                || (recursive && path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }
    }

    public IEnumerable<string> BannerKeys() =>
        _entries.Where(e => e.Value.Header is not null)
            .Select(e => BannerCache.Key(e.Value.Header!.GameId ?? string.Empty, e.Value.Header.Revision, e.Key, e.Value.Stamp));

    public bool Save()
    {
        if (!_dirty)
        {
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
        KeepEntriesAddedMeanwhile();
        AtomicFile.Write(_file, temp => File.WriteAllText(temp, JsonSerializer.Serialize(_entries, Options)));
        _dirty = false;
        _removed.Clear();
        return true;
    }

    private void KeepEntriesAddedMeanwhile()
    {
        try
        {
            if (!File.Exists(_file)
                || JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_file), Options) is not { } onDisk)
            {
                return;
            }

            foreach (var (path, entry) in onDisk)
            {
                if (!_entries.ContainsKey(path) && !_removed.Contains(path))
                {
                    _entries[path] = entry;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string Key(string gamePath) => Path.GetFullPath(gamePath);

    private void Put(string gamePath, Entry entry)
    {
        string key = Key(gamePath);
        if (!_entries.TryGetValue(key, out var current) || current != entry)
        {
            _entries[key] = entry;
            _dirty = true;
        }
    }

    private sealed record Entry(
        [property: JsonPropertyName("stamp")] FileStamp Stamp,
        [property: JsonPropertyName("header")] DiscHeader? Header,
        [property: JsonPropertyName("notADiscBy")] FileStamp? NotADiscBy = null);
}

public sealed class BannerCache(string directory)
{
    public string Directory { get; } = directory;

    public bool Refresh { get; init; }

    public static string Key(string gameId, int revision, string gamePath, FileStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(gameId);
        string identity = FormattableString.Invariant($"{Path.GetFullPath(gamePath).ToUpperInvariant()}|{stamp.Length}|{stamp.LastWriteUtcTicks}");
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
        string safeId = new(gameId.Where(char.IsAsciiLetterOrDigit).Take(6).ToArray());
        return FormattableString.Invariant($"{(safeId.Length > 0 ? safeId : "NOID")}_r{revision}_{hash}");
    }

    public byte[]? TryGet(string key)
    {
        string path = PathOf(key);
        if (Refresh)
        {
            return null;
        }

        try
        {
            return File.Exists(path) && new FileInfo(path).Length is > 0 and <= DolphinToolClient.MaxBannerBytes ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool IsKnownMissing(string key, FileStamp tool)
    {
        if (Refresh)
        {
            return false;
        }

        try
        {
            string marker = PathOf(key, MissingExtension);
            return File.Exists(marker) && File.ReadAllText(marker) == Stamp(tool);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void SetMissing(string key, FileStamp tool)
    {
        System.IO.Directory.CreateDirectory(Directory);
        AtomicFile.WriteAllText(PathOf(key, MissingExtension), Stamp(tool));
    }

    public void Set(string key, byte[] banner)
    {
        ArgumentNullException.ThrowIfNull(banner);
        System.IO.Directory.CreateDirectory(Directory);
        AtomicFile.WriteAllBytes(PathOf(key), banner);
    }

    public int Prune(IEnumerable<string> liveKeys, TimeSpan minimumAge)
    {
        ArgumentNullException.ThrowIfNull(liveKeys);
        if (!CacheFiles.IsPlainDirectory(Directory))
        {
            return 0;
        }

        var keep = new HashSet<string>(liveKeys, StringComparer.OrdinalIgnoreCase);
        int removed = 0;
        foreach (var file in CacheFiles.PlainFiles(Directory))
        {
            if (CacheFiles.BannerFileName().IsMatch(file.Name)
                && !keep.Contains(Path.GetFileNameWithoutExtension(file.Name))
                && CacheFiles.IsOlderThan(file, minimumAge)
                && CacheFiles.TryDelete(file))
            {
                removed++;
            }
        }

        return removed;
    }

    private const string MissingExtension = ".none";

    private string PathOf(string key, string extension = ".bnr") => Path.Combine(Directory, key + extension);

    private static string Stamp(FileStamp tool) => FormattableString.Invariant($"{tool.Length}|{tool.LastWriteUtcTicks}");
}
