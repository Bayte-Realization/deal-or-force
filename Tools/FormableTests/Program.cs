using System;
using System.IO;

static class Program
{
    static void Main(string[] args)
    {
        UseWorktreeCache();
        // The whole default run, past a suite that fails: one red suite must not hide the state of the rest.
        if (args.Length == 1 && args[0] == "--keep-going")
        {
            Environment.ExitCode = SuiteRegistry.RunDefault(keepGoing: true) == 0 ? 0 : 1;
            return;
        }
        if (SuiteRegistry.TryDispatch(args)) return;
        SuiteRegistry.RunDefault();
    }

    /// <summary>The map caches of this stand live in the worktree's own tmp_logs/cache (it has a .gdignore), not in
    /// Documents, which every worktree's stand shared: TestFastBootMatchesRawRasterTopology moves and deletes files
    /// there. An empty folder falls back to the shipped boot files and is filled on first use. A DOF_CACHE_DIR the
    /// caller set stays.</summary>
    static void UseWorktreeCache()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOF_CACHE_DIR"))) return;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (!File.Exists(Path.Combine(dir.FullName, "project.godot"))) continue;
            var cache = Path.Combine(dir.FullName, "tmp_logs", "cache");
            Directory.CreateDirectory(cache);
            Environment.SetEnvironmentVariable("DOF_CACHE_DIR", cache);
            return;
        }
    }
}
