using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Nautic.App.Controls;
using Nautic.Core.Storage;
using Nautic.Platform.Windows;

namespace Nautic.App;

internal static class FatalErrors
{
    public const int ExitCode = 1;

    private static int handling;
    private static volatile string? logDirectory;

    public static void Install(Application application)
    {
        ArgumentNullException.ThrowIfNull(application);
        application.DispatcherUnhandledException += OnDispatcherError;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledError;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskError;
    }

    public static void UseLogDirectory(string directory) => logDirectory = directory;

    public static string? Write(string kind, Exception? error, IEnumerable<string?>? folders = null)
    {
        string text = FormattableString.Invariant($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {kind}, process {Environment.ProcessId}, Nautic {typeof(FatalErrors).Assembly.GetName().Version}{Environment.NewLine}{error}{Environment.NewLine}");
        string name = FormattableString.Invariant($"crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log");
        foreach (string? folder in folders ?? [logDirectory, Path.Combine(Path.GetTempPath(), "Nautic")])
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                continue;
            }

            try
            {
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, name);
                File.AppendAllText(path, text, Encoding.UTF8);
                LogRotation.RotateCrashLogs(folder, path);
                return path;
            }
#pragma warning disable CA1031
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        return null;
    }

    private static void OnDispatcherError(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        Fail("Unhandled error on the interface thread", e.Exception);
    }

    private static void OnUnhandledError(object sender, UnhandledExceptionEventArgs e) =>
        Fail("Unhandled error" + (e.IsTerminating ? " (terminating)" : string.Empty), e.ExceptionObject as Exception);

    private static void OnUnobservedTaskError(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Write("Unobserved task error (not fatal)", e.Exception);
        e.SetObserved();
    }

    private static void Fail(string kind, Exception? error)
    {
        if (Interlocked.Exchange(ref handling, 1) == 1)
        {
            Environment.Exit(ExitCode);
            return;
        }

        string? path = Write(kind, error);
        ErrorMessageBox.Show(Message(path, error), "Nautic");
        Environment.Exit(ExitCode);
    }

    private static string Message(string? path, Exception? error)
    {
        string detail = error is null ? string.Empty : $"{error.GetType().Name}: {error.Message}";
        try
        {
            if (TrExtension.Source is { } localizer)
            {
                string text = localizer.Format("Fatal_Message", detail);
                return path is null ? text + Environment.NewLine + Environment.NewLine + localizer["Fatal_NoLog"] : text + Environment.NewLine + Environment.NewLine + localizer.Format("Fatal_LogAt", path);
            }
        }
#pragma warning disable CA1031
        catch (Exception)
#pragma warning restore CA1031
        {
        }

        return string.Create(CultureInfo.InvariantCulture, $"Nautic found an unexpected error and has to close.{Environment.NewLine}{detail}")
            + (path is null ? string.Empty : $"{Environment.NewLine}{Environment.NewLine}Details: {path}");
    }
}
