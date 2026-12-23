using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Nautic.Platform.Windows;

public sealed unsafe partial class CurtainWindow
{
    private const uint StopConfirmMilliseconds = 1000;

    private int _stopScanCode;
    private bool _rawRegistered;
    private bool _rawUnavailableReported;
    private nint _foregroundHook;
    private bool _stopKeyDown;
    private bool _anticipated;
    private long _anticipatedStamp;
    private nuint _confirmTimer;

    public void Guard(int processId, Func<int, nint?> findWindow, int stopScanCode)
    {
        Post(() => _stopScanCode = stopScanCode is > 0 and < 0x100 ? stopScanCode : 0);
        Guard(processId, findWindow);
    }

    public static int ScanCodeOf(ushort makeCode, ushort flags) =>
        (makeCode & 0x7F) | ((flags & NativeMethods.RiKeyE0) != 0 ? 0x80 : 0);

    private void UpdateStopKeyWatch()
    {
        bool wanted = _stopScanCode != 0 && _guardProcess != 0 && _guardWindow != 0
            && _guardFullscreen == true && _visible && !_topmost
            && NativeMethods.GetForegroundWindow() == _guardWindow;
        if (_stopScanCode != 0 && _guardProcess != 0 && _foregroundHook == 0)
        {
            const uint flags = NativeMethods.WinEventOutOfContext;
            _foregroundHook = NativeMethods.SetWinEventHook(NativeMethods.EventSystemForeground, NativeMethods.EventSystemForeground, 0, &OnForeground, 0, 0, flags);
        }
        else if ((_stopScanCode == 0 || _guardProcess == 0) && _foregroundHook != 0)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = 0;
        }

        if (wanted && !_rawRegistered)
        {
            RegisterRawKeyboard();
        }
        else if (!wanted && _rawRegistered)
        {
            UnregisterRawKeyboard();
        }
    }

    private void RegisterRawKeyboard()
    {
        uint count = 0;
        NativeMethods.GetRegisteredRawInputDevices(null, ref count, (uint)sizeof(RawInputDevice));
        if (count > 0)
        {
            var existing = stackalloc RawInputDevice[(int)Math.Min(count, 16)];
            uint n = Math.Min(count, 16);
            if (NativeMethods.GetRegisteredRawInputDevices(existing, ref n, (uint)sizeof(RawInputDevice)) != uint.MaxValue)
            {
                for (int i = 0; i < n; i++)
                {
                    if (existing[i].UsagePage == NativeMethods.HidUsagePageGeneric && existing[i].Usage == NativeMethods.HidUsageKeyboard)
                    {
                        if (!_rawUnavailableReported)
                        {
                            _rawUnavailableReported = true;
                            Report("stop key watch unavailable (keyboard raw input already registered in this process)");
                        }

                        return;
                    }
                }
            }
        }

        var device = new RawInputDevice { UsagePage = NativeMethods.HidUsagePageGeneric, Usage = NativeMethods.HidUsageKeyboard, Flags = NativeMethods.RideVInputSink, Target = _window };
        _rawRegistered = NativeMethods.RegisterRawInputDevices(&device, 1, (uint)sizeof(RawInputDevice));
        _stopKeyDown = false;
        Report(_rawRegistered ? "stop key watch on" : $"stop key watch failed ({Marshal.GetLastPInvokeError()})");
    }

    private void UnregisterRawKeyboard()
    {
        if (!_rawRegistered)
        {
            return;
        }

        var device = new RawInputDevice { UsagePage = NativeMethods.HidUsagePageGeneric, Usage = NativeMethods.HidUsageKeyboard, Flags = NativeMethods.RideVRemove, Target = 0 };
        NativeMethods.RegisterRawInputDevices(&device, 1, (uint)sizeof(RawInputDevice));
        _rawRegistered = false;
        _stopKeyDown = false;
        Report("stop key watch off");
    }

    private void StopKeyShutdown()
    {
        UnregisterRawKeyboard();
        if (_foregroundHook != 0)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = 0;
        }

        ClearAnticipation();
    }

    private void OnRawInput(nint rawInput)
    {
        long stamp = Stopwatch.GetTimestamp();
        if (!_rawRegistered)
        {
            return;
        }

        RawKeyboardInput data;
        uint size = (uint)sizeof(RawKeyboardInput);
        uint read = NativeMethods.GetRawInputData(rawInput, NativeMethods.RidInput, &data, ref size, (uint)(sizeof(uint) * 2 + (sizeof(nint) * 2)));
        if (read == uint.MaxValue || read < (uint)sizeof(RawKeyboardInput) || data.Type != NativeMethods.RimTypeKeyboard
            || (data.Flags & NativeMethods.RiKeyE1) != 0 || ScanCodeOf(data.MakeCode, data.Flags) != _stopScanCode)
        {
            return;
        }

        if ((data.Flags & NativeMethods.RiKeyBreak) != 0)
        {
            _stopKeyDown = false;
            return;
        }

        if (_stopKeyDown)
        {
            return;
        }

        _stopKeyDown = true;

        if (_topmost || NativeMethods.GetForegroundWindow() != _guardWindow || ModifierHeld())
        {
            return;
        }

        AnticipateCover(stamp);
    }

    private static bool ModifierHeld()
    {
        ReadOnlySpan<int> modifiers = [0x10, 0x11, 0x12, 0x5B, 0x5C];
        foreach (int key in modifiers)
        {
            if (NativeMethods.GetAsyncKeyState(key) < 0)
            {
                return true;
            }
        }

        return false;
    }

    private void AnticipateCover(long stamp)
    {
        _covering = true;
        _anticipated = true;
        _anticipatedStamp = stamp;
        StopFade();
        SetAlpha(255);
        ShowTopmost(_guardBounds);
        long applied = Stopwatch.GetTimestamp();
        bool composed = NativeMethods.DwmFlush() == 0;
        long flushed = Stopwatch.GetTimestamp();
        Report($"stop key: anticipated cover (applied +{Micro(stamp, applied)} us, composed{(composed ? string.Empty : "?")} +{Micro(stamp, flushed)} us, qpc {QpcMs(stamp):0.000} ms)");
        _confirmTimer = NativeMethods.SetTimer(0, 0, StopConfirmMilliseconds, 0);
    }

    private bool ConfirmAnticipation(nint window)
    {
        if (!_anticipated || window != _guardWindow)
        {
            return false;
        }

        bool left = !NativeMethods.IsWindowVisible(window)
            || (NativeMethods.GetWindowRect(window, out var rect) && !rect.ToPixelRect().Contains(_guardBounds));
        if (!left)
        {
            return false;
        }

        long now = Stopwatch.GetTimestamp();
        Report($"stop confirmed: render window {(NativeMethods.IsWindowVisible(window) ? "left full screen" : "hidden")} +{Micro(_anticipatedStamp, now)} us after the key");
        ClearAnticipation();

        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TaskbarWatch)
        {
            KeepAboveTaskbar();
            Thread.Yield();
        }

        return true;
    }

    private void OnConfirmTimeout()
    {
        bool wasAnticipated = _anticipated;
        ClearAnticipation();
        if (!wasAnticipated || _guardWindow == 0 || !NativeMethods.IsWindowVisible(_guardWindow)
            || !NativeMethods.GetWindowRect(_guardWindow, out var rect) || !rect.ToPixelRect().Contains(_guardBounds))
        {
            return;
        }

        _covering = false;
        var geometry = Win32Windows.Measure(_guardWindow);
        if (geometry is { Fullscreen: true })
        {
            PlaceBackdrop(_guardWindow, geometry);
            Report("stop key not followed by a stop: cover withdrawn");
        }
    }

    private void ClearAnticipation()
    {
        _anticipated = false;
        if (_confirmTimer != 0)
        {
            NativeMethods.KillTimer(0, _confirmTimer);
            _confirmTimer = 0;
        }
    }

    private static long Micro(long from, long to) => (to - from) * 1_000_000 / Stopwatch.Frequency;

    private static double QpcMs(long stamp) => stamp * 1000.0 / Stopwatch.Frequency;

    [UnmanagedCallersOnly]
    private static void OnForeground(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time)
    {
        var curtain = _current;
        if (curtain is not null)
        {
            Execute(() => curtain._stopKeyDown = false);
        }
    }
}
