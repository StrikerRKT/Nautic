using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nautic.Core.Library;

public sealed record ManifestEntry(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("game_id")] string GameId,
    [property: JsonPropertyName("game_name")] string GameName,
    [property: JsonPropertyName("full_game_name")] string FullGameName,
    [property: JsonPropertyName("company")] string Company,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("kind"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault), JsonConverter(typeof(JsonStringEnumConverter<EntryKind>))] EntryKind Kind = EntryKind.Game);

public sealed record GameManifest(
    [property: JsonPropertyName("contract_id")] string ContractId,
    [property: JsonPropertyName("game_count")] int GameCount,
    [property: JsonPropertyName("games")] IReadOnlyList<ManifestEntry> Games)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static GameManifest FromLibrary(GameLibrary library, string contractId)
    {
        ArgumentNullException.ThrowIfNull(library);
        var games = library.Entries
            .Select((e, i) => new ManifestEntry(i, e.GameId, e.GameName, e.FullGameName, e.FullCompany, e.Path, e.Kind))
            .ToList();
        return new GameManifest(contractId, games.Count, games);
    }

    public bool TryGetEntry(int index, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ManifestEntry? entry)
    {
        entry = index >= 0 && index < Games.Count ? Games[index] : null;
        return entry is not null;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Options);
}
