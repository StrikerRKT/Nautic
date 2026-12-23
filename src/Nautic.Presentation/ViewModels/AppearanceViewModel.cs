using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nautic.Core.Firmware;
using Nautic.Core.Settings;
using Nautic.Presentation.Localization;
using Nautic.Presentation.Services;

namespace Nautic.Presentation.ViewModels;

public sealed partial class PaletteSwatch : LocalizedObject
{
    public PaletteSwatch(Localizer localizer, CubePalette palette)
        : base(localizer)
    {
        Palette = palette;
        Hex = CubePalettes.Color(palette).ToString();
    }

    public CubePalette Palette { get; }

    public string Hex { get; }

    public string Name => L.Get("Palette_" + Palette);

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public override string ToString() => Name;
}

public sealed partial class MenuColorViewModel : LocalizedObject
{
    private readonly IFileDialogs dialogs;
    private readonly string labelKey;

    public MenuColorViewModel(Localizer localizer, IFileDialogs dialogs, string labelKey, bool palettes)
        : base(localizer)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        this.dialogs = dialogs;
        this.labelKey = labelKey;
        Palettes = palettes ? [.. Enum.GetValues<CubePalette>().Select(p => new PaletteSwatch(localizer, p))] : [];
    }

    public event EventHandler? Changed;

    public string Label => L.Get(labelKey);

    public IReadOnlyList<PaletteSwatch> Palettes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOriginal), nameof(IsCustom), nameof(CustomHex), nameof(CustomName), nameof(FollowsTheme), nameof(SavedPalette), nameof(HasSavedPalette))]
    public partial MenuColor? Value { get; private set; }

    public bool IsOriginal => Value is null;

    public bool IsCustom => Value?.Rgb is not null;

    public string? CustomHex => Value?.Rgb?.ToString();

    public string CustomName => IsCustom ? L.Format("Appearance_CustomColorIs", CustomHex!) : L.Get("Appearance_CustomColor");

    public RgbColor? EffectiveColor { get; private set; }

    public RgbColor? InheritedColor { get; private set; }

    public bool FollowsTheme => InheritedColor is not null && Value is null;

    public bool IsTheme => labelKey == "Appearance_Theme";

    public string FirstChoiceLabel => L.Get(IsTheme ? "Appearance_Original" : "Appearance_Inherit");

    public string FirstChoiceName => IsTheme ? L.Get("Appearance_OriginalName")
        : InheritedColor is { } inherited ? L.Format("Appearance_InheritName", inherited.ToString()) : L.Get("Appearance_InheritOriginal");

    public PaletteSwatch? SavedPalette => Value?.Palette is { } p ? Palettes.FirstOrDefault(s => s.Palette == p) ?? new PaletteSwatch(L, p) { IsSelected = true } : null;

    public bool HasSavedPalette => Value?.Palette is not null;

    public string? FirstChoiceHex => InheritedColor?.ToString();

    public void Set(MenuColor? value) => Value = value;

    internal void ShowEffective(RgbColor? effective, RgbColor? inherited)
    {
        if (EffectiveColor == effective && InheritedColor == inherited)
        {
            return;
        }

        EffectiveColor = effective;
        InheritedColor = inherited;
        OnPropertyChanged(nameof(EffectiveColor));
        OnPropertyChanged(nameof(InheritedColor));
        OnPropertyChanged(nameof(FollowsTheme));
        OnPropertyChanged(nameof(FirstChoiceLabel));
        OnPropertyChanged(nameof(FirstChoiceName));
        OnPropertyChanged(nameof(FirstChoiceHex));
    }

    [RelayCommand]
    private void SelectOriginal() => Value = null;

    [RelayCommand]
    private void SelectPalette(PaletteSwatch? swatch)
    {
        if (swatch is not null)
        {
            Value = MenuColor.FromPalette(swatch.Palette);
        }
    }

    [RelayCommand]
    private void ChooseCustom()
    {
        var initial = Value?.Rgb ?? (Value?.Palette is { } p ? CubePalettes.Color(p) : EffectiveColor ?? RgbColor.FromValue(0x8973CB));
        if (dialogs.ChooseColor(initial) is { } chosen)
        {
            Value = MenuColor.FromRgb(chosen);
        }
    }

    partial void OnValueChanged(MenuColor? value)
    {
        foreach (var swatch in Palettes)
        {
            swatch.IsSelected = value?.Palette == swatch.Palette;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}

public sealed partial class AppearanceViewModel : LocalizedObject
{
    private AppearanceSettings saved = AppearanceSettings.Original;
    private MenuSettings savedMenu = new();
    private bool loading;
    private readonly IFileDialogs files;
    private readonly ICubeLogoStore? logos;

    public AppearanceViewModel(Localizer localizer, IFileDialogs dialogs, ICubeLogoStore? logos = null)
        : base(localizer)
    {
        files = dialogs;
        this.logos = logos;
        Layouts =
        [
            LocalizedOption.Keyed(localizer, MenuGridLayout.SmallBanners, "Layout_Small"),
            LocalizedOption.Keyed(localizer, MenuGridLayout.Banners, "Layout_Large"),
            LocalizedOption.Keyed(localizer, MenuGridLayout.SquareIcons, "Layout_Square"),
        ];
        ScrollSpeeds =
        [
            LocalizedOption.Keyed(localizer, TitleScrollSpeed.Slow, "Appearance_SpeedSlow"),
            LocalizedOption.Keyed(localizer, TitleScrollSpeed.Normal, "Appearance_SpeedNormal"),
            LocalizedOption.Keyed(localizer, TitleScrollSpeed.Fast, "Appearance_SpeedFast"),
        ];
        Theme = new MenuColorViewModel(localizer, dialogs, "Appearance_Theme", palettes: true);
        BootCube = new MenuColorViewModel(localizer, dialogs, "Appearance_BootCube", palettes: false);
        GridCubes = new MenuColorViewModel(localizer, dialogs, "Appearance_GridCubes", palettes: true);
        Panel = new MenuColorViewModel(localizer, dialogs, "Appearance_Panel", palettes: false);
        foreach (var color in new[] { Theme, BootCube, GridCubes, Panel })
        {
            color.Changed += (_, _) => OnAppearanceChanged();
        }

        loading = true;
        SelectedLayout = Layouts[0];
        SelectedScrollSpeed = ScrollSpeeds[1];
        loading = false;
        ShowEffectiveColors();
    }

    public event EventHandler? ChangesChanged;

    public const int MaximumTitleLength = MenuTitleRules.MaximumLength;

    [ObservableProperty]
    public partial string MenuTitle { get; set; } = string.Empty;

    public const string DefaultTitle = MenuTitleRules.FirmwareDefault;

    public string? TitleProblem =>
        MenuTitleRules.FirstUnsupported(MenuTitle) is { } c ? L.Format("Appearance_TitleUnsupported", c)
        : MenuTitleRules.Width(MenuTitle) > MaximumTitleLength ? L.Format("Appearance_TitleTooLong", MaximumTitleLength, MaximumTitleLength / 2)
        : null;

    public IReadOnlyList<LocalizedOption<MenuGridLayout>> Layouts { get; }

    [ObservableProperty]
    public partial LocalizedOption<MenuGridLayout> SelectedLayout { get; set; }

    public MenuColorViewModel Theme { get; }

    public MenuColorViewModel BootCube { get; }

    public MenuColorViewModel GridCubes { get; }

    public MenuColorViewModel Panel { get; }

    [ObservableProperty]
    public partial bool ScrollLongTitles { get; set; } = true;

    public IReadOnlyList<LocalizedOption<TitleScrollSpeed>> ScrollSpeeds { get; }

    [ObservableProperty]
    public partial LocalizedOption<TitleScrollSpeed> SelectedScrollSpeed { get; set; }

    public AppearanceSettings State => new AppearanceSettings
    {
        Title = MenuTitle,
        Layout = SelectedLayout.Value,
        ThemeColor = Theme.Value,
        BootCubeColor = BootCube.Value?.Rgb,
        GridCubeColor = GridCubes.Value,
        PanelColor = Panel.Value?.Rgb,
        ScrollLongTitles = ScrollLongTitles,
        ScrollSpeed = SelectedScrollSpeed.Value,
    }.Normalized();

    public bool HasChanges => State != saved || MenuState != savedMenu;

    public MenuSettings MenuState => savedMenu with { CubeLogo = CubeLogoName,
        CubeLogoText = IsTextLogo ? LogoText : null, CubeLogoColor = IsTextLogo ? LogoColor : null,
    };

    [ObservableProperty]
    public partial CubeLogoMode LogoMode { get; set; }

    [ObservableProperty]
    public partial string LogoText { get; set; } = DefaultLogoText;

    [ObservableProperty]
    public partial RgbColor LogoColor { get; set; } = WhiteLogo;

    public const string DefaultLogoText = "Nautic";

    public static RgbColor WhiteLogo { get; } = RgbColor.FromValue(0xFFFFFF);

    public string? ImageLogoName { get; private set; }

    private string? generatedName;
    private (string Text, RgbColor Color, CubeLogoRender? Render) rendered;

    public string? CubeLogoName => LogoMode switch
    {
        CubeLogoMode.Image => ImageLogoName,
        CubeLogoMode.Text => generatedName,
        _ => null,
    };

    private CubeLogoRender? Rendered
    {
        get
        {
            if (logos is null || LogoMode != CubeLogoMode.Text)
            {
                return null;
            }

            if (rendered.Render is null || rendered.Text != LogoText || rendered.Color != LogoColor)
            {
                rendered = (LogoText, LogoColor, logos.Render(LogoText, LogoColor));
            }

            return rendered.Render;
        }
    }

    public byte[]? CubeLogoPixels => LogoMode switch
    {
        CubeLogoMode.Image when ImageLogoName is { } name => logos?.Read(name),
        CubeLogoMode.Text => SavedTextLogo ?? Rendered?.Pixels,
        _ => null,
    };

    private byte[]? SavedTextLogo => generatedName is { } name && savedMenu.CubeLogoText == LogoText && savedMenu.CubeLogoColor == LogoColor
        ? logos?.Read(name)
        : null;

    public bool CanGenerateLogo => logos?.CanRenderText == true;

    public bool HasCustomLogo => CubeLogoPixels is not null;

    public bool IsOriginalLogo => LogoMode == CubeLogoMode.Original;

    public bool IsTextLogo => LogoMode == CubeLogoMode.Text;

    public bool ShowsOriginalLogo => IsOriginalLogo || IsLogoMissing;

    public bool IsImageLogo => LogoMode == CubeLogoMode.Image;

    public bool HasImageLogo => ImageLogoName is not null;

    public string LogoColorHex => LogoColor.ToString();

    public bool IsLogoMissing => LogoMode == CubeLogoMode.Image && CubeLogoPixels is null;

    public byte[]? OriginalLogoPixels => originalLogo ??= logos?.Render("GAMECUBE", OriginalLogoColor).Pixels;

    private byte[]? originalLogo;

    public static RgbColor OriginalLogoColor { get; } = RgbColor.FromValue(0xD8D8D8);

    public string CubeLogoStatus => LogoMode == CubeLogoMode.Original ? L.Get("Appearance_LogoOriginal")
        : IsLogoMissing ? L.Get("Appearance_LogoMissing") : L.Get("Appearance_LogoCustom");

    public string? LogoTextProblem => LogoMode == CubeLogoMode.Text && SavedTextLogo is not null ? null : Rendered switch
    {
        { Problem: Nautic.Core.Firmware.LogoTextProblem.Empty } => L.Get("Appearance_LogoEmpty"),
        { Problem: Nautic.Core.Firmware.LogoTextProblem.MissingCharacters } r => L.Format("Appearance_LogoUnsupported", r.Missing),
        { Problem: Nautic.Core.Firmware.LogoTextProblem.TooLong } => L.Get("Appearance_LogoTooLong"),
        _ => null,
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLogoProblem))]
    public partial string LogoProblem { get; set; } = string.Empty;

    public bool HasLogoProblem => LogoProblem.Length > 0;

    [RelayCommand]
    private void ImportLogo()
    {
        if (logos is null || files.OpenFile(FileKind.Image, null) is not { } path)
        {
            return;
        }

        var (name, problem) = logos.Import(path);
        LogoProblem = problem switch
        {
            CubeLogoProblem.None => string.Empty,
            CubeLogoProblem.TooLarge => L.Get("Appearance_LogoTooLarge"),
            _ => L.Get("Appearance_LogoUnreadable"),
        };
        if (name is not null)
        {
            ImageLogoName = name;
            LogoMode = CubeLogoMode.Image;
            LogoChanged();
        }
    }

    [RelayCommand]
    private void OriginalLogo()
    {
        LogoProblem = string.Empty;
        LogoMode = CubeLogoMode.Original;
    }

    [RelayCommand]
    private void TextLogo()
    {
        LogoProblem = string.Empty;
        LogoMode = CubeLogoMode.Text;
    }

    [RelayCommand]
    private void ImageLogo()
    {
        if (ImageLogoName is not null)
        {
            LogoMode = CubeLogoMode.Image;
        }
    }

    [RelayCommand]
    private void ChooseLogoColor()
    {
        if (files.ChooseColor(LogoColor) is { } color)
        {
            LogoColor = color;
        }
    }

    partial void OnLogoModeChanged(CubeLogoMode value) => LogoChanged();

    partial void OnLogoTextChanged(string value) => LogoChanged();

    partial void OnLogoColorChanged(RgbColor value) => LogoChanged();

    private void LogoChanged()
    {
        foreach (string name in new[]
        {
            nameof(CubeLogoName), nameof(CubeLogoPixels), nameof(HasCustomLogo), nameof(IsOriginalLogo), nameof(IsTextLogo), nameof(IsImageLogo),
            nameof(HasImageLogo), nameof(LogoColorHex), nameof(IsLogoMissing), nameof(ShowsOriginalLogo), nameof(CubeLogoStatus), nameof(LogoTextProblem),
        })
        {
            OnPropertyChanged(name);
        }

        OnAppearanceChanged();
    }

    public void CommitLogo()
    {
        if (LogoMode != CubeLogoMode.Text || logos is null)
        {
            return;
        }

        if (generatedName is not null && savedMenu.CubeLogoText == LogoText && savedMenu.CubeLogoColor == LogoColor)
        {
            return;
        }

        if (Rendered?.Pixels is not { } pixels)
        {
            throw new InvalidOperationException("The logo text cannot be drawn.");
        }

        generatedName = logos.Save(pixels);
        LogoChanged();
    }

    public void LoadMenu(MenuSettings menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        savedMenu = menu;
        loading = true;
        try
        {
            LogoProblem = string.Empty;
            if (menu.CubeLogo is { } file && menu.CubeLogoText is { } text)
            {
                LogoText = text;
                LogoColor = menu.CubeLogoColor ?? WhiteLogo;
                ImageLogoName = null;
                generatedName = logos?.Read(file) is null ? null : file;
                LogoMode = CubeLogoMode.Text;
            }
            else
            {
                LogoText = DefaultLogoText;
                LogoColor = WhiteLogo;
                ImageLogoName = menu.CubeLogo;
                generatedName = null;
                LogoMode = menu.CubeLogo is null ? CubeLogoMode.Original : CubeLogoMode.Image;
            }
        }
        finally
        {
            loading = false;
        }

        LogoChanged();
    }

    public void MarkMenuSaved(MenuSettings menu)
    {
        ArgumentNullException.ThrowIfNull(menu);
        savedMenu = menu;
        OnAppearanceChanged();
    }

    public bool IsOriginal => State.IsOriginal;

    public MenuPreview Preview => MenuPreview.Of(State);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBootView), nameof(IsMenuView))]
    public partial int ViewIndex { get; set; }

    public bool IsBootView => ViewIndex == 0;

    public bool IsMenuView => ViewIndex == 1;

    public BootPreview Boot => BootPreview.Of(MenuColors.Of(State).BootCube);

    public IReadOnlyList<GameItem> SampleGames
    {
        get;
        set
        {
            field = value ?? [];
            OnPropertyChanged(nameof(Slots));
            OnPropertyChanged(nameof(PreviewGame));
            OnPropertyChanged(nameof(PreviewName));
            OnPropertyChanged(nameof(PreviewDescription));
        }
    } = [];

    public IReadOnlyList<MenuPreviewSlot> Slots => MenuPreviewSlot.Fill(SampleGames, State.Normalized().Layout, MenuFolderOf ?? MenuPreviewSlot.PhysicalTopFolder);

    public Func<GameItem, string?>? MenuFolderOf { get; set; }

    public GameItem? PreviewGame => Slots.FirstOrDefault(s => s.Game is not null)?.Game;

    public string PreviewName => PreviewGame is { } g ? (g.CommercialName is { Length: > 0 } c ? c : g.Title) : L.Get("Appearance_PreviewNoGames");

    public string PreviewDescription => PreviewGame is { } g ? $"{g.GameIdText} · {g.RegionText}" : string.Empty;

    public void Load(AppearanceSettings appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        saved = appearance.Normalized();
        Show(saved);
    }

    public void MarkSaved(AppearanceSettings appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        saved = appearance.Normalized();
        OnAppearanceChanged();
    }

    public Func<string, string, bool>? Confirm { get; set; }

    [RelayCommand]
    private void RestoreOriginal()
    {
        if (State.IsOriginal || Confirm is not { } confirm || confirm(L.Get("Appearance_RestoreQuestion"), "Appearance_RestoreConfirm"))
        {
            Show(AppearanceSettings.Original);
        }
    }

    private void Show(AppearanceSettings a)
    {
        loading = true;
        try
        {
            MenuTitle = a.Title ?? string.Empty;
            SelectedLayout = Layouts.First(o => o.Value == a.Layout);
            Theme.Set(a.ThemeColor);
            BootCube.Set(a.BootCubeColor is { } boot ? MenuColor.FromRgb(boot) : null);
            GridCubes.Set(a.GridCubeColor);
            Panel.Set(a.PanelColor is { } panel ? MenuColor.FromRgb(panel) : null);
            ScrollLongTitles = a.ScrollLongTitles;
            SelectedScrollSpeed = ScrollSpeeds.First(o => o.Value == a.ScrollSpeed);
        }
        finally
        {
            loading = false;
        }

        OnAppearanceChanged();
    }

    private void OnAppearanceChanged()
    {
        if (loading)
        {
            return;
        }

        ShowEffectiveColors();
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(Boot));
        OnPropertyChanged(nameof(Slots));
        OnPropertyChanged(nameof(PreviewGame));
        OnPropertyChanged(nameof(PreviewName));
        OnPropertyChanged(nameof(PreviewDescription));
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(IsOriginal));
        ChangesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowEffectiveColors()
    {
        var state = State;
        var colors = MenuColors.Of(state);
        var inherited = state.ThemeColor is null ? null : MenuColors.Of(state with { BootCubeColor = null, GridCubeColor = null, PanelColor = null });
        static RgbColor Grid(MenuColor? grid) => grid?.Rgb ?? CubePalettes.Color(grid?.Palette ?? CubePalette.Purple);
        Theme.ShowEffective(state.ThemeColor?.Rgb ?? (state.ThemeColor?.Palette is { } p ? CubePalettes.Color(p) : null), inherited: null);
        BootCube.ShowEffective(colors.BootCube, inherited?.BootCube);
        GridCubes.ShowEffective(Grid(colors.GridCubes), inherited is null ? null : Grid(inherited.GridCubes));
        Panel.ShowEffective(colors.Panel ?? RgbColor.FromValue(MenuPreview.StockPanelTop), inherited?.Panel);
    }

    partial void OnMenuTitleChanged(string value)
    {
        OnPropertyChanged(nameof(TitleProblem));
        OnAppearanceChanged();
    }

    partial void OnSelectedLayoutChanged(LocalizedOption<MenuGridLayout> value) => OnAppearanceChanged();

    partial void OnScrollLongTitlesChanged(bool value) => OnAppearanceChanged();

    partial void OnSelectedScrollSpeedChanged(LocalizedOption<TitleScrollSpeed> value) => OnAppearanceChanged();
}

public sealed record BootPreview(string Top, string Left, string Right)
{
    public static RgbColor OriginalCube { get; } = RgbColor.FromValue(0x5A44B0);

    public static BootPreview Of(RgbColor? cube)
    {
        var c = cube ?? OriginalCube;
        return new(Shade(c, 1.25), Shade(c, 1.0), Shade(c, 0.62));
    }

    private static string Shade(RgbColor c, double f) =>
        new RgbColor((byte)Math.Min(255, Math.Round(c.R * f)), (byte)Math.Min(255, Math.Round(c.G * f)), (byte)Math.Min(255, Math.Round(c.B * f))).ToString();
}

public sealed record MenuPreviewSlot(GameItem? Game, string? Folder, bool Selected)
{
    public bool IsEmpty => Game is null && Folder is null;

    public bool IsFolder => Folder is not null;

    public static int Capacity(MenuGridLayout layout) => layout switch
    {
        MenuGridLayout.Banners => 12,
        MenuGridLayout.SquareIcons => 32,
        _ => 16,
    };

    public static string? PhysicalTopFolder(GameItem game) => LibraryViewModel.DirectoryOf(game) is [var top, ..] ? top : null;

    public static IReadOnlyList<MenuPreviewSlot> Fill(IReadOnlyList<GameItem> games, MenuGridLayout layout, Func<GameItem, string?>? folderOf)
    {
        ArgumentNullException.ThrowIfNull(games);
        int capacity = Capacity(layout);
        var slots = new List<MenuPreviewSlot>(capacity);
        var folders = folderOf is null ? null : games.Select(g => (Game: g, Folder: folderOf(g))).ToList();
        if (folders is not null)
        {
            foreach (string folder in folders.Select(p => p.Folder).OfType<string>().Where(n => n.Length > 0)
                         .DistinctBy(Nautic.Core.Text.UnicodeText.Lower, StringComparer.Ordinal)
                         .OrderBy(Nautic.Core.Text.UnicodeText.Lower, Nautic.Core.Text.UnicodeText.CodePointComparer).Take(capacity / 4))
            {
                slots.Add(new(null, folder, false));
            }
        }

        var loose = folders is null ? games : [.. folders.Where(p => string.IsNullOrEmpty(p.Folder)).Select(p => p.Game)];
        foreach (var game in loose.Where(g => !g.IsDuplicate).Take(capacity - slots.Count))
        {
            slots.Add(new(game, null, false));
        }

        int selected = slots.FindIndex(s => s.Game is not null);
        if (selected >= 0)
        {
            slots[selected] = slots[selected] with { Selected = true };
        }

        while (slots.Count < capacity)
        {
            slots.Add(new(null, null, false));
        }

        return slots;
    }
}

public sealed record MenuPreview(string Title, MenuGridLayout Layout, string EmptyCube, string CubeFrame, string PanelTop, string PanelBottom)
{
    public bool SmallBanners => Layout == MenuGridLayout.SmallBanners;

    public bool LargeBanners => Layout == MenuGridLayout.Banners;

    public bool SquareIcons => Layout == MenuGridLayout.SquareIcons;

    internal const int StockPanelTop = 0x6E00B3;
    private const int StockPanelBottom = 0x800057;
    private const byte PanelTopAlpha = 0xC8;
    private const byte PanelBottomAlpha = 0xB4;

    public static MenuPreview Of(AppearanceSettings appearance)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        var a = appearance.Normalized();
        var colors = MenuColors.Of(a);

        RgbColor? tint = colors.GridCubes?.Rgb;
        CubePalette? palette = colors.GridCubes?.Palette;
        RgbColor empty, frame;
        if (tint is { } t)
        {
            (empty, frame) = (Scale(t, CubePalettes.EmptyCubeShare), t);
        }
        else if (palette is { } p)
        {
            (empty, frame) = (CubePalettes.EmptyCube(p), CubePalettes.Color(p));
        }
        else
        {
            (empty, frame) = (CubePalettes.OriginalEmptyCube, CubePalettes.Color(CubePalette.Purple));
        }

        RgbColor? panel = colors.Panel;
        var top = panel ?? RgbColor.FromValue(StockPanelTop);
        var bottom = panel is { } c ? FarEnd(c) : RgbColor.FromValue(StockPanelBottom);

        return new MenuPreview(
            a.Title ?? MenuTitleRules.FirmwareDefault,
            a.Layout,
            empty.ToString(),
            frame.ToString(),
            Argb(PanelTopAlpha, top),
            Argb(PanelBottomAlpha, bottom));
    }

    internal static RgbColor FarEnd(RgbColor color)
    {
        var (h, s, l) = ToHsl(color);
        return FromHsl(h, s, l * 0.20);
    }

    private static RgbColor Scale(RgbColor c, double f) =>
        new((byte)Math.Round(c.R * f), (byte)Math.Round(c.G * f), (byte)Math.Round(c.B * f));

    private static string Argb(byte alpha, RgbColor c) => "#" + alpha.ToString("X2", System.Globalization.CultureInfo.InvariantCulture) + c.ToString()[1..];

    private static (double H, double S, double L) ToHsl(RgbColor c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2, d = max - min;
        if (d == 0)
        {
            return (0, 0, l);
        }

        double s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h = max == r ? ((g - b) / d) + (g < b ? 6 : 0) : max == g ? ((b - r) / d) + 2 : ((r - g) / d) + 4;
        return (h / 6, s, l);
    }

    private static RgbColor FromHsl(double h, double s, double l)
    {
        if (s == 0)
        {
            byte v = (byte)Math.Round(l * 255);
            return new RgbColor(v, v, v);
        }

        double q = l < 0.5 ? l * (1 + s) : l + s - (l * s), p = (2 * l) - q;
        static double Hue(double p, double q, double t)
        {
            t = t < 0 ? t + 1 : t > 1 ? t - 1 : t;
            return t < 1.0 / 6 ? p + ((q - p) * 6 * t) : t < 0.5 ? q : t < 2.0 / 3 ? p + ((q - p) * ((2.0 / 3) - t) * 6) : p;
        }

        return new RgbColor(
            (byte)Math.Round(Hue(p, q, h + (1.0 / 3)) * 255),
            (byte)Math.Round(Hue(p, q, h) * 255),
            (byte)Math.Round(Hue(p, q, h - (1.0 / 3)) * 255));
    }
}

public enum CubeLogoMode
{
    Original,
    Text,
    Image,
}
