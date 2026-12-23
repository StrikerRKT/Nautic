using Nautic.Core.Library;
using Nautic.Dolphin.Installation;

namespace Nautic.Dolphin.Tools;

public sealed class GameSourceReader(DolphinToolClient tool, BannerCache banners, string scratchDirectory)
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _cacheWarnings = new();

    public IReadOnlyList<string> CacheWarnings => [.. _cacheWarnings];

    public IReadOnlyList<string> Keys { get; private set; } = [];

    public async Task<IReadOnlyList<GameSource>> ReadAsync(IEnumerable<(string Path, DiscHeader Header)> games, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(games);
        var list = games.ToList();
        var found = new byte[]?[list.Count];
        var keys = new string?[list.Count];
        var pending = new List<int>();
        for (int i = 0; i < list.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (path, header) = list[i];
            if (FileStamp.Of(path) is not { } stamp)
            {
                continue;
            }

            string key = BannerCache.Key(header.GameId ?? string.Empty, header.Revision, path, stamp);
            keys[i] = key;
            found[i] = banners.TryGet(key);
            if (found[i] is null && !banners.IsKnownMissing(key, tool.Identity))
            {
                pending.Add(i);
            }
        }

        Keys = [.. keys.OfType<string>()];

        var options = new ParallelOptions { MaxDegreeOfParallelism = DolphinToolClient.MaxParallel, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(pending, options, async (i, token) =>
        {
            var result = await tool.ExtractOpeningBannerAsync(list[i].Path, scratchDirectory, token).ConfigureAwait(false);
            found[i] = result.Banner;
            try
            {
                if (result.Banner is not null)
                {
                    banners.Set(keys[i]!, result.Banner);
                }
                else if (result.NoBanner)
                {
                    banners.SetMissing(keys[i]!, tool.Identity);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _cacheWarnings.Enqueue($"Banner cache not saved for {Path.GetFileName(list[i].Path)} ({ex.Message}); the banner is used from memory.");
            }
        }).ConfigureAwait(false);

        return [.. list.Select((game, i) => new GameSource(game.Path, game.Header, found[i]))];
    }
}
