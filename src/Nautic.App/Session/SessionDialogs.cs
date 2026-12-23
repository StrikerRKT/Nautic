using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Nautic.App.Views;
using Nautic.Core.Session;
using Nautic.Platform.Windows;
using Nautic.Presentation.Localization;
using Nautic.Presentation.ViewModels;

namespace Nautic.App.Session;

internal sealed class SessionDialogs(Localizer localizer, Func<bool> userIsElsewhere)
{
    private static readonly TimeSpan KeyGuard = TimeSpan.FromSeconds(1);

    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private DialogWindow? open;
    private nint waitQuestion;

    public bool WaitQuestionInFront => Volatile.Read(ref waitQuestion) is var window and not 0 && Win32Windows.Foreground() == window;

    public bool UserIsElsewhere() => dispatcher.Invoke(userIsElsewhere);

    public Task<bool> AskStopAsync(StopQuestion question, bool wantedByUser, CancellationToken cancellationToken) => question switch
    {
        StopQuestion.Game => AskAsync(
            new MessageDialogViewModel(localizer, MessageKind.Warning, localizer["Session_StopGameQuestion"], "Footer_StopSession", "Dialog_Cancel", defaultYes: false, choice: true),
            mayWait: false, wantedByUser, cancellationToken),
        _ => AskAsync(
            new MessageDialogViewModel(localizer, MessageKind.Question, localizer[question == StopQuestion.SlowMenu ? "Session_SlowMenu" : "Session_SlowDolphin"], "Footer_StopSession", "Session_KeepWaiting", defaultYes: false),
            mayWait: true, wantedByUser, cancellationToken),
    };

    public bool BringForward() => dispatcher.Invoke(() =>
    {
        if (open is null)
        {
            return false;
        }

        WindowFocus.BringForward(open);
        return true;
    });

    private Task<bool> AskAsync(MessageDialogViewModel question, bool mayWait, bool wantedByUser, CancellationToken cancellationToken)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        dispatcher.BeginInvoke(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                answer.TrySetResult(false);
                return;
            }

            bool behind = !wantedByUser && userIsElsewhere();
            var window = new DialogWindow(question)
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ShowInTaskbar = true,
                ShowActivated = !behind,
                WindowState = behind ? WindowState.Minimized : WindowState.Normal,
            };
            IgnoreAccidentalKeys(window);
            CancellationTokenRegistration withdrawn = cancellationToken.Register(() => dispatcher.BeginInvoke(window.Close));
            window.Closed += (_, _) =>
            {
                withdrawn.Dispose();
                open = null;
                Volatile.Write(ref waitQuestion, 0);
                answer.TrySetResult(question.Confirmed);
            };
            open = window;
            window.Show();
            if (mayWait)
            {
                Volatile.Write(ref waitQuestion, new WindowInteropHelper(window).Handle);
            }

            if (behind)
            {
                WindowFocus.ShowBehind(window);
                return;
            }

            window.Topmost = true;
            window.Topmost = false;
            WindowFocus.BringForward(window);
        });
        return answer.Task;
    }

    private static void IgnoreAccidentalKeys(DialogWindow window)
    {
        var shown = new Stopwatch();
        window.ContentRendered += (_, _) => shown.Start();
        window.PreviewKeyDown += (_, e) =>
            e.Handled |= e.Key is Key.Enter or Key.Escape or Key.Space && (e.IsRepeat || shown.Elapsed < KeyGuard);
    }
}
