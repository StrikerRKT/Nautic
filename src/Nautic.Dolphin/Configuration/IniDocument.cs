using System.Text;

namespace Nautic.Dolphin.Configuration;

public sealed class IniDocument
{
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private readonly List<string> _lines;
    private readonly string _newLine;
    private readonly bool _bom;
    private readonly bool _finalNewLine;

    private IniDocument(List<string> lines, string newLine, bool bom, bool finalNewLine)
    {
        _lines = lines;
        _newLine = newLine;
        _bom = bom;
        _finalNewLine = finalNewLine;
    }

    public static IniDocument Empty() => new([], "\n", bom: false, finalNewLine: true);

    public static IniDocument Parse(ReadOnlySpan<byte> bytes)
    {
        bool bom = bytes.StartsWith(Utf8Bom);
        string text = new UTF8Encoding(false, throwOnInvalidBytes: false).GetString(bom ? bytes[3..] : bytes);
        string newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        bool finalNewLine = text.Length == 0 || text.EndsWith('\n');
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        if (finalNewLine && lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return new IniDocument(lines, newLine, bom, finalNewLine);
    }

    public byte[] ToBytes()
    {
        string text = string.Join(_newLine, _lines) + (_finalNewLine && _lines.Count > 0 ? _newLine : string.Empty);
        byte[] body = new UTF8Encoding(false).GetBytes(text);
        return _bom ? [.. Utf8Bom, .. body] : body;
    }

    public string? Get(string section, string key)
    {
        int index = FindKey(section, key);
        return index < 0 ? null : SplitKeyValue(_lines[index])!.Value.Value;
    }

    public void Set(string section, string key, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(section);
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        int index = FindKey(section, key);
        if (index >= 0)
        {
            string existingKey = SplitKeyValue(_lines[index])!.Value.Key;
            _lines[index] = $"{existingKey} = {value}";
            return;
        }

        var (start, end) = FindSection(section);
        if (start < 0)
        {
            _lines.Add($"[{section}]");
            _lines.Add($"{key} = {value}");
            return;
        }

        int insert = end;
        while (insert > start + 1 && _lines[insert - 1].Trim().Length == 0)
        {
            insert--;
        }

        _lines.Insert(insert, $"{key} = {value}");
    }

    private int FindKey(string section, string key)
    {
        var (start, end) = FindSection(section);
        for (int i = start + 1; start >= 0 && i < end; i++)
        {
            if (SplitKeyValue(_lines[i]) is { } pair && string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private (int Start, int End) FindSection(string section)
    {
        int start = -1;
        for (int i = 0; i < _lines.Count; i++)
        {
            if (SectionName(_lines[i]) is { } name)
            {
                if (start >= 0)
                {
                    return (start, i);
                }

                if (string.Equals(name, section, StringComparison.OrdinalIgnoreCase))
                {
                    start = i;
                }
            }
        }

        return (start, _lines.Count);
    }

    private static string? SectionName(string line)
    {
        string trimmed = line.TrimStart();
        if (!trimmed.StartsWith('['))
        {
            return null;
        }

        int close = trimmed.IndexOf(']', StringComparison.Ordinal);
        return close > 0 ? trimmed[1..close] : null;
    }

    private static (string Key, string Value)? SplitKeyValue(string line)
    {
        string trimmed = line.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] is '#' or '[' or '$' or '+' or '*')
        {
            return null;
        }

        int equals = line.IndexOf('=', StringComparison.Ordinal);
        if (equals < 0)
        {
            return null;
        }

        string value = line[(equals + 1)..].Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1];
        }

        return (line[..equals].Trim(), value);
    }
}
