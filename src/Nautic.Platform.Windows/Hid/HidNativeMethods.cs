using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Nautic.Platform.Windows.Hid;

internal static unsafe partial class HidNativeMethods
{
    public const uint WmInputDeviceChange = 0x00FE;
    public const nint GidcArrival = 1;
    public const nint GidcRemoval = 2;
    public const uint RideVDevNotify = 0x00002000;
    public const uint RidiPreparsedData = 0x20000005;
    public const uint RidiDeviceName = 0x20000007;
    public const uint RidiDeviceInfo = 0x2000000b;
    public const uint RimTypeHid = 2;
    public const ushort HidUsageJoystick = 0x04;
    public const ushort HidUsageGamepad = 0x05;
    public const nint HwndMessage = -3;
    public const int HidpInput = 0;
    public const int HidpStatusSuccess = 0x00110000;
    public const uint FileShareRead = 0x1;
    public const uint FileShareWrite = 0x2;
    public const uint OpenExisting = 3;

    public static readonly int RawInputHeaderSize = (sizeof(uint) * 2) + (sizeof(nint) * 2);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial uint GetRawInputDeviceList(RawInputDeviceListEntry* list, ref uint count, uint size);

    [LibraryImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", SetLastError = true)]
    public static partial uint GetRawInputDeviceInfo(nint device, uint command, void* data, ref uint size);

    [LibraryImport("user32.dll")]
    public static partial uint GetRawInputData(nint rawInput, uint command, void* data, ref uint size, uint headerSize);

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint CreateWindowEx(uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DestroyWindow(nint window);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetProductString(SafeFileHandle device, char* buffer, uint bufferBytes);

    [LibraryImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetManufacturerString(SafeFileHandle device, char* buffer, uint bufferBytes);

    [LibraryImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool HidD_GetSerialNumberString(SafeFileHandle device, char* buffer, uint bufferBytes);

    [LibraryImport("hid.dll")]
    public static partial int HidP_GetCaps(void* preparsed, byte* caps);

    [LibraryImport("hid.dll")]
    public static partial int HidP_GetButtonCaps(int reportType, byte* caps, ref ushort length, void* preparsed);

    [LibraryImport("hid.dll")]
    public static partial int HidP_GetValueCaps(int reportType, byte* caps, ref ushort length, void* preparsed);

    [LibraryImport("hid.dll")]
    public static partial int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection, ushort* usages, ref uint length, void* preparsed, byte* report, uint reportLength);

    [LibraryImport("hid.dll")]
    public static partial int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage, out uint value, void* preparsed, byte* report, uint reportLength);
}

[StructLayout(LayoutKind.Sequential)]
internal struct RawInputDeviceListEntry
{
    public nint Device;
    public uint Type;
}
