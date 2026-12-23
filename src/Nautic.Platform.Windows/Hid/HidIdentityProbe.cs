using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Nautic.Platform.Windows.Hid;

public enum HidIdentityClass
{
    Unknown,

    Physical,

    Port,
}

public readonly record struct DeviceNode(string InstanceId, bool UniqueId);

public sealed record HidIdentity(HidIdentityClass Class, string Bus, string Reason)
{
    public static readonly HidIdentity Unknown = new(HidIdentityClass.Unknown, "unknown", "the device tree could not be read");
}

public static partial class HidIdentityProbe
{
    private const int CrSuccess = 0;
    private const uint CmDrpCapabilities = 0x10;
    private const uint CmDevcapUniqueId = 0x10;
    private const int MaxDepth = 8;

    private static readonly DevPropKey InstanceIdKey = new(new Guid(0x78c34fc8, 0x104a, 0x4aca, 0x9e, 0xa4, 0x52, 0x4d, 0x52, 0x99, 0x6e, 0x57), 256);

    public static HidIdentity Probe(string devicePath)
    {
        ArgumentNullException.ThrowIfNull(devicePath);
        try
        {
            return Classify(Ancestors(devicePath));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            return HidIdentity.Unknown;
        }
    }

    public static HidIdentity Classify(IReadOnlyList<DeviceNode> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        foreach (var node in chain.Skip(1))
        {
            string id = node.InstanceId;
            string enumerator = id.Split('\\')[0].ToUpperInvariant();
            switch (enumerator)
            {
                case "USB" when id.StartsWith(@"USB\ROOT_HUB", StringComparison.OrdinalIgnoreCase):
                    return new HidIdentity(HidIdentityClass.Unknown, "USB", "no USB device node above the HID device");
                case "USB" when id.Contains("&MI_", StringComparison.OrdinalIgnoreCase):
                    continue;
                case "USB":
                    return node.UniqueId
                        ? new HidIdentity(HidIdentityClass.Physical, "USB", "the USB device declares a unique ID (serial number accepted by Windows)")
                        : new HidIdentity(HidIdentityClass.Port, "USB", "the USB device has no unique ID: Windows identifies it by its port");
                case "BTHENUM" or "BTHLEDEVICE" or "BTHLE":
                    return BluetoothAddress().IsMatch(ServiceGuid().Replace(id, string.Empty))
                        ? new HidIdentity(HidIdentityClass.Physical, "Bluetooth", "paired Bluetooth device (identified by its address)")
                        : new HidIdentity(HidIdentityClass.Unknown, "Bluetooth", "Bluetooth node without an address in its ID");
                case "HID":
                    continue;
                default:
                    return new HidIdentity(HidIdentityClass.Unknown, enumerator, $"parent enumerated by {enumerator}");
            }
        }

        return new HidIdentity(HidIdentityClass.Unknown, "unknown", "no USB or Bluetooth parent found");
    }

    private static unsafe List<DeviceNode> Ancestors(string devicePath)
    {
        var chain = new List<DeviceNode>();
        uint size = 0;
        _ = CM_Get_Device_Interface_PropertyW(devicePath, InstanceIdKey, out _, null, ref size, 0);
        if (size == 0 || size > 4096)
        {
            return chain;
        }

        var buffer = stackalloc byte[(int)size];
        if (CM_Get_Device_Interface_PropertyW(devicePath, InstanceIdKey, out _, buffer, ref size, 0) != CrSuccess)
        {
            return chain;
        }

        string instanceId = new string((char*)buffer).TrimEnd('\0');
        if (CM_Locate_DevNodeW(out uint node, instanceId, 0) != CrSuccess)
        {
            return chain;
        }

        for (int depth = 0; depth < MaxDepth; depth++)
        {
            if (DeviceId(node) is not { } id)
            {
                break;
            }

            chain.Add(new DeviceNode(id, HasUniqueId(node)));
            if (CM_Get_Parent(out uint parent, node, 0) != CrSuccess)
            {
                break;
            }

            node = parent;
        }

        return chain;
    }

    private static unsafe string? DeviceId(uint node)
    {
        const int length = 201;
        var text = stackalloc char[length];
        return CM_Get_Device_IDW(node, text, length, 0) == CrSuccess ? new string(text) : null;
    }

    private static unsafe bool HasUniqueId(uint node)
    {
        uint capabilities = 0;
        uint length = sizeof(uint);
        return CM_Get_DevNode_Registry_PropertyW(node, CmDrpCapabilities, out _, &capabilities, ref length, 0) == CrSuccess
            && (capabilities & CmDevcapUniqueId) != 0;
    }

    [GeneratedRegex("(?<![0-9A-F])[0-9A-F]{12}(?![0-9A-F])", RegexOptions.IgnoreCase)]
    private static partial Regex BluetoothAddress();

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex ServiceGuid();

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DevPropKey(Guid fmtid, uint pid)
    {
        public readonly Guid FmtId = fmtid;
        public readonly uint Pid = pid;
    }

    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int CM_Get_Device_Interface_PropertyW(string deviceInterface, in DevPropKey propertyKey, out uint propertyType, byte* buffer, ref uint bufferSize, uint flags);

    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    private static partial int CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    private static unsafe partial int CM_Get_Device_IDW(uint devInst, char* buffer, uint bufferLength, uint flags);

    [LibraryImport("cfgmgr32.dll")]
    private static unsafe partial int CM_Get_DevNode_Registry_PropertyW(uint devInst, uint property, out uint regDataType, void* buffer, ref uint length, uint flags);
}
