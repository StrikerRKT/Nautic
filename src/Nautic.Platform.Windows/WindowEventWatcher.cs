using System.Runtime.InteropServices;

namespace Nautic.Platform.Windows;

public enum WindowEventKind
{
    Shown,
    Hidden,
    Destroyed,
    LocationChanged,
    TitleChanged,
    MinimizeStarted,
    MinimizeEnded,
    MoveSizeEnded,
}

public sealed unsafe class WindowEventWatcher : IDisposable
{
    private const uint EventSystemMoveSizeEnd = 0x000B;
    private const uint EventSystemMinimizeStart = 0x0016;
    private const uint EventSystemMinimizeEnd = 0x0017;
    private const uint EventObjectDestroy = 0x8001;
    private const uint EventObjectShow = 0x8002;
    private const uint EventObjectHide = 0x8003;
    private const uint EventObjectLocationChange = 0x800B;
    private const uint EventObjectNameChange = 0x800C;
    private const int ObjIdWindow = 0;
    private const int ChildIdSelf = 0;

    [ThreadStatic]
    private static WindowEventWatcher? _current;

    private readonly Action<WindowEventKind, nint> _callback;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _started = new();
    private uint _threadId;
    private int _disposed;

    public WindowEventWatcher(int processId, Action<WindowEventKind, nint> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ProcessId = processId;
        _callback = callback;
        _thread = new Thread(Run) { IsBackground = true, Name = $"WinEvents {processId}" };
        _thread.Start();
        _started.Wait(TimeSpan.FromSeconds(5));
    }

    public int ProcessId { get; }

    public bool IsActive { get; private set; }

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

    private void Run()
    {
        _current = this;
        _threadId = NativeMethods.GetCurrentThreadId();
        const uint flags = NativeMethods.WinEventOutOfContext | NativeMethods.WinEventSkipOwnProcess;
        nint system = NativeMethods.SetWinEventHook(EventSystemMoveSizeEnd, EventSystemMinimizeEnd, 0, &OnEvent, (uint)ProcessId, 0, flags);
        nint objects = NativeMethods.SetWinEventHook(EventObjectDestroy, EventObjectNameChange, 0, &OnEvent, (uint)ProcessId, 0, flags);
        IsActive = system != 0 && objects != 0;
        _started.Set();
        try
        {
            while (NativeMethods.GetMessage(out var message, 0, 0, 0) > 0)
            {
                NativeMethods.DispatchMessage(message);
            }
        }
        finally
        {
            if (system != 0)
            {
                NativeMethods.UnhookWinEvent(system);
            }

            if (objects != 0)
            {
                NativeMethods.UnhookWinEvent(objects);
            }

            _current = null;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(nint hook, uint eventType, nint window, int objectId, int childId, uint thread, uint time)
    {
        var watcher = _current;
        if (watcher is null || window == 0 || objectId != ObjIdWindow || childId != ChildIdSelf)
        {
            return;
        }

        WindowEventKind? kind = eventType switch
        {
            EventObjectShow => WindowEventKind.Shown,
            EventObjectHide => WindowEventKind.Hidden,
            EventObjectDestroy => WindowEventKind.Destroyed,
            EventObjectLocationChange => WindowEventKind.LocationChanged,
            EventObjectNameChange => WindowEventKind.TitleChanged,
            EventSystemMinimizeStart => WindowEventKind.MinimizeStarted,
            EventSystemMinimizeEnd => WindowEventKind.MinimizeEnded,
            EventSystemMoveSizeEnd => WindowEventKind.MoveSizeEnded,
            _ => null,
        };
        if (kind is null)
        {
            return;
        }

        try
        {
            watcher._callback(kind.Value, window);
        }
#pragma warning disable CA1031
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }
}
