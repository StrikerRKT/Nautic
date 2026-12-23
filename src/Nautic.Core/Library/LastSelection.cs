using System.Text.Json;
using System.Text.Json.Serialization;
using Nautic.Core.Storage;

namespace Nautic.Core.Library;

public sealed record LastSelection(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("gameId")] string GameId)
{
    public static LastSelection Of(ManifestEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new LastSelection(entry.Path, entry.Kind == EntryKind.Game ? entry.GameId : string.Empty);
    }

    public int? FindIn(IReadOnlyList<ManifestEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var byPath = entries.FirstOrDefault(e => e.Kind != EntryKind.Folder && string.Equals(e.Path, Path, StringComparison.OrdinalIgnoreCase));
        var match = byPath ?? (GameId.Length == 0 ? null
            : entries.FirstOrDefault(e => e.Kind == EntryKind.Game && string.Equals(e.GameId, GameId, StringComparison.Ordinal)));
        return match?.Index;
    }

    public static LastSelection? Load(string file)
    {
        try
        {
            if (!File.Exists(file) || new FileInfo(file).Length > 64 * 1024)
            {
                return null;
            }

            var read = JsonSerializer.Deserialize<LastSelection>(File.ReadAllText(file));
            return read is { Path.Length: > 0 } ? read with { GameId = read.GameId ?? string.Empty } : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    public bool Save(string file)
    {
        if (Load(file) == this)
        {
            return false;
        }

        AtomicFile.WriteAllText(file, JsonSerializer.Serialize(this));
        return true;
    }
}
