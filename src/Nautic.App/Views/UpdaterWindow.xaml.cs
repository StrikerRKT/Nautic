using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using Nautic.App.Theme;
using Nautic.Platform.Windows;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Views;

public partial class UpdaterWindow : Window
{
    private readonly UpdaterWindowViewModel viewModel;

    public UpdaterWindow(UpdaterWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        this.viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        FirstFrame.HideUntilRendered(this);

        SourceInitialized += (_, _) =>
        {
            AppTheme.ApplyTitleBar(this);
            SyncCloseButton();
        };

        EventHandler themeChanged = (_, _) => AppTheme.ApplyTitleBar(this);
        AppTheme.Changed += themeChanged;

        PropertyChangedEventHandler vmChanged = (_, e) =>
        {
            if (e.PropertyName is nameof(UpdaterWindowViewModel.IsCriticalSection) or nameof(UpdaterWindowViewModel.State) or "")
            {
                SyncCloseButton();
            }
        };
        viewModel.PropertyChanged += vmChanged;
        viewModel.CloseRequested += OnCloseRequested;

        Closing += (_, e) =>
        {
            if (viewModel.IsCriticalSection)
            {
                e.Cancel = true;
                return;
            }

            if (viewModel.CanCancel)
            {
                viewModel.CancelCommand.Execute(null);
            }
        };

        Closed += (_, _) =>
        {
            AppTheme.Changed -= themeChanged;
            viewModel.PropertyChanged -= vmChanged;
            viewModel.CloseRequested -= OnCloseRequested;
        };
    }

    private void OnCloseRequested(object? sender, EventArgs e)
    {
        if (IsVisible)
        {
            Close();
        }
    }

    private void SyncCloseButton()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        if (handle != 0)
        {
            UpdaterWin32.SetCloseButtonEnabled(handle, !viewModel.IsCriticalSection);
        }
    }
}
