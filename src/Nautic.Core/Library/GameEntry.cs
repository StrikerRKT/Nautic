using Nautic.Core.GameCube;

namespace Nautic.Core.Library;

public sealed record DiscHeader(string? GameId, string? InternalName, int Revision, string? Region);

public sealed record GameSource(string Path, DiscHeader? Header, byte[]? OpeningBnr, EntryKind Kind = EntryKind.Game)
{
    public MenuFormat Format { get; init; }
}

public enum EntryKind
{
    Game,

    Program,

    App,

    Folder,
}

[Flags]
public enum GameIssues
{
    None = 0,

    InvalidGameId = 1,

    NoBanner = 2,
}

public enum SkipReason
{
    UnsupportedExtension,
    ExceedsLimit,
    UnreadableHeader,

    InvalidRevision,

    Duplicate,

    WiiGame,

    NotADisc,

    Unreadable,
}

public sealed record SkippedGame(string Path, SkipReason Reason);

public sealed record GameEntry(
    string GameId,
    byte DiscNumber,
    byte DiscVersion,
    BannerType BannerType,
    string GameName,
    string Company,
    string FullGameName,
    string FullCompany,
    string Description,
    byte[]? BannerPixels,
    string Path,
    GameIssues Issues = GameIssues.None,
    BannerTextBytes? ShiftJisText = null,
    EntryKind Kind = EntryKind.Game,
    int Parent = -1)
{
    public MenuFormat Format { get; init; }
}
