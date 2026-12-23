using System.Runtime.CompilerServices;
using Nautic.Core.Session;
using Nautic.Dolphin.Gecko;

namespace Nautic.Dolphin.Session;

public sealed class GeckoMenuChannel(GeckoLinkClient client) : IMenuChannel
{
    public async Task<IMenuLink?> ConnectAsync(IEmulatorInstance menu, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(menu);
        var connection = await client.ConnectAsync(() => !menu.HasExited, menu.ProcessId, cancellationToken).ConfigureAwait(false);
        return connection is null ? null : new GeckoMenuLink(connection);
    }

    public const string BlobErrorPrefix = "BLOB:ERR:";

    public const string SelectedPrefix = "NAV:";

    public static MenuSignal ToSignal(GeckoMessage message) => message switch
    {
        GeckoMessage.Ready r => new MenuSignal.Ready(r.GameCount),
        GeckoMessage.Launch l => new MenuSignal.Launch(l.Index),
        GeckoMessage.Debug d when d.Text.StartsWith(BlobErrorPrefix, StringComparison.Ordinal)
            => new MenuSignal.ListRejected(d.Text[BlobErrorPrefix.Length..]),
        GeckoMessage.Debug d when d.Text.StartsWith(SelectedPrefix, StringComparison.Ordinal)
            && int.TryParse(d.Text.AsSpan(SelectedPrefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int selected)
            => new MenuSignal.Selected(selected),
        GeckoMessage.Debug d => new MenuSignal.Info(d.Text),
        GeckoMessage.Hello h => new MenuSignal.Info($"HELLO ({h.Payload.Length} bytes)"),
        GeckoMessage.Unknown u => new MenuSignal.Invalid($"unknown command 0x{u.Command:X2} ({u.Payload.Length} bytes)"),
        GeckoMessage.Malformed m => new MenuSignal.Invalid(m.Reason),
        _ => new MenuSignal.Invalid(message?.GetType().Name ?? "null"),
    };

    private sealed class GeckoMenuLink(GeckoConnection connection) : IMenuLink
    {
        public async IAsyncEnumerable<MenuSignal> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var message in connection.ReadMessagesAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return ToSignal(message);
            }
        }

        public void Dispose() => connection.Dispose();
    }
}
