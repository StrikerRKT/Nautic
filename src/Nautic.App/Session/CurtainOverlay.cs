using Nautic.Core.Session;
using Nautic.Platform.Windows;

namespace Nautic.App.Session;

internal sealed class CurtainOverlay : ITransitionOverlay, IDisposable
{
    private readonly CurtainWindow _curtain = new();

    public TimeSpan FadeIn { get; init; } = Fade(180);

    public TimeSpan FadeOut { get; init; } = Fade(220);

    public int StopScanCode { get; init; }

    public event Action<string>? Diagnostic
    {
        add => _curtain.Diagnostic += value;
        remove => _curtain.Diagnostic -= value;
    }

    public bool IsCovering => _curtain.IsCovering;

    public Task CoverAsync(ScreenRect? area, CancellationToken cancellationToken)
    {
        var bounds = area is { IsEmpty: false } a ? new PixelRect(a.X, a.Y, a.Width, a.Height) : Win32Windows.PrimaryMonitor();
        return _curtain.CoverAsync(bounds, FadeIn);
    }

    public Task RevealAsync(CancellationToken cancellationToken) => _curtain.RevealAsync(FadeOut);

    public void Guard(int processId)
    {
        if (StopScanCode != 0)
        {
            _curtain.Guard(processId, Win32WindowTracker.Find, StopScanCode);
        }
        else
        {
            _curtain.Guard(processId, Win32WindowTracker.Find);
        }
    }

    public void ReleaseGuard() => _curtain.ReleaseGuard();

    public void Dispose() => _curtain.Dispose();

    private static TimeSpan Fade(int milliseconds) =>
        System.Windows.SystemParameters.ClientAreaAnimation ? TimeSpan.FromMilliseconds(milliseconds) : TimeSpan.Zero;
}
