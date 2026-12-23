using System.Windows;
using System.Windows.Input;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Views;

public partial class DialogWindow : Window
{
    private const double SetupWidth = 560;

    public DialogWindow(DialogViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        InitializeComponent();
        DataContext = viewModel;
        if (viewModel is SetupDialogViewModel)
        {
            Width = SetupWidth;
        }

        viewModel.CloseRequested += (_, _) => Close();
        FirstFrame.HideUntilRendered(this);
        SourceInitialized += (_, _) =>
        {
            Nautic.App.Theme.AppTheme.ApplyTitleBar(this);
            FitToWorkArea();
        };
        Loaded += (_, _) => FitToWorkArea();

        ContentRendered += (_, _) => MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        DpiChanged += (_, _) => FitToWorkArea();
        SizeChanged += (_, _) => FitToWorkArea();
    }

    private void FitToWorkArea()
    {
        if (WorkArea.Of(this) is not { } work)
        {
            return;
        }

        double top = work.Top;
        double height = work.Height;
        MaxHeight = height;
        if (IsLoaded && Top + ActualHeight > top + height)
        {
            Top = Math.Max(top, top + ((height - ActualHeight) / 2));
        }
    }
}

internal sealed class DialogService : IDialogService
{
    public void Show(DialogViewModel dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        Window? owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
            ?? Application.Current.MainWindow;
        var window = new DialogWindow(dialog);
        if (owner is not null && owner.IsVisible)
        {
            window.Owner = owner;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.ShowInTaskbar = true;
        }

        window.ShowDialog();
    }
}

internal static class FirstFrame
{
    public static void HideUntilRendered(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        void Show(object? sender, EventArgs e) => Nautic.Platform.Windows.DwmCloak.Set(Handle(window), cloaked: false);

        window.SourceInitialized += (_, _) => Nautic.Platform.Windows.DwmCloak.Set(Handle(window), cloaked: true);
        window.ContentRendered += Show;

        window.Closed += Show;
        window.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false)
            {
                Show(window, EventArgs.Empty);
            }
        };
    }

    private static nint Handle(Window window) => new System.Windows.Interop.WindowInteropHelper(window).Handle;
}
