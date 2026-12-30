// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace DealOrForce.Launcher;

internal static class DirectWatch
{
    // Returning true is an explicit request to open the existing launcher.
    internal static bool Run(string[] args)
    {
        if (!GameWatch.TryParse(args, out var request)) return false;
        if (request.Wait() is not { Unexpected: true } exit) return false;
        L.Use(request.Language);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var session = LaunchSession.WatcherProfile();
        var decision = CrashWindow.Ask(exit, session, owner: null, allowRetry: session != null);
        if (decision == CrashAction.SafeMap && session != null) decision = Retry(session);
        if (decision == CrashAction.Launcher) return true;
        app.Shutdown();
        return false;
    }

    private static CrashAction Retry(LaunchSession session)
    {
        try
        {
            var catalog = new LauncherCatalog(session.Root, session.Profile);
            if (catalog.IsProject || !File.Exists(Path.Combine(session.Root, GameWatch.Image))) return CrashAction.Launcher;
            var info = catalog.LaunchInfo(null, GameWatch.SafeOnce(new StartOptions()));
            session.Configure(info);
            GameWatch.Mark(info);
            using var game = Process.Start(info);
            if (game is null) return CrashAction.Launcher;
            game.WaitForExit();
            if (game.ExitCode == 0) return CrashAction.Close;
            var next = new GameExit(game.Id, game.StartTime.ToUniversalTime(), game.ExitTime.ToUniversalTime(), game.ExitCode);
            return CrashWindow.Ask(next, session, owner: null, allowRetry: false);
        }
        catch (Exception)
        {
            MessageBox.Show(L.T("Could not start the game process."), "Deal or Force");
            return CrashAction.Launcher;
        }
    }
}
