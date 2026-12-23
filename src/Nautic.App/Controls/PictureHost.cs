using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Nautic.App.Controls;

public sealed class PictureHost : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new PicturePeer(this);

    private sealed class PicturePeer(PictureHost owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;

        protected override string GetClassNameCore() => nameof(PictureHost);

        protected override List<AutomationPeer>? GetChildrenCore() => null;
    }
}
