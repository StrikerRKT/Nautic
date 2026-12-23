using System.Runtime.InteropServices;

namespace Nautic.Platform.Windows;

public sealed unsafe class ForegroundTracker : IDisposable
{
    [ThreadStatic]
    private static ForegroundTracker? _current;

    private readonly Func<int, bool> _isOurs;
    private readonly nint _hook;
    private nint _last;
    private bool _elsewhere;

    public ForegroundTracker(Func<int, bool> isOurs)
    {
        ArgumentNullException.ThrowIfNull(isOurs);
        _isOurs = isOurs;
        _last = NativeMethods.GetForegroundWindow();
        _current = this;
        _hook = NativeMethods.SetWinEventHook(NativeMethods.EventSystemForeground, NativeMethods.EventSystemForeground, 0, &OnForeground, 0, 0, NativeMethods.WinEventOutOfContext);
    }

    public bool UserIsElsewhere
    {
        get
        {
            Update(NativeMethods.GetForegroundWindow());
            return _elsewhere;
        }
    }

    public static bool Decide(bool elsewhere, bool toOurWindow, bool previousStillThere) => !toOurWindow && (elsewhere || previousStillThere);

    public void Dispose()
    {
        if (_hook != 0)
        {
            NativeMethods.UnhookWinEvent(_hook);
        }

        _current = null;
    }

    private void Update(nint window)
    {
        if (window == 0 || window == _last)
        {
            return;
        }

        bool previousStillThere = NativeMethods.IsWindowVisible(_last)
            && !(NativeMethods.IsIconic(_last) && Win32Windows.GetProcessId(_last) == Environment.ProcessId);
        int processId = Win32Windows.GetProcessId(window);
        _elsewhere = Decide(_elsewhere, processId == Environment.ProcessId || _isOurs(processId), previousStillThere);
        _last = window;
    }

    [UnmanagedCallersOnly]
    private static void OnForeground(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time)
    {
        try
        {
            if (window == NativeMethods.GetForegroundWindow() || Win32Windows.GetProcessId(window) != Environment.ProcessId)
            {
                _current?.Update(window);
            }
        }
#pragma warning disable CA1031
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
