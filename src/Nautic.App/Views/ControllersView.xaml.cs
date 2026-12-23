using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using Nautic.Core.Input;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Views;

public partial class ControllersView : UserControl
{
    private ControllersViewModel? model;

    public ControllersView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (model is not null)
            {
                model.PropertyChanged -= OnModelChanged;
            }

            model = DataContext as ControllersViewModel;
            if (model is not null)
            {
                model.PropertyChanged += OnModelChanged;
            }
        };
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && model?.ActiveCapture is { } capture)
        {
            capture.Close.Execute(null);
            e.Handled = true;
        }
    }

    private void OnComboHover(object sender, RoutedEventArgs e) =>
        Drawing.Outlined = (sender as FrameworkElement)?.Tag as IReadOnlyList<InputControlId>;

    private void OnComboLeave(object sender, RoutedEventArgs e) => Drawing.Outlined = null;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ControllersViewModel.HeldText) && model is { HasHeldText: true }
            && UIElementAutomationPeer.FromElement(HeldLive) is { } peer)
        {
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }
}
