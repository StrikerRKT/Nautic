namespace Nautic.Core.Library;

public enum MenuFormat : byte
{
    Unknown = 0,
    Iso = 1,
    Gcm = 2,
    Rvz = 3,
    Gcz = 4,
    Ciso = 5,
    Wia = 6,
    Bin = 7,
    Dol = 8,
    Elf = 9,
    App = 10,
    Dir = 11,
}

public static class MenuFormats
{
    public static MenuFormat FromName(string? name) => name?.Trim().ToUpperInvariant() switch
    {
        "ISO" => MenuFormat.Iso,
        "GCM" => MenuFormat.Gcm,
        "RVZ" => MenuFormat.Rvz,
        "GCZ" => MenuFormat.Gcz,
        "CISO" => MenuFormat.Ciso,
        "WIA" => MenuFormat.Wia,
        "BIN" => MenuFormat.Bin,
        "DOL" => MenuFormat.Dol,
        "ELF" => MenuFormat.Elf,
        "APP" => MenuFormat.App,
        "DIR" => MenuFormat.Dir,
        _ => MenuFormat.Unknown,
    };
}
