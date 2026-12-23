using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;

namespace Nautic.Dolphin.Gecko;

public sealed class GeckoLinkClient
{
    public const int FirstPort = 55020;

    public const int LastPort = 55030;

    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromMilliseconds(150);

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(200);

    public int FirstPortToTry { get; init; } = FirstPort;

    public int LastPortToTry { get; init; } = LastPort;

    public Func<int, int?>? PortOwner { get; init; }

    public Func<IPEndPoint, IPEndPoint, int?>? ConnectionOwner { get; init; }

    public async Task<GeckoConnection?> ConnectAsync(Func<bool> isTargetAlive, int? expectedProcessId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(isTargetAlive);
        while (isTargetAlive())
        {
            for (int port = FirstPortToTry; port <= LastPortToTry; port++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!isTargetAlive())
                {
                    return null;
                }

                if (expectedProcessId is { } expected && PortOwner?.Invoke(port) != expected)
                {
                    continue;
                }

                TcpClient? client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attempt.CancelAfter(AttemptTimeout);
                try
                {
                    await client.ConnectAsync(IPAddress.Loopback, port, attempt.Token).ConfigureAwait(false);
                    if (await IsServerOfAsync(client.Client, expectedProcessId, attempt.Token).ConfigureAwait(false))
                    {
                        var connection = new GeckoConnection(client, port);
                        client = null;
                        return connection;
                    }
                }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
                {
                }
                finally
                {
                    client?.Dispose();
                }
            }

            await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private async Task<bool> IsServerOfAsync(Socket socket, int? expectedProcessId, CancellationToken cancellationToken)
    {
        if (socket.LocalEndPoint is not IPEndPoint near || socket.RemoteEndPoint is not IPEndPoint far
            || !IPAddress.IsLoopback(far.Address) || near.Equals(far))
        {
            return false;
        }

        if (expectedProcessId is not { } expected)
        {
            return true;
        }

        while (true)
        {
            if (ConnectionOwner?.Invoke(far, near) is { } owner)
            {
                return owner == expected;
            }

            await Task.Delay(OwnerPoll, cancellationToken).ConfigureAwait(false);
        }
    }

    private static readonly TimeSpan OwnerPoll = TimeSpan.FromMilliseconds(5);
}

public sealed class GeckoConnection(TcpClient client, int port) : IDisposable
{
    public int Port { get; } = port;

    public async IAsyncEnumerable<GeckoMessage> ReadMessagesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var reader = new GeckoFrameReader();
        var stream = client.GetStream();
        var buffer = new byte[4096];
        while (true)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                yield break;
            }

            if (read == 0)
            {
                yield break;
            }

            foreach (var message in reader.Append(buffer.AsSpan(0, read)))
            {
                yield return message;
            }
        }
    }

    public void Dispose() => client.Dispose();
}
