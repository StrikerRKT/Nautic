namespace Nautic.Core.Dol;

public static class DolFile
{
    public const int SectionAlignment = 32;

    public static long AlignUp(long value) => (value + (SectionAlignment - 1)) & ~(long)(SectionAlignment - 1);

    public static DolHeader Validate(ReadOnlySpan<byte> dol)
    {
        var header = DolHeader.Parse(dol);
        if ((ulong)dol.Length > uint.MaxValue)
        {
            throw new InvalidDolException("DOL is larger than 4 GiB.");
        }

        foreach (var section in header.GetSections())
        {
            if (section.FileOffset < DolHeader.Size)
            {
                throw new InvalidDolException($"Section {section.Name} starts inside the header (offset 0x{section.FileOffset:X}).");
            }

            if (section.FileEnd > (ulong)dol.Length)
            {
                throw new InvalidDolException(
                    $"Section {section.Name} is truncated: ends at 0x{section.FileEnd:X}, file is 0x{dol.Length:X} bytes.");
            }

            if (section.AddressEnd > 0x1_0000_0000UL)
            {
                throw new InvalidDolException($"Section {section.Name} wraps past the 32-bit address space.");
            }
        }

        return header;
    }

    public static byte[] NormalizeAlignment(ReadOnlySpan<byte> dol)
    {
        var header = Validate(dol);
        long length = dol.Length;

        AlignLengths(header.TextOffsets, header.TextLengths, ref length);
        AlignLengths(header.DataOffsets, header.DataLengths, ref length);
        length = AlignUp(length);
        EnsureFits32(length);

        var output = new byte[length];
        dol.CopyTo(output);
        header.WriteTo(output);
        return output;
    }

    public static byte[] AppendDataSection(ReadOnlySpan<byte> dol, uint loadAddress, ReadOnlySpan<byte> payload)
    {
        var header = Validate(dol);
        int slot = header.FindFreeDataSlot();
        if (slot < 0)
        {
            throw new InvalidOperationException("No free DOL data section slot left.");
        }

        long paddedLength = AlignUp(payload.Length);
        long offset = AlignUp(dol.Length);
        long total = offset + paddedLength;
        EnsureFits32(total);
        if ((ulong)loadAddress + (ulong)paddedLength > 0x1_0000_0000UL)
        {
            throw new ArgumentOutOfRangeException(nameof(loadAddress), "Section would wrap past the 32-bit address space.");
        }

        header.DataOffsets[slot] = (uint)offset;
        header.DataAddresses[slot] = loadAddress;
        header.DataLengths[slot] = (uint)paddedLength;

        var output = new byte[total];
        dol.CopyTo(output);
        payload.CopyTo(output.AsSpan((int)offset));
        header.WriteTo(output);
        return output;
    }

    public static IReadOnlyList<SectionOverlap> FindOverlaps(DolHeader header)
    {
        var sections = header.GetSections();
        var overlaps = new List<SectionOverlap>();
        for (int i = 0; i < sections.Count; i++)
        {
            for (int j = i + 1; j < sections.Count; j++)
            {
                ulong start = Math.Max(sections[i].Address, sections[j].Address);
                ulong end = Math.Min(sections[i].AddressEnd, sections[j].AddressEnd);
                if (start < end)
                {
                    overlaps.Add(new SectionOverlap(sections[i], sections[j], start, end));
                }
            }
        }

        return overlaps;
    }

    private static void AlignLengths(uint[] offsets, uint[] lengths, ref long fileLength)
    {
        for (int i = 0; i < lengths.Length; i++)
        {
            if (lengths[i] == 0)
            {
                continue;
            }

            long aligned = AlignUp(lengths[i]);
            fileLength = Math.Max(fileLength, offsets[i] + aligned);
            lengths[i] = checked((uint)aligned);
        }
    }

    private static void EnsureFits32(long length)
    {
        if (length > uint.MaxValue || length > Array.MaxLength)
        {
            throw new InvalidDolException("Resulting DOL would exceed the supported size.");
        }
    }
}
