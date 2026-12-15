using System;

namespace DealOrForce;

/// <summary>Window placement requested by a host or test takes priority over a saved preference.</summary>
internal static class DesktopWindowPolicy
{
    internal static bool LaunchControlsWindow(string[] args, bool userArgs = false)
    {
        foreach (var arg in args)
        {
            if (arg is "--" or "++") { userArgs = true; continue; }
            if (arg.StartsWith("--verify-", StringComparison.OrdinalIgnoreCase) ||
                arg is "--layout-audit" or "--touch-audit" or "--ui-census") return true;
            if (!userArgs && arg is ("-f" or "--fullscreen" or "-w" or "--windowed" or
                "-m" or "--maximized" or "--resolution" or "--position" or "--screen" or
                "--wid" or "--embedded" or "--headless" or "--always-on-top" or "--single-window")) return true;
        }
        return false;
    }
}
