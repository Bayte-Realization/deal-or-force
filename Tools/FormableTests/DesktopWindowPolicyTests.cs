using System;
using DealOrForce;

internal static class DesktopWindowPolicyTests
{
    [TestSuite("--desktop-window-policy-only", Order = 3191, IncludeInDefaultRun = false,
        Description = "Window launch overrides and capture hosts leave the application window untouched.")]
    public static void Run()
    {
        foreach (var arg in new[] { "-w", "--windowed", "-f", "--fullscreen", "-m", "--maximized", "--screen",
            "--position", "--resolution", "--wid", "--headless", "--embedded", "--always-on-top", "--single-window" })
            Check(DesktopWindowPolicy.LaunchControlsWindow(new[] { "DoF.exe", arg }), arg);
        Check(DesktopWindowPolicy.LaunchControlsWindow(new[] { "--", "--verify-build" }), "export probe");
        Check(DesktopWindowPolicy.LaunchControlsWindow(new[] { "--layout-audit" }, userArgs: true), "layout probe");
        Check(!DesktopWindowPolicy.LaunchControlsWindow(new[] { "DoF.exe", "--rendering-driver", "vulkan", "--", "--safe-map" }),
            "renderer and safe-map launch honour the saved mode");
        Check(!DesktopWindowPolicy.LaunchControlsWindow(new[] { "++", "--screen" }), "user option is not a placement flag");
        Check(!DesktopWindowPolicy.LaunchControlsWindow(Array.Empty<string>()), "ordinary launch");
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Window policy: " + description);
        Console.WriteLine("PASS window policy: " + description);
    }
}
