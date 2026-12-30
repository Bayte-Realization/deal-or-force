// SPDX-License-Identifier: GPL-3.0-only
using Godot;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace DealOrForce.Platform;

/// <summary>A direct Windows start has no surviving parent to show the crash notice.</summary>
internal static class GameExitWatcher
{
    private static int _started;
    internal static bool Attached { get; private set; }

    private static bool DirectRelease() =>
        OperatingSystem.IsWindows() && !OS.HasFeature("editor") && DisplayServer.GetName() != "headless";

    internal static void Attach(string language)
    {
        if (!DirectRelease()) return;
        if (OS.GetEnvironment("DOF_CRASH_WATCHER") == "launcher" ||
            OS.GetEnvironment("DOF_VERIFICATION_DOCUMENTS").Length > 0) return;
        if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--verify-build") >= 0) return;
        if (Interlocked.Exchange(ref _started, 1) != 0) return;

        try
        {
            Start(language);
        }
        catch (Exception error)
        {
            // Diagnostics must never prevent a launch.
            BootCrashDiagnostics.Step("exit_watcher_unavailable", error.GetType().Name);
        }
    }

    private static void Start(string language)
    {
        var folder = Path.GetDirectoryName(System.Environment.ProcessPath);
        if (string.IsNullOrEmpty(folder)) return;
        var app = Path.Combine(folder, "Deal or Force Launcher.exe");
        if (!File.Exists(app)) return;
        using var current = Process.GetCurrentProcess();
        using var watcher = Process.Start(new ProcessStartInfo(app)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList =
            {
                "--watch-game", current.Id.ToString(CultureInfo.InvariantCulture),
                "--start-ticks", current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                "--language", language
            }
        });
        Attached = watcher != null;
    }
}
