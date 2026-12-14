using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Kernels;

/// <summary>
/// The Linux build reads the same files as the Windows one, from a file system that tells
/// `Flag.png` from `flag.png`. Windows does not, so a reference spelled with the wrong case works
/// in every Windows build and the editor and fails only on Linux: a missing picture, a missing
/// sound, a data file that is not read. The pack (.pck) is case-exact on every system; the data
/// under `game/` is read through System.IO, which is case-exact only on Linux.
///
/// So every path the game names - `res://` literals in C#, GDScript, scenes, resources, shaders,
/// import files and project.godot; relative data paths in C# literals and `Path.Combine` runs;
/// file paths in the JSON under `game/` and the shipped mods - is compared with the files that
/// exist, letter by letter. A path that exists only in another case fails, and so does a
/// backslash in a `res://` path or a data path, and an upper-case file extension (the loaders
/// enumerate `*.png`, `*.json`, which Linux matches case-exactly). A path that resolves to
/// nothing in any case is not a case question; those are counted and a few are shown.
///
/// The same suite holds the other Linux checks that need no Linux: the native-kernel loader
/// asks for `libdof_kernels.so` beside the game and in its data folder, the CJK and Devanagari
/// language descriptors name faces a Linux desktop has, and the documents folder follows XDG.
/// </summary>
public static class CasePathTests
{
    static int _passed;

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL case paths: " + text);
        _passed++;
        Console.WriteLine("PASS case paths: " + text);
    }

    [TestSuite("--case-paths-only", Order = 2923, IncludeInDefaultRun = true,
        Description = "Linux: every res:// and data path in code, scenes and game JSON matches a file case-exactly, no backslashes; libdof_kernels.so is looked for; Linux font families; XDG documents")]
    public static void Run()
    {
        _passed = 0;
        var root = ProjectRoot();
        Check(root is not null, "the project root (the folder with project.godot) is found");
        CasePaths(root!);
        Kernels();
        Fonts();
        Documents();
        Console.WriteLine("case paths: " + _passed + " checks");
    }

    static string ProjectRoot()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "project.godot"))) root = Path.GetDirectoryName(root);
        return root;
    }

    // ------------------------------------------------------------------------------- the paths

    static void CasePaths(string root)
    {
        var audit = CasePathAudit.Scan(root);
        Console.WriteLine($"case paths: {audit.Files} files indexed, {audit.Sources} sources read, " +
                          $"{audit.Exact} references exact, {audit.Unresolved} resolve to nothing in any case");
        Console.WriteLine("case paths: exact by kind: " + string.Join(", ", audit.ExactByKind.Select(k => $"{k.Key}={k.Value}")));
        foreach (var sample in audit.UnresolvedSamples.Take(8)) Console.WriteLine("  (unresolved, not a case question) " + sample);
        foreach (var line in audit.Mismatches.Take(40)) Console.WriteLine("  MISMATCH " + line);
        foreach (var line in audit.Backslashes.Take(20)) Console.WriteLine("  BACKSLASH " + line);
        foreach (var line in audit.UpperExtensions.Take(20)) Console.WriteLine("  EXTENSION " + line);
        Check(audit.Files > 5000 && audit.Sources > 1000 && audit.Exact > 2000,
            $"the audit sees the tree ({audit.Files} files, {audit.Sources} sources, {audit.Exact} exact references)");
        Check(audit.Mismatches.Count == 0,
            $"every referenced path matches a file letter for letter ({audit.Mismatches.Count} differ only in case; first: {audit.Mismatches.FirstOrDefault()})");
        Check(audit.Backslashes.Count == 0,
            $"no res:// or data path uses a backslash ({audit.Backslashes.Count}; first: {audit.Backslashes.FirstOrDefault()})");
        Check(audit.UpperExtensions.Count == 0,
            $"no shipped file has an upper-case extension ({audit.UpperExtensions.Count}; first: {audit.UpperExtensions.FirstOrDefault()})");

        // The audit must be able to fail: a reference in the wrong case is caught, the right one is not.
        var probe = CasePathAudit.Resolve(audit.Tree, "game/gfx/flags/FLAG_TWN.png", new[] { "" });
        Check(probe.Kind == CasePathAudit.Kind.Mismatch && probe.Actual == "game/gfx/flags/flag_twn.png",
            $"a reference in the wrong case is reported with the real spelling ({probe.Kind} {probe.Actual})");
        Check(CasePathAudit.Resolve(audit.Tree, "gfx/flags/flag_twn.png", new[] { "game" }).Kind == CasePathAudit.Kind.Exact,
            "the same reference in the right case, relative to game/, is exact");

        // A map's id is a folder name twice over: game/maps/<id>/ and game/history/provinces/<id>/
        // are opened by Path.Combine with it, so it must be the folder's own spelling.
        foreach (var map in Directory.EnumerateDirectories(Path.Combine(root, "game", "maps")))
        {
            var file = Path.Combine(map, "map.json");
            if (!File.Exists(file)) continue;
            var id = Regex.Match(File.ReadAllText(file), "\"id\"\\s*:\\s*\"([^\"]*)\"").Groups[1].Value;
            Check(id == Path.GetFileName(map), $"map '{Path.GetFileName(map)}' declares the id '{id}', its folder's exact spelling");
        }
    }

    // ----------------------------------------------------------------------- native kernels

    static void Kernels()
    {
        Check(NativeKernelsLoader.LibraryFileNameFor("linux") == "libdof_kernels.so", "on Linux the loader asks for libdof_kernels.so");
        Check(NativeKernelsLoader.LibraryFileNameFor("windows") == "dof_kernels.dll", "on Windows it still asks for dof_kernels.dll");
        Check(NativeKernelsLoader.LibraryFileNameFor("macos") == "libdof_kernels.dylib", "on macOS libdof_kernels.dylib");

        const string game = "/home/player/games/Deal or Force";
        const string data = game + "/data_DealOrForce_linuxbsd_x86_64";
        var candidates = NativeKernelsLoader.CandidateLibraryPaths("libdof_kernels.so", null, null, data + "/", data, game)
            .Where(c => c.Length > 0).Select(c => c.Replace('\\', '/')).ToArray();
        Check(candidates.Contains(data + "/libdof_kernels.so"), "the Linux data folder is searched: " + string.Join(" | ", candidates));
        Check(candidates.Contains(game + "/libdof_kernels.so"), "and the folder of the Linux binary itself");
        Check(Array.IndexOf(candidates, data + "/libdof_kernels.so") < Array.IndexOf(candidates, game + "/libdof_kernels.so"),
            "the data folder, where the build puts it, comes before the binary's folder");
        var explicitFirst = NativeKernelsLoader.CandidateLibraryPaths("libdof_kernels.so", "/opt/k/libdof_kernels.so", "/opt/d", data, data, game);
        Check(explicitFirst[0] == "/opt/k/libdof_kernels.so" && explicitFirst[1].Replace('\\', '/') == "/opt/d/libdof_kernels.so",
            "DOF_KERNELS_PATH and DOF_KERNELS_DIR still come first");
    }

    // ------------------------------------------------------------------------------- typefaces

    static void Fonts()
    {
        var errors = new List<string>();
        Loc.ResetCatalog(errors);
        foreach (var (id, windows, noto) in new[]
                 {
                     ("chinese_simplified", "Microsoft YaHei UI", "Noto Sans CJK SC"),
                     ("chinese_traditional", "Microsoft JhengHei UI", "Noto Sans CJK TC"),
                     ("cantonese", "Microsoft JhengHei UI", "Noto Sans CJK HK"),
                 })
        {
            var faces = Loc.FontsOf(id);
            Check(faces.FirstOrDefault() == windows, $"{id} keeps its Windows face first ({windows})");
            Check(faces.Contains(noto), $"{id} names {noto}, the face Ubuntu and Fedora ship (fonts-noto-cjk)");
            Check(faces.Contains("WenQuanYi Zen Hei") || faces.Contains("WenQuanYi Micro Hei"),
                $"{id} names WenQuanYi, the older Linux CJK face");
        }
        var hindi = Loc.FontsOf("hindi");
        Check(hindi.FirstOrDefault() == "Nirmala UI" && hindi.Contains("Noto Sans Devanagari"),
            "Hindi keeps Nirmala UI first and names Noto Sans Devanagari for Linux");
        Check(Loc.FontsOf("english").Count == 0 && Loc.FontsOf("russian").Count == 0,
            "Latin and Cyrillic languages still name no face of their own");
    }

    // ------------------------------------------------------------------------ documents (XDG)

    static void Documents()
    {
        const string home = "/home/player";
        var none = new Dictionary<string, string>();
        Func<string, string> Files(Dictionary<string, string> files) => path => files.TryGetValue(path, out var text) ? text : null;
        Func<string, bool> Dirs(params string[] dirs) => path => dirs.Contains(path);

        var configured = new Dictionary<string, string>
        {
            [home + "/.config/user-dirs.dirs"] = "# written by xdg-user-dirs-update\nXDG_DESKTOP_DIR=\"$HOME/Desktop\"\nXDG_DOCUMENTS_DIR=\"$HOME/Dokumente\"\n",
        };
        Check(GameFolders.LinuxDocuments(home, null, null, null, Files(configured), Dirs()) == home + "/Dokumente",
            "a desktop's own documents folder is used, in its own language");
        Check(GameFolders.LinuxDocuments(home, null, null, "/data/docs", Files(configured), Dirs()) == "/data/docs",
            "XDG_DOCUMENTS_DIR in the environment wins");
        var homeItself = new Dictionary<string, string> { [home + "/.config/user-dirs.dirs"] = "XDG_DOCUMENTS_DIR=\"$HOME/\"\n" };
        Check(GameFolders.LinuxDocuments(home, null, null, null, Files(homeItself), Dirs()) == home + "/.local/share",
            "documents set to the home folder itself is not taken: the data folder is");
        Check(GameFolders.LinuxDocuments(home, null, null, null, Files(none), Dirs(home + "/Documents")) == home + "/Documents",
            "without user-dirs.dirs an existing ~/Documents is used");
        Check(GameFolders.LinuxDocuments(home, null, null, null, Files(none), Dirs()) == home + "/.local/share",
            "without either (WSL's Ubuntu, a server image) ~/.local/share is used, never the folder the game was started from");
        Check(GameFolders.LinuxDocuments(home, null, "/xdg/data", null, Files(none), Dirs()) == "/xdg/data",
            "XDG_DATA_HOME is honoured");
        Check(GameFolders.LinuxDocuments(home, "/xdg/config", null, null,
                  Files(new Dictionary<string, string> { ["/xdg/config/user-dirs.dirs"] = "XDG_DOCUMENTS_DIR=\"/srv/papers\"" }), Dirs()) == "/srv/papers",
            "user-dirs.dirs is read from XDG_CONFIG_HOME");
        Check(GameFolders.LinuxDocuments(null, null, null, null, Files(none), Dirs()) is null &&
              GameFolders.LinuxDocuments(".", null, null, null, Files(none), Dirs()) is null,
            "no home folder, or a relative one, is no answer rather than a relative folder");
        if (!OperatingSystem.IsLinux())
            Check(GameFolders.DesktopDocuments() == Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "off Linux the documents folder is exactly the system's, as before");
    }
}

/// <summary>The scan itself: an index of the tree with its real spelling, and every reference in it.</summary>
public static class CasePathAudit
{
    public enum Kind { Exact, Mismatch, Unresolved }

    public readonly record struct Resolution(Kind Kind, string Actual);

    public sealed class Index
    {
        public readonly HashSet<string> Exact = new(StringComparer.Ordinal);
        public readonly Dictionary<string, string> Folded = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> ModRoots = new(StringComparer.Ordinal);

        public void Add(string relative)
        {
            Exact.Add(relative);
            Folded.TryAdd(relative, relative);
        }
    }

    public sealed class Report
    {
        public Index Tree = new();
        public int Files, Sources, Exact, Unresolved;
        public readonly List<string> Mismatches = new();
        public readonly List<string> Backslashes = new();
        public readonly List<string> UpperExtensions = new();
        public readonly List<string> UnresolvedSamples = new();
        public readonly SortedDictionary<string, int> ExactByKind = new(StringComparer.Ordinal);
    }

    /// <summary>The folders a player's copy of the game is made of; Tools/ExportVerification is compiled into it.</summary>
    static readonly string[] Shipped = { "Scripts", "Scenes", "game", "mods", "Tools/ExportVerification" };

    static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
        { "bin", "obj", ".godot", ".git", "build", "tmp", "tmp_logs", "node_modules", "target" };

    static readonly string[] AssetExtensions =
    {
        ".png", ".svg", ".jpg", ".jpeg", ".webp", ".bmp", ".tga", ".ogg", ".wav", ".mp3", ".ogv", ".ttf", ".otf",
        ".json", ".jsonc", ".yaml", ".yml", ".csv", ".txt", ".obj", ".mtl", ".gdshader", ".gdshaderinc", ".tres",
        ".tscn", ".res", ".map", ".bin", ".gd", ".cs", ".md",
    };

    /// <summary>First folders a relative data path starts with, under game/ or the project.</summary>
    static readonly HashSet<string> DataRoots = new(StringComparer.Ordinal)
    {
        "game", "common", "map_data", "history", "gfx", "sound", "music", "fonts", "localization", "scenarios", "events",
        "interface", "presentation", "shaders", "maps", "gui", "documentation", "extensions", "Scripts", "Scenes",
    };

    static readonly Regex Literal = new(@"""((?:[^""\\\r\n]|\\.)*)""", RegexOptions.Compiled);
    static readonly Regex Combine = new(@"Path\.Combine\(", RegexOptions.Compiled);

    public static Report Scan(string root)
    {
        var report = new Report();
        var tree = report.Tree;
        foreach (var file in Directory.EnumerateFiles(root))
        {
            tree.Add(Path.GetFileName(file));
            report.Files++;
        }
        var sources = new List<string>();
        foreach (var top in Shipped)
        {
            var full = Path.Combine(root, top.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(full)) continue;
            // The intermediate folders of Tools/ExportVerification are folders too.
            var parts = top.Split('/');
            for (var i = 1; i <= parts.Length; i++) tree.Add(string.Join("/", parts.Take(i)));
            Walk(full, top, tree, report, sources);
        }
        foreach (var file in new[] { "project.godot" }) if (File.Exists(Path.Combine(root, file))) sources.Add(file);

        foreach (var relative in sources)
        {
            report.Sources++;
            var text = File.ReadAllText(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            var csharp = relative.EndsWith(".cs", StringComparison.Ordinal);
            // A C# character literal '"' would otherwise open a string that runs to the next quote.
            if (csharp) text = CharLiteral.Replace(text, m => new string(' ', m.Length));
            var bases = Bases(relative, tree);
            foreach (Match match in Literal.Matches(text))
                Examine(match.Groups[1].Value, relative, text, match.Index, bases, report);
            if (csharp)
                foreach (var (joined, at) in CombineRuns(text))
                    Examine(joined, relative, text, at, bases, report, fromCombine: true);
        }
        return report;
    }

    static readonly Regex CharLiteral = new(@"'(?:[^'\\\r\n]|\\.)'", RegexOptions.Compiled);

    static void Walk(string directory, string relative, Index tree, Report report, List<string> sources)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var name = Path.GetFileName(entry);
            if (name.Contains("~RF", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".TMP", StringComparison.OrdinalIgnoreCase)) continue;
            var child = relative + "/" + name;
            if (Directory.Exists(entry))
            {
                if (SkippedDirectories.Contains(name) || name.StartsWith('.')) continue;
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0) continue;
                tree.Add(child);
                Walk(entry, child, tree, report, sources);
                continue;
            }
            tree.Add(child);
            report.Files++;
            if (name == "manifest.json" && relative.StartsWith("mods/", StringComparison.Ordinal)) tree.ModRoots.Add(relative);
            var extension = Path.GetExtension(name);
            if (extension.Length > 1 && extension != extension.ToLowerInvariant()) report.UpperExtensions.Add(child);
            switch (extension.ToLowerInvariant())
            {
                case ".cs": case ".gd": case ".tscn": case ".tres": case ".gdshader": case ".gdshaderinc": case ".import":
                case ".json": case ".jsonc": case ".yaml": case ".yml": case ".cfg":
                    sources.Add(child);
                    break;
            }
        }
    }

    /// <summary>Where a relative path in a file may start: its own folder, its mod, the game folder, the project.</summary>
    static string[] Bases(string relative, Index tree)
    {
        var bases = new List<string>();
        var folder = relative.Contains('/') ? relative[..relative.LastIndexOf('/')] : "";
        bases.Add(folder);
        // A data file deep in game/sound/... names files from game/sound: every ancestor up to game/.
        for (var at = folder.LastIndexOf('/'); at > 0; at = folder.LastIndexOf('/', at - 1))
            bases.Add(folder[..at]);
        foreach (var mod in tree.ModRoots)
            if (relative.StartsWith(mod + "/", StringComparison.Ordinal)) bases.Add(mod);
        bases.Add("game");
        bases.Add("");
        return bases.Distinct().ToArray();
    }

    static void Examine(string literal, string source, string text, int index, string[] bases, Report report, bool fromCombine = false)
    {
        if (literal.Length < 3) return;
        string Where() => $"{source}:{LineOf(text, index)}";
        var res = literal.IndexOf("res://", StringComparison.Ordinal);
        if (res >= 0)
        {
            var after = literal[(res + "res://".Length)..];
            var path = Cut(after);
            if (path.Contains('\\')) { report.Backslashes.Add($"{Where()} \"{literal}\""); return; }
            if (path.Length == 0 || path.StartsWith(".godot", StringComparison.Ordinal) || path.StartsWith("addons/", StringComparison.Ordinal)) return;
            Classify(Resolve(report.Tree, ToCheck(after, path), new[] { "" }), literal, source, Where, report, isRes: true);
            return;
        }
        if (literal.Contains("://", StringComparison.Ordinal) || literal.StartsWith('/') || (literal.Length > 1 && literal[1] == ':')) return;
        if (literal.IndexOfAny(new[] { '<', '>', '|', '*', '?', '"', '\n', '\t' }) >= 0) return;

        // In source text a backslash in a path is written doubled: "gfx\\flags\\x.png".
        if (literal.Contains("\\\\", StringComparison.Ordinal))
        {
            var slashed = Cut(literal.Replace("\\\\", "/"));
            if (StartsWithDataRoot(slashed) || (HasAssetExtension(slashed) && slashed.Contains('/') && !slashed.Contains(' ')))
                report.Backslashes.Add($"{Where()} \"{literal}\"");
            return;
        }
        if (literal.Contains('\\')) return; // an escape sequence in code or a message, not a path

        var cut = Cut(literal);
        var looksLikePath = fromCombine
            ? cut.Contains('/') || HasAssetExtension(cut)
            : (HasAssetExtension(cut) && !cut.Contains(' ')) || StartsWithDataRoot(cut);
        if (!looksLikePath) return;
        if (cut.Contains(' ') && !cut.Contains('/')) return; // a sentence that happens to end in ".txt"
        var check = ToCheck(literal, cut);
        if (check.Length == 0) return;
        Classify(Resolve(report.Tree, check, bases), literal, source, Where, report, isRes: false);
    }

    /// <summary>A path up to its first interpolation, format argument or sub-resource marker.</summary>
    static string Cut(string path)
    {
        var end = path.Length;
        foreach (var stop in new[] { "{", "%", "::", "\"" })
        {
            var at = path.IndexOf(stop, StringComparison.Ordinal);
            if (at >= 0 && at < end) end = at;
        }
        return path[..end];
    }

    /// <summary>
    /// A whole path is checked whole, and so is one followed by a sub-resource ("x.tres::1");
    /// one cut short by an interpolation or a format argument only up to its folder.
    /// </summary>
    static string ToCheck(string text, string cut)
    {
        var complete = cut.Length >= text.Length || text.AsSpan(cut.Length).StartsWith("::");
        var path = complete ? cut : cut.Contains('/') ? cut[..cut.LastIndexOf('/')] : "";
        return path.TrimEnd('/');
    }

    static bool HasAssetExtension(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Length > 1 && AssetExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) &&
               Path.GetFileNameWithoutExtension(path).Length > 0;
    }

    static bool StartsWithDataRoot(string path)
    {
        var slash = path.IndexOf('/');
        return slash > 0 && DataRoots.Contains(path[..slash]);
    }

    static void Classify(Resolution resolution, string literal, string source, Func<string> where, Report report, bool isRes)
    {
        switch (resolution.Kind)
        {
            case Kind.Exact:
                report.Exact++;
                var kind = (isRes ? "res " : "data ") + Path.GetExtension(source);
                report.ExactByKind[kind] = report.ExactByKind.GetValueOrDefault(kind) + 1;
                break;
            case Kind.Mismatch: report.Mismatches.Add($"{where()} \"{literal}\" is spelled \"{resolution.Actual}\" on disk"); break;
            default:
                report.Unresolved++;
                if (isRes && report.UnresolvedSamples.Count < 40) report.UnresolvedSamples.Add($"{where()} \"{literal}\"");
                break;
        }
    }

    public static Resolution Resolve(Index tree, string path, IEnumerable<string> bases)
    {
        var starts = bases as string[] ?? bases.ToArray();
        string folded = null;
        foreach (var start in starts)
        {
            var candidate = Normalize(start.Length == 0 ? path : start + "/" + path);
            if (candidate is null || candidate.Length == 0) continue;
            if (tree.Exact.Contains(candidate)) return new Resolution(Kind.Exact, candidate);
            if (folded is null && tree.Folded.TryGetValue(candidate, out var actual)) folded = actual;
        }
        if (folded is not null) return new Resolution(Kind.Mismatch, folded);
        // "res://game/gfx/interface/icons/icon_" + name: a prefix, not a file. Its folder is
        // still a path the game names, and still has to be spelled right.
        var slash = path.LastIndexOf('/');
        var last = slash < 0 ? path : path[(slash + 1)..];
        if (slash > 0 && !last.Contains('.'))
        {
            var folder = Resolve(tree, path[..slash], starts);
            if (folder.Kind != Kind.Unresolved) return folder;
        }
        return new Resolution(Kind.Unresolved, "");
    }

    static string Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Replace('\\', '/').Split('/'))
        {
            if (part.Length == 0 || part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(part);
        }
        return string.Join("/", parts);
    }

    static int LineOf(string text, int index)
    {
        var line = 1;
        for (var i = 0; i < index && i < text.Length; i++) if (text[i] == '\n') line++;
        return line;
    }

    /// <summary>
    /// `Path.Combine(root, "map_data", "ground")`: every run of two or more plain string literals
    /// among the arguments, joined with '/'. Interpolated and verbatim-interpolated strings break a run.
    /// </summary>
    static IEnumerable<(string Joined, int At)> CombineRuns(string text)
    {
        foreach (Match match in Combine.Matches(text))
        {
            var arguments = new List<string>();
            var depth = 0;
            var start = match.Index + match.Length;
            var current = start;
            var inString = false;
            var end = -1;
            for (var i = start; i < text.Length; i++)
            {
                var c = text[i];
                if (inString)
                {
                    if (c == '\\') { i++; continue; }
                    if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') { inString = true; continue; }
                if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}')
                {
                    if (depth == 0) { arguments.Add(text[current..i].Trim()); end = i; break; }
                    depth--;
                }
                else if (c == ',' && depth == 0) { arguments.Add(text[current..i].Trim()); current = i + 1; }
                if (i - start > 600) break;
            }
            if (end < 0) continue;
            var run = new List<string>();
            foreach (var argument in arguments.Append(""))
            {
                var plain = argument.Length >= 2 && argument[0] == '"' && argument[^1] == '"' &&
                            argument.IndexOf('"', 1) == argument.Length - 1 && !argument.Contains('\\');
                if (plain) { run.Add(argument[1..^1]); continue; }
                if (run.Count >= 2) yield return (string.Join("/", run), match.Index);
                run.Clear();
            }
        }
    }
}
