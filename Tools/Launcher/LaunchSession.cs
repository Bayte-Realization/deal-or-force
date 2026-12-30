using System.Diagnostics;
using System.IO;
using DealOrForce.Simulation;

namespace DealOrForce.Launcher;

// The personal build's policy is compiled in. A read-only folder or missing file
// must never silently select the player's ordinary profile.
internal sealed record LaunchSession(string Root, string Profile, string? Sandbox, bool Check)
{
#if DOF_PERSONAL_QA
    private static bool Personal => true;
#else
    private static bool Personal => false;
#endif

    internal string MutexName => Personal ? @"Local\DealOrForcePersonalLauncher" : @"Local\DealOrForceLauncher";

    // Observation itself must not create directories or test write access.
    internal static LaunchSession? WatcherProfile()
    {
        var install = AppContext.BaseDirectory;
        var sandbox = Personal ? Path.Combine(install, "TestProfile") : null;
        var documents = sandbox is null ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            : Path.Combine(sandbox, "Documents");
        var profile = GameFolders.For(documents);
        return profile == null ? null : new(install, profile.Root, sandbox, false);
    }

    internal static LaunchSession Create(string? root, string? profile, bool check)
    {
        if (!Personal && !check)
            return new(root ?? LauncherCatalog.FindRoot(AppContext.BaseDirectory),
                profile ?? LauncherCatalog.ProfileInDocuments(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)), null, false);

        var install = AppContext.BaseDirectory;
        if (root != null || (profile != null && !check) || !File.Exists(Path.Combine(install, "Deal or Force.exe")) ||
            File.Exists(Path.Combine(install, "project.godot")))
            throw new InvalidOperationException("This launcher requires the packaged game next to it.");

        var sandbox = Path.Combine(install, "TestProfile");
        if (check && Directory.Exists(sandbox))
            throw new IOException("Verify only a fresh unpacking without a TestProfile.");

        var home = LauncherCatalog.ProfileInDocuments(Path.Combine(sandbox, "Documents"));
        if (profile != null && !string.Equals(Path.GetFullPath(profile), home, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The check profile must belong to this unpacking.");
        var result = new LaunchSession(install, home, sandbox, check);
        result.CheckWritable();
        return result;
    }

    private void CheckWritable()
    {
        if (Sandbox == null) return;
        foreach (var dir in new[] { Sandbox, Path.Combine(Sandbox, "Documents"),
            Path.GetDirectoryName(Profile)!, Profile, Path.Combine(Profile, GameFolders.SettingsFolder),
            Path.Combine(Profile, GameFolders.SavesFolder), Path.Combine(Profile, GameFolders.LogsFolder),
            Path.Combine(Sandbox, "Roaming"), Path.Combine(Sandbox, "Local"), Path.Combine(Sandbox, "Cache") })
        {
            var info = Directory.CreateDirectory(dir);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(dir);
            using var probe = new FileStream(Path.Combine(dir, Path.GetRandomFileName()),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
    }

    internal void Configure(ProcessStartInfo info)
    {
        if (Sandbox == null) return;
        CheckWritable();
        info.Environment["APPDATA"] = Path.Combine(Sandbox, "Roaming");
        info.Environment["LOCALAPPDATA"] = Path.Combine(Sandbox, "Local");
        info.Environment["DOF_CACHE_DIR"] = Path.Combine(Sandbox, "Cache");
        info.Environment.Remove("DOF_CORE_DIR");
        info.Environment.Remove("DOF_KERNELS_PATH");
        info.Environment.Remove("DOF_VERIFICATION_DOCUMENTS");
        if (!Check) return;
        // A clean QA copy exercises the actual personal profile. A normal release
        // is run as an export probe so it cannot migrate the tester's Documents.
        if (info.ArgumentList.Count != 0) throw new InvalidOperationException("Unexpected launch overrides.");
        info.ArgumentList.Add("--headless");
        info.ArgumentList.Add("--log-file");
        info.ArgumentList.Add(Path.Combine(Sandbox, "launch-check.log"));
        if (Personal)
        {
            info.ArgumentList.Add("--quit-after");
            info.ArgumentList.Add("45");
        }
        else
        {
            info.Environment["DOF_VERIFICATION_DOCUMENTS"] = Path.Combine(Sandbox, "Documents");
            info.ArgumentList.Add("--");
            info.ArgumentList.Add("--verify-build");
        }
    }
}
