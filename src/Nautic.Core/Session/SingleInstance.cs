using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Nautic.Core.Updates;

namespace Nautic.Core.Session;

public sealed class SingleInstance : IDisposable
{
    public const string Launch = "Launch";

    public const string Settings = "Settings";

    public const string RunningSession = "Session";

    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(25);

    private readonly Lock sync = new();
    private readonly EventWaitHandle? request;
    private readonly Action show;
    private Mutex? owned;
    private RegisteredWaitHandle? wait;
    private bool disposed;

    private SingleInstance(EventWaitHandle? request, Mutex? owned, Action show)
    {
        this.request = request;
        this.owned = owned;
        this.show = show;
        Listen();
    }

    public static SingleInstance? Claim(string role, Action show, Action? beforeAsking = null)
    {
        ArgumentNullException.ThrowIfNull(show);
        string name = Name(role);

        EventWaitHandle? request = OpenRequest(name);
        if (request is null)
        {
            return new SingleInstance(null, null, show);
        }

        Mutex? owned = UpdateLocks.TryAcquire(name);
        if (owned is null)
        {
            beforeAsking?.Invoke();
            request.Set();
            var clock = Stopwatch.StartNew();
            while (true)
            {
                owned = UpdateLocks.TryAcquireWithTimeout(name, Poll);
                bool answered = !request.WaitOne(0);
                if (answered || (owned is null && clock.Elapsed >= AnswerTimeout))
                {
                    UpdateLocks.Release(ref owned);
                    request.Dispose();
                    return null;
                }

                if (owned is not null)
                {
                    break;
                }
            }
        }

        request.Reset();
        return new SingleInstance(request, owned, show);
    }

    public static SingleInstance Answer(string role, Action show)
    {
        ArgumentNullException.ThrowIfNull(show);
        EventWaitHandle? request = OpenRequest(Name(role));
        request?.Reset();
        return new SingleInstance(request, null, show);
    }

    public static bool Ask(string role, Action? beforeAsking = null)
    {
        EventWaitHandle? request;
        try
        {
            if (!OperatingSystem.IsWindows() || !EventWaitHandle.TryOpenExisting(RequestName(Name(role)), out request))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }

        using (request)
        {
            beforeAsking?.Invoke();
            request.Set();
            var clock = Stopwatch.StartNew();
            while (request.WaitOne(0))
            {
                if (clock.Elapsed >= TimeSpan.FromSeconds(1))
                {
                    return false;
                }

                Thread.Sleep(Poll);
            }

            return true;
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            wait?.Unregister(null);
        }

        UpdateLocks.Release(ref owned);
        request?.Dispose();
    }

    private void Listen()
    {
        lock (sync)
        {
            if (!disposed && request is not null)
            {
                wait = ThreadPool.RegisterWaitForSingleObject(request, (_, _) => OnRequest(), null, Timeout.Infinite, executeOnlyOnce: true);
            }
        }
    }

    private void OnRequest()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            wait?.Unregister(null);
            request!.Reset();
        }

        show();
        Listen();
    }

    private static EventWaitHandle? OpenRequest(string name)
    {
        try
        {
            return new EventWaitHandle(false, EventResetMode.ManualReset, RequestName(name));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return null;
        }
    }

    private static string RequestName(string name) => name + ".Show";

    private static string Name(string role)
    {
        byte[] user = SHA256.HashData(Encoding.UTF8.GetBytes($@"{Environment.UserDomainName}\{Environment.UserName}".ToUpperInvariant()));
        return $@"Local\Nautic.{role}.{Convert.ToHexStringLower(user)[..16]}";
    }
}
