using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Nautic.App.Controls;
using Nautic.App.Views;
using Nautic.Core.Storage;
using Nautic.Core.Updates;
using Nautic.Platform.Windows;
using Nautic.Presentation.Services;
using Nautic.Dolphin.Processes;
using Nautic.Dolphin.Installation;
using Nautic.Dolphin.Configuration;
using Nautic.Core.Settings;
using Nautic.App.Services;
using Nautic.Presentation.Localization;
using Nautic.Presentation.ViewModels;
using Nautic.Core.Session;

namespace Nautic.App;

public partial class App : Application
{
    public const string SettingsSwitch = "--settings";
    public const string SettingsExecutable = "Nautic Settings";
    public const string UpdaterExecutable = "Nautic Updater";
    public const string UpdaterSwitch = "--updater";
    public const string PlanSwitch = "--plan";
    public const string RecoverSwitch = "--recover";
    public const string CleanupUpdaterSwitch = "--cleanup-updater";
    public const string DebugSwitch = "--debug";
    public const string RebuildSwitch = "--rebuild";

    private bool debug;
    private bool rebuild;
    private string? cleanupTransactionId;
    private int? cleanupUpdaterPid;
    private SingleInstance? launchInstance;
    private SingleInstance? settingsInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        FatalErrors.Install(this);
        UpdateLocks.DirectoryIdentityProvider = UpdaterWin32.TryGetDirectoryLockKey;
        Nautic.App.Theme.AppTheme.Initialize(this);

        base.OnStartup(e);

        debug = HasSwitch(e.Args, DebugSwitch);
        rebuild = HasSwitch(e.Args, RebuildSwitch);

        if (IsUpdaterExecutable() || HasSwitch(e.Args, UpdaterSwitch) || HasSwitch(e.Args, PlanSwitch) || HasSwitch(e.Args, RecoverSwitch))
        {
            RunUpdater(e.Args);
            return;
        }

        ParseCleanupArgs(e.Args);
        if (HasSwitch(e.Args, SettingsSwitch) || IsSettingsExecutable())
        {
            ShowSettings();
            return;
        }

        RunDirect();
    }

    private static bool IsSettingsExecutable() =>
        string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), SettingsExecutable, StringComparison.OrdinalIgnoreCase);

    private static bool IsUpdaterExecutable() =>
        string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), UpdaterExecutable, StringComparison.OrdinalIgnoreCase);

    private static bool HasSwitch(string[] args, string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static string? GetSwitchValue(string[] args, string name)
    {
        int at = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    private void ParseCleanupArgs(string[] args)
    {
        int at = Array.FindIndex(args, a => string.Equals(a, CleanupUpdaterSwitch, StringComparison.OrdinalIgnoreCase));
        if (at >= 0 && at + 1 < args.Length)
        {
            cleanupTransactionId = args[at + 1];
            if (at + 2 < args.Length && int.TryParse(args[at + 2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pid))
            {
                cleanupUpdaterPid = pid;
            }
        }
    }

    private void RunUpdater(string[] args)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var localizer = new Localizer(CultureInfo.CurrentUICulture);
        TrExtension.Source = localizer;

        string runnerDir = Path.GetDirectoryName(Environment.ProcessPath) is { Length: > 0 } dir ? dir : AppContext.BaseDirectory;
        var runner = new UpdaterRunner(localizer);

        string? planPath = GetSwitchValue(args, PlanSwitch);
        if (!string.IsNullOrWhiteSpace(planPath))
        {
            ApplyUpdaterLanguageReadOnly(runnerDir, localizer);
            Shutdown(runner.RunPlan(runnerDir, planPath));
            return;
        }

        bool recoveryRequested = HasSwitch(args, RecoverSwitch);
        bool launchedFromSystem = string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(runnerDir)),
            "System", StringComparison.OrdinalIgnoreCase);
        if ((recoveryRequested && !launchedFromSystem) || IsIncompleteRunnerLaunch(runnerDir))
        {
            ApplyUpdaterLanguageReadOnly(runnerDir, localizer);
            Shutdown(runner.RunRecovery(runnerDir));
            return;
        }

        string installDir = ResolveInstallDirectoryFromSystem(runnerDir);
        installDir = UpdaterWin32.TryResolvePhysicalDirectory(installDir) ?? installDir;
        var inspector = new UpdateInstaller(
            trustedKeys: UpdateFeedConfig.ResolveCurrent().TrustedKeys,
            fileOps: Win32UpdaterFileOperations.Instance);
        TransactionInspection tx = inspector.InspectForLaunch(installDir);
        if (tx.Kind == TransactionStateKind.IncompleteRecoverable)
        {
            if (TryLaunchInterruptedRecovery(installDir, tx.Journal?.OriginalManifest))
            {
                Shutdown(0);
                return;
            }

            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Warning, localizer["Update_CorruptTransactionNotice"]));
            Shutdown(1);
            return;
        }
        else if (tx.Kind == TransactionStateKind.CorruptOrAmbiguous)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Warning, localizer["Update_CorruptTransactionNotice"]));
            Shutdown(1);
            return;
        }

        if (recoveryRequested)
        {
            Shutdown(tx.Kind == TransactionStateKind.Active ? 1 : 0);
            return;
        }

        string settingsExe = Path.Combine(installDir, "Nautic Settings.exe");
        if (File.Exists(settingsExe) && UpdaterWin32.IsRealPathConfinedToRoot(installDir, settingsExe))
        {
            try
            {
                using FileStream lockedSettings = Win32UpdaterFileOperations.Instance.OpenVerifiedFileStreamForRead(installDir, settingsExe, FileShare.Read);
                Process.Start(new ProcessStartInfo(settingsExe) { UseShellExecute = false, WorkingDirectory = installDir })?.Dispose();
                Shutdown(0);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
            }
        }

        new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Warning, localizer[File.Exists(settingsExe) ? "Update_LocationNotSupported" : "Update_StartFailed"]));
        Shutdown(1);
    }

    private static bool IsIncompleteRunnerLaunch(string runnerDir)
    {
        if (!UpdaterRunner.TryDeriveInstallDirectoryFromRunner(runnerDir, out string? installDir, out _) || installDir is null)
        {
            return false;
        }

        var inspector = new UpdateInstaller(
            trustedKeys: UpdateFeedConfig.ResolveCurrent().TrustedKeys,
            fileOps: Win32UpdaterFileOperations.Instance);
        TransactionInspection state = inspector.InspectTransaction(installDir);
        return state.Kind is TransactionStateKind.IncompleteRecoverable or TransactionStateKind.CorruptOrAmbiguous;
    }

    private static string ResolveInstallDirectoryFromSystem(string exeDir)
    {
        string trimmed = Path.GetFullPath(exeDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(Path.GetFileName(trimmed), "System", StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(trimmed) is { Length: > 0 } parent)
        {
            return parent;
        }

        return trimmed;
    }

    private static void ApplyUpdaterLanguageReadOnly(string runnerDir, Localizer localizer)
    {
        if (!UpdaterRunner.TryDeriveInstallDirectoryFromRunner(runnerDir, out string? installDir, out _) || installDir is null)
        {
            return;
        }

        try
        {
            DataDirectories data = DataDirectories.Resolve(installDir, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            InterfaceLanguage lang = SettingsStore.TryReadLanguageReadOnly(data.Settings);
            localizer.Language = lang switch
            {
                InterfaceLanguage.English => AppLanguage.English,
                InterfaceLanguage.Spanish => AppLanguage.Spanish,
                _ => AppLanguage.System,
            };
        }
        catch (InvalidOperationException)
        {
        }
    }

    private async void RunDirect()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        launchInstance = SingleInstance.Claim(SingleInstance.Launch, ShowLaunch, Win32Windows.AllowForeground);
        if (launchInstance is null || SingleInstance.Ask(SingleInstance.RunningSession, Win32Windows.AllowForeground))
        {
            Shutdown(0);
            return;
        }

        var localizer = new Localizer(CultureInfo.CurrentUICulture);
        TrExtension.Source = localizer;
        string appDir = InstallationLocation.Directory;
        if (UpdateLocks.IsCommitGateHeld(appDir))
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Warning, localizer["Update_InProgressNotice"]));
            Shutdown(1);
            return;
        }

        var txInspector = new UpdateInstaller(
            trustedKeys: UpdateFeedConfig.ResolveCurrent().TrustedKeys,
            fileOps: Win32UpdaterFileOperations.Instance);
        TransactionInspection directTx = txInspector.InspectForLaunch(appDir);
        if (directTx.Kind == TransactionStateKind.IncompleteRecoverable)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Warning, localizer["Update_PendingRecoveryNotice"]));
            Shutdown(1);
            return;
        }

        if (directTx.Kind == TransactionStateKind.CorruptOrAmbiguous)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Warning, localizer["Update_CorruptTransactionNotice"]));
            Shutdown(1);
            return;
        }
        DataDirectories data;
        try
        {
            data = DataDirectories.ResolveForCurrentProcess();
        }
        catch (InvalidOperationException ex)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, ex.Message));
            Shutdown(1);
            return;
        }

        FatalErrors.UseLogDirectory(data.Logs);
        var load = SettingsStore.For(data, DataDirectories.ApplicationDirectory).Load();
        localizer.Language = load.Settings.Interface.Language switch
        {
            InterfaceLanguage.English => AppLanguage.English,
            InterfaceLanguage.Spanish => AppLanguage.Spanish,
            _ => AppLanguage.System,
        };
        if (load.NeedsSetup || load.Origin is SettingsOrigin.Recovered or SettingsOrigin.Unavailable)
        {
            ShowNoticeThenSettings(localizer, localizer["Launch_SettingsNeeded"]);
            return;
        }

        string? problem;
        bool configuration = false;
        try
        {
            var result = await new SessionService(data, localizer, debug, rebuild)
                .RunAsync(load.Settings, new Progress<SessionStateChange>(), CancellationToken.None)
                .ConfigureAwait(true);
            problem = result.FinalState == SessionState.Error ? SessionMessages.Failure(localizer, result.Failure) : null;
            configuration = result.FinalState == SessionState.Error && result.Failure is SessionFailureKind.Validation or SessionFailureKind.NoGames;
        }
        catch (DolphinAlreadyOpenException)
        {
            problem = localizer["Notice_CloseDolphin"];
        }
        catch (InvalidOperationException)
        {
            if (SingleInstance.Ask(SingleInstance.RunningSession, Win32Windows.AllowForeground))
            {
                Shutdown(0);
                return;
            }

            problem = localizer["Notice_SessionAlreadyRunning"];
        }

        if (problem is null)
        {
            Shutdown(0);
            return;
        }

        if (configuration)
        {
            ShowNoticeThenSettings(localizer, localizer["Launch_SettingsNeeded"]);
            return;
        }

        if (AskOpenSettings(localizer, localizer.Format("Launch_OpenSettingsQuestion", problem)))
        {
            ShowSettings(localizer);
            return;
        }

        Shutdown(1);
    }

    private void ShowNoticeThenSettings(Localizer localizer, string message)
    {
        if (SingleInstance.Ask(SingleInstance.Settings, Win32Windows.AllowForeground))
        {
            Shutdown(0);
            return;
        }

        InFront(() => new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Warning, message)));
        ShowSettings(localizer);
    }

    private static bool AskOpenSettings(Localizer localizer, string message)
    {
        var question = new MessageDialogViewModel(localizer, MessageKind.Question, message, "Launch_OpenSettings", "Dialog_Close");
        InFront(() => new DialogService().Show(question));
        return question.Confirmed;
    }

    private static void InFront(Action show)
    {
        var owner = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Width = 0,
            Height = 0,
            Left = SystemParameters.WorkArea.Left + (SystemParameters.WorkArea.Width / 2),
            Top = SystemParameters.WorkArea.Top + (SystemParameters.WorkArea.Height / 2),
        };
        owner.Show();
        owner.Activate();
        try
        {
            show();
        }
        finally
        {
            owner.Close();
        }
    }

    private void ShowLaunch()
    {
        if (!SingleInstance.Ask(SingleInstance.RunningSession))
        {
            ShowOwnWindow();
        }
    }

    private void ShowOwnWindow() => Dispatcher.BeginInvoke(() =>
    {
        Window? window = Windows.OfType<DialogWindow>().LastOrDefault(w => w.IsVisible)
            ?? (Window?)Windows.OfType<SettingsWindow>().FirstOrDefault(w => w.IsVisible);
        if (window is null)
        {
            return;
        }

        if (window.Owner is SettingsWindow { WindowState: WindowState.Minimized } owner)
        {
            owner.WindowState = WindowState.Normal;
        }

        WindowFocus.BringForward(window);
    });

    protected override void OnExit(ExitEventArgs e)
    {
        settingsInstance?.Dispose();
        launchInstance?.Dispose();
        base.OnExit(e);
    }

    private async void ShowSettings(Localizer? existing = null)
    {
        ShutdownMode = ShutdownMode.OnLastWindowClose;
        settingsInstance = SingleInstance.Claim(SingleInstance.Settings, ShowOwnWindow, Win32Windows.AllowForeground);
        if (settingsInstance is null)
        {
            if (cleanupTransactionId is not null)
            {
                await CleanUpCompletedTransactionAsync(InstallationLocation.Directory).ConfigureAwait(true);
            }

            Shutdown(0);
            return;
        }

        launchInstance?.Dispose();
        launchInstance = null;
        var localizer = existing ?? new Localizer(CultureInfo.CurrentUICulture);
        TrExtension.Source = localizer;
        string installDir = InstallationLocation.Directory;
        if (UpdateLocks.IsCommitGateHeld(installDir))
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Warning, localizer["Update_InProgressNotice"]));
            Shutdown(1);
            return;
        }

        var settingsInspector = new UpdateInstaller(
            trustedKeys: UpdateFeedConfig.ResolveCurrent().TrustedKeys,
            fileOps: Win32UpdaterFileOperations.Instance);
        TransactionInspection settingsTx = settingsInspector.InspectForLaunch(installDir);
        if (settingsTx.Kind == TransactionStateKind.IncompleteRecoverable && TryLaunchInterruptedRecovery(installDir, settingsTx.Journal?.OriginalManifest))
        {
            Shutdown(0);
            return;
        }

        if (settingsTx.Kind == TransactionStateKind.CorruptOrAmbiguous)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Warning, localizer["Update_CorruptTransactionNotice"]));
        }
        else
        {
            _ = CleanUpCompletedTransactionAsync(installDir);
        }
        string version = ReadVersion();
        DataDirectories data;
        try
        {
            data = DataDirectories.ResolveForCurrentProcess();
        }
        catch (InvalidOperationException ex)
        {
            new DialogService().Show(new MessageDialogViewModel(localizer, MessageKind.Error, ex.Message));
            Shutdown(1);
            return;
        }

        FatalErrors.UseLogDirectory(data.Logs);
        var session = new SessionService(data, localizer, debug, rebuild);
        var viewModel = new MainViewModel(localizer, new DialogService(), new AppInfo(version, OpenLicenses), CreateServices(data, session, localizer, version));

        var window = new SettingsWindow(viewModel, () => session.UserIsElsewhere);
        MainWindow = window;
        var updateCheckCts = new CancellationTokenSource();
        window.Closed += (_, _) =>
        {
            updateCheckCts.Cancel();
            updateCheckCts.Dispose();
            viewModel.Dispose();
            Shutdown();
        };

        Task initialization = viewModel.InitializeAsync();
        if (!viewModel.SetupPending)
        {
            window.Show();
            await initialization.ConfigureAwait(true);
            StartDeferredUpdateCheck(viewModel, updateCheckCts.Token);
            return;
        }

        await initialization.ConfigureAwait(true);
        viewModel.RunSetup();
        window.Show();
        StartDeferredUpdateCheck(viewModel, updateCheckCts.Token);
    }

    private void StartDeferredUpdateCheck(MainViewModel viewModel, CancellationToken cancellationToken)
    {
        Dispatcher.BeginInvoke(
            DispatcherPriority.ApplicationIdle,
            new Action(() => _ = viewModel.CheckUpdatesAutomaticallyAsync(cancellationToken)));
    }

    private static bool TryLaunchInterruptedRecovery(string installDir, UpdateManifest? original)
    {
        if (original is null || UpdateLocks.IsUpdateMutexHeldOrUnavailable(installDir))
        {
            return false;
        }

        try
        {
            return Win32UpdaterFileOperations.Instance.StartVerifiedRunner(installDir, original, RecoverSwitch);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private Task CleanUpCompletedTransactionAsync(string installDir)
    {
        string? txId = cleanupTransactionId;
        int? pid = cleanupUpdaterPid;
        cleanupTransactionId = null;
        cleanupUpdaterPid = null;

        if (txId is null && !Directory.Exists(UpdateInstaller.TransactionDirectory(installDir)))
        {
            return Task.CompletedTask;
        }

        return Task.Run(async () =>
        {
            if (pid is { } updaterPid)
            {
                try
                {
                    using Process p = Process.GetProcessById(updaterPid);
                    await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception)
                {
                }
            }

            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (UpdateInstaller.TryCleanupCompletedTransaction(
                    installDir,
                    txId,
                    trustedKeys: UpdateFeedConfig.ResolveCurrent().TrustedKeys,
                    fileOps: Win32UpdaterFileOperations.Instance))
                {
                    break;
                }

                await Task.Delay(300).ConfigureAwait(false);
            }
        });
    }

    private static AppServices CreateServices(DataDirectories data, SessionService session, Localizer localizer, string version)
    {
        var runner = new ProcessRunner();
        var activity = new RunningDolphinProcesses();
        BannerImages.Current = new BannerImages(data, runner);
        return new AppServices(
            new DolphinService(data, new WindowsDolphinRegistry(), UserFolders.FromSystem(), runner, activity),
            new SettingsService(SettingsStore.For(data, DataDirectories.ApplicationDirectory)),
            new GameLibraryService(data, activity, runner),
            new FileDialogs(localizer),
            new ControllerInput(),
            session,
            new CubeLogoStore(data.Logos))
        {
            Organization = new LibraryOrganizationFile(data.LibraryOrganization),
            Updates = new UpdateService(data, InstallationLocation.Directory, version),
        };
    }

    private static string ReadVersion()
    {
        string version = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(App).Assembly.GetName().Version?.ToString(3)
            ?? "0.0.0";
        int plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? version[..plus] : version;
    }

    private static void OpenLicenses()
    {
        string notices = Path.Combine(AppContext.BaseDirectory, "ThirdPartyNotices.txt");
        if (!File.Exists(notices))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(notices) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.GetDirectoryName(notices)!) { UseShellExecute = true })?.Dispose();
        }
    }
}
