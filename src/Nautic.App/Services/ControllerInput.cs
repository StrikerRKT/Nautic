using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Nautic.App.Session;
using Nautic.Core.Input;
using Nautic.Presentation.Services;

namespace Nautic.App.Services;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The HID source is part of the source Open returns; its caller disposes it.")]
internal sealed class ControllerInput : IControllerInput
{
    private readonly Stopwatch clock = Stopwatch.StartNew();

    public TimeSpan Now => clock.Elapsed;

    private HidGamepadSource? hid;

    public IReadOnlyList<(ushort VendorId, ushort ProductId)> XInputHidModels => hid?.XInputModels ?? [];

    public IGamepadSource Open()
    {
        hid = new HidGamepadSource();
        return new CompositeGamepadSource(new XInputGamepadSource(), hid);
    }

    public IDisposable Every(TimeSpan interval, Action tick)
    {
        ArgumentNullException.ThrowIfNull(tick);
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = interval };
        timer.Tick += (_, _) =>
        {
            if (Application.Current?.Windows.OfType<Window>().Any(w => w.IsActive) == true)
            {
                tick();
            }
        };
        timer.Start();
        return new Stop(timer);
    }

    private sealed class Stop(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }
}
