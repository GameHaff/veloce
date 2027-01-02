using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Veloce.App.Controls;

/// <summary>
/// A Border wrapper that exposes a Group AutomationPeer so UI Automation tools can locate it by AutomationId.
/// </summary>
public sealed class AccessibleBorder : Border
{
    protected override AutomationPeer OnCreateAutomationPeer() => new AccessibleBorderAutomationPeer(this);

    private sealed class AccessibleBorderAutomationPeer(AccessibleBorder owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Group;
        protected override bool IsControlElementCore() => true;
        protected override bool IsContentElementCore() => true;
    }
}
