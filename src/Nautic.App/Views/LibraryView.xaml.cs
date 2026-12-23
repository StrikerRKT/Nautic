using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Views;

public partial class LibraryView : UserControl
{
    public LibraryView()
    {
        InitializeComponent();
        TitleColumn.SortDirection = System.ComponentModel.ListSortDirection.Ascending;
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is LibraryViewModel old)
            {
                old.PropertyChanged -= OnLibraryChanged;
            }

            if (e.NewValue is LibraryViewModel library)
            {
                library.PropertyChanged += OnLibraryChanged;
                FolderColumn.Visibility = library.ShowFolderColumn ? Visibility.Visible : Visibility.Collapsed;
            }
        };
        FolderList.SelectionChanged += (_, _) =>
        {
            if (FolderList.SelectedItem is { } item)
            {
                FolderList.ScrollIntoView(item);
            }
        };
    }

    private LibraryViewModel? Library => DataContext as LibraryViewModel;

    private void OnLibraryChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.ShowFolderColumn) && Library is { } library)
        {
            FolderColumn.Visibility = library.ShowFolderColumn ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnFolderPopupOpened(object? sender, EventArgs e) => FolderSearchBox.Focus();

    private void OnFolderPopupClosed(object? sender, EventArgs e)
    {
        if (Library is not { } library)
        {
            return;
        }

        foreach (FolderNode node in library.FolderNodes.Where(n => n.IsEditing).ToList())
        {
            library.CommitRename(node, accept: true);
        }

        if (library.PickerMode == FolderPickerMode.View)
        {
            FolderButton.Focus();
        }
        else
        {
            Games.Focus();
        }
    }

    private void OnFolderKey(object sender, KeyEventArgs e)
    {
        if (Library is not { } library || (e.OriginalSource is TextBox box && box != FolderSearchBox))
        {
            return;
        }

        bool inSearch = e.OriginalSource == FolderSearchBox;
        switch (e.Key)
        {
            case Key.Down when inSearch:
                library.MoveHighlight(1);
                break;
            case Key.Up when inSearch:
                library.MoveHighlight(-1);
                break;
            case Key.Right when !inSearch || FolderSearchBox.Text.Length == 0:
                library.ExpandHighlighted(open: true);
                FocusHighlighted(inSearch);
                break;
            case Key.Left when !inSearch || FolderSearchBox.Text.Length == 0:
                library.ExpandHighlighted(open: false);
                FocusHighlighted(inSearch);
                break;
            case Key.Enter:
                library.ChooseFolderCommand.Execute(library.HighlightedFolder);
                break;
            case Key.F2:
                library.RenameFolderCommand.Execute(library.HighlightedFolder);
                break;
            case Key.Delete when !inSearch:
                library.DeleteFolderCommand.Execute(library.HighlightedFolder);
                FocusHighlighted(inSearch);
                break;
            case Key.Escape:
                library.CloseFolderPickerCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void FocusHighlighted(bool inSearch)
    {
        if (inSearch || FolderList.SelectedItem is not { } item)
        {
            return;
        }

        FolderList.UpdateLayout();
        (FolderList.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
    }

    private void OnFolderRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FolderNode node } && Library is { } library)
        {
            library.ChooseFolderCommand.Execute(node);
        }
    }

    private void OnFolderExpand(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FolderNode node } && Library is { } library)
        {
            library.HighlightedFolder = node;
            library.ToggleFolderCommand.Execute(node);
        }
    }

    private void OnEditorShown(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox { IsVisible: true } editor)
        {
            editor.Dispatcher.BeginInvoke(() =>
            {
                editor.Focus();
                editor.SelectAll();
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void OnEditorKey(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: FolderNode node } || Library is not { } library || e.Key is not (Key.Enter or Key.Escape))
        {
            return;
        }

        library.CommitRename(node, accept: e.Key == Key.Enter);
        e.Handled = true;
        FolderSearchBox.Focus();
    }

    private void OnEditorLeft(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: FolderNode { IsEditing: true } node } && Library is { } library)
        {
            library.CommitRename(node, accept: true);
        }
    }

    private void OnGamesSelected(object sender, SelectionChangedEventArgs e)
    {
        if (Library is { } library)
        {
            library.SelectedGames = [.. Games.SelectedItems.OfType<GameItem>()];
        }
    }

    private void OnGamesRightButton(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<DataGridRow>(source) is { IsSelected: false } row)
        {
            Games.SelectedItem = row.Item;
        }
    }

    private void OnGamesMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<DataGridColumnHeader>(source) is not null
            && Games.Resources["HeaderMenu"] is ContextMenu menu)
        {
            e.Handled = true;
            menu.DataContext = DataContext;
            menu.PlacementTarget = Games;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }
    }

    private static T? FindAncestor<T>(DependencyObject? node)
        where T : DependencyObject
    {
        while (node is not null and not T)
        {
            node = node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }

        return node as T;
    }

    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not Nautic.Presentation.ViewModels.LibraryViewModel library
            || !Enum.TryParse(e.Column.SortMemberPath, out Nautic.Presentation.ViewModels.LibraryColumn column))
        {
            return;
        }

        library.SortByCommand.Execute(column);
        foreach (DataGridColumn other in Games.Columns)
        {
            other.SortDirection = null;
        }

        e.Column.SortDirection = library.SortDescending ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
    }

    private void OnGamesFocused(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus != Games)
        {
            return;
        }

        if (e.OldFocus is DependencyObject old && Games.IsAncestorOf(old))
        {
            Games.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
            return;
        }

        object? game = Games.SelectedItem ?? (Games.Items.Count > 0 ? Games.Items[0] : null);
        if (game is null)
        {
            return;
        }

        Games.ScrollIntoView(game, TitleColumn);
        Games.UpdateLayout();
        if (TitleColumn.GetCellContent(game)?.Parent is DataGridCell cell)
        {
            Games.CurrentCell = new DataGridCellInfo(game, TitleColumn);
            cell.Focus();
        }
    }
}
