using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Documents;
using System.Windows.Media;
using DealOrForce.Launcher;
using DealOrForce.Simulation;

internal static class ArchiveChecks
{
    public static void SwitchReleases(Action<bool, string> check, string temporary)
    {
        const string current = "0.12.4.6";
        var root = Path.Combine(temporary, "release archive");
        var docs = Path.Combine(root, "docs");
        var shipped = Path.Combine(root, "changelogs");
        IReadOnlyList<Changelog.Release> Load() => Changelog.Archive(root, current, "-test");
        check(Load().Count == 0, "A missing archive and missing root notes leave the empty state");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "CHANGELOG.md"), "root EN");
        File.WriteAllText(Path.Combine(root, "CHANGELOG.ru.md"), "root RU");
        var single = Load().Single();
        check(single.Label == current + "-test" && single.Read(true)?.Markdown == "root RU" &&
              single.Read(false)?.Markdown == "root EN", "Both installed translations work without an archive directory");

        Directory.CreateDirectory(docs);
        Directory.CreateDirectory(shipped);
        void Write(string folder, string id, string text) => File.WriteAllText(Path.Combine(folder, $"CHANGELOG_{id}.md"), text);
        Write(docs, current + "_RU", "development RU");
        Write(shipped, current + "_RU", "installed RU");
        Write(shipped, "0.12.2.1_EN", "previous EN");
        Write(docs, "0.12.2.1_RU", "previous RU");
        Write(shipped, "0.11.8.8_RU", "only RU");
        Write(docs, "0.10.2.10_EN", "ten EN");
        Write(shipped, "0.10.2.2_EN", "two EN");
        foreach (var invalid in new[] { "0.9.4.3_EN", "0.11.2.2_FR", "0.10.foo_RU", "0.11.8.10-test_RU", "0.11.3.2_EN_copy" })
            Write(shipped, invalid, "ignore");
        var releases = Load();
        check(releases.Select(r => r.Label).SequenceEqual([current + "-test", "0.12.2.1", "0.11.8.8", "0.10.2.10", "0.10.2.2"]),
            "One row per release, installed first, numeric order in 0.10 through 0.12, no decoys");
        check(releases[0].Read(true)?.Markdown == "installed RU" && releases[0].Read(false)?.Markdown == "root EN" &&
              releases[1].Read(false)?.Markdown == "previous EN" && releases[1].Read(true)?.Markdown == "previous RU" &&
              releases[3].Read(false)?.Markdown == "ten EN" && releases[0].Read(true)?.Markdown == "installed RU",
            "Switch version and language in both directions, prefer the package and retain legacy docs");
        check(!releases[2].HasLanguage(false) && releases[2].Read(false) is { Russian: true, Markdown: "only RU" },
            "Missing translation falls back to the same historical release and reports the actual language");
        File.Delete(Path.Combine(shipped, "CHANGELOG_0.11.8.8_RU.md"));
        check(releases[2].Read(true) is null, "A removed historical file never shows today's notes");
        File.WriteAllText(Path.Combine(root, "project.godot"), "");
        check(Load()[0].Read(true)?.Markdown == "development RU", "A source checkout reads docs over a staged package");
    }

    public static void ProjectFiles(Action<bool, string> check, string root)
    {
        var archive = Changelog.Archive(root, GameBuildInfo.Version, GameBuildInfo.VersionSuffix);
        var files = Directory.GetFiles(Path.Combine(root, "docs"), "CHANGELOG_*.md")
            .Where(p => Regex.IsMatch(Path.GetFileName(p), @"^CHANGELOG_0\.1[012]\.\d+\.\d+_(EN|RU)\.md$")).ToList();
        check(archive.Any(r => !r.Current && r.Number == "0.12.4.4"), "0.12.4.4 remains a separate historical entry");
        check(archive.Any(r => !r.Current && r.Number == "0.12.2.1"), "0.12.2.1 remains a separate historical entry");
        check(archive[0].Current && archive[0].Label == GameBuildInfo.Version + GameBuildInfo.VersionSuffix,
            "The installed release comes first");
        check(archive.Any(r => r.Number.StartsWith("0.10.")), "0.10 notes are still available");
        check(archive.Any(r => r.Number.StartsWith("0.11.")), "0.11 notes are still available");
        check(files.Count == archive.Count * 2, "All historical versions have English and Russian source files");
        foreach (var entry in archive)
        foreach (var ru in new[] { true, false })
        {
            var file = Path.Combine(root, "docs", $"CHANGELOG_{entry.Number}_{(ru ? "RU" : "EN")}.md");
            var page = entry.Read(ru);
            check(files.Contains(file) && page?.Russian == ru && page.Markdown == File.ReadAllText(file),
                $"Full source text available for {Path.GetFileName(file)}");
        }
    }

    public static void LongDocument(Action<bool, string> check)
    {
        var lines = Enumerable.Range(1, 1500).Select(i => $"Строка {i} · Release notes in English · раздел об изменениях").ToArray();
        var doc = LauncherNotes.Render(string.Join("\r\n\r\n", lines), Brushes.Wheat, Brushes.White, Brushes.Gray, Brushes.SkyBlue);
        var shown = new TextRange(doc.ContentStart, doc.ContentEnd).Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        check(shown.SequenceEqual(lines), "The scrollable document includes every paragraph, in order, even after 64 KiB");
    }
}
