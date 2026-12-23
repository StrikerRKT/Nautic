using System.Buffers.Binary;
using System.Net;

namespace Nautic.Platform.Windows;

public static unsafe class TcpPortOwners
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;
    private const int TcpTableOwnerPidConnections = 4;
    private const uint ErrorInsufficientBuffer = 122;
    private const int RowBytes = 24;

    public static int? FindListeningProcess(int port)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(port);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, ushort.MaxValue);
        return Read(TcpTableOwnerPidListener) is { } table ? Parse(table, port) : null;
    }

    public static int? FindConnectedProcess(IPEndPoint local, IPEndPoint remote)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(remote);
        if (Read(TcpTableOwnerPidConnections) is not { } table)
        {
            return null;
        }

        for (int i = 0; i < Rows(table); i++)
        {
            var row = Row(table, i);
            if (Matches(row.Slice(4, 8), local) && Matches(row.Slice(12, 8), remote))
            {
                return Owner(row) is int owner and not 0 ? owner : null;
            }
        }

        return null;
    }

    private static byte[]? Read(int tableClass)
    {
        int size = 0;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var buffer = new byte[Math.Max(size, 4)];
            uint result;
            fixed (byte* p = buffer)
            {
                result = NativeMethods.GetExtendedTcpTable(p, ref size, false, AfInet, tableClass, 0);
            }

            if (result != ErrorInsufficientBuffer)
            {
                return result == 0 ? buffer : null;
            }
        }

        return null;
    }

    internal static int? Parse(ReadOnlySpan<byte> table, int port)
    {
        int? everyAddress = null;
        for (int i = 0; i < Rows(table); i++)
        {
            var row = Row(table, i);
            if (Port(row.Slice(4, 8)) != port)
            {
                continue;
            }

            uint address = BinaryPrimitives.ReadUInt32BigEndian(row.Slice(4, 4));
            if (address == 0x7F000001)
            {
                return Owner(row);
            }

            if (address == 0)
            {
                everyAddress ??= Owner(row);
            }
        }

        return everyAddress;
    }

    private static int Rows(ReadOnlySpan<byte> table) =>
        table.Length < 4 ? 0 : (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(table), (uint)((table.Length - 4) / RowBytes));

    private static ReadOnlySpan<byte> Row(ReadOnlySpan<byte> table, int index) => table.Slice(4 + (index * RowBytes), RowBytes);

    private static int Port(ReadOnlySpan<byte> end) => BinaryPrimitives.ReadUInt16BigEndian(end.Slice(4, 2));

    private static bool Matches(ReadOnlySpan<byte> end, IPEndPoint expected) =>
        Port(end) == expected.Port && new IPAddress(end[..4]).Equals(expected.Address);

    private static int Owner(ReadOnlySpan<byte> row) => (int)BinaryPrimitives.ReadUInt32LittleEndian(row.Slice(20, 4));
}
