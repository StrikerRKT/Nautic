using System.Runtime.InteropServices;

namespace Nautic.Platform.Windows.Hid;

public sealed record HidGamepadInfo(
    nint Handle,
    string Path,
    ushort VendorId,
    ushort ProductId,
    string Name,
    bool HasSerialNumber,
    HidLayout Layout,
    HidKnownModel? KnownModel)
{
    public string? Manufacturer { get; init; }

    public string Connection => HidDeviceIdentity.IsBluetooth(Path) ? "Bluetooth" : "USB / other";

    public string InstanceKey { get; } = HidDeviceIdentity.InstanceKey(Path);

    public string? SerialNumber { get; init; }

    public HidIdentity Identity { get; init; } = HidIdentity.Unknown;
}

public readonly record struct HidReportStat(byte ReportId, uint Length, long Count);

public sealed record HidDiagnostics(string Decoder, IReadOnlyList<HidReportStat> Reports, long RejectedVendorReports, byte[]? LatestReport)
{
    public long DecodedVendorReports { get; init; }

    public string? LastRejection { get; init; }
}

public sealed class RawHidGamepads : IDisposable
{
    private static readonly Lock SharedLock = new();
    private static Pump? _shared;
    private static int _leases;

    private Pump? _pump;

    private RawHidGamepads(Pump pump) => _pump = pump;

    public string? Problem => _pump?.Problem;

    public int Generation => _pump?.Generation ?? 0;

    public IReadOnlyList<HidGamepadInfo> Devices => _pump?.Devices ?? [];

    public int SkippedXInputDevices => _pump?.SkippedXInput ?? 0;

    public IReadOnlyList<(ushort VendorId, ushort ProductId)> XInputModels => _pump?.XInputModels ?? [];

    public static RawHidGamepads Acquire()
    {
        lock (SharedLock)
        {
            _shared ??= Pump.Start();
            _leases++;
            return new RawHidGamepads(_shared);
        }
    }

    public bool TryRead(nint handle, out UInt128 pressed, Span<float> axes)
    {
        pressed = UInt128.Zero;
        return _pump is { } pump && pump.TryRead(handle, out pressed, axes);
    }

    public HidDiagnostics? Diagnostics(nint handle) => _pump?.Diagnostics(handle);

    public void SetRawView(nint handle) => _pump?.SetRawView(handle);

    public void Dispose()
    {
        Pump? stop = null;
        lock (SharedLock)
        {
            if (_pump is null)
            {
                return;
            }

            _pump = null;
            if (--_leases == 0)
            {
                stop = _shared;
                _shared = null;
            }
        }

        stop?.Stop();
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Not disposable by design: Stop ends its thread and disposes the wait handle.")]
    private sealed unsafe class Pump
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<nint, DeviceState> _devices = [];
        private readonly ManualResetEventSlim _ready = new();
        private readonly Thread _thread;
        private IReadOnlyList<HidGamepadInfo> _snapshot = [];
        private uint _threadId;
        private nint _window;
        private byte[] _buffer = new byte[1024];
        private int _generation;
        private int _skippedXInput;
        private readonly Dictionary<nint, (ushort VendorId, ushort ProductId)> _skipped = [];

        private Pump()
        {
            _thread = new Thread(Run) { IsBackground = true, Name = "Nautic HID input" };
        }

        public string? Problem { get; private set; }

        public int Generation => Volatile.Read(ref _generation);

        public int SkippedXInput => Volatile.Read(ref _skippedXInput);

        public IReadOnlyList<(ushort VendorId, ushort ProductId)> XInputModels
        {
            get
            {
                lock (_lock)
                {
                    return [.. _skipped.Values];
                }
            }
        }

        public IReadOnlyList<HidGamepadInfo> Devices
        {
            get
            {
                lock (_lock)
                {
                    return _snapshot;
                }
            }
        }

        public static Pump Start()
        {
            var pump = new Pump();
            pump._thread.Start();
            pump._ready.Wait(TimeSpan.FromSeconds(5));
            return pump;
        }

        public bool TryRead(nint handle, out UInt128 pressed, Span<float> axes)
        {
            lock (_lock)
            {
                if (_devices.TryGetValue(handle, out var state))
                {
                    pressed = state.Pressed;
                    state.Axes.AsSpan(0, Math.Min(axes.Length, state.Axes.Length)).CopyTo(axes);
                    return true;
                }
            }

            pressed = UInt128.Zero;
            return false;
        }

        public HidDiagnostics? Diagnostics(nint handle)
        {
            lock (_lock)
            {
                return _devices.TryGetValue(handle, out var state) ? state.Diagnostics() : null;
            }
        }

        public void SetRawView(nint handle)
        {
            lock (_lock)
            {
                foreach (var (key, state) in _devices)
                {
                    state.RawView = key == handle;
                }
            }
        }

        public void Stop()
        {
            if (_threadId != 0)
            {
                NativeMethods.PostThreadMessage(_threadId, NativeMethods.WmQuit, 0, 0);
            }

            if (_thread.Join(TimeSpan.FromSeconds(2)))
            {
                _ready.Dispose();
            }
        }

        private void Run()
        {
            _threadId = NativeMethods.GetCurrentThreadId();
            try
            {
                _window = HidNativeMethods.CreateWindowEx(0, "STATIC", null, 0, 0, 0, 0, 0, HidNativeMethods.HwndMessage, 0, 0, 0);
                if (_window == 0 || !Register(NativeMethods.RideVInputSink | HidNativeMethods.RideVDevNotify, _window))
                {
                    Problem = $"HID input unavailable (Raw Input registration failed, error {Marshal.GetLastPInvokeError()})";
                    return;
                }

                EnumerateExisting();
                _ready.Set();
                while (NativeMethods.GetMessage(out var message, 0, 0, 0) > 0)
                {
                    if (message.Message == NativeMethods.WmInput)
                    {
                        OnInput(message.LParam);
                    }
                    else if (message.Message == HidNativeMethods.WmInputDeviceChange)
                    {
                        if ((nint)message.WParam == HidNativeMethods.GidcArrival)
                        {
                            Add(message.LParam);
                        }
                        else if ((nint)message.WParam == HidNativeMethods.GidcRemoval)
                        {
                            Remove(message.LParam);
                        }
                    }

                    NativeMethods.DispatchMessage(in message);
                }
            }
            finally
            {
                if (_window != 0)
                {
                    Register(NativeMethods.RideVRemove, 0);
                    HidNativeMethods.DestroyWindow(_window);
                    _window = 0;
                }

                lock (_lock)
                {
                    foreach (var state in _devices.Values)
                    {
                        state.Dispose();
                    }

                    _devices.Clear();
                    _snapshot = [];
                }

                _ready.Set();
            }
        }

        private static bool Register(uint flags, nint target)
        {
            var devices = stackalloc RawInputDevice[2];
            devices[0] = new RawInputDevice { UsagePage = HidLayout.UsagePageGenericDesktop, Usage = HidNativeMethods.HidUsageJoystick, Flags = flags, Target = target };
            devices[1] = new RawInputDevice { UsagePage = HidLayout.UsagePageGenericDesktop, Usage = HidNativeMethods.HidUsageGamepad, Flags = flags, Target = target };
            return NativeMethods.RegisterRawInputDevices(devices, 2, (uint)sizeof(RawInputDevice));
        }

        private void EnumerateExisting()
        {
            uint count = 0;
            if (HidNativeMethods.GetRawInputDeviceList(null, ref count, (uint)sizeof(RawInputDeviceListEntry)) == uint.MaxValue || count == 0)
            {
                return;
            }

            var list = new RawInputDeviceListEntry[count + 8];
            count = (uint)list.Length;
            fixed (RawInputDeviceListEntry* p = list)
            {
                uint n = HidNativeMethods.GetRawInputDeviceList(p, ref count, (uint)sizeof(RawInputDeviceListEntry));
                for (uint i = 0; i < n && n != uint.MaxValue; i++)
                {
                    if (p[i].Type == HidNativeMethods.RimTypeHid)
                    {
                        Add(p[i].Device);
                    }
                }
            }
        }

        private void Add(nint handle)
        {
            lock (_lock)
            {
                if (_devices.ContainsKey(handle) || _skipped.ContainsKey(handle))
                {
                    return;
                }
            }

            var info = stackalloc byte[32];
            *(uint*)info = 32;
            uint size = 32;
            if (HidNativeMethods.GetRawInputDeviceInfo(handle, HidNativeMethods.RidiDeviceInfo, info, ref size) == uint.MaxValue
                || *(uint*)(info + 4) != HidNativeMethods.RimTypeHid)
            {
                return;
            }

            ushort vendor = (ushort)*(uint*)(info + 8);
            ushort product = (ushort)*(uint*)(info + 12);
            ushort usagePage = *(ushort*)(info + 20);
            ushort usage = *(ushort*)(info + 22);
            if (usagePage != HidLayout.UsagePageGenericDesktop || usage is not (HidNativeMethods.HidUsageJoystick or HidNativeMethods.HidUsageGamepad))
            {
                return;
            }

            string? path = DeviceName(handle);
            if (path is null)
            {
                return;
            }

            if (HidDeviceIdentity.IsXInputDevice(path))
            {
                lock (_lock)
                {
                    if (_skipped.TryAdd(handle, (vendor, product)))
                    {
                        _skippedXInput++;
                    }
                }

                return;
            }

            var state = DeviceState.Create(handle, path, vendor, product);
            if (state is null)
            {
                return;
            }

            lock (_lock)
            {
                _devices[handle] = state;
                _snapshot = _devices.Values.Select(d => d.Info).OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase).ToArray();
                _generation++;
            }
        }

        private void Remove(nint handle)
        {
            lock (_lock)
            {
                if (_skipped.Remove(handle))
                {
                    _skippedXInput--;
                }

                if (_devices.Remove(handle, out var state))
                {
                    state.Dispose();
                    _snapshot = _devices.Values.Select(d => d.Info).OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase).ToArray();
                    _generation++;
                }
            }
        }

        private static string? DeviceName(nint handle)
        {
            uint chars = 0;
            HidNativeMethods.GetRawInputDeviceInfo(handle, HidNativeMethods.RidiDeviceName, null, ref chars);
            if (chars is 0 or > 4096)
            {
                return null;
            }

            var name = new char[chars];
            fixed (char* p = name)
            {
                uint got = HidNativeMethods.GetRawInputDeviceInfo(handle, HidNativeMethods.RidiDeviceName, p, ref chars);
                return got == uint.MaxValue ? null : new string(p).TrimEnd('\0');
            }
        }

        private void OnInput(nint rawInput)
        {
            uint size = 0;
            uint headerSize = (uint)HidNativeMethods.RawInputHeaderSize;
            if (HidNativeMethods.GetRawInputData(rawInput, NativeMethods.RidInput, null, ref size, headerSize) != 0 || size == 0)
            {
                return;
            }

            if (_buffer.Length < size)
            {
                _buffer = new byte[Math.Max(size, (uint)_buffer.Length * 2)];
            }

            fixed (byte* data = _buffer)
            {
                uint read = HidNativeMethods.GetRawInputData(rawInput, NativeMethods.RidInput, data, ref size, headerSize);
                if (read == uint.MaxValue || read < headerSize + 8 || *(uint*)data != HidNativeMethods.RimTypeHid)
                {
                    return;
                }

                nint device = *(nint*)(data + 8);
                DeviceState? state;
                lock (_lock)
                {
                    _devices.TryGetValue(device, out state);
                }

                if (state is null)
                {
                    return;
                }

                byte* hid = data + headerSize;
                uint reportSize = *(uint*)hid;
                uint count = *(uint*)(hid + 4);
                if (reportSize == 0 || headerSize + 8 + ((ulong)reportSize * count) > read)
                {
                    return;
                }

                for (uint i = 0; i < count; i++)
                {
                    byte* report = hid + 8 + (i * reportSize);
                    lock (_lock)
                    {
                        state.Decode(report, reportSize);
                    }
                }
            }
        }
    }

    private sealed unsafe class DeviceState : IDisposable
    {
        private const int CapsSize = 72;
        private const int MaximumReportIds = 8;
        private const int RawViewBytes = 96;
        private readonly HidReportStat[] _reports = new HidReportStat[MaximumReportIds];
        private int _reportIds;
        private long _rejected;
        private long _decoded;
        private string? _lastRejection;
        private string _decoder = "HID report descriptor";
        private byte[]? _rawView;
        private void* _preparsed;

        private DeviceState(HidGamepadInfo info, void* preparsed)
        {
            Info = info;
            _preparsed = preparsed;
            Axes = new float[info.Layout.Axes.Count];
            Array.Fill(Axes, float.NaN);
        }

        public HidGamepadInfo Info { get; }

        public UInt128 Pressed { get; private set; }

        public float[] Axes { get; }

        public bool RawView
        {
            get => _rawView is not null;
            set => _rawView = value ? (_rawView ?? new byte[RawViewBytes]) : null;
        }

        public HidDiagnostics Diagnostics() => new(
            _decoder,
            _reports.AsSpan(0, _reportIds).ToArray(),
            _rejected,
            _rawView is { } raw ? (byte[])raw.Clone() : null)
        {
            DecodedVendorReports = _decoded,
            LastRejection = _lastRejection,
        };

        public static DeviceState? Create(nint handle, string path, ushort vendor, ushort product)
        {
            uint size = 0;
            HidNativeMethods.GetRawInputDeviceInfo(handle, HidNativeMethods.RidiPreparsedData, null, ref size);
            if (size is 0 or > 1 << 20)
            {
                return null;
            }

            void* preparsed = NativeMemory.Alloc(size);
            if (HidNativeMethods.GetRawInputDeviceInfo(handle, HidNativeMethods.RidiPreparsedData, preparsed, ref size) == uint.MaxValue)
            {
                NativeMemory.Free(preparsed);
                return null;
            }

            try
            {
                var caps = stackalloc byte[64];
                if (HidNativeMethods.HidP_GetCaps(preparsed, caps) != HidNativeMethods.HidpStatusSuccess)
                {
                    NativeMemory.Free(preparsed);
                    return null;
                }

                ushort buttonCount = *(ushort*)(caps + 46);
                ushort valueCount = *(ushort*)(caps + 48);
                var known = HidKnownModels.Find(vendor, product);
                var layout = HidLayout.Build(ReadButtonCaps(preparsed, buttonCount), ReadValueCaps(preparsed, valueCount), known);
                var (name, manufacturer, serial) = ReadStrings(path);
                name ??= known?.Name ?? $"HID game controller {vendor:X4}:{product:X4}";
                var info = new HidGamepadInfo(handle, path, vendor, product, name, serial is not null, layout, known)
                {
                    Manufacturer = manufacturer,
                    SerialNumber = serial,
                    Identity = HidIdentityProbe.Probe(path),
                };
                return new DeviceState(info, preparsed);
            }
            catch
            {
                NativeMemory.Free(preparsed);
                throw;
            }
        }

        private static List<HidButtonCap> ReadButtonCaps(void* preparsed, ushort count)
        {
            var result = new List<HidButtonCap>();
            if (count == 0)
            {
                return result;
            }

            var buffer = new byte[count * CapsSize];
            fixed (byte* p = buffer)
            {
                ushort length = count;
                if (HidNativeMethods.HidP_GetButtonCaps(HidNativeMethods.HidpInput, p, ref length, preparsed) != HidNativeMethods.HidpStatusSuccess)
                {
                    return result;
                }

                for (int i = 0; i < length; i++)
                {
                    byte* c = p + (i * CapsSize);
                    bool isRange = c[12] != 0;
                    ushort min = *(ushort*)(c + 56);
                    ushort max = isRange ? *(ushort*)(c + 58) : min;
                    result.Add(new HidButtonCap(*(ushort*)c, c[2], min, max));
                }
            }

            return result;
        }

        private static List<HidValueCap> ReadValueCaps(void* preparsed, ushort count)
        {
            var result = new List<HidValueCap>();
            if (count == 0)
            {
                return result;
            }

            var buffer = new byte[count * CapsSize];
            fixed (byte* p = buffer)
            {
                ushort length = count;
                if (HidNativeMethods.HidP_GetValueCaps(HidNativeMethods.HidpInput, p, ref length, preparsed) != HidNativeMethods.HidpStatusSuccess)
                {
                    return result;
                }

                for (int i = 0; i < length; i++)
                {
                    byte* c = p + (i * CapsSize);
                    bool isRange = c[12] != 0;
                    ushort usageMin = *(ushort*)(c + 56);
                    ushort usageMax = isRange ? *(ushort*)(c + 58) : usageMin;
                    for (int u = usageMin; u <= usageMax && u - usageMin < 64; u++)
                    {
                        result.Add(new HidValueCap(*(ushort*)c, c[2], (ushort)u, *(int*)(c + 40), *(int*)(c + 44), *(ushort*)(c + 18), *(ushort*)(c + 20)));
                    }
                }
            }

            return result;
        }

        private static (string? Name, string? Manufacturer, string? Serial) ReadStrings(string path)
        {
            using var handle = HidNativeMethods.CreateFile(path, 0, HidNativeMethods.FileShareRead | HidNativeMethods.FileShareWrite, 0, HidNativeMethods.OpenExisting, 0, 0);
            if (handle.IsInvalid)
            {
                return (null, null, null);
            }

            const int chars = 127;
            var text = stackalloc char[chars + 1];
            string? name = null;
            if (HidNativeMethods.HidD_GetProductString(handle, text, chars * sizeof(char)))
            {
                text[chars] = '\0';
                name = new string(text).Trim();
                name = name.Length == 0 ? null : name;
            }

            string? manufacturer = null;
            if (HidNativeMethods.HidD_GetManufacturerString(handle, text, chars * sizeof(char)))
            {
                text[chars] = '\0';
                manufacturer = new string(text).Trim();
                manufacturer = manufacturer.Length == 0 ? null : manufacturer;
            }

            string? serial = null;
            if (HidNativeMethods.HidD_GetSerialNumberString(handle, text, chars * sizeof(char)))
            {
                text[chars] = '\0';
                serial = new string(text).Trim();
                serial = serial.Length == 0 ? null : serial;
            }

            return (name, manufacturer, serial);
        }

        public void Decode(byte* report, uint length)
        {
            var layout = Info.Layout;
            byte reportId = layout.UsesReportIds ? report[0] : (byte)0;
            Count(reportId, length);
            if (_rawView is { } raw)
            {
                Array.Clear(raw);
                new ReadOnlySpan<byte>(report, (int)Math.Min(length, (uint)raw.Length)).CopyTo(raw);
            }

            if (layout.KnownModel is { Family: not HidReportFamily.None } known)
            {
                var bytes = new ReadOnlySpan<byte>(report, (int)Math.Min(length, 4096u));
                var outcome = known.Family == HidReportFamily.SwitchPro
                    ? SwitchReports.TryDecode(bytes, out var decoded)
                    : PlayStationReports.TryDecode(known.Family, bytes, out decoded);
                if (outcome == PlayStationReports.Outcome.Decoded)
                {
                    Pressed = layout.ApplyDecoded(Axes, decoded);
                    _decoded++;
                    _decoder = known.Family == HidReportFamily.SwitchPro
                        ? $"{known.Name} full report 0x{report[0]:X2}"
                        : $"{known.Name} Bluetooth full report 0x{report[0]:X2} (CRC verified)";
                    return;
                }

                if (outcome != PlayStationReports.Outcome.NotApplicable)
                {
                    _rejected++;
                    _lastRejection = $"report 0x{report[0]:X2}: {outcome}";
                    return;
                }
            }

            _decoder = "HID report descriptor";

            var reader = new Reader(_preparsed, report, length);
            Pressed = layout.Apply(Pressed, Axes, reportId, ref reader);
        }

        private void Count(byte reportId, uint length)
        {
            for (int i = 0; i < _reportIds; i++)
            {
                if (_reports[i].ReportId == reportId)
                {
                    _reports[i] = _reports[i] with { Length = length, Count = _reports[i].Count + 1 };
                    return;
                }
            }

            if (_reportIds < MaximumReportIds)
            {
                _reports[_reportIds++] = new HidReportStat(reportId, length, 1);
            }
        }

        public void Dispose()
        {
            if (_preparsed is not null)
            {
                NativeMemory.Free(_preparsed);
                _preparsed = null;
            }
        }

        private readonly struct Reader(void* preparsed, byte* report, uint length) : IHidReportReader
        {
            public bool TryReadButtons(Span<ushort> usages, out int count)
            {
                uint n = (uint)usages.Length;
                fixed (ushort* p = usages)
                {
                    int status = HidNativeMethods.HidP_GetUsages(HidNativeMethods.HidpInput, HidLayout.UsagePageButton, 0, p, ref n, preparsed, report, length);
                    count = status == HidNativeMethods.HidpStatusSuccess ? (int)n : 0;
                    return status == HidNativeMethods.HidpStatusSuccess;
                }
            }

            public bool TryReadValue(ushort usagePage, ushort usage, out uint value) =>
                HidNativeMethods.HidP_GetUsageValue(HidNativeMethods.HidpInput, usagePage, 0, usage, out value, preparsed, report, length) == HidNativeMethods.HidpStatusSuccess;
        }
    }
}
