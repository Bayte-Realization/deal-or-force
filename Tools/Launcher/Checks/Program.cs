// SPDX-License-Identifier: GPL-3.0-only
using System.Diagnostics;
using System.Text.Json;
using DealOrForce.Launcher;

internal static class CrashChecks
{
    private static readonly DateTime Start = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
    private static readonly GameExit Exit = new(17, Start, Start.AddMinutes(2), unchecked((int)0xE0434352));
    private const string Secret = "untrusted-text-782";
    private const string Oom = "FATAL System.OutOfMemoryException: " + Secret;

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
    }

    private static string Line(int sec, string text) => $"{Start.AddSeconds(sec):O} seq=1 day=42 thread=9 {text}\n";

    private static void Input(string folder, int pid, int started, string last)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "system.log"), Line(started, $"SESSION_START pid={pid} runtime=test logs={Secret}"));
        File.WriteAllText(Path.Combine(folder, "errors.log"), last);
    }

    public static void Main()
    {
        // Every file used here is generated below this new temporary directory.
        var directory = Directory.CreateTempSubdirectory("launcher-check-");
        try
        {
            Identity();
            Options();
            Records(directory.FullName);
            Json(Path.Combine(directory.FullName, "copy"));
            Locales();
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Identity()
    {
        string[] args = ["--watch-game", "17", "--start-ticks", Start.Ticks.ToString(), "--language", "russian"];
        Check(GameWatch.TryParse(args, out var watch), "direct invocation");
        string home = @"C:\Тест игры";
        var image = Path.Combine(home, GameWatch.Image);
        Check(watch.Accepts(new(home), new(image), Start), "Cyrillic and spaces");
        Check(watch.Accepts(new(@"\\server\игра"), new(@"\\?\UNC\server\игра\Deal or Force.exe"), Start), "UNC alias");
        Check(!watch.Accepts(new(home), new(image), Start.AddTicks(1)), "PID reused");
        Check(!watch.Accepts(new(home), new(image + ".old"), Start), "unrelated executable");
        Check(!GameWatch.TryParse([.. args, "--root", "other"], out _), "no caller-selected directory");
        Check(!GameWatch.TryParse(["--watch-game", "0"], out _), "bad invocation");
        Check(Exit.CodeText == "-532462766  (0xE0434352)", "Windows signed and hexadecimal code");
    }

    private static void Options()
    {
        var before = new StartOptions { Renderer = "vulkan", SafeMap = false };
        var safe = GameWatch.SafeOnce(before);
        var info = new ProcessStartInfo { UseShellExecute = false };
        safe.AppendTo(info);
        GameWatch.Mark(info);
        Check(safe.SafeMap && !before.SafeMap && safe.Renderer == before.Renderer, "temporary options only");
        Check(info.ArgumentList.TakeLast(2).SequenceEqual(["--", "--safe-map"]), "game arguments behind separator");
        Check(info.Environment[GameWatch.Marker] == "launcher", "second watcher suppressed");
    }

    private static void Records(string folder)
    {
        Check(CrashLog.Read(Exit, folder) == null, "code alone is not an OOM");
        Input(folder, 17, 1, Line(110, Oom));
        Check(CrashLog.Read(Exit with { Code = 0 }, folder) == null, "normal exit, even with a fatal log");
        var result = CrashLog.Read(Exit, folder);
        Check(result is { MemoryFault: true, Day: 42, Kind: RecordKind.Fatal }, "matching fatal");
        Check(!result!.ToString().Contains(Secret), "no exception data in report model");
        Input(folder, 170, 1, Line(110, Oom));
        Check(CrashLog.Read(Exit, folder) == null, "PID prefix rejected");
        Input(folder, 17, -200, Line(110, Oom));
        Check(CrashLog.Read(Exit, folder) == null, "reused log rejected");
        Input(folder, 17, 1, Line(-5, Oom) + Line(125, Oom));
        Check(CrashLog.Read(Exit, folder) == null, "outside the process lifetime");
        Input(folder, 17, 1, Line(110, "NON-FATAL System.OutOfMemoryException: ignored"));
        File.WriteAllText(Path.Combine(folder, "last_crash.txt"), "NON-FATAL " + Oom);
        Check(CrashLog.Read(Exit, folder) is { MemoryFault: false }, "non-fatal warning is not a diagnosis");
        Input(Path.Combine(folder, "instance-17"), 17, 1, new string('x', 90000) + "\n" + Line(115, Oom));
        Check(CrashLog.Read(Exit, folder) is { MemoryFault: true, Instance: true }, "second instance and bounded tail");
    }

    private static void Json(string folder)
    {
        Input(folder, 17, 1, "");
        var path = Path.Combine(folder, "crash_envelope_latest.json");
        File.WriteAllText(path, "{");
        Check(CrashLog.Read(Exit, folder) == null, "truncated envelope");
        File.WriteAllText(path, JsonSerializer.Serialize(new { timestamp_utc = Start.AddDays(-1).ToString("O"), exception_type = "System.OutOfMemoryException" }));
        Check(CrashLog.Read(Exit, folder) == null, "stale envelope");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            timestamp_utc = Start.AddSeconds(115).ToString("O"), elapsed_days = 7,
            exception_type = "System.OutOfMemoryException", exception_message = Secret
        }));
        Check(CrashLog.Read(Exit, folder) is { MemoryFault: true, Kind: RecordKind.Envelope, Day: 7 }, "matching envelope");
        File.WriteAllText(path, new string(' ', 70000));
        Check(CrashLog.Read(Exit, folder) == null, "large envelope ignored");
    }

    private static void Locales()
    {
        var source = L.Rows("english") ?? throw new InvalidOperationException("No embedded English table.");
        Check(L.Available.Count >= 12, "twelve built-in languages");
        foreach (var language in L.Available)
        {
            L.Use(language.Id);
            var table = L.Rows(language.Id) ?? throw new InvalidOperationException(language.Id);
            Check(source.Keys.All(k => table.TryGetValue(k, out var value) && !string.IsNullOrWhiteSpace(value)),
                "complete table " + language.Id);
            var title = L.T("The game closed unexpectedly");
            Check(language.Id == "english" || title != "The game closed unexpectedly", "embedded " + language.Id);
        }
    }
}
