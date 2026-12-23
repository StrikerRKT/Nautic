using Nautic.Core.Session;

namespace Nautic.Presentation.Localization;

public static class SessionMessages
{
    public static string ReasonKey(SessionFailureKind kind) => kind switch
    {
        SessionFailureKind.Validation => "Session_Failed_Validation",
        SessionFailureKind.NoGames => "Session_Failed_NoGames",
        SessionFailureKind.Preparation => "Session_Failed_Preparation",
        SessionFailureKind.MenuStart => "Session_Failed_MenuStart",
        SessionFailureKind.MenuLink => "Session_Failed_MenuLink",
        SessionFailureKind.Game => "Session_Failed_Game",
        SessionFailureKind.OtherDolphinOpen => "Notice_CloseDolphin",
        SessionFailureKind.DolphinClosed => "Session_Failed_DolphinClosed",
        _ => "Session_Failed_Unexpected",
    };

    public static string Failure(Localizer localizer, SessionFailureKind kind)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        return localizer.Format("Notice_SessionFailed", localizer.Get(ReasonKey(kind)));
    }
}
