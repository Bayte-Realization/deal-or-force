using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

/// <summary>
/// The corpus of old saves of step E0 (docs/ERAS_AND_CHARACTERS_DESIGN_RU.md §8.3, §11): three 2024
/// campaigns saved by earlier builds, each loaded and replayed by `--replay-save` in a process of its
/// own and expected to reach the same world bit for bit. Every later step that touches the save
/// (people's migration, the eras block, technologies as floor plus additions) must keep them loading
/// by the rules of 2024.
///
/// The list, with sizes, hashes and fingerprints, is Tools/FormableTests/save-corpus-2024.json; the
/// files are too big for Git and live in deal-or-force-tools/save-corpus/2024 beside the project
/// (or in DOF_SAVE_CORPUS). Where the folder is absent the suite says so and passes: a machine without
/// the corpus cannot check it. With DOF_GOLDEN_PRINT=1 the fingerprints are printed, not checked.
/// </summary>
public static class SaveCorpusTests
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("save corpus: " + label);
        Console.WriteLine("PASS save corpus: " + label);
    }

    [TestSuite("--save-corpus-only", Order = 3102, IncludeInDefaultRun = true,
        Description = "E0: three old 2024 saves load and replay to their reference fingerprints (corpus outside Git)")]
    public static void Run()
    {
        var root = RepositoryRoot();
        Check(root is not null, "the repository root (project.godot) is found");
        var manifestPath = Path.Combine(root!, "Tools", "FormableTests", "save-corpus-2024.json");
        Check(File.Exists(manifestPath), "the corpus list Tools/FormableTests/save-corpus-2024.json exists");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var folderName = manifest.RootElement.GetProperty("folder").GetString() ?? "";
        var days = manifest.RootElement.GetProperty("days").GetInt32();
        var saves = new List<JsonElement>();
        foreach (var save in manifest.RootElement.GetProperty("saves").EnumerateArray()) saves.Add(save);
        Check(saves.Count >= 3 && days > 0, $"the list names {saves.Count} saves (at least three) and {days} day(s) to replay");

        var folder = CorpusFolder(root!, folderName);
        if (folder is null)
        {
            Console.WriteLine($"SKIP save corpus: no folder {folderName} beside the project and no DOF_SAVE_CORPUS; " +
                              "nothing to replay on this machine");
            return;
        }
        Console.WriteLine($"save corpus: replaying {saves.Count} saves from {folder}, {days} day(s) each");

        var print = Environment.GetEnvironmentVariable("DOF_GOLDEN_PRINT") == "1";
        foreach (var save in saves)
        {
            var file = save.GetProperty("file").GetString()!;
            var path = Path.Combine(folder, file);
            Check(File.Exists(path), $"{file} is in the corpus folder");
            var bytes = new FileInfo(path).Length;
            Check(bytes == save.GetProperty("bytes").GetInt64(), $"{file} has its listed size ({bytes.ToString(CultureInfo.InvariantCulture)} bytes)");
            string hash;
            using (var stream = File.OpenRead(path)) hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            Check(hash == save.GetProperty("sha256").GetString(), $"{file} is the listed file (SHA-256 {hash[..12]}...)");

            var actual = ReplayInItsOwnProcess(root!, path, days, file);
            if (print)
            {
                Console.WriteLine($"FPVAL save {file} after {days} day(s): {actual}");
                continue;
            }
            var expected = save.GetProperty("fingerprint").GetString();
            Check(string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase),
                $"{file} (saved on day {save.GetProperty("loaded_day").GetInt32()}) replays {days} day(s) to the reference fingerprint {expected} ({actual})");
        }
    }

    /// <summary>
    /// `FormableTests --replay-save &lt;file&gt; &lt;days&gt;` in a fresh process; returns its REPLAY_FINGERPRINT.
    ///
    /// Not in this process: a save loaded after another campaign has been simulated in the same
    /// process does not replay bit for bit (measured 7 December 2026: the 29 November save after the
    /// 1 December one parted on its first day, in the hunger clock and supply of four pocketed
    /// formations), and this stand simulates hundreds of campaigns before it gets here. The leak is
    /// recorded in docs/ERAS_BASELINES_RU.md; a fresh process is what a player loading a save gets.
    /// </summary>
    private static string ReplayInItsOwnProcess(string root, string path, int days, string file)
    {
        var assembly = typeof(SaveCorpusTests).Assembly.Location;
        var start = new ProcessStartInfo(Environment.ProcessPath ?? "dotnet")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // Run as `dotnet FormableTests.dll` or as the apphost FormableTests.exe, whichever this is.
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(assembly);
        start.ArgumentList.Add("--replay-save");
        start.ArgumentList.Add(path);
        start.ArgumentList.Add(days.ToString(CultureInfo.InvariantCulture));
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        string fingerprint = null, ok = null, loaded = null, failure = null;
        string line;
        while ((line = process.StandardOutput.ReadLine()) is not null)
        {
            if (line.StartsWith("REPLAY_FINGERPRINT ", StringComparison.Ordinal)) fingerprint = line["REPLAY_FINGERPRINT ".Length..].Trim();
            else if (line.StartsWith("REPLAY_OK ", StringComparison.Ordinal)) ok = line;
            else if (line.StartsWith("REPLAY_LOADED ", StringComparison.Ordinal)) loaded = line;
            else if (line.StartsWith("REPLAY_CRASH", StringComparison.Ordinal) || line.StartsWith("REPLAY_FAULT", StringComparison.Ordinal) ||
                     line.StartsWith("REPLAY_LOAD FAILED", StringComparison.Ordinal)) failure ??= line;
        }
        process.WaitForExit();
        if (loaded is not null) Console.WriteLine("  " + loaded);
        if (ok is not null) Console.WriteLine("  " + ok);
        var stderr = errors.Result;
        Check(process.ExitCode == 0 && failure is null && ok is not null,
            $"{file} loads and runs {days} day(s) in its own process (REPLAY_OK; exit {process.ExitCode}" +
            (failure is null ? "" : "; " + failure) + (stderr.Length == 0 ? "" : "; " + stderr.Trim().Split('\n')[0]) + ")");
        return fingerprint ?? "";
    }

    private static string RepositoryRoot()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "project.godot"))) return directory.FullName;
        }
        return null;
    }

    private static string CorpusFolder(string root, string folderName)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("DOF_SAVE_CORPUS");
        if (!string.IsNullOrWhiteSpace(fromEnvironment)) return Directory.Exists(fromEnvironment) ? fromEnvironment : null;
        // Beside the project, or beside any folder above it: D:\Godot Projects\<worktree> finds
        // D:\Godot Projects\deal-or-force-tools\save-corpus\2024.
        for (var directory = new DirectoryInfo(root); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, folderName);
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }
}
