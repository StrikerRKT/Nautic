using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Views;

public partial class SettingsWindow : Window
{
    private static readonly TimeSpan NoticeDuration = TimeSpan.FromSeconds(3.5);

    private void ShowTab()
    {
        if (Tabs.SelectedItem is not TabItem { Content: null } tab || DataContext is not MainViewModel model)
        {
            return;
        }

        tab.Content = Tabs.Items.IndexOf(tab) switch
        {
            0 => new GeneralView { DataContext = model.General },
            1 => new LibraryView { DataContext = model.Library },
            2 => new ControllersView { DataContext = model.Controllers },
            _ => new AppearanceView { DataContext = model.Appearance },
        };
    }

    private void OnTabSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Tabs))
        {
            ShowTab();
        }
    }
    private readonly DispatcherTimer noticeTimer;
    private readonly Size designSize;
    private readonly Func<bool> userIsElsewhere;
    private bool minimizedForSession;
    private bool followingSession;

    public SettingsWindow(MainViewModel viewModel, Func<bool> userIsElsewhere)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(userIsElsewhere);
        this.userIsElsewhere = userIsElsewhere;
        InitializeComponent();
        designSize = new Size(Width, Height);
        DataContext = viewModel;
        ShowTab();
        noticeTimer = new DispatcherTimer { Interval = NoticeDuration };
        noticeTimer.Tick += (_, _) =>
        {
            noticeTimer.Stop();
            Toast.Visibility = Visibility.Collapsed;
        };
        viewModel.Notices.PropertyChanged += OnNotice;
        FirstFrame.HideUntilRendered(this);
        SourceInitialized += (_, _) =>
        {
            Nautic.App.Theme.AppTheme.ApplyTitleBar(this);
            FitToWorkArea();
        };
        Loaded += (_, _) => KeepOnScreen();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
            }
        };
        DpiChanged += (_, _) => FitToWorkArea();
        LocationChanged += (_, _) =>
        {
            if (WorkArea.Of(this) != fittedWorkArea)
            {
                FitToWorkArea();
            }
        };
        Closing += (_, e) => e.Cancel = !viewModel.ConfirmClose();

        Activated += (_, _) => viewModel.OnActivated();
        viewModel.CloseRequested += (_, _) => Close();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.MinimizeForSession))
            {
                FollowSession(viewModel.MinimizeForSession);
            }
        };
    }

    private Rect? fittedWorkArea;

    private void FitToWorkArea()
    {
        if (WorkArea.Of(this) is not { } work)
        {
            return;
        }

        fittedWorkArea = work;
        Width = Math.Min(designSize.Width, work.Width);
        Height = Math.Min(designSize.Height, work.Height);
    }

    private void KeepOnScreen()
    {
        if (WindowState != WindowState.Normal || WorkArea.Of(this) is not { } work)
        {
            return;
        }

        Left = Math.Max(work.Left, Math.Min(Left, work.Right - ActualWidth));
        Top = Math.Max(work.Top, Math.Min(Top, work.Bottom - ActualHeight));
    }

    private void FollowSession(bool minimize)
    {
        if (minimize == followingSession)
        {
            return;
        }

        followingSession = minimize;
        if (minimize)
        {
            if (WindowState != WindowState.Minimized)
            {
                minimizedForSession = true;
                WindowState = WindowState.Minimized;
            }

            return;
        }

        if (!minimizedForSession)
        {
            return;
        }

        minimizedForSession = false;
        if (userIsElsewhere())
        {
            WindowFocus.ShowBehind(this);
        }
        else
        {
            WindowFocus.BringForward(this);
        }
    }

    private void OnNotice(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Notices.Sequence))
        {
            return;
        }

        Toast.Visibility = Visibility.Visible;
        noticeTimer.Stop();
        noticeTimer.Start();
    }
}
