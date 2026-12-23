using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Nautic.Core.GameCube;
using Nautic.Core.Library;
using Nautic.Core.Storage;
using Nautic.Dolphin.Installation;
using Nautic.Dolphin.Processes;
using Nautic.Dolphin.Tools;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Services;

internal sealed class BannerImages(DataDirectories data, IProcessRunner runner) : IDisposable
{
    private const int MemoryEntries = 512;

    private readonly SemaphoreSlim extractions = new(DolphinToolClient.MaxParallel);
    private readonly Lock gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, ImageSource? Image)>> memory = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, ImageSource? Image)> recent = new();
    private DolphinToolClient? tool;
    private string? toolExecutable;

    public void Dispose() => extractions.Dispose();

    public static BannerImages? Current { get; set; }

    public void UseDolphin(string? executable)
    {
        lock (gate)
        {
            if (string.Equals(executable, toolExecutable, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            toolExecutable = executable;
            var installation = executable is null ? null : DolphinInstallation.Inspect(executable).Installation;
            tool = installation is null ? null : new DolphinToolClient(installation, runner);
        }
    }

    public async Task<ImageSource?> GetAsync(GameItem game, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(game);
        string? path = game.IsProgram ? game.BannerPath : game.FilePath;
        if (path is null)
        {
            return null;
        }

        string memoryKey = path;
        lock (gate)
        {
            if (memory.TryGetValue(memoryKey, out var node))
            {
                recent.Remove(node);
                recent.AddFirst(node);
                return node.Value.Image;
            }
        }

        (ImageSource? image, bool final) = await Task.Run(() => LoadAsync(game, path, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (final)
        {
            Remember(memoryKey, image);
        }

        return image;
    }

    private async Task<(ImageSource? Image, bool Final)> LoadAsync(GameItem game, string path, CancellationToken cancellationToken)
    {
        if (game.IsProgram)
        {
            try
            {
                var info = new FileInfo(path);
                return (info.Exists && info.Length <= DolphinToolClient.MaxBannerBytes ? Decode(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)) : null, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (null, false);
            }
        }

        if (FileStamp.Of(path) is not { } stamp)
        {
            return (null, false);
        }

        var cache = new BannerCache(data.BannerCache);
        string key = BannerCache.Key(game.HasGameId ? game.GameId : string.Empty, game.Revision, path, stamp);
        if (cache.TryGet(key) is { } cached)
        {
            return (Decode(cached), true);
        }

        DolphinToolClient? client;
        lock (gate)
        {
            client = tool;
        }

        if (client is null || cache.IsKnownMissing(key, client.Identity))
        {
            return (null, client is not null);
        }

        await extractions.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(data.Scratch);
            var header = new DiscHeader(game.HasGameId ? game.GameId : null, game.Title, game.Revision, game.Region);
            var read = await new GameSourceReader(client, cache, data.Scratch).ReadAsync([(path, header)], cancellationToken).ConfigureAwait(false);
            byte[]? banner = read[0].OpeningBnr;
            return (banner is null ? null : Decode(banner), banner is not null || cache.IsKnownMissing(key, client.Identity));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (null, false);
        }
        finally
        {
            extractions.Release();
        }
    }

    internal static BitmapSource? Decode(byte[] bnr)
    {
        int end = OpeningBanner.PixelOffset + Rgb5a3.BannerBytes;
        if (bnr.Length < end || bnr[0] != (byte)'B' || bnr[1] != (byte)'N' || bnr[2] != (byte)'R' || bnr[3] is not ((byte)'1' or (byte)'2'))
        {
            return null;
        }

        byte[] rgba = Rgb5a3.DecodeTiled(bnr.AsSpan(OpeningBanner.PixelOffset, Rgb5a3.BannerBytes));
        for (int i = 0; i < rgba.Length; i += 4)
        {
            (rgba[i], rgba[i + 2]) = (rgba[i + 2], rgba[i]);
        }

        var image = BitmapSource.Create(Rgb5a3.BannerWidth, Rgb5a3.BannerHeight, 96, 96, PixelFormats.Bgra32, null, rgba, Rgb5a3.BannerWidth * 4);
        image.Freeze();
        return image;
    }

    private void Remember(string key, ImageSource? image)
    {
        lock (gate)
        {
            if (memory.TryGetValue(key, out var existing))
            {
                recent.Remove(existing);
            }

            memory[key] = recent.AddFirst((key, image));
            while (recent.Count > MemoryEntries)
            {
                memory.Remove(recent.Last!.Value.Key);
                recent.RemoveLast();
            }
        }
    }
}
