using System.Runtime.InteropServices;

namespace Nautic.Platform.Windows;

public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Contains(PixelRect other) => other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;
}

public sealed record WindowInfo(nint Handle, int ProcessId, string Title, bool Visible);

public sealed record WindowGeometry(
    PixelRect Outer,
    PixelRect Frame,
    PixelRect Client,
    PixelRect Monitor,
    PixelRect WorkArea,
    bool Maximized,
    bool Minimized,
    bool Fullscreen,
    PixelRect Cover)
{
    public static WindowGeometry Classify(PixelRect outer, PixelRect frame, PixelRect client, PixelRect monitor, PixelRect workArea, bool maximized, bool minimized)
    {
        var visible = frame.IsEmpty ? outer : frame;
        bool fullscreen = !maximized && !minimized && !monitor.IsEmpty && outer.Contains(monitor);
        var cover = fullscreen ? monitor : maximized ? workArea : visible;
        return new WindowGeometry(outer, visible, client, monitor, workArea, maximized, minimized, fullscreen, cover);
    }
}

public static unsafe class Win32Windows
{
    public static IReadOnlyList<WindowInfo> ListTopLevel(int processId, bool visibleOnly = true)
    {
        var state = new EnumState(processId, visibleOnly);
        var handle = GCHandle.Alloc(state);
        try
        {
            NativeMethods.EnumWindows(&EnumCallback, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return state.Found;
    }

    public static string GetTitle(nint window)
    {
        int length = NativeMethods.GetWindowTextLength(window);
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new char[length + 1];
        fixed (char* p = buffer)
        {
            int copied = NativeMethods.GetWindowText(window, p, buffer.Length);
            return new string(buffer, 0, Math.Max(0, copied));
        }
    }

    public static bool IsAlive(nint window) => window != 0 && NativeMethods.IsWindow(window);

    public static bool IsHung(nint window) => NativeMethods.IsHungAppWindow(window);

    public static nint Foreground() => NativeMethods.GetForegroundWindow();

    public static int GetProcessId(nint window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out uint pid);
        return (int)pid;
    }

    public static WindowGeometry? Measure(nint window)
    {
        if (!IsAlive(window) || !NativeMethods.GetWindowRect(window, out var outerRect))
        {
            return null;
        }

        var outer = outerRect.ToPixelRect();
        if (outer.IsEmpty)
        {
            return null;
        }

        var frame = NativeMethods.DwmGetWindowAttribute(window, NativeMethods.DwmwaExtendedFrameBounds, out var frameRect, (uint)sizeof(NativeRect)) == 0
            ? frameRect.ToPixelRect()
            : default;

        NativeMethods.GetClientRect(window, out var clientRect);
        var origin = default(NativePoint);
        NativeMethods.ClientToScreen(window, ref origin);
        var client = new PixelRect(origin.X, origin.Y, clientRect.Right - clientRect.Left, clientRect.Bottom - clientRect.Top);

        var (monitor, work) = MonitorOf(NativeMethods.MonitorFromWindow(window, NativeMethods.MonitorDefaultToNearest));
        return WindowGeometry.Classify(outer, frame, client, monitor, work, NativeMethods.IsZoomed(window), NativeMethods.IsIconic(window));
    }

    public static PixelRect WorkAreaOf(nint window) =>
        MonitorOf(NativeMethods.MonitorFromWindow(window, NativeMethods.MonitorDefaultToNearest)).Work;

    public static PixelRect PrimaryMonitor() => MonitorOf(NativeMethods.MonitorFromPoint(default, NativeMethods.MonitorDefaultToPrimary)).Monitor;

    public static bool Apply(nint window, PixelRect outer, bool maximized, bool fullscreen)
    {
        if (!IsAlive(window) || fullscreen)
        {
            return IsAlive(window);
        }

        if (maximized)
        {
            return NativeMethods.IsZoomed(window) || NativeMethods.ShowWindow(window, NativeMethods.SwMaximize);
        }

        if (NativeMethods.IsZoomed(window) || NativeMethods.IsIconic(window))
        {
            NativeMethods.ShowWindow(window, NativeMethods.SwRestore);
        }

        return !outer.IsEmpty && NativeMethods.SetWindowPos(window, 0, outer.X, outer.Y, outer.Width, outer.Height, NativeMethods.SwpNoZOrder | NativeMethods.SwpNoActivate);
    }

    public static void MakeIndicator(nint window)
    {
        if (!IsAlive(window))
        {
            return;
        }

        nint style = NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlExStyle);
        NativeMethods.SetWindowLongPtr(window, NativeMethods.GwlExStyle, style | NativeMethods.WsExNoActivate | NativeMethods.WsExTransparent | NativeMethods.WsExToolWindow | NativeMethods.WsExTopmost);
    }

    public static bool PlaceIndicator(nint window, PixelRect bounds) =>
        IsAlive(window) && NativeMethods.SetWindowPos(window, NativeMethods.HwndTopmost, bounds.X, bounds.Y, bounds.Width, bounds.Height, NativeMethods.SwpNoActivate);

    public static bool PostClose(nint window) => IsAlive(window) && NativeMethods.PostMessage(window, NativeMethods.WmClose, 0, 0);

    public static bool BringToForeground(nint window)
    {
        if (!IsAlive(window))
        {
            return false;
        }

        if (NativeMethods.IsIconic(window))
        {
            NativeMethods.ShowWindow(window, NativeMethods.SwRestore);
        }

        if (NativeMethods.SetForegroundWindow(window) && NativeMethods.GetForegroundWindow() == window)
        {
            return true;
        }

        uint foregroundThread = NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out _);
        uint current = NativeMethods.GetCurrentThreadId();
        bool attached = foregroundThread != 0 && foregroundThread != current && NativeMethods.AttachThreadInput(current, foregroundThread, true);
        try
        {
            NativeMethods.BringWindowToTop(window);
            NativeMethods.SetForegroundWindow(window);
        }
        finally
        {
            if (attached)
            {
                NativeMethods.AttachThreadInput(current, foregroundThread, false);
            }
        }

        return NativeMethods.GetForegroundWindow() == window;
    }

    public static void ShowBehind(nint window)
    {
        if (!IsAlive(window))
        {
            return;
        }

        if (NativeMethods.IsIconic(window))
        {
            nint front = NativeMethods.GetForegroundWindow();
            NativeMethods.ShowWindow(window, NativeMethods.SwShowNoActivate);
            if (front != 0)
            {
                NativeMethods.SetWindowPos(window, front, 0, 0, 0, 0, NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);
            }
        }

        NativeMethods.FlashWindowEx(new FlashInfo { Size = (uint)sizeof(FlashInfo), Window = window, Flags = NativeMethods.FlashTray, Count = 3 });
    }

    public static nint ActivePopup(nint window) => NativeMethods.GetLastActivePopup(window) is var popup and not 0 ? popup : window;

    public static void AllowForeground() => NativeMethods.AllowSetForegroundWindow(NativeMethods.AnyProcess);

    private static (PixelRect Monitor, PixelRect Work) MonitorOf(nint monitor)
    {
        var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
        return monitor != 0 && NativeMethods.GetMonitorInfo(monitor, ref info)
            ? (info.Monitor.ToPixelRect(), info.Work.ToPixelRect())
            : (default, default);
    }

    [UnmanagedCallersOnly]
    private static int EnumCallback(nint window, nint state)
    {
        var s = (EnumState)GCHandle.FromIntPtr(state).Target!;
        NativeMethods.GetWindowThreadProcessId(window, out uint pid);
        if (pid == (uint)s.ProcessId)
        {
            bool visible = NativeMethods.IsWindowVisible(window);
            if (visible || !s.VisibleOnly)
            {
                s.Found.Add(new WindowInfo(window, s.ProcessId, GetTitle(window), visible));
            }
        }

        return 1;
    }

    private sealed class EnumState(int processId, bool visibleOnly)
    {
        public int ProcessId { get; } = processId;

        public bool VisibleOnly { get; } = visibleOnly;

        public List<WindowInfo> Found { get; } = [];
    }
}
