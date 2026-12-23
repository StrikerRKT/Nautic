using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Nautic.Platform.Windows;

public enum GuardAction
{
    None,

    Cover,

    HideBackdrop,

    PlaceBackdrop,
}

public static class CurtainGuardPolicy
{
    public static GuardAction Decide(bool covering, WindowGeometry? window, bool? wasFullscreen, bool moving)
    {
        if (covering)
        {
            return GuardAction.None;
        }

        if (window is null)
        {
            return wasFullscreen is null ? GuardAction.HideBackdrop : GuardAction.Cover;
        }

        if (window.Minimized)
        {
            return GuardAction.HideBackdrop;
        }

        if (wasFullscreen == true && !window.Fullscreen)
        {
            return GuardAction.Cover;
        }

        return moving ? GuardAction.HideBackdrop : GuardAction.PlaceBackdrop;
    }
}

public sealed unsafe partial class CurtainWindow : IDisposable
{
    private const string ClassName = "Nautic.Curtain";
    private const uint EventSystemMoveSizeStart = 0x000A;
    private const uint EventSystemMoveSizeEnd = 0x000B;
    private const uint EventSystemMinimizeEnd = 0x0017;
    private const uint EventObjectDestroy = 0x8001;
    private const uint EventObjectNameChange = 0x800C;
    private const int CornerDoNotRound = 1;
    private const int CornerRound = 2;
    private const uint FadeStepMilliseconds = 10;
    private const uint ZCheckMilliseconds = 15;
    private static readonly TimeSpan TaskbarWatch = TimeSpan.FromMilliseconds(150);

    [ThreadStatic]
    private static CurtainWindow? _current;

    private static int _classRegistered;

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _started = new();
    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly Stopwatch _fadeClock = new();
    private uint _threadId;
    private nint _window;
    private int _disposed;

    private byte _alpha;
    private bool _visible;
    private bool _topmost;
    private int _fadeFrom;
    private int _fadeTo;
    private TimeSpan _fadeDuration;
    private TaskCompletionSource? _fadeDone;
    private nuint _timer;
    private nuint _zTimer;
    private bool _raisedAboveTaskbar;
    private int _guardProcess;
    private Func<int, nint?>? _findWindow;
    private nint _systemHook;
    private nint _objectHook;
    private bool? _guardFullscreen;
    private PixelRect _guardBounds;
    private bool _moving;
    private volatile bool _covering;
    private nint _guardWindow;
    private PixelRect _placed;
    private bool _rounded;
    private long _eventStamp;
    private uint _eventType;

    public CurtainWindow()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Nautic curtain", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _started.Wait(TimeSpan.FromSeconds(5));
    }

    public event Action<string>? Diagnostic;

    public bool IsAvailable => _window != 0;

    public bool IsCovering => _covering;

    public Task CoverAsync(PixelRect bounds, TimeSpan fade)
    {
        _covering = true;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            Report($"cover requested {bounds} fade {fade.TotalMilliseconds:0} ms");
            bool fromBackdrop = _visible && !_topmost;
            if (fromBackdrop && GuardedWindowGone())
            {
                CoverNow("cover requested after the render window went away");
                FlushComposition();
                done.TrySetResult();
                return;
            }

            if (!_visible || fromBackdrop)
            {
                SetAlpha(0);
            }

            ShowTopmost(bounds);
            StartFade(255, fade, done);
        });
        return done.Task;
    }

    public Task RevealAsync(TimeSpan fade)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            if (!_visible || !_topmost)
            {
                _covering = false;
                done.TrySetResult();
                return;
            }

            Report($"reveal requested fade {fade.TotalMilliseconds:0} ms");
            StartFade(0, fade, done);
        });
        return done.Task;
    }

    public void Guard(int processId, Func<int, nint?> findWindow)
    {
        ArgumentNullException.ThrowIfNull(findWindow);
        Post(() =>
        {
            Unhook();
            _guardProcess = processId;
            _findWindow = findWindow;
            _guardFullscreen = null;
            _moving = false;
            const uint flags = NativeMethods.WinEventOutOfContext | NativeMethods.WinEventSkipOwnProcess;
            _systemHook = NativeMethods.SetWinEventHook(EventSystemMoveSizeStart, EventSystemMinimizeEnd, 0, &OnWinEvent, (uint)processId, 0, flags);
            _objectHook = NativeMethods.SetWinEventHook(EventObjectDestroy, EventObjectNameChange, 0, &OnWinEvent, (uint)processId, 0, flags);
            Report($"guard process {processId} (hooks {(_systemHook != 0 && _objectHook != 0 ? "on" : "FAILED")})");
            Evaluate();
        });
    }

    public void ReleaseGuard() => Post(() =>
    {
        if (_guardProcess == 0)
        {
            return;
        }

        Report($"guard released ({_guardProcess})");
        ClearAnticipation();
        _stopScanCode = 0;
        Unhook();
        _guardProcess = 0;
        _guardWindow = 0;
        _findWindow = null;
        _guardFullscreen = null;
        if (_visible && !_topmost)
        {
            Hide();
        }
    });

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        if (_threadId != 0)
        {
            NativeMethods.PostThreadMessage(_threadId, NativeMethods.WmQuit, 0, 0);
        }

        _thread.Join(TimeSpan.FromSeconds(2));
        _started.Dispose();
    }

    private void Post(Action command)
    {
        if (_threadId == 0 || Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        _commands.Enqueue(command);
        NativeMethods.PostThreadMessage(_threadId, NativeMethods.WmApp, 0, 0);
    }

    private void Run()
    {
        _current = this;
        _threadId = NativeMethods.GetCurrentThreadId();
        try
        {
            _window = CreateCurtain();
            _started.Set();
            while (NativeMethods.GetMessage(out var message, 0, 0, 0) > 0)
            {
                if (message.Window == 0 && message.Message == NativeMethods.WmApp)
                {
                    while (_commands.TryDequeue(out var command))
                    {
                        Execute(command);
                    }

                    continue;
                }

                if (message.Window == 0 && message.Message == NativeMethods.WmTimer)
                {
                    Execute(message.WParam == _zTimer ? KeepAboveTaskbar : message.WParam == _confirmTimer ? OnConfirmTimeout : OnFadeStep);
                    continue;
                }

                NativeMethods.DispatchMessage(message);
            }
        }
        finally
        {
            _started.Set();
            StopKeyShutdown();
            Unhook();
            _fadeDone?.TrySetResult();
            if (_window != 0)
            {
                NativeMethods.DestroyWindow(_window);
            }

            _current = null;
        }
    }

    private static void Execute(Action command)
    {
        try
        {
            command();
            _current?.UpdateStopKeyWatch();
        }
#pragma warning disable CA1031
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    private static nint CreateCurtain()
    {
        fixed (char* name = ClassName)
        {
            if (Interlocked.Exchange(ref _classRegistered, 1) == 0)
            {
                var windowClass = new WindowClassEx
                {
                    Size = (uint)sizeof(WindowClassEx),
                    WindowProc = &WindowProc,
                    Instance = NativeMethods.GetModuleHandle(null),
                    Background = NativeMethods.GetStockObject(NativeMethods.BlackBrush),
                    ClassName = name,
                };
                NativeMethods.RegisterClassEx(windowClass);
            }

            nint exStyle = NativeMethods.WsExLayered | NativeMethods.WsExTransparent | NativeMethods.WsExToolWindow | NativeMethods.WsExNoActivate | NativeMethods.WsExTopmost;
            nint window = NativeMethods.CreateWindowEx(exStyle, name, name, NativeMethods.WsPopup, 0, 0, 1, 1, 0, 0, NativeMethods.GetModuleHandle(null), 0);
            if (window != 0)
            {
                NativeMethods.SetLayeredWindowAttributes(window, 0, 0, NativeMethods.LwaAlpha);
            }

            return window;
        }
    }

    [UnmanagedCallersOnly]
    private static nint WindowProc(nint window, uint message, nuint wParam, nint lParam)
    {
        switch (message)
        {
            case NativeMethods.WmNcHitTest:
                return NativeMethods.HtTransparent;
            case NativeMethods.WmMouseActivate:
                return NativeMethods.MaNoActivate;
            case NativeMethods.WmInput:
                var curtain = _current;
                if (curtain is not null)
                {
                    Execute(() => curtain.OnRawInput(lParam));
                }

                break;
        }

        return NativeMethods.DefWindowProc(window, message, wParam, lParam);
    }

    [UnmanagedCallersOnly]
    private static void OnWinEvent(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time)
    {
        var curtain = _current;
        if (curtain is null || window == 0 || objectId != 0 || childId != 0)
        {
            return;
        }

        long stamp = Stopwatch.GetTimestamp();
        Execute(() =>
        {
            curtain._eventStamp = stamp;
            curtain._eventType = eventType;
            if (curtain.ConfirmAnticipation(window) || curtain.CoverIfGuardedWindowLeft(window))
            {
                return;
            }

            if (eventType == EventSystemMoveSizeStart)
            {
                curtain._moving = true;
            }
            else if (eventType == EventSystemMoveSizeEnd)
            {
                curtain._moving = false;
            }

            curtain.Evaluate();
        });
    }

    private void Evaluate(bool revealing = false)
    {
        if (_guardProcess == 0 || _findWindow is null)
        {
            return;
        }

        nint target = _findWindow(_guardProcess) ?? 0;
        var geometry = target != 0 ? Win32Windows.Measure(target) : null;

        bool covering = _visible && _topmost && !revealing;
        switch (CurtainGuardPolicy.Decide(covering, geometry, _guardFullscreen, _moving))
        {
            case GuardAction.Cover:
                CoverNow(geometry is null ? "render window hidden" : "render window left full screen");
                break;
            case GuardAction.HideBackdrop:
                if (_visible && !_topmost)
                {
                    Hide();
                }

                if (geometry is { Minimized: false })
                {
                    _guardFullscreen = geometry.Fullscreen;
                    _guardBounds = geometry.Cover;
                }

                break;
            case GuardAction.PlaceBackdrop:
                PlaceBackdrop(target, geometry!);
                break;
        }
    }

    private bool CoverIfGuardedWindowLeft(nint window)
    {
        if (window != _guardWindow || _guardFullscreen != true || !_visible || _topmost)
        {
            return false;
        }

        if (!NativeMethods.IsWindowVisible(window))
        {
            CoverNow("render window hidden");
            return true;
        }

        if (NativeMethods.GetWindowRect(window, out var rect) && !rect.ToPixelRect().Contains(_guardBounds))
        {
            CoverNow("render window left full screen");
            return true;
        }

        return false;
    }

    private bool GuardedWindowGone()
    {
        if (_guardProcess == 0 || _findWindow is null)
        {
            return false;
        }

        nint target = _findWindow(_guardProcess) ?? 0;
        var geometry = target != 0 ? Win32Windows.Measure(target) : null;
        return CurtainGuardPolicy.Decide(false, geometry, _guardFullscreen, false) == GuardAction.Cover;
    }

    private static bool FlushComposition() => NativeMethods.DwmFlush() == 0 && NativeMethods.DwmFlush() == 0;

    private void CoverNow(string reason)
    {
        _covering = true;
        StopFade();
        SetAlpha(255);
        ShowTopmost(_guardBounds.IsEmpty ? Win32Windows.PrimaryMonitor() : _guardBounds);
        long applied = Stopwatch.GetTimestamp();
        Report(_eventStamp == 0
            ? $"guard covered at once: {reason} {_guardBounds}"
            : $"guard covered at once: {reason} {_guardBounds} (event 0x{_eventType:x4} handled in {(applied - _eventStamp) * 1_000_000 / Stopwatch.Frequency} us, qpc {applied * 1000.0 / Stopwatch.Frequency:0.000} ms)");

        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TaskbarWatch)
        {
            KeepAboveTaskbar();
            Thread.Yield();
        }
    }

    private void PlaceBackdrop(nint target, WindowGeometry geometry)
    {
        bool rounded = !geometry.Fullscreen && !geometry.Maximized;
        if (_topmost)
        {
            SetAlpha(0);
            NativeMethods.SetWindowPos(_window, NativeMethods.HwndNoTopmost, 0, 0, 0, 0, NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
            LeaveTopmost();
        }

        bool changed = !_visible || geometry.Cover != _guardBounds || _guardFullscreen != geometry.Fullscreen;
        SetCorners(rounded);
        var b = geometry.Cover;
        NativeMethods.SetWindowPos(_window, target, b.X, b.Y, b.Width, b.Height, NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
        SetAlpha(255);
        _visible = true;
        _placed = b;
        _guardWindow = target;
        _guardFullscreen = geometry.Fullscreen;
        _guardBounds = b;
        if (changed)
        {
            Report($"backdrop behind {target:x} {b}{(geometry.Fullscreen ? " full screen" : geometry.Maximized ? " maximised" : string.Empty)}");
        }
    }

    private void ShowTopmost(PixelRect bounds)
    {
        SetCorners(false);

        uint keep = _visible && _placed == bounds ? NativeMethods.SwpNoMove | NativeMethods.SwpNoSize : 0;
        NativeMethods.SetWindowPos(_window, NativeMethods.HwndTopmost, bounds.X, bounds.Y, bounds.Width, bounds.Height, NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow | keep);
        _visible = true;
        _placed = bounds;
        _topmost = true;
        _raisedAboveTaskbar = false;
        if (_zTimer == 0)
        {
            _zTimer = NativeMethods.SetTimer(0, 0, ZCheckMilliseconds, 0);
        }
    }

    private void Hide()
    {
        NativeMethods.ShowWindow(_window, NativeMethods.SwHide);
        SetAlpha(0);
        _visible = false;
        _guardWindow = 0;
        LeaveTopmost();
    }

    private void LeaveTopmost()
    {
        _topmost = false;
        if (_zTimer != 0)
        {
            NativeMethods.KillTimer(0, _zTimer);
            _zTimer = 0;
        }
    }

    private void KeepAboveTaskbar()
    {
        if (!_visible || !_topmost)
        {
            return;
        }

        for (nint above = NativeMethods.GetWindow(_window, NativeMethods.GwHwndPrev); above != 0; above = NativeMethods.GetWindow(above, NativeMethods.GwHwndPrev))
        {
            if (NativeMethods.IsWindowVisible(above) && IsTaskbar(above))
            {
                NativeMethods.SetWindowPos(_window, NativeMethods.HwndTopmost, 0, 0, 0, 0, NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
                if (!_raisedAboveTaskbar)
                {
                    _raisedAboveTaskbar = true;
                    Report("raised above the Windows taskbar");
                }

                return;
            }
        }
    }

    private static bool IsTaskbar(nint window)
    {
        char* name = stackalloc char[32];
        int length = NativeMethods.GetClassName(window, name, 32);
        var cls = new ReadOnlySpan<char>(name, Math.Max(0, length));
        return cls.SequenceEqual("Shell_TrayWnd") || cls.SequenceEqual("Shell_SecondaryTrayWnd");
    }

    private void SetCorners(bool rounded)
    {
        if (_rounded != rounded || _placed.IsEmpty)
        {
            NativeMethods.DwmSetWindowAttribute(_window, NativeMethods.DwmwaWindowCornerPreference, rounded ? CornerRound : CornerDoNotRound, sizeof(int));
            _rounded = rounded;
        }
    }

    private void SetAlpha(byte alpha)
    {
        if (_alpha == alpha && alpha != 0)
        {
            return;
        }

        _alpha = alpha;
        NativeMethods.SetLayeredWindowAttributes(_window, 0, alpha, NativeMethods.LwaAlpha);
    }

    private void StartFade(int to, TimeSpan duration, TaskCompletionSource done)
    {
        StopFade();
        _fadeFrom = _alpha;
        _fadeTo = to;
        _fadeDuration = duration;
        _fadeDone = done;
        _fadeClock.Restart();
        if (duration <= TimeSpan.Zero || _fadeFrom == _fadeTo)
        {
            FinishFade();
            return;
        }

        _timer = NativeMethods.SetTimer(0, 0, FadeStepMilliseconds, 0);
    }

    private void StopFade()
    {
        if (_timer != 0)
        {
            NativeMethods.KillTimer(0, _timer);
            _timer = 0;
        }

        _fadeDone?.TrySetResult();
        _fadeDone = null;
    }

    private void OnFadeStep()
    {
        if (_fadeDone is null)
        {
            return;
        }

        double t = Math.Min(1, _fadeClock.Elapsed / _fadeDuration);
        SetAlpha((byte)Math.Round(_fadeFrom + ((_fadeTo - _fadeFrom) * t)));
        if (t >= 1)
        {
            FinishFade();
        }
    }

    private void FinishFade()
    {
        if (_timer != 0)
        {
            NativeMethods.KillTimer(0, _timer);
            _timer = 0;
        }

        SetAlpha((byte)_fadeTo);
        var done = _fadeDone;
        _fadeDone = null;
        if (_fadeTo == 255)
        {
            bool composed = FlushComposition();
            Report(composed ? "cover opaque (composed)" : "cover opaque (DwmFlush failed)");
        }
        else
        {
            _covering = false;
            _guardFullscreen = null;
            ClearAnticipation();
            if (_guardProcess != 0)
            {
                Evaluate(revealing: true);
            }

            if (_topmost)
            {
                Hide();
            }

            Report(_visible ? "revealed; backdrop in place" : "revealed; hidden");
        }

        done?.TrySetResult();
    }

    private void Report(string message) => Diagnostic?.Invoke(message);

    private void Unhook()
    {
        if (_systemHook != 0)
        {
            NativeMethods.UnhookWinEvent(_systemHook);
            _systemHook = 0;
        }

        if (_objectHook != 0)
        {
            NativeMethods.UnhookWinEvent(_objectHook);
            _objectHook = 0;
        }
    }
}
