using System.Diagnostics;
using System.Globalization;
using System.IO;
using Nautic.Core.Firmware;
using Nautic.Core.GameCube;
using Nautic.Core.Input;
using Nautic.Core.Library;
using Nautic.Core.Session;
using Nautic.Core.Settings;
using Nautic.Core.Storage;
using Nautic.Dolphin.Configuration;
using Nautic.Dolphin.Gecko;
using Nautic.Dolphin.Input;
using Nautic.Dolphin.Installation;
using Nautic.Dolphin.Processes;
using Nautic.Dolphin.Session;
using Nautic.Platform.Windows;

namespace Nautic.App.Session;

internal sealed class SessionComposer : IDisposable
{
    private byte[]? BootLogo(DataDirectories data)
    {
        if (_setup.Menu.CubeLogo is not { } name)
        {
            return null;
        }

        byte[]? logo = CubeLogo.Read(Path.Combine(data.Logos, name));
        Log(logo is null ? $"Boot logo '{name}' is missing or not {CubeLogo.Bytes} bytes; the original logo is used." : $"Boot logo: {name}.");
        return logo;
    }
    private const string InstanceName = Nautic.Core.Updates.UpdateLocks.SessionMutexName;

    private readonly SessionSetup _setup;
    private readonly Mutex _instance;
    private readonly SingleInstance _answer;
    private readonly Action<string>? _display;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Lock _fileLock = new();
    private StreamWriter? _file;
    private CurtainOverlay? _curtain;
    private Win32WindowTracker? _tracker;
    private SessionDialogs? _dialogs;
    private SessionOrchestrator? _orchestrator;
    private ExitHoldIndicator? _exitHold;

    public SessionComposer(SessionSetup setup, Action<string>? display = null)
    {
        ArgumentNullException.ThrowIfNull(setup);
        string appDir = Nautic.App.Services.InstallationLocation.Directory;
        Mutex? commitGate = null;
        if (Nautic.Core.Updates.UpdateLocks.TryGetCommitGateMutexName(appDir, out string? gateName) && gateName is not null)
        {
            commitGate = Nautic.Core.Updates.UpdateLocks.TryAcquire(gateName);
            if (commitGate is null)
            {
                throw new SessionAlreadyRunningException();
            }
        }

        try
        {
            var inspector = new Nautic.Core.Updates.UpdateInstaller(
                trustedKeys: Nautic.Core.Updates.UpdateFeedConfig.ResolveCurrent().TrustedKeys,
                fileOps: Nautic.App.Services.Win32UpdaterFileOperations.Instance);
            var txState = inspector.InspectForLaunch(appDir);
            if (txState.Kind is Nautic.Core.Updates.TransactionStateKind.IncompleteRecoverable
                or Nautic.Core.Updates.TransactionStateKind.CorruptOrAmbiguous)
            {
                throw new SessionAlreadyRunningException();
            }

            _setup = setup;
            _display = display;
            try
            {
                _instance = new Mutex(initiallyOwned: false, InstanceName);
            }
            catch (UnauthorizedAccessException)
            {
                throw new SessionAlreadyRunningException();
            }
            bool owned;
            try
            {
                owned = _instance.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                owned = true;
            }

            if (!owned)
            {
                _instance.Dispose();
                throw new SessionAlreadyRunningException();
            }
        }
        finally
        {
            Nautic.Core.Updates.UpdateLocks.Release(ref commitGate);
        }

        try
        {
            setup.Data.EnsureCreated();
            LogPath = Path.Combine(setup.Data.Logs, $"{setup.LogName}-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.log");
            _file = new StreamWriter(LogPath, append: false) { AutoFlush = true };
        }
        catch
        {
            _instance.ReleaseMutex();
            _instance.Dispose();
            throw;
        }

        _answer = SingleInstance.Answer(SingleInstance.RunningSession, ShowAgain);
        Log($"Data directory: {setup.Data.Root}; log: {LogPath}");

        int rotated = LogRotation.RotateSessionLogs(setup.Data.Logs, setup.LogName, LogPath);
        if (rotated > 0)
        {
            Log($"Logs: {rotated} older {setup.LogName} log(s) removed (the newest are kept).");
        }
        if (setup.Debug)
        {
            Log($"Debug: Nautic {typeof(SessionComposer).Assembly.GetName().Version}; {Environment.OSVersion.VersionString}; process {Environment.ProcessId}; portable data: {setup.Data.IsPortable}; generated files: {setup.Data.GeneratedRoot}.");
            Log($"Debug: setup: BIOS file {setup.Ipl}; return to the menu {setup.ReturnToMenu}; curtain {setup.Curtain}; rebuild {setup.Rebuild}; purpose {setup.Purpose}.");
        }
    }

    public string LogPath { get; }

    public SessionOrchestrator Compose(SessionDialogs dialogs)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        var data = _setup.Data;
        var inspection = DolphinInstallation.Inspect(_setup.Dolphin);
        if (inspection.Installation is not { } installation)
        {
            throw new ArgumentException($"Dolphin at '{_setup.Dolphin}': {string.Join(", ", inspection.Problems)}.");
        }

        var ipl = IplLocator.Inspect(_setup.Ipl);
        if (!ipl.IsValid || ipl.Info is null)
        {
            throw new ArgumentException($"IPL '{_setup.Ipl}': {ipl.Problem}.");
        }

        if (_setup.UserDirectory is { } userDir)
        {
            Directory.CreateDirectory(userDir);
        }

        var purpose = _setup.Purpose;
        string contract = Path.Combine(AppContext.BaseDirectory, "firmware", FirmwareContracts.ProductionId);
        Log($"Dolphin: {installation.ExecutablePath}; profile: {_setup.UserDirectory ?? "(Dolphin's own)"}; contract: {contract}; purpose: {purpose}; IPL region: {ipl.Info.Region}");

        var folders = GameFoldersFor(installation);
        const string origin = "Dolphin.ini";
        Log($"Game folders ({origin}{(folders.Recursive ? ", with subfolders" : string.Empty)}): {(folders.Paths.Count == 0 ? "none" : string.Join("; ", folders.Paths))}");

        var locale = MenuLocale.Resolve(ipl.Info);
        if (_setup.Language is { } forced)
        {
            locale = locale with { SelectedLanguage = forced };
        }

        var bannerLanguage = BannerLanguageFor(installation, locale);
        Log($"Menu region: {locale.FallbackRegion}; language: {(locale.SelectedLanguage is { } l ? l.ToString(CultureInfo.InvariantCulture) : "Dolphin's")}; banner text: {bannerLanguage}; full screen: {(_setup.Fullscreen ? "forced" : "Dolphin's")}");

        var runner = new ProcessRunner();
        if (_setup.Rebuild)
        {
            Log("Rebuild requested: game headers and banners are read again; nothing else changes.");
        }

        var appearance = _setup.Appearance;

        byte[]? appearanceIni = _setup.ConfigIni is null ? MenuConfigIni.Build(appearance) : null;
        Log(_setup.ConfigIni is not null ? $"Menu appearance: config.ini file {_setup.ConfigIni}"
            : appearanceIni is null ? "Menu appearance: original (no config.ini)"
            : $"Menu appearance: custom ({appearanceIni.Length} bytes of config.ini)");

        var stored = LibraryOrganization.Load(data.LibraryOrganization);
        var organization = (stored ?? LibraryOrganization.Empty).Decide(_setup.Menu.FollowsDirectories);
        Log(stored is null
            ? $"Menu: {data.LibraryOrganization} could not be read; folders from the game directories' structure only, without the Library's changes."
            : $"Menu: library organisation ({organization.Folders.Count} folder(s), {organization.Items.Count} placed entr{(organization.Items.Count == 1 ? "y" : "ies")}, "
              + $"{(organization.FollowDirectories == true ? "other entries by directory" : "other entries at the top level")}).");

        Action<string>? debug = _setup.Debug ? m => Log("Debug: " + m) : null;
        var preparer = new LibraryPreparer(
            new LibraryPreparerSettings(installation, _setup.Ipl, folders, contract, _setup.ConfigIni, bannerLanguage, purpose, data, _setup.UserDirectory, _setup.Rebuild, appearanceIni)
            {
                Folders = organization,
                CubeLogo = BootLogo(data),
                CommercialNamesLanguage = _setup.NamesLanguage,
            },
            runner)
        {
            Log = Log,
            Diagnostic = debug,
        };
        var tracker = _tracker = new Win32WindowTracker { UserIsElsewhere = dialogs.UserIsElsewhere };
        var host = new DolphinEmulatorHost(
            new DolphinSessionSettings(installation, locale, _setup.Language, _setup.Fullscreen, _setup.UserDirectory, _setup.DolphinConfig),
            Win32WindowTracker.DolphinAccess)
        {
            IsOtherDolphinRunning = OtherDolphinRunning,
            Diagnostic = debug,
        };
        var channel = new GeckoMenuChannel(new GeckoLinkClient { PortOwner = TcpPortOwners.FindListeningProcess, ConnectionOwner = TcpPortOwners.FindConnectedProcess });
        ITransitionOverlay overlay = new NoTransitionOverlay();
        if (_setup.Curtain)
        {
            _curtain = new CurtainOverlay { StopScanCode = ResolveStopKey(installation) };
            _curtain.Diagnostic += m => Log("Curtain: " + m);
            overlay = _curtain;
        }

        var options = new SessionOptions
        {
            ReturnToMenu = _setup.ReturnToMenu,
            AskStop = dialogs.AskStopAsync,
        };

        var orchestrator = new SessionOrchestrator(preparer, host, channel, tracker, overlay, options, CreateInGameReset(installation, dialogs));
        orchestrator.Machine.Changed += c => Log($"STATE {c.From} -> {c.To}" + (c.Reason is null ? string.Empty : $" ({c.Reason})"));
        orchestrator.Notice += n => Log($"{n.Kind}: {n.Message}");
        _dialogs = dialogs;
        _orchestrator = orchestrator;
        return orchestrator;
    }

    private async void ShowAgain()
    {
        if (_dialogs?.BringForward() != true && !(_orchestrator is { } session && await session.AskAgainAsync().ConfigureAwait(false)))
        {
            _tracker?.FocusAgain();
        }
    }

    public void Log(string message)
    {
        string line = string.Create(CultureInfo.InvariantCulture, $"{_clock.Elapsed.TotalSeconds,8:0.000} {message}");
        lock (_fileLock)
        {
            _file?.WriteLine(line);
        }

        _display?.Invoke(line);
    }

    public void Dispose()
    {
        _exitHold?.Dispose();
        _exitHold = null;
        _curtain?.Dispose();
        _curtain = null;
        lock (_fileLock)
        {
            if (_file is null)
            {
                return;
            }

            _file.Dispose();
            _file = null;
        }

        _answer.Dispose();
        _instance.ReleaseMutex();
        _instance.Dispose();
    }

    private static string DescribeExit(SessionExitMode mode, IReadOnlyList<InputControlId>? own) => mode switch
    {
        SessionExitMode.SameAsReset => "same combination as the reset",
        SessionExitMode.Own => own is { Count: > 0 } ids ? GamepadDevices.FormatIds(ids) : "own (not captured)",
        _ => "off",
    };

    private GameFolderList GameFoldersFor(DolphinInstallation installation)
    {
        return new GameFolderStore(ResolveUserDirectory(installation), _setup.Data.DolphinIniBackups, new RunningDolphinProcesses()).Read().Folders;
    }

    public static bool OtherDolphinRunning() => RunningDolphinProcesses.Count() > 0;

    private BannerLanguage BannerLanguageFor(DolphinInstallation installation, MenuLocale locale)
    {
        if (locale.FallbackRegion != GcRegion.Pal)
        {
            return BannerLanguage.English;
        }

        int language = locale.SelectedLanguage ?? new DolphinPreferencesStore(ResolveUserDirectory(installation), _setup.Data.DolphinIniBackups, new RunningDolphinProcesses()).Read().Preferences.GcLanguage;
        return Enum.IsDefined((BannerLanguage)language) ? (BannerLanguage)language : BannerLanguage.English;
    }

    private IInGameResetSource CreateInGameReset(DolphinInstallation installation, SessionDialogs dialogs)
    {
        var settings = _setup.InGameReset;
        foreach (var profile in settings.Profiles)
        {
            Log($"In-game reset profile '{profile.Name}': {profile.Device}, {(profile.Enabled ? GamepadDevices.FormatIds(profile.Combination) : "off")}" + (profile.Hold is { } h ? $", hold {GamepadInGameReset.FormatSeconds(h)}" : string.Empty)
                + (profile.Exit is { } e ? $"; exit {DescribeExit(e.Mode, e.Combination)}" + (e.Hold is { } eh ? $", exit hold {GamepadInGameReset.FormatSeconds(eh)}" : string.Empty) : string.Empty));
        }

        Log($"Controller exit from the menu: {DescribeExit(settings.ExitMode, null)} for controllers without their own, exit hold {GamepadInGameReset.FormatSeconds(settings.ExitHold)}.");
        if (settings.ExitMode == SessionExitMode.SameAsReset || settings.Profiles.Any(p => p.Exit?.Mode == SessionExitMode.SameAsReset))
        {
            Log("Controller exit: warning: " + InGameResetConfiguration.SameAsResetWarning + ".");
        }

        if (!settings.ResetPossible)
        {
            Log("In-game reset: off.");
        }
        else if (!settings.Enabled)
        {
            Log("In-game reset: off for controllers without their own configuration; on for the controllers whose configuration has it on.");
        }

        if (!settings.ResetPossible && !settings.ExitPossible)
        {
            return new NoInGameReset();
        }

        var controllerHotkeys = ControllerHotkeyCheck.Read(ResolveUserDirectory(installation));
        if (controllerHotkeys.Count > 0)
        {
            Log($"In-game reset: Dolphin hotkeys that may use a controller: {string.Join(", ", controllerHotkeys)}. Make sure none of them uses the reset buttons (not changed by Nautic).");
        }

        Func<IGamepadSource> open = () => new CompositeGamepadSource(new XInputGamepadSource(), new HidGamepadSource());

        bool fineDiagnostics = false;
        if (!fineDiagnostics && _setup.Debug)
        {
            Log("In-game reset: --debug: hold phase changes and a reading summary every 30 s, no control names.");
        }

        if (settings.ExitPossible)
        {
            _exitHold = new ExitHoldIndicator(_setup.ExitHoldText, m => Log(m));
        }

        Func<IGamepadSource>? openExit = null;

        var exitHold = _exitHold;
        var foreground = new ForegroundGameCheck();
        return new GamepadInGameReset(settings, open, id => foreground.IsGameInForeground(id) || dialogs.WaitQuestionInFront, m => Log("IGR: " + m))
        {
            Diagnostics = fineDiagnostics || _setup.Debug,
            DiagnosticsInterval = fineDiagnostics ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(30),
            OpenExitSource = openExit,
            Progress = exitHold is null ? null : exitHold.Report,
        };
    }

    private string ResolveUserDirectory(DolphinInstallation installation) => _setup.UserDirectory
        ?? UserDirectoryResolver.Resolve(installation, new WindowsDolphinRegistry(), UserFolders.FromSystem()).Path;

    private int ResolveStopKey(DolphinInstallation installation)
    {
        if (!_setup.StopKeyAnticipation)
        {
            return 0;
        }

        string userDirectory = ResolveUserDirectory(installation);
        var hotkey = StopHotkeyReader.Read(userDirectory, out string reason);
        Log(hotkey is null
            ? $"Stop key anticipation: off ({reason})."
            : $"Stop key anticipation: on, Dolphin Stop = {hotkey.KeyName} ({hotkey.Source}).");
        return hotkey?.ScanCode ?? 0;
    }
}

internal sealed class SessionAlreadyRunningException : InvalidOperationException
{
    public SessionAlreadyRunningException()
        : base("A Nautic session is already running.")
    {
    }
}
