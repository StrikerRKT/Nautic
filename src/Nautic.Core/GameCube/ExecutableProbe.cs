using System.Buffers.Binary;
using Nautic.Core.Dol;

namespace Nautic.Core.GameCube;

public enum ExecutableKind
{
    None,
    Dol,
    Elf,
}

public sealed record ExecutableIdentity(ExecutableKind Kind, bool IsWii)
{
}

public static class ExecutableProbe
{
    public const long MaxBytes = 24L * 1024 * 1024;

    private const uint Hid4Pattern = 0x7C13FBA6;
    private const uint Hid4Mask = 0xFC1FFFFF;
    private const uint MemoryStart = 0x80000000;
    private const uint MemoryEnd = 0x81800000;

    private static readonly ExecutableIdentity NotAProgram = new(ExecutableKind.None, false);

    public static ExecutableIdentity Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > MaxBytes)
        {
            return NotAProgram;
        }

        return Identify(File.ReadAllBytes(path));
    }

    public static ExecutableIdentity Identify(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && data[0] == 0x7F && data[1] == (byte)'E' && data[2] == (byte)'L' && data[3] == (byte)'F'
            ? IdentifyElf(data)
            : IdentifyDol(data);

    private static ExecutableIdentity IdentifyDol(ReadOnlySpan<byte> data)
    {
        if (data.Length < DolHeader.Size)
        {
            return NotAProgram;
        }

        var header = DolHeader.Parse(data);
        if (header.EntryPoint is < MemoryStart or >= MemoryEnd)
        {
            return NotAProgram;
        }

        bool hasText = false;
        bool wii = false;
        for (int i = 0; i < DolHeader.TextSectionCount; i++)
        {
            long offset = header.TextOffsets[i];
            long length = header.TextLengths[i];
            if (length == 0)
            {
                continue;
            }

            if (offset < DolHeader.Size || offset + length > data.Length || !InMemory(header.TextAddresses[i], length))
            {
                return NotAProgram;
            }

            hasText = true;
            wii |= HasHid4(data.Slice((int)offset, (int)length));
        }

        for (int i = 0; i < DolHeader.DataSectionCount; i++)
        {
            long length = header.DataLengths[i];
            if (length != 0 && (header.DataOffsets[i] < DolHeader.Size || header.DataOffsets[i] >= data.Length || !InMemory(header.DataAddresses[i], length)))
            {
                return NotAProgram;
            }
        }

        return hasText ? new ExecutableIdentity(ExecutableKind.Dol, wii) : NotAProgram;
    }

    private static ExecutableIdentity IdentifyElf(ReadOnlySpan<byte> data)
    {
        const int HeaderSize = 0x34;
        if (data.Length < HeaderSize || data[4] != 1  || data[5] != 2 )
        {
            return NotAProgram;
        }

        ushort machine = BinaryPrimitives.ReadUInt16BigEndian(data[0x12..]);
        uint phoff = BinaryPrimitives.ReadUInt32BigEndian(data[0x1C..]);
        ushort phentsize = BinaryPrimitives.ReadUInt16BigEndian(data[0x2A..]);
        ushort phnum = BinaryPrimitives.ReadUInt16BigEndian(data[0x2C..]);
        if (machine != 20  || phnum == 0 || phentsize < 0x20 || (long)phoff + ((long)phentsize * phnum) > data.Length)
        {
            return NotAProgram;
        }

        bool hasCode = false;
        bool wii = false;
        for (int i = 0; i < phnum; i++)
        {
            var ph = data.Slice((int)phoff + (i * phentsize), 0x20);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(ph);
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(ph[0x04..]);
            uint fileSize = BinaryPrimitives.ReadUInt32BigEndian(ph[0x10..]);
            uint memSize = BinaryPrimitives.ReadUInt32BigEndian(ph[0x14..]);
            uint flags = BinaryPrimitives.ReadUInt32BigEndian(ph[0x18..]);
            if (fileSize > memSize || (long)offset + fileSize > data.Length)
            {
                return NotAProgram;
            }

            if (type == 1  && (flags & 1) != 0  && fileSize > 0)
            {
                hasCode = true;
                wii |= HasHid4(data.Slice((int)offset, (int)fileSize));
            }
        }

        return hasCode ? new ExecutableIdentity(ExecutableKind.Elf, wii) : NotAProgram;
    }

    private static bool InMemory(uint address, long length) =>
        address >= MemoryStart && address + length <= MemoryEnd;

    private static bool HasHid4(ReadOnlySpan<byte> code)
    {
        for (int i = 0; i + 4 <= code.Length; i += 4)
        {
            if ((BinaryPrimitives.ReadUInt32BigEndian(code[i..]) & Hid4Mask) == Hid4Pattern)
            {
                return true;
            }
        }

        return false;
    }
}
