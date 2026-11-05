using System.Windows.Input;

namespace Veloce.App.Controls
{
    /// <summary>
    /// Arrow-key focus movement for the sidebar. The sidebar sits in a ScrollViewer, which consumes
    /// Up/Down for scrolling, so WPF's own directional navigation never moved focus between items.
    /// Arrows only move focus; Space/Enter activates the focused item as before.
    /// </summary>
    public static class NavKeyboard
    {
        /// <summary>Index to focus for <paramref name="key"/>, or null when the key is not handled.</summary>
        public static int? TargetIndex(int current, int count, Key key)
        {
            if (count <= 0 || current < 0 || current >= count) return null;
            return key switch
            {
                Key.Down => (current + 1) % count,
                Key.Up => (current - 1 + count) % count,
                Key.Home => 0,
                Key.End => count - 1,
                _ => null
            };
        }

        /// <summary>
        /// True for Enter: RadioButtons switch on Space natively but ignore Enter, so the sidebar
        /// selects the focused item itself.
        /// </summary>
        public static bool IsActivationKey(Key key) => key == Key.Enter;
    }
}
