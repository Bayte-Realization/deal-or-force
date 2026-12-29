// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class RegionalStandardLayoutTests
{
    [TestSuite("--regional-standard-layout-only", Order = 3221, IncludeInDefaultRun = false,
        Description = "Historical regional flags keep inherited marks without the generic horizontal seal")]
    internal static void Run()
    {
        SpriteCatalog.Load();
        FlagCatalog.ResetCatalog();
        FlagDesignCatalog.ResetCatalog();
        try
        {
            KashmirStandards();
            ExistingArt();
            Console.WriteLine("PASS regional layouts, stable pixels, inherited marks, custom and mod flags");
        }
        finally
        {
            FlagDesignCatalog.ResetCatalog();
            FlagCatalog.ResetCatalog();
        }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Regional standard: " + label);
    }

    private static Nation Branch(Campaign world, string parent, string tag, string origin)
    {
        var founder = world.AddNation(new Nation { Tag = parent, MapIndex = 7 });
        return world.AddNation(new Nation
        {
            Tag = tag, MapIndex = 1144, SecededFromId = founder.Id,
            FoundNameKind = origin == "kashmiri" ? "culture" : "region", FoundNameId = origin,
            DeclaredCulture = "ladakhi", Government = "military_dictatorship", Ideology = "conservatism"
        });
    }

    private static FlagDesign Draw(Campaign world, Nation nation)
    {
        var stem = "flag_" + FlagCatalog.Slug(nation.Tag);
        var sprite = FlagCatalog.DisplayOverride(world, nation, stem, true, out var regional);
        Check(regional && sprite == "" && FlagCatalog.Resolve(world, nation) == "", "counter uses generated art");
        var period = OpeningBanners.PeriodFor(world, nation);
        Check(period == world.HistoryFolder, "founding period");
        return OpeningBanners.Standard(world, nation, period).Draw();
    }

    // These three founding keys previously produced the same large disc and centred stamp.
    private static void KashmirStandards()
    {
        var patterns = new HashSet<string>();
        foreach (var (period, tag, origin, mark) in new[]
        {
            ("1619", "ZQZ", "kashmiri", "stamp_horse"),
            ("1854", "ZQZ", "in_jk", "stamp_peaks"),
            ("1854", "KAS", "in_jk", "stamp_horse")
        })
        {
            var world = new Campaign(42) { HistoryFolder = period };
            var nation = Branch(world, "IND", tag, origin);
            var rng = world.Random.State;
            var art = Draw(world, nation);
            Check(!HasSeal(art), $"generic seal for {period} {tag} {origin}");
            Check(art.Emblems.Exists(e => e.Sprite == mark), "local mark");
            patterns.Add(art.Pattern);
            nation.Name = "Renamed";
            nation.CapitalProvinceId = 51;
            Check(art.Render(60).Pixels.SequenceEqual(Draw(world, nation).Render(60).Pixels), "stable after a move");
            Check(world.Random.State == rng, "game RNG consumed");
        }
        Check(patterns.Count == 3, "different layouts for distinct founding keys");
    }

    private static bool HasSeal(FlagDesign art) =>
        art.Pattern == "horizontal" &&
        art.Emblems.Exists(e => e is { Shape: "disc", Size: >= .7f, X: .5f, Y: .5f }) &&
        art.Emblems.Exists(e => e is { X: .5f, Y: .5f } && e.Sprite.StartsWith("stamp_", StringComparison.Ordinal));

    private static void ExistingArt()
    {
        var japan = new Campaign(42) { HistoryFolder = "1619" };
        var petals = Draw(japan, Branch(japan, "JPN", "ZAB", "jpn"));
        Check(petals.Pattern == "horizontal" && petals.Emblems.Count(e => e.Shape == "disc") >= 5,
            "geometric flower is still available");

        var world = new Campaign(42) { HistoryFolder = "1854" };
        var nation = Branch(world, "IND", "ZQZ", "in_jk");
        var design = new FlagDesign
        {
            Id = "flag_ind_1854", Pattern = "horizontal", Colours = new() { "#083660", "#981445" },
            Emblems = new()
            {
                new FlagEmblem { Shape = "disc", Colour = "#fff2ce", Size = .79f },
                new FlagEmblem { Sprite = "stamp_lotus", Colour = "#083660", Size = .47f }
            }
        };
        var saved = design.ToJson();
        FlagDesignCatalog.Put(design);
        Check(Draw(world, nation).Emblems.Exists(e => e.Sprite == "stamp_lotus"), "inherited mod crest");
        Check(FlagDesignCatalog.Find(design.Id).ToJson() == saved, "parent artwork intact");

        var local = design.Clone();
        local.Id = "flag_region_in_jk_1854";
        FlagDesignCatalog.Put(local);
        Check(FlagCatalog.Resolve(world, nation) == local.Id && HasSeal(FlagDesignCatalog.Find(local.Id)),
            "dated mod artwork with a deliberate seal");
        nation.CustomFlag = "flag_culture_ladakhi";
        Check(FlagCatalog.Resolve(world, nation) == nation.CustomFlag, "manual selection has priority");
        Check(CampaignCosmetics.TryNormaliseFlagDesign(saved, nation.Id, out var document, out var error), error);
        nation.CustomFlagDesignJson = document;
        var restored = CampaignCosmetics.ReadFlagDesign(nation);
        Check(HasSeal(restored) && restored.Render(60).Pixels.SequenceEqual(design.Render(60).Pixels),
            "player's own design retains the original pixels");
        world.HistoryFolder = "2024";
        Check(OpeningBanners.PeriodFor(world, nation) == "", "modern game skips historical drawing");
    }
}
