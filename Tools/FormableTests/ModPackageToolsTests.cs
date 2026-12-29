using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>A mod as one file, the player's order, the version a mod fits and two mods on one file.</summary>
static partial class ModPackageToolsTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL mod package tools: " + label);
        Console.WriteLine("PASS mod package tools: " + label);
    }

    static void Throws<T>(Action action, string label) where T : Exception
    {
        try { action(); }
        catch (T) { Check(true, label); return; }
        Check(false, label + " (no " + typeof(T).Name + ")");
    }

    [TestSuite("--mod-package-tools-only", Description = "A .dofmod file in and out, the mod order, version fit and file conflicts.")]
    public static void Run()
    {
        var work = Path.Combine(Path.GetTempPath(), "dof-modtools-" + Guid.NewGuid().ToString("N"));
        try
        {
            CheckImportChoices(work);
            var source = Path.Combine(work, "source", "red_flood_lite");
            Directory.CreateDirectory(Path.Combine(source, "common", "countries"));
            File.WriteAllText(Path.Combine(source, "manifest.json"), "{ \"id\": \"red_flood_lite\", \"name\": \"Red Flood Lite\", \"version\": \"1.2\" }");
            File.WriteAllText(Path.Combine(source, "common", "countries", "00_countries.json"), "{}");
            File.WriteAllText(Path.Combine(source, "common", "countries", "00_countries.json.bak"), "old");
            Directory.CreateDirectory(Path.Combine(source, ".git"));
            File.WriteAllText(Path.Combine(source, ".git", "HEAD"), "ref");

            var file = ModPackageTools.Export(source, Path.Combine(work, "exports"));
            Check(Path.GetFileName(file) == "red_flood_lite-1.2.dofmod", "the export is named by id and version: " + Path.GetFileName(file));
            using (var zip = ZipFile.OpenRead(file))
                Check(zip.Entries.Select(e => e.FullName).OrderBy(x => x).SequenceEqual(new[] { "common/countries/00_countries.json", "manifest.json" }),
                    "the manifest is at the root, and backups and dot-folders stay behind");

            var mods = Path.Combine(work, "mods");
            var first = ModPackageTools.Import(file, mods, false);
            Check(first.Id == "red_flood_lite" && first.Name == "Red Flood Lite" && !first.Replaced &&
                  File.Exists(Path.Combine(mods, "red_flood_lite", "common", "countries", "00_countries.json")), "an import unpacks into mods/<id>");
            Throws<IOException>(() => ModPackageTools.Import(file, mods, false), "an installed mod is not overwritten without asking");
            File.WriteAllText(Path.Combine(mods, "red_flood_lite", "stale.json"), "{}");
            var again = ModPackageTools.Import(file, mods, true);
            Check(again.Replaced && !File.Exists(Path.Combine(mods, "red_flood_lite", "stale.json")), "a replaced mod loses the files the new one does not have");
            Check(!Directory.EnumerateDirectories(mods).Any(d => Path.GetFileName(d).StartsWith('.')), "no staging or old folders are left behind");

            var wrapped = Path.Combine(work, "wrapped.zip");
            using (var zip = ZipFile.Open(wrapped, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("tfr/manifest.json").Open())) w.Write("{ \"id\": \"tfr\" }");
                using (var w = new StreamWriter(zip.CreateEntry("tfr/events/a.json").Open())) w.Write("{}");
            }
            using (var peek = File.OpenRead(wrapped)) Check(ModPackageTools.PeekId(peek) == "tfr", "the id is read without unpacking");
            var inner = ModPackageTools.Import(wrapped, mods, false);
            Check(File.Exists(Path.Combine(mods, "tfr", "events", "a.json")) && File.Exists(Path.Combine(mods, "tfr", "manifest.json")),
                "a zip of the mod's folder itself installs the folder's contents");

            var evil = Path.Combine(work, "evil.zip");
            using (var zip = ZipFile.Open(evil, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open())) w.Write("{ \"id\": \"evil\" }");
                using (var w = new StreamWriter(zip.CreateEntry("../../outside.txt").Open())) w.Write("x");
            }
            Throws<InvalidDataException>(() => ModPackageTools.Import(evil, mods, false), "a path leading out of the mod's folder is refused");
            Check(!File.Exists(Path.Combine(work, "outside.txt")) && !Directory.Exists(Path.Combine(mods, "evil")), "and nothing of it is written");

            var badId = Path.Combine(work, "badid.zip");
            using (var zip = ZipFile.Open(badId, ZipArchiveMode.Create))
                using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open())) w.Write("{ \"id\": \"../mods2\" }");
            Throws<InvalidDataException>(() => ModPackageTools.Import(badId, mods, false), "an id that is not a folder name is refused");
            var noManifest = Path.Combine(work, "none.zip");
            using (var zip = ZipFile.Open(noManifest, ZipArchiveMode.Create))
                using (var w = new StreamWriter(zip.CreateEntry("a/b/c.json").Open())) w.Write("{}");
            Throws<InvalidDataException>(() => ModPackageTools.Import(noManifest, mods, false), "a zip without a manifest is not a mod");

            Check(ModPackageTools.Fits("*", "0.9.3.3") && ModPackageTools.Fits("", "0.9.3.3") && ModPackageTools.Fits("0.9.*", "0.9.3.3") &&
                  ModPackageTools.Fits("0.9.3", "0.9.3.3") && ModPackageTools.Fits("0.8.*, 0.9.*", "0.9.3.3") && ModPackageTools.Fits("v0.9.3.3", "0.9.3.3"),
                "a mod fits the versions it names");
            Check(!ModPackageTools.Fits("0.8.*", "0.9.3.3") && !ModPackageTools.Fits("0.9.30", "0.9.3.3") && !ModPackageTools.Fits("0.9.3.33", "0.9.3.3"),
                "and not the ones it does not");

            var order = new[] { "a", "b", "c", "d" };
            Check(ModPackageTools.Move(order, "c", -1).SequenceEqual(new[] { "a", "c", "b", "d" }) &&
                  ModPackageTools.Move(order, "a", -1).SequenceEqual(order) && ModPackageTools.Move(order, "d", 5).SequenceEqual(order) &&
                  ModPackageTools.Move(order, "B", 2).SequenceEqual(new[] { "a", "c", "d", "b" }), "a mod moves up and down the order and stops at its ends");

            var conflicts = ModPackageTools.Conflicts(new[] { ("red_flood_lite", Path.Combine(mods, "red_flood_lite")), ("tfr", Path.Combine(mods, "tfr")) });
            Check(conflicts.Count == 0, "two mods with different files do not conflict");
            Directory.CreateDirectory(Path.Combine(mods, "tfr", "common", "countries"));
            File.WriteAllText(Path.Combine(mods, "tfr", "common", "countries", "00_countries.json"), "{}");
            conflicts = ModPackageTools.Conflicts(new[] { ("red_flood_lite", Path.Combine(mods, "red_flood_lite")), ("tfr", Path.Combine(mods, "tfr")) });
            Check(conflicts.Count == 1 && conflicts[0].File == "common/countries/00_countries.json" && conflicts[0].Mods.SequenceEqual(new[] { "red_flood_lite", "tfr" }),
                "two mods on one data file are named in load order, the winner last");
            Check(!ModPackageTools.IsSafeId("..") && !ModPackageTools.IsSafeId(".hidden") && !ModPackageTools.IsSafeId("a/b") && ModPackageTools.IsSafeId("tno_2.0"),
                "ids are folder names and nothing else");

            // A compiled mod as a build leaves it: intermediates, a copy of the game, a Rust target folder.
            var code = Path.Combine(work, "source", "code_mod");
            void Put(string relative, string text = "x")
            {
                var full = Path.Combine(code, relative.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllText(full, text);
            }
            Put("manifest.json", "{ \"id\": \"code_mod\", \"version\": \"1\", \"corecode_assembly\": \"corecode/bin/Debug/net10.0/CodeMod.dll\", \"worker_executable\": \"corecode/target/release/code-mod.exe\" }");
            Put("corecode/CodeMod.csproj"); Put("corecode/ModEntry.cs");
            Put("corecode/bin/Debug/net10.0/CodeMod.dll"); Put("corecode/bin/Debug/net10.0/CodeMod.deps.json"); Put("corecode/bin/Debug/net10.0/FSharp.Core.dll");
            Put("corecode/bin/Debug/net10.0/DealOrForce.dll"); Put("corecode/bin/Debug/net10.0/GodotSharp.dll");
            Put("corecode/obj/Debug/net10.0/CodeMod.AssemblyInfo.cs"); Put("corecode/obj/project.assets.json");
            Put("corecode/target/release/code-mod.exe"); Put("corecode/target/release/deps/libserde.rlib"); Put("corecode/target/debug/code-mod.exe");
            Put("assets/obj/model.txt");
            var codeFile = ModPackageTools.Export(code, Path.Combine(work, "exports"));
            string[] packed;
            using (var zip = ZipFile.OpenRead(codeFile)) packed = zip.Entries.Select(e => e.FullName).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Check(packed.Contains("corecode/bin/Debug/net10.0/CodeMod.dll") && packed.Contains("corecode/bin/Debug/net10.0/FSharp.Core.dll") &&
                  packed.Contains("corecode/ModEntry.cs") && packed.Contains("corecode/target/release/code-mod.exe"),
                "a compiled mod keeps its DLL, its dependencies, its sources and the worker its manifest names");
            Check(!packed.Any(e => e.Contains("/obj/", StringComparison.Ordinal) && e.StartsWith("corecode/", StringComparison.Ordinal)) &&
                  !packed.Contains("corecode/target/release/deps/libserde.rlib") && !packed.Contains("corecode/target/debug/code-mod.exe"),
                "and leaves the build's intermediates behind: " + string.Join(", ", packed));
            Check(!packed.Any(e => e.EndsWith("/DealOrForce.dll", StringComparison.Ordinal) || e.EndsWith("/GodotSharp.dll", StringComparison.Ordinal)),
                "a copy of the game is not packed: the game hands the mod its own");
            Check(packed.Contains("assets/obj/model.txt"), "a folder called obj outside corecode/ is the mod's own and stays");

            // What the studio makes for a compiled mod names what its build will produce.
            var studio = Path.Combine(work, "studio");
            foreach (var kind in new[] { ModScaffoldKind.CSharp, ModScaffoldKind.FSharp, ModScaffoldKind.RustWorker })
            {
                var id = "studio_" + kind.ToString().ToLowerInvariant();
                var made = ModStudioScaffolder.Scaffold(new ModScaffoldRequest(studio, id, "Studio " + kind, "QA", kind));
                using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(made.ManifestPath));
                var root = manifest.RootElement;
                string Field(string name) => root.TryGetProperty(name, out var value) ? value.GetString() ?? "" : "";
                if (kind == ModScaffoldKind.RustWorker)
                    Check(Field("worker_executable").StartsWith("corecode/target/release/studio-rustworker", StringComparison.Ordinal),
                        "the studio's worker names the program cargo builds: " + Field("worker_executable"));
                else
                {
                    var assembly = Field("corecode_assembly");
                    Check(assembly.StartsWith("corecode/bin/Debug/net10.0/", StringComparison.Ordinal) && assembly.EndsWith(".dll", StringComparison.Ordinal) &&
                          ModCodePaths.AssemblyPath(assembly, "") == assembly,
                        $"the studio's {kind} mod names the DLL its build makes: {assembly}");
                    var project = Directory.GetFiles(Path.Combine(made.ModRoot, "corecode"), kind == ModScaffoldKind.CSharp ? "*.csproj" : "*.fsproj").Single();
                    var xml = System.Xml.Linq.XDocument.Load(project);
                    Check(xml.Root.Elements("PropertyGroup").Count() == 1 &&
                          xml.Descendants("Reference").Any(r => (string)r.Attribute("Include") == "DealOrForce" && r.Element("Private")?.Value == "false"),
                        $"its {kind} project is well formed and references the game without copying it");
                    Check(!File.ReadAllText(project).Contains("../../../../DealOrForce.csproj", StringComparison.Ordinal),
                        "without the fixed path that was one folder off");
                }
                Check(Field("supported_game_version") == string.Join('.', GameBuildInfo.Version.Split('.').Take(2)) + ".*",
                    "and says the game it was made in: " + Field("supported_game_version"));
            }
        }
        finally
        {
            if (Directory.Exists(work)) Directory.Delete(work, true);
        }
    }

    private static void CheckImportChoices(string work)
    {
        CheckDescriptorCase(work);
        var root = Path.Combine(work, "profiles");
        var profile = Path.Combine(work, "selection.json");
        const string data = "{\"id\":\"budget\",\"name\":\"Budget\"}";
        ModImportResult Install(string manifest, string writePath = null)
        {
            using var stream = new MemoryStream();
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            using (var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
                writer.Write(manifest);
            stream.Position = 0;
            return ModPackageTools.Import(stream, root, replace: true, writePath ?? profile);
        }

        Check(ModPackageTools.MoveVisible(["a", "missing", "b"], ["a", "b", "c"], "b", -1)
            .SequenceEqual(new[] { "b", "missing", "a", "c" }), "reordering keeps a missing package's original slot");
        Check(Install(data).Selected, "first data-only import keeps its ordinary switch");
        var prior = ContentSelection.Load(profile);
        prior.Mods["budget"] = false;
        prior.Mods["other"] = true;
        prior.Save(profile);
        Check(!Install(data).Selected && !ContentSelection.Load(profile).Mods["budget"],
            "updating a disabled package cannot switch it back on");

        var manifestPath = Path.Combine(root, "budget", "manifest.json");
        var unwritable = Directory.CreateDirectory(Path.Combine(work, "blocked-profile")).FullName;
        Throws<IOException>(() => Install("{\"id\":\"budget\",\"version\":\"2\"}", unwritable),
            "a profile write failure cancels installation");
        Check(File.ReadAllText(manifestPath) == data, "failed profile commit restores the previous mod");
        foreach (var field in new[] { "wasm", "wasm_entry", "corecode_assembly", "csharp_assembly",
                     "worker_executable", "worker_script", "gdscript_entry", "engine_script_entry" })
        {
            var selection = ContentSelection.Load(profile);
            selection.Mods["budget"] = true;
            selection.Save(profile);
            var result = Install("{\"id\":\"budget\",\"enabled\":true,\"" + field + "\":\"source\"}");
            var after = ContentSelection.Load(profile);
            Check(result.RequiresApproval && !result.Selected && !after.Mods["budget"] && after.Mods["other"],
                "importing " + field + " needs explicit consent, including a replacement of an enabled mod");
        }
    }
}
