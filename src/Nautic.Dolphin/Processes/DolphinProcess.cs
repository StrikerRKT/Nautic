using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Nautic.Dolphin.Installation;

namespace Nautic.Dolphin.Processes;

public enum CloseOutcome
{
    AlreadyExited,
    Exited,

    NoWindow,
    TimedOut,
}

public sealed partial class DolphinProcess : IDisposable
{
    private readonly Process _process;

    private DolphinProcess(Process process) => _process = process;

    public int Id => _process.Id;

    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    public int? ExitCode => HasExited ? _process.ExitCode : null;

    public static DolphinProcess Start(DolphinInstallation installation, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(installation);
        return Start(installation.ExecutablePath, arguments);
    }

    public static DolphinProcess Start(string executable, IReadOnlyList<string> arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ArgumentNullException.ThrowIfNull(arguments);
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable) ?? string.Empty,
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return new DolphinProcess(Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {executable}."));
    }

    public Task WaitForExitAsync(CancellationToken cancellationToken = default) => _process.WaitForExitAsync(cancellationToken);

    public string MainWindowTitle
    {
        get
        {
            if (HasExited)
            {
                return string.Empty;
            }

            _process.Refresh();
            return _process.MainWindowTitle;
        }
    }

    public async Task<CloseOutcome> RequestCloseAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (HasExited)
        {
            return CloseOutcome.AlreadyExited;
        }

        _process.Refresh();
        if (!_process.CloseMainWindow())
        {
            return HasExited ? CloseOutcome.AlreadyExited : CloseOutcome.NoWindow;
        }

        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(timeout);
        try
        {
            await _process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
            return CloseOutcome.Exited;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return CloseOutcome.TimedOut;
        }
    }

    public async Task<bool> IsIdleAsync()
    {
        try
        {
            _process.Refresh();
            TimeSpan before = _process.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            await Task.Delay(IdleSample).ConfigureAwait(false);
            _process.Refresh();
            return IsIdle(_process.TotalProcessorTime - before, clock.Elapsed);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    public static bool IsIdle(TimeSpan processorTime, TimeSpan elapsed) => processorTime < elapsed * 0.2;

    private static readonly TimeSpan IdleSample = TimeSpan.FromMilliseconds(600);

    public void Terminate(bool userConfirmed)
    {
        if (!userConfirmed)
        {
            throw new InvalidOperationException("Terminating Dolphin requires explicit user confirmation; use RequestCloseAsync.");
        }

        if (!HasExited)
        {
            _process.Kill();
        }
    }

    public static string? GameIdFromTitle(string? title)
    {
        var match = GameTitleRegex().Match(title ?? string.Empty);
        return match.Success ? match.Groups["id"].Value : null;
    }

    public static bool IsEmulationTitle(string? title) => EmulationTitleRegex().IsMatch(title ?? string.Empty);

    public void Dispose() => _process.Dispose();

    [GeneratedRegex(@"^Dolphin\s+[^|]+(\|[^|]+){3,}$", RegexOptions.CultureInvariant)]
    private static partial Regex EmulationTitleRegex();

    [GeneratedRegex(@"\|\s*(?:[^|]*\((?<id>[A-Z0-9]{6})\)|(?<id>[A-Z0-9]{6}))\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex GameTitleRegex();
}
