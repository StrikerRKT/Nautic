namespace Nautic.Core.Dol;

public enum DolSectionKind
{
    Text,
    Data,
}

public readonly record struct DolSection(DolSectionKind Kind, int Index, uint FileOffset, uint Address, uint Length)
{
    public ulong AddressEnd => (ulong)Address + Length;

    public ulong FileEnd => (ulong)FileOffset + Length;

    public string Name => (Kind == DolSectionKind.Text ? "T" : "D") + Index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public override string ToString() => $"{Name} addr=0x{Address:X8} len=0x{Length:X} off=0x{FileOffset:X}";
}

public readonly record struct SectionOverlap(DolSection Earlier, DolSection Later, ulong Start, ulong End)
{
    public ulong Bytes => End - Start;

    public override string ToString() =>
        $"{Earlier.Name} x {Later.Name}: [0x{Start:X}, 0x{End:X}) = {Bytes} bytes, {Later.Name} overwrites {Earlier.Name}";
}

public sealed class InvalidDolException : FormatException
{
    public InvalidDolException(string message)
        : base(message)
    {
    }

    public InvalidDolException()
    {
    }

    public InvalidDolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
