namespace Nautic.Dolphin.Input;

public static class ControllerHotkeyCheck
{
    public static IReadOnlyList<string> Read(string userDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userDirectory);
        string path = Path.Combine(userDirectory, "Config", StopHotkeyReader.FileName);
        try
        {
            return File.Exists(path) ? Find(File.ReadAllText(path)) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static IReadOnlyList<string> Find(string iniText)
    {
        ArgumentNullException.ThrowIfNull(iniText);
        var section = StopHotkeyReader.ReadSection(iniText, StopHotkeyReader.Section);
        if (section is null)
        {
            return [];
        }

        bool keyboardDevice = !section.TryGetValue(StopHotkeyReader.DeviceKey, out string? device) || StopHotkeyReader.IsKeyboardDevice(device);
        var found = new List<string>();
        foreach (var (key, value) in section)
        {
            if (key == StopHotkeyReader.DeviceKey || !key.Contains('/', StringComparison.Ordinal) || value.Length == 0)
            {
                continue;
            }

            bool otherDevice = value.Contains(':', StringComparison.Ordinal) && !value.Contains("Keyboard Mouse:", StringComparison.Ordinal);
            if (!keyboardDevice || otherDevice)
            {
                found.Add(key);
            }
        }

        found.Sort(StringComparer.Ordinal);
        return found;
    }
}
