namespace Nautic.Core.Input;

public sealed class CompositeGamepadSource : IGamepadSource, IGamepadDiagnostics, IDisposable
{
    private readonly IGamepadSource[] _sources;
    private readonly int[] _offsets;

    public CompositeGamepadSource(params IReadOnlyList<IGamepadSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0)
        {
            throw new ArgumentException("At least one provider is needed.", nameof(sources));
        }

        _sources = [.. sources];
        _offsets = new int[_sources.Length];
        int total = 0;
        for (int i = 0; i < _sources.Length; i++)
        {
            _offsets[i] = total;
            total += _sources[i].SlotCount;
        }

        SlotCount = total;
        Name = string.Join(" + ", _sources.Select(s => s.Name));
    }

    public string Name { get; }

    public int SlotCount { get; }

    public InputDeviceInfo? Describe(int slot) => Locate(slot, out var source, out int local) ? source.Describe(local) : null;

    public GamepadReading Read(int slot) => Locate(slot, out var source, out int local) ? source.Read(local) : GamepadReading.Disconnected;

    public string? Diagnose(int slot) =>
        Locate(slot, out var source, out int local) && source is IGamepadDiagnostics diagnostics ? diagnostics.Diagnose(local) : null;

    public void Dispose()
    {
        foreach (var source in _sources)
        {
            (source as IDisposable)?.Dispose();
        }
    }

    private bool Locate(int slot, out IGamepadSource source, out int local)
    {
        for (int i = _sources.Length - 1; i >= 0; i--)
        {
            if (slot >= _offsets[i])
            {
                source = _sources[i];
                local = slot - _offsets[i];
                return local < source.SlotCount;
            }
        }

        source = _sources[0];
        local = -1;
        return false;
    }
}
