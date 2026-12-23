using System.Runtime.InteropServices;

namespace Nautic.Platform.Windows;

[Flags]
public enum XInputButtons : ushort
{
    None = 0,
    DPadUp = 0x0001,
    DPadDown = 0x0002,
    DPadLeft = 0x0004,
    DPadRight = 0x0008,
    Start = 0x0010,
    Back = 0x0020,
    LeftThumb = 0x0040,
    RightThumb = 0x0080,
    LeftShoulder = 0x0100,
    RightShoulder = 0x0200,
    A = 0x1000,
    B = 0x2000,
    X = 0x4000,
    Y = 0x8000,
}

public readonly record struct XInputSample(XInputButtons Buttons, byte LeftTrigger, byte RightTrigger)
{
    public short ThumbLX { get; init; }

    public short ThumbLY { get; init; }

    public short ThumbRX { get; init; }

    public short ThumbRY { get; init; }
}

public static partial class XInputPads
{
    public const int SlotCount = 4;

    private const uint ErrorSuccess = 0;

    public static bool TryRead(int slot, out XInputSample sample)
    {
        sample = default;
        if (slot is < 0 or >= SlotCount)
        {
            return false;
        }

        if (XInputGetState((uint)slot, out var state) != ErrorSuccess)
        {
            return false;
        }

        sample = new XInputSample((XInputButtons)state.Buttons, state.LeftTrigger, state.RightTrigger)
        {
            ThumbLX = state.ThumbLX, ThumbLY = state.ThumbLY, ThumbRX = state.ThumbRX, ThumbRY = state.ThumbRY,
        };
        return true;
    }

    [LibraryImport("xinput1_4.dll")]
    private static partial uint XInputGetState(uint userIndex, out XInputState state);

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }
}
