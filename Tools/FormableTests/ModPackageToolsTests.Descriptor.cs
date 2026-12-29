using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using DealOrForce.Modding;

static partial class ModPackageToolsTests
{
    private const string CustomFile = "History/Custom/Port_A/Mine.JSON";
    private static readonly (string Source, string Portable)[] ScenarioFiles =
    [
        ("Scenarios/Port_A/Scenario.JSON", "scenarios/Port_A/scenario.json"),
        ("Scenarios/Port_A/world.json", "scenarios/Port_A/world.json"),
        ("History/Diplomacy/Port_A/00_pacts.json", "history/diplomacy/Port_A/00_pacts.json"),
        ("History/Conflicts/Port_A/05_opening_wars.json", "history/conflicts/Port_A/05_opening_wars.json"),
        ("History/Countries/Port_A/00_roster.csv", "history/countries/Port_A/00_roster.csv"),
        ("History/Diplomacy/Port_A/MyTreaties.YAML", "history/diplomacy/Port_A/MyTreaties.YAML"),
        ("Localization/English/scenario_Port_A.json", "localization/english/scenario_Port_A.json"),
        ("Localization/Russian/scenario_Port_A.json", "localization/russian/scenario_Port_A.json"),
        ("assets/Manifest.JSON", "assets/Manifest.JSON")
    ];

    private static void CheckDescriptorCase(string work)
    {
        const string descriptor = """{"id":"Port_A","name":"South Bay"}""";
        var source = Path.Combine(work, "mixed");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "Manifest.JSON"), descriptor);
        foreach (var (name, _) in ScenarioFiles)
        {
            var path = Path.Combine(source, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{}");
        }
        var extra = Path.Combine(source, CustomFile);
        Directory.CreateDirectory(Path.GetDirectoryName(extra)!);
        File.WriteAllText(extra, "{}");
        var exported = ModPackageTools.Export(source, Path.Combine(work, "exports"));
        using (var zip = ZipFile.OpenRead(exported))
        {
            Check(zip.GetEntry("manifest.json") is not null && ScenarioFiles.All(file => zip.GetEntry(file.Portable) is not null),
                "the archive uses portable directory names and preserves original IDs and filenames");
            Check(zip.GetEntry(CustomFile) is not null, "an unknown authored category keeps its exact archive path");
        }
        var installed = ModPackageTools.Import(exported, Path.Combine(work, "clean"), false);
        Check(installed.Id == "Port_A" && File.ReadAllText(Path.Combine(installed.Folder, "manifest.json")) == descriptor,
            "a Windows descriptor round-trips through the package unchanged");

        CheckArchivedDescriptor(work, descriptor, "");
        CheckArchivedDescriptor(work, descriptor, "Ports/");
    }

    private static void CheckArchivedDescriptor(string work, string descriptor, string prefix)
    {
        var path = Path.Combine(work, prefix == "" ? "loose.zip" : "folder.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry(prefix + "MaNiFeSt.Json").Open())) writer.Write(descriptor);
            foreach (var (name, _) in ScenarioFiles)
            {
                using var writer = new StreamWriter(zip.CreateEntry(prefix + name).Open());
                writer.Write("{}");
            }
            using (var writer = new StreamWriter(zip.CreateEntry(prefix + CustomFile).Open())) writer.Write("custom");
        }
        using (var stream = File.OpenRead(path))
            Check(ModPackageTools.PeekId(stream) == "Port_A", "preview reads the same descriptor as import");
        var destination = Path.ChangeExtension(path, "mods");
        var installed = ModPackageTools.Import(path, destination, false);
        var files = Directory.EnumerateFiles(installed.Folder, "*", SearchOption.AllDirectories)
            .Select(name => Path.GetRelativePath(installed.Folder, name).Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
        var missing = ScenarioFiles.Select(item => item.Portable).Append("manifest.json").Except(files, StringComparer.Ordinal).ToArray();
        Check(missing.Length == 0, $"older archive has {missing.Length} missing or mismatched scenario paths");
        // History and history share a directory on Windows. The original reference
        // still needs to resolve on each platform, including case-sensitive systems.
        Check(File.ReadAllText(Path.Combine(installed.Folder, CustomFile)) == "custom",
            "the author's original path still opens custom data");

        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(zip.CreateEntry(prefix + "history/diplomacy/Port_A/00_pacts.json").Open()))
            writer.Write("other");
        Throws<InvalidDataException>(() => ModPackageTools.Import(path, destination, true), "colliding history files cancel the update");
        Check(File.ReadAllText(Path.Combine(installed.Folder, "history/diplomacy/Port_A/00_pacts.json")) == "{}",
            "the installed history stays intact");

        using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
        using (var writer = new StreamWriter(zip.CreateEntry(prefix + "manifest.json").Open()))
            writer.Write("""{"id":"Port_A","name":"Other"}""");
        using (var stream = File.OpenRead(path))
            Throws<InvalidDataException>(() => ModPackageTools.PeekId(stream), "two descriptor spellings are ambiguous at preview");
        Throws<InvalidDataException>(() => ModPackageTools.Import(path, destination, true), "ambiguous update is refused");
        Check(File.ReadAllText(Path.Combine(installed.Folder, "manifest.json")) == descriptor, "ambiguous update preserves the installed mod");
    }
}
