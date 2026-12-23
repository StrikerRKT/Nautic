using Nautic.Core.Session;
using Nautic.Dolphin.Session;
using Nautic.Platform.Windows;

namespace Nautic.App.Session;

internal sealed class Win32WindowTracker : IWindowTracker
{
    private int? focused;

    public static DolphinWindowAccess DolphinAccess { get; } =
        new(pid => Find(pid) is { } w ? Win32Windows.GetTitle(w) : null, pid => Find(pid) is { } w && Win32Windows.PostClose(w));

    public static nint? Find(int processId)
    {
        var windows = Win32Windows.ListTopLevel(processId);
        int index = DolphinWindows.SelectRenderWindow([.. windows.Select(w => w.Title)]);
        return index < 0 ? null : windows[index].Handle;
    }

    public WindowSnapshot? Capture(int processId)
    {
        if (Find(processId) is not { } window || Win32Windows.Measure(window) is not { } g)
        {
            return null;
        }

        return new WindowSnapshot(Map(g.Outer), Map(g.Client), Map(g.Cover), Map(g.Monitor), g.Maximized, g.Fullscreen, g.Minimized);
    }

    public bool Apply(int processId, WindowSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var o = snapshot.Outer;
        return Find(processId) is { } window && Win32Windows.Apply(window, new PixelRect(o.X, o.Y, o.Width, o.Height), snapshot.Maximized, snapshot.Fullscreen);
    }

    public bool IsResponding(int processId) => Find(processId) is not { } window || !Win32Windows.IsHung(window);

    public bool Focus(int processId)
    {
        focused = processId;
        return Find(processId) is { } window && Win32Windows.BringToForeground(window);
    }

    public Func<bool> UserIsElsewhere { get; init; } = () => false;

    public bool FocusUnlessElsewhere(int processId)
    {
        focused = processId;
        return UserIsElsewhere() || Focus(processId);
    }

    public void FocusAgain()
    {
        if (focused is int processId)
        {
            Focus(processId);
        }
    }

    public IDisposable Watch(int processId, Action changed)
    {
        ArgumentNullException.ThrowIfNull(changed);
        return new WindowEventWatcher(processId, (_, _) => changed());
    }

    private static ScreenRect Map(PixelRect r) => new(r.X, r.Y, r.Width, r.Height);
}
