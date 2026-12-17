using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class CourtFlagsTests
{
    private static readonly string[] Tags = { "BOH", "PAP", "PRT", "NAP", "NOG", "KZH", "RUS", "PAL", "KUR", "MAG", "BAM", "BRG", "AAC", "WRT", "FRK" };
    private const string Shuisky = "flag_moscow_shuisky_standard";
    private const string ShuiskySha256 = "5D4C3AAFE1737D1C67BF1E6CF0125AEFBF7C4476429F1C5A8ACE142E29E52B71";

    [TestSuite("--court-flags-only", Order = 3216, IncludeInDefaultRun = false,
        Description = "Fifteen 1619 court flags and Lippe 1854, manual Shuisky standard, RNG and later scenario isolation")]
    public static void Run()
    {
        try
        {
            SpriteCatalog.Load();
            CheckCourt(Start("1619"));
            CheckLater(Start("1854"), "flag_prt_absolute_monarchy");
            CheckLater(Start("2024"), "flag_prt");
        }
        finally
        {
            ScenarioHistory.UseBase();
            FlagDesignCatalog.ResetCatalog();
        }
    }

    private static Campaign Start(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        new ModLoader().ApplyCampaignData(c);
        Require(c.HistoryFolder == year && ScenarioWorldCheck.AttachMap(c, out _),
            $"Cannot attach the {year} scenario map (history {c.HistoryFolder}).");
        return c;
    }

    private static void CheckCourt(Campaign c)
    {
        var before = c.Random.State;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tag in Tags)
        {
            var expected = $"flag_{tag.ToLowerInvariant()}_court_1619";
            Expect(c, tag, expected);
            var file = Picture(expected, ".png");
            var rgb = DataMapPng.LoadRgb(file);
            Require(seen.Add(Convert.ToHexString(SHA256.HashData(rgb.Pixels))),
                $"{tag} repeats an earlier court painting: {file}");
            Console.WriteLine($"PASS 1619 {tag} {expected} {rgb.Width}x{rgb.Height}");
        }

        // Keep the historical JPEG available as an explicit player choice.
        var jpg = Picture(Shuisky, ".jpg");
        Require(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(jpg))) == ShuiskySha256,
            "The original Shuisky JPEG changed.");
        var rus = c.NationByTag("RUS");
        var original = rus.CustomFlag;
        try
        {
            rus.CustomFlag = Shuisky;
            Expect(c, "RUS", Shuisky);
        }
        finally
        {
            rus.CustomFlag = original;
        }
        Expect(c, "RUS", "flag_rus_court_1619");
        Require(c.Random.State == before, "1619 court flag selection advanced the campaign RNG.");
        Console.WriteLine("PASS 1619 original Shuisky JPEG, manual selection, reset and stable RNG");
    }

    private static void CheckLater(Campaign c, string portugal)
    {
        var before = c.Random.State;
        Expect(c, "PRT", portugal);
        Expect(c, "RUS", "flag_rus");
        if (c.HistoryFolder == "1854")
        {
            Expect(c, "PAP", "flag_ita_theocratic_rule");
            Expect(c, "LIP", "flag_lip_court_1854");
            var lip = DataMapPng.LoadRgb(Picture("flag_lip_court_1854", ".png"));
            Require(lip.Width > 0 && lip.Height > 0, "Lippe 1854");
        }

        // Several of the 1619 tags do not exist in these scenarios. Check the actual roster.
        foreach (var n in c.Nations)
        {
            var display = FlagCatalog.DisplayOverride(c, n, "flag_" + n.Tag.ToLowerInvariant(), true);
            var resolved = FlagCatalog.Resolve(c, n);
            Require(!display.EndsWith("_court_1619", StringComparison.OrdinalIgnoreCase) &&
                    !resolved.EndsWith("_court_1619", StringComparison.OrdinalIgnoreCase),
                $"{c.HistoryFolder} {n.Tag} inherited 1619 artwork: {display} / {resolved}");
        }
        Require(before == c.Random.State, $"{c.HistoryFolder} flag selection advanced the campaign RNG.");
        Console.WriteLine($"PASS {c.HistoryFolder} opening flags, no 1619 court art in {c.Nations.Count} entries, stable RNG");
    }

    private static void Expect(Campaign c, string tag, string expected)
    {
        var n = c.NationByTag(tag) ?? throw new InvalidDataException($"Missing {tag} in {c.HistoryFolder}.");
        var resolved = FlagCatalog.Resolve(c, n);
        var direct = FlagCatalog.DisplayOverride(c, n, "flag_" + tag.ToLowerInvariant(), true, out var regional);
        var displayed = direct.Length == 0 ? resolved : direct;
        Require(!regional && displayed == expected && resolved == expected && SpriteCatalog.Has(expected),
            $"{c.HistoryFolder} {tag} expected {expected}, resolved {resolved}, display {displayed}, regional {regional}.");
    }

    private static string Picture(string sprite, string suffix)
    {
        var file = sprite + suffix;
        var texture = SpriteCatalog.TextureOf(sprite);
        Require(texture == "res://game/common/flag_pictures/" + file,
            $"{sprite} routed to {texture} instead of the shipped picture.");
        var path = GameDataLoader.FindDataFile("common", "flag_pictures", file);
        Require(File.Exists(path), $"Missing historical artwork: {file}");
        return path;
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidDataException("Court flags: " + detail);
    }
}