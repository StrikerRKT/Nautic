using System.Diagnostics;
using Nautic.Core.Session;

namespace Nautic.Core.Input;

public enum ControllerAction
{
    ReturnToMenu,

    ExitSession,
}

public readonly record struct HoldProgress(ControllerAction Action, int Slot, double Fraction);

public sealed class GamepadInGameReset(
    InGameResetConfiguration configuration,
    Func<IGamepadSource> openSource,
    Func<int, bool> isGameInForeground,
    Action<string>? log = null) : IInGameResetSource
{
    public TimeSpan ActiveInterval { get; init; } = TimeSpan.FromMilliseconds(40);

    public TimeSpan IdleInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    public TimeSpan ProbeInterval { get; init; } = TimeSpan.FromSeconds(2);

    public bool Diagnostics { get; init; }

    public TimeSpan DiagnosticsInterval { get; init; } = TimeSpan.FromSeconds(1);

    public Func<IGamepadSource>? OpenExitSource { get; init; }

    public Action<HoldProgress>? Progress { get; init; }

    public IDisposable Watch(int processId, Action requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        configuration.Validate();
        return configuration.ResetPossible ? new Watcher(this, processId, requested, ControllerAction.ReturnToMenu) : NoWatch.Instance;
    }

    public IDisposable WatchExit(int processId, Action requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        configuration.Validate();
        return configuration.ExitPossible ? new Watcher(this, processId, requested, ControllerAction.ExitSession) : NoWatch.Instance;
    }

    private sealed class NoWatch : IDisposable
    {
        public static readonly NoWatch Instance = new();

        public void Dispose()
        {
        }
    }

    private void Log(string message) => log?.Invoke(message);

    private sealed class Watcher : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();

        public Watcher(GamepadInGameReset owner, int processId, Action requested, ControllerAction action)
        {
            var token = _stop.Token;
            var thread = new Thread(() =>
            {
                try
                {
                    owner.Run(processId, requested, action, token);
                }
                finally
                {
                    _stop.Dispose();
                }
            })
            {
                IsBackground = true,
                Name = action == ControllerAction.ExitSession ? "Nautic controller exit" : "Nautic in-game reset",
            };
            thread.Start();
        }

        public void Dispose()
        {
            try
            {
                _stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void Run(int processId, Action requested, ControllerAction action, CancellationToken token)
    {
        string what = action == ControllerAction.ExitSession ? "exit" : "in-game reset";
        IGamepadSource source;
        try
        {
            source = action == ControllerAction.ExitSession && OpenExitSource is { } openExit ? openExit() : openSource();
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log($"{what} unavailable ({ex.GetType().Name}: {ex.Message})");
            return;
        }

        var clock = Stopwatch.StartNew();
        source = new AnalogGamepadSource(source, configuration.AnalogFor, () => clock.Elapsed);
        int count = source.SlotCount;
        var detector = new InGameResetDetector(count);
        var readings = new GamepadReading[count];
        var bindings = new ResetBinding?[count];
        var connected = new bool[count];
        var nextProbe = new TimeSpan[count];
        var diagnostics = Diagnostics ? new DiagnosticsState(count) : null;
        string only = configuration.OnlyDevice is { } d ? d.ToString() : "any controller";
        Log(action == ControllerAction.ExitSession
            ? $"exit watch on ({source.Name}, {only}, {configuration.Profiles.Count} profile(s), exit hold {FormatSeconds(configuration.ExitHold)})"
            : $"in-game reset watch on ({source.Name}, {only}, {configuration.Profiles.Count} profile(s), hold {FormatSeconds(configuration.Hold)})");
        double lastProgress = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var now = clock.Elapsed;
                bool active = isGameInForeground(processId);
                bool anyConnected = false;
                for (int i = 0; i < count; i++)
                {
                    readings[i] = GamepadReading.Disconnected;
                    if (!active || ((!connected[i] || bindings[i] is null) && now < nextProbe[i]))
                    {
                        continue;
                    }

                    var reading = source.Read(i);
                    if (reading.Connected != connected[i])
                    {
                        connected[i] = reading.Connected;
                        bindings[i] = reading.Connected ? Bind(source, i, action) : null;
                        if (!reading.Connected)
                        {
                            Log($"controller {i + 1} disconnected");
                        }
                    }

                    if (!reading.Connected || bindings[i] is null)
                    {
                        nextProbe[i] = now + ProbeInterval;
                    }

                    readings[i] = reading;
                    anyConnected |= reading.Connected && bindings[i] is not null;
                }

                int? firedSlot = detector.Update(now, active, readings, bindings);
                if (diagnostics is not null)
                {
                    Report(diagnostics, source, detector, now, active, readings, bindings, connected);
                }

                if (firedSlot is { } fired)
                {
                    Log($"{what}: combination held on controller {fired + 1} ({clock.Elapsed.TotalMilliseconds:0} ms into the watch)");
                    Progress?.Invoke(new HoldProgress(action, fired, 1));
                    requested();
                    return;
                }

                if (Progress is { } progress)
                {
                    int best = -1;
                    double fraction = 0;
                    for (int i = 0; i < count; i++)
                    {
                        double p = detector.Progress(i, now);
                        if (p > fraction)
                        {
                            (best, fraction) = (i, p);
                        }
                    }

                    if (fraction != lastProgress)
                    {
                        lastProgress = fraction;
                        progress(new HoldProgress(action, best, fraction));
                    }
                }

                if (token.WaitHandle.WaitOne(active && anyConnected ? ActiveInterval : IdleInterval))
                {
                    break;
                }
            }
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Log($"{what} watch failed ({ex.GetType().Name}: {ex.Message})");
        }
        finally
        {
            Array.Clear(readings);
            (source as IDisposable)?.Dispose();
            Log($"{what} watch off");
        }
    }

    private sealed class DiagnosticsState(int count)
    {
        public readonly ResetHoldPhase[] Phases = new ResetHoldPhase[count];
        public readonly TimeSpan?[] HeldSince = new TimeSpan?[count];
        public bool? Active;
        public TimeSpan NextSummary;
    }

    private void Report(DiagnosticsState state, IGamepadSource source, InGameResetDetector detector, TimeSpan now, bool active, GamepadReading[] readings, ResetBinding?[] bindings, bool[] connected)
    {
        if (state.Active != active)
        {
            state.Active = active;
            Log($"diag: game window {(active ? "in the foreground: controllers read" : "not in the foreground: controllers not read")}");
        }

        for (int i = 0; i < readings.Length; i++)
        {
            var phase = detector.Phase(i);
            if (phase != state.Phases[i] && bindings[i] is not null)
            {
                string change = phase switch
                {
                    ResetHoldPhase.WaitingForRelease => "waiting for the combination to be released first",
                    ResetHoldPhase.Armed when state.Phases[i] == ResetHoldPhase.Holding && state.HeldSince[i] is { } since =>
                        $"hold cancelled after {(now - since).TotalMilliseconds:0} ms (armed again)",
                    ResetHoldPhase.Armed => "armed (combination released; a full press starts the hold)",
                    ResetHoldPhase.Holding => "hold started",
                    _ => "no binding / not read",
                };
                Log($"diag: controller {i + 1}: {change}");
            }

            state.Phases[i] = phase;
            state.HeldSince[i] = detector.HeldSince(i);
        }

        if (now < state.NextSummary)
        {
            return;
        }

        state.NextSummary = now + DiagnosticsInterval;
        for (int i = 0; i < readings.Length; i++)
        {
            if (!connected[i])
            {
                continue;
            }

            string held = bindings[i] is { } b
                ? $"{new ControlSet(readings[i].Pressed.Bits & b.Required.Bits).Count}/{b.Required.Count} of the combination held"
                : "no binding";
            string reading = (source as IGamepadDiagnostics)?.Diagnose(i) ?? "-";
            Log($"diag: controller {i + 1}: {(active ? "read" : "not read")}, {detector.Phase(i)}, {held}; {reading}");
        }
    }

    private ResetBinding? Bind(IGamepadSource source, int slot, ControllerAction action)
    {
        var device = source.Describe(slot);
        if (device is null)
        {
            Log($"controller {slot + 1} connected (not described by {source.Name}; no reset)");
            return null;
        }

        string identity = device.IdentityNote ?? (device.Identity == DeviceIdentityKind.Instance ? "recognised by device" : "recognised by slot only");
        bool exit = action == ControllerAction.ExitSession;
        var binding = exit ? configuration.ResolveExit(device, out string reason) : configuration.Resolve(device, out reason);
        string verb = exit ? "exit" : "reset";
        Log(binding is null
            ? $"controller {slot + 1} connected: {device.Name} ({identity}); no {verb}: {reason}"
            : $"controller {slot + 1} connected: {device.Name} ({identity}); {verb} {binding.Description}, hold {FormatSeconds(binding.Hold)}");
        if (binding?.Note is { } note)
        {
            Log($"controller {slot + 1}: warning: {note}");
        }

        return binding;
    }

    public static string FormatSeconds(TimeSpan time) => time.TotalSeconds.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture) + " s";
}
