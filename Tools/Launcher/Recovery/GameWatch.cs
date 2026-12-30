// SPDX-License-Identifier: GPL-3.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace DealOrForce.Launcher;

// Bind a watcher to one process instance. Its caller supplies no file names,
// launch arguments, profile path, or command to execute after the wait.
internal readonly record struct GameWatch(int Pid, long StartTicks, string Language)
{
    internal const string Marker = "DOF_CRASH_WATCHER";
    internal const string Image = "Deal or Force.exe";

    internal static bool TryParse(string[] args, out GameWatch watch)
    {
        watch = default;
        if (args is not ["--watch-game", var id, "--start-ticks", var start, "--language", var locale]) return false;
        if (!int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0) return false;
        if (!long.TryParse(start, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || ticks <= 0) return false;
        if (!ValidLocale(locale)) return false;
        watch = new(pid, ticks, locale);
        return true;
    }

    private static bool ValidLocale(string id) =>
        id.Length is > 0 and <= 64 && id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-');

    private static string Canonical(FileInfo file)
    {
        var path = file.FullName;
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path[4..];
        return Path.GetFullPath(path);
    }

    internal bool Accepts(DirectoryInfo install, FileInfo image, DateTime startUtc) =>
        startUtc.Ticks == StartTicks &&
        string.Equals(Canonical(new FileInfo(Path.Combine(install.FullName, Image))), Canonical(image), StringComparison.OrdinalIgnoreCase);

    // This wait runs only in the second, windowless executable. Do not touch
    // preferences or construct WPF on the ordinary direct-launch exit path.
    internal GameExit? Wait()
    {
        try
        {
            using var game = Process.GetProcessById(Pid);
            // Hold the original Windows handle across exit. A PID-only lookup
            // can no longer read the exit time and code after WaitForExit.
            _ = game.SafeHandle;
            var started = game.StartTime.ToUniversalTime();
            if (game.MainModule?.FileName is not { Length: > 0 } path) return null;
            if (!Accepts(new DirectoryInfo(AppContext.BaseDirectory), new FileInfo(path), started)) return null;
            game.WaitForExit();
            return new GameExit(Pid, started, game.ExitTime.ToUniversalTime(), game.ExitCode);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Exited before attach, PID recycled, or the image is inaccessible.
            return null;
        }
    }

    internal static StartOptions SafeOnce(StartOptions previous) => new() { Renderer = previous.Renderer, SafeMap = true };

    internal static void Mark(ProcessStartInfo info) => info.Environment[Marker] = "launcher";
}
