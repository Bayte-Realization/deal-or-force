using System.Windows.Input;

namespace DealOrForce.Launcher;

// The language list and Ctrl+Tab navigation wrap in both directions. An unhandled
// key must still reach the control, especially Enter and Space on a language row.
internal static class LauncherNavigation
{
    public static int Destination(int current, int count, Key key) => count <= 0 ? -1 : key switch
    {
        Key.Home => 0,
        Key.End => count - 1,
        Key.Up => current <= 0 ? count - 1 : current - 1,
        Key.Down => current + 1 >= count ? 0 : current + 1,
        _ => -1,
    };
}
