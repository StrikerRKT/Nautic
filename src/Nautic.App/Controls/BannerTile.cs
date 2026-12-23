using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Nautic.App.Services;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Controls;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The token source is disposed on Unloaded and on every reload; a WPF element has no Dispose.")]
public sealed class BannerTile : Border
{
    public static readonly DependencyProperty GameProperty =
        DependencyProperty.Register(nameof(Game), typeof(GameItem), typeof(BannerTile), new PropertyMetadata(null, (d, _) => ((BannerTile)d).Reload()));

    private readonly Image image = new() { Width = 96, Height = 32, Stretch = Stretch.None, SnapsToDevicePixels = true };
    private readonly Icon placeholder = new() { Size = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private CancellationTokenSource? loading;

    public BannerTile()
    {
        Width = 96;
        Height = 32;
        CornerRadius = new CornerRadius(2);
        ClipToBounds = true;
        SetResourceReference(BackgroundProperty, "BarBrush");
        placeholder.SetResourceReference(Control.ForegroundProperty, "MutedBrush");
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
        Child = new Grid { Children = { placeholder, image } };
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Cancel();
    }

    public GameItem? Game
    {
        get => (GameItem?)GetValue(GameProperty);
        set => SetValue(GameProperty, value);
    }

    private async void Reload()
    {
        Cancel();
        image.Source = null;
        GameItem? game = Game;
        ShowPlaceholder(game, loaded: false);
        if (game is null || !IsLoaded || BannerImages.Current is not { } banners)
        {
            return;
        }

        var token = (loading = new CancellationTokenSource()).Token;
        ImageSource? source;
        try
        {
            source = await banners.GetAsync(game, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!token.IsCancellationRequested && ReferenceEquals(game, Game))
        {
            image.Source = source;
            ShowPlaceholder(game, loaded: source is not null);
        }
    }

    private void ShowPlaceholder(GameItem? game, bool loaded)
    {
        placeholder.Visibility = loaded ? Visibility.Collapsed : Visibility.Visible;
        placeholder.Data = TryFindResource(game?.IsProgram == true ? "IconApp" : "IconPicture") as Geometry;
        string name = loaded ? string.Empty : TrExtension.Source?.Get(game?.IsProgram == true ? "Library_ProgramNoBanner" : "Library_NoBanner") ?? string.Empty;
        AutomationProperties.SetName(this, name);
        ToolTip = loaded || game is null ? null : name;
    }

    private void Cancel()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }
}
