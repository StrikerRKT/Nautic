using System.Buffers.Binary;

namespace Nautic.Core.Dol;

public sealed class DolHeader
{
    public const int Size = 256;
    public const int TextSectionCount = 7;
    public const int DataSectionCount = 11;

    public uint[] TextOffsets { get; } = new uint[TextSectionCount];
    public uint[] DataOffsets { get; } = new uint[DataSectionCount];
    public uint[] TextAddresses { get; } = new uint[TextSectionCount];
    public uint[] DataAddresses { get; } = new uint[DataSectionCount];
    public uint[] TextLengths { get; } = new uint[TextSectionCount];
    public uint[] DataLengths { get; } = new uint[DataSectionCount];
    public uint BssAddress { get; set; }
    public uint BssLength { get; set; }
    public uint EntryPoint { get; set; }

    public static DolHeader Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < Size)
        {
            throw new InvalidDolException($"DOL is too small ({data.Length} bytes, header needs {Size}).");
        }

        var header = new DolHeader();
        int offset = 0;
        offset = ReadArray(data, offset, header.TextOffsets);
        offset = ReadArray(data, offset, header.DataOffsets);
        offset = ReadArray(data, offset, header.TextAddresses);
        offset = ReadArray(data, offset, header.DataAddresses);
        offset = ReadArray(data, offset, header.TextLengths);
        offset = ReadArray(data, offset, header.DataLengths);
        header.BssAddress = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
        header.BssLength = BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 4)..]);
        header.EntryPoint = BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 8)..]);
        return header;
    }

    public void WriteTo(Span<byte> destination)
    {
        if (destination.Length < Size)
        {
            throw new ArgumentException($"Destination needs at least {Size} bytes.", nameof(destination));
        }

        int offset = 0;
        offset = WriteArray(destination, offset, TextOffsets);
        offset = WriteArray(destination, offset, DataOffsets);
        offset = WriteArray(destination, offset, TextAddresses);
        offset = WriteArray(destination, offset, DataAddresses);
        offset = WriteArray(destination, offset, TextLengths);
        offset = WriteArray(destination, offset, DataLengths);
        BinaryPrimitives.WriteUInt32BigEndian(destination[offset..], BssAddress);
        BinaryPrimitives.WriteUInt32BigEndian(destination[(offset + 4)..], BssLength);
        BinaryPrimitives.WriteUInt32BigEndian(destination[(offset + 8)..], EntryPoint);
        destination[(offset + 12)..Size].Clear();
    }

    public IReadOnlyList<DolSection> GetSections()
    {
        var sections = new List<DolSection>();
        for (int i = 0; i < TextSectionCount; i++)
        {
            if (TextLengths[i] != 0)
            {
                sections.Add(new DolSection(DolSectionKind.Text, i, TextOffsets[i], TextAddresses[i], TextLengths[i]));
            }
        }

        for (int i = 0; i < DataSectionCount; i++)
        {
            if (DataLengths[i] != 0)
            {
                sections.Add(new DolSection(DolSectionKind.Data, i, DataOffsets[i], DataAddresses[i], DataLengths[i]));
            }
        }

        return sections;
    }

    public int FindFreeDataSlot()
    {
        for (int i = 0; i < DataSectionCount; i++)
        {
            if (DataOffsets[i] == 0 && DataLengths[i] == 0)
            {
                return i;
            }
        }

        return -1;
    }

    private static int ReadArray(ReadOnlySpan<byte> data, int offset, uint[] target)
    {
        for (int i = 0; i < target.Length; i++, offset += 4)
        {
            target[i] = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
        }

        return offset;
    }

    private static int WriteArray(Span<byte> data, int offset, uint[] source)
    {
        for (int i = 0; i < source.Length; i++, offset += 4)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data[offset..], source[i]);
        }

        return offset;
    }
}
