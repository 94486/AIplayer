using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace AIplayer.Controls;

/// <summary>
/// Timeline surface that exposes pointer-cursor hints so cue edges read as trim handles
/// and the track reads as grabbable, matching familiar video-editor affordances.
/// </summary>
public sealed class TimelineCanvasControl : Canvas
{
    public void SetPointerCursor(InputSystemCursorShape shape) =>
        ProtectedCursor = InputSystemCursor.Create(shape);

    // Gives UI automation and screen readers a concrete element for the custom-drawn track.
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}