using System.Collections.Frozen;

namespace Nautic.Dolphin.Input;

public sealed record StopHotkey(int ScanCode, string KeyName, string Source);

public static class StopHotkeyReader
{
    public const string FileName = "Hotkeys.ini";
    public const string Section = "Hotkeys";
    public const string StopKey = "General/Stop";
    public const string DeviceKey = "Device";

    public const string DefaultKeyName = "ESCAPE";

    private static readonly FrozenDictionary<string, int> Keys = BuildKeys();

    public static StopHotkey? Read(string userDirectory, out string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDirectory);
        string path = Path.Combine(userDirectory, "Config", FileName);
        string? text;
        try
        {
            text = File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException e)
        {
            reason = $"{FileName} unreadable ({e.GetType().Name})";
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            reason = $"{FileName} unreadable (access denied)";
            return null;
        }

        return Parse(text, out reason);
    }

    public static StopHotkey? Parse(string? iniText, out string reason)
    {
        if (iniText is null)
        {
            reason = string.Empty;
            return new StopHotkey(Keys[DefaultKeyName], DefaultKeyName, "Dolphin default");
        }

        var section = ReadSection(iniText, Section);
        if (section is null)
        {
            reason = $"no [{Section}] section";
            return null;
        }

        if (!section.TryGetValue(DeviceKey, out string? device) || !IsKeyboardDevice(device))
        {
            reason = "hotkey device is not the keyboard";
            return null;
        }

        if (!section.TryGetValue(StopKey, out string? expression) || expression.Length == 0)
        {
            reason = "Stop is not bound";
            return null;
        }

        string name = expression.Length > 2 && expression[0] == '`' && expression[^1] == '`' ? expression[1..^1] : expression;
        if (!Keys.TryGetValue(name, out int scanCode))
        {
            reason = "Stop is not a single plain key";
            return null;
        }

        reason = string.Empty;
        return new StopHotkey(scanCode, name, FileName);
    }

    internal static bool IsKeyboardDevice(string device)
    {
        string[] parts = device.Split('/');
        return parts.Length == 3 && parts[0] == "DInput" && int.TryParse(parts[1], out _) && parts[2] == "Keyboard Mouse";
    }

    internal static Dictionary<string, string>? ReadSection(string text, string name)
    {
        Dictionary<string, string>? found = null;
        bool inside = false;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inside = line[1..^1].Trim() == name;
                if (inside)
                {
                    found ??= new Dictionary<string, string>(StringComparer.Ordinal);
                }

                continue;
            }

            int equals = line.IndexOf('=', StringComparison.Ordinal);
            if (inside && equals > 0)
            {
                found![line[..equals].Trim()] = line[(equals + 1)..].Trim();
            }
        }

        return found;
    }

    private static FrozenDictionary<string, int> BuildKeys()
    {
        var keys = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ESCAPE"] = 0x01, ["MINUS"] = 0x0C, ["EQUALS"] = 0x0D, ["BACK"] = 0x0E, ["TAB"] = 0x0F,
            ["LBRACKET"] = 0x1A, ["RBRACKET"] = 0x1B, ["RETURN"] = 0x1C, ["SEMICOLON"] = 0x27,
            ["APOSTROPHE"] = 0x28, ["GRAVE"] = 0x29, ["BACKSLASH"] = 0x2B, ["COMMA"] = 0x33,
            ["PERIOD"] = 0x34, ["SLASH"] = 0x35, ["MULTIPLY"] = 0x37, ["SPACE"] = 0x39,
            ["SUBTRACT"] = 0x4A, ["ADD"] = 0x4E, ["DECIMAL"] = 0x53, ["F11"] = 0x57, ["F12"] = 0x58,
            ["NUMPADENTER"] = 0x9C, ["DIVIDE"] = 0xB5, ["HOME"] = 0xC7, ["UP"] = 0xC8, ["PRIOR"] = 0xC9,
            ["LEFT"] = 0xCB, ["RIGHT"] = 0xCD, ["END"] = 0xCF, ["DOWN"] = 0xD0, ["NEXT"] = 0xD1,
            ["INSERT"] = 0xD2, ["DELETE"] = 0xD3,
            ["NUMPAD7"] = 0x47, ["NUMPAD8"] = 0x48, ["NUMPAD9"] = 0x49, ["NUMPAD4"] = 0x4B, ["NUMPAD5"] = 0x4C,
            ["NUMPAD6"] = 0x4D, ["NUMPAD1"] = 0x4F, ["NUMPAD2"] = 0x50, ["NUMPAD3"] = 0x51, ["NUMPAD0"] = 0x52,
        };
        for (int i = 1; i <= 9; i++)
        {
            keys[i.ToString(System.Globalization.CultureInfo.InvariantCulture)] = 0x01 + i;
        }

        keys["0"] = 0x0B;
        for (int i = 0; i < 10; i++)
        {
            keys[$"F{i + 1}"] = 0x3B + i;
        }

        AddRow(keys, "QWERTYUIOP", 0x10);
        AddRow(keys, "ASDFGHJKL", 0x1E);
        AddRow(keys, "ZXCVBNM", 0x2C);
        return keys.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static void AddRow(Dictionary<string, int> keys, string row, int first)
    {
        for (int i = 0; i < row.Length; i++)
        {
            keys[row[i].ToString()] = first + i;
        }
    }
}
