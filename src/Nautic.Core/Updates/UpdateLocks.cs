using System.Security.Cryptography;
using System.Text;

namespace Nautic.Core.Updates;

public static class UpdateLocks
{
    public const string SessionMutexName = @"Global\Nautic.Session";

    public static Func<string, string?>? DirectoryIdentityProvider { get; set; }

    public static bool TryGetInstallationId(string installDirectory, out string? id)
    {
        id = null;
        if (string.IsNullOrWhiteSpace(installDirectory))
        {
            return false;
        }

        string identitySource;
        Func<string, string?>? provider = DirectoryIdentityProvider;
        if (provider is not null)
        {
            string? realKey;
            try
            {
                realKey = provider(installDirectory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(realKey))
            {
                return false;
            }

            identitySource = "ntfs:" + realKey;
        }
        else
        {
            try
            {
                identitySource = "path:" + Path.GetFullPath(installDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    .ToUpperInvariant();
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(identitySource));
        id = Convert.ToHexStringLower(hash)[..16];
        return true;
    }

    public static bool TryGetUpdateMutexName(string installDirectory, out string? name)
    {
        if (!TryGetInstallationId(installDirectory, out string? id) || id is null)
        {
            name = null;
            return false;
        }

        name = $@"Global\Nautic.Update.{id}";
        return true;
    }

    public static bool TryGetCommitGateMutexName(string installDirectory, out string? name)
    {
        if (!TryGetInstallationId(installDirectory, out string? id) || id is null)
        {
            name = null;
            return false;
        }

        name = $@"Global\Nautic.UpdateCommit.{id}";
        return true;
    }

    public static Mutex? TryAcquireUpdateMutex(string installDirectory, TimeSpan timeout = default) =>
        TryGetUpdateMutexName(installDirectory, out string? name) && name is not null
            ? TryAcquireWithTimeout(name, timeout)
            : null;

    public static Mutex? TryAcquireCommitGate(string installDirectory, TimeSpan timeout = default) =>
        TryGetCommitGateMutexName(installDirectory, out string? name) && name is not null
            ? TryAcquireWithTimeout(name, timeout)
            : null;

    public static bool IsUpdateMutexHeldOrUnavailable(string installDirectory) =>
        !TryGetUpdateMutexName(installDirectory, out string? name)
        || name is null
        || IsHeldByAnotherProcess(name);

    public static bool IsCommitGateHeld(string installDirectory) =>
        TryGetCommitGateMutexName(installDirectory, out string? name)
        && name is not null
        && IsHeldByAnotherProcess(name);

    public static Mutex? TryAcquire(string name) => TryAcquireWithTimeout(name, TimeSpan.Zero);

    public static Mutex? TryAcquireWithTimeout(string name, TimeSpan timeout)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        Mutex? mutex;
        try
        {
            mutex = new Mutex(initiallyOwned: false, name);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException or ArgumentException)
        {
            return null;
        }

        bool owned;
        try
        {
            owned = mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            owned = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ObjectDisposedException)
        {
            mutex.Dispose();
            return null;
        }

        if (!owned)
        {
            mutex.Dispose();
            return null;
        }

        return mutex;
    }

    public static bool IsHeldByAnotherProcess(string name)
    {
        Mutex? acquired = TryAcquire(name);
        if (acquired is null)
        {
            return true;
        }

        Release(ref acquired);
        return false;
    }

    public static void Release(ref Mutex? mutex)
    {
        Mutex? current = Interlocked.Exchange(ref mutex, null);
        if (current is null)
        {
            return;
        }

        try
        {
            current.ReleaseMutex();
        }
        catch (Exception ex) when (ex is ApplicationException or ObjectDisposedException)
        {
        }
        finally
        {
            current.Dispose();
        }
    }
}
