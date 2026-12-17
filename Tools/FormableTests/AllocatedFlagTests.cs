using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

internal static class AllocatedFlagTests
{
    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Allocated flag: " + description);
        Console.WriteLine("PASS allocated flag: " + description);
    }

    [TestSuite("--historical-regional-flags-only", Order = 3208, IncludeInDefaultRun = false,
        Description = "Period art and deterministic regional standards for secessions and factions")]
    public static void HistoricalRegionalFlags()
    {
        SpriteCatalog.Load();
        FlagCatalog.ResetCatalog();
        FlagDesignCatalog.ResetCatalog();
        var c = new Campaign(42) { HistoryFolder = "1619", Date = new GameDate(1623, 9, 1) };
        var rus = c.AddNation(new Nation { Tag = "RUS", MapIndex = 7 });
        var ott = c.AddNation(new Nation { Tag = "OTT", MapIndex = 8 });
        var eng = c.AddNation(new Nation { Tag = "ENG", MapIndex = 9 });
        var state = c.Random.State;
        Nation Branch(Nation parent, string tag, string region) => new()
        {
            Tag = tag, MapIndex = 1220, Name = "rising:front:" + parent.Tag,
            SecededFromId = parent.Id, RevoltParentId = parent.Id, FoundedInRevolt = "civil_war",
            FoundNameKind = "region", FoundNameId = region,
            Ideology = "communism", Government = "one_party_state"
        };
        byte[] Draw(Nation n)
        {
            var sprite = FlagCatalog.Resolve(c, n);
            var direct = FlagCatalog.DisplayOverride(c, n, "flag_" + FlagCatalog.Slug(n.Tag), true, out var draw);
            Check(sprite == "" && draw && direct == "" && FlagCatalog.NeedsRegionalBanner(c, n, sprite),
                $"{n.Tag} uses regional art instead of a modern political or movement sprite ({sprite})");
            var art = OpeningBanners.Standard(c, n, OpeningBanners.RegionalPeriod(c)).Draw();
            return art.Render(64).Pixels;
        }
        try
        {
            var northwest = Branch(rus, "BLA", "novgorod");
            var north = Draw(northwest);
            Check(north.SequenceEqual(Draw(northwest)), "same origin, same rendering");
            Check(!north.SequenceEqual(Draw(Branch(rus, "PSK", "pskov"))), "neighbouring origins differ");
            var osman = Draw(Branch(ott, "TUR", "adrianople"));
            var british = Draw(Branch(eng, "GBR", "york"));
            Check(!osman.SequenceEqual(british) && !osman.SequenceEqual(north) && !british.SequenceEqual(north),
                "Ottoman, English and Muscovite branches have distinct standards");
            var restored = Branch(ott, "BLA", "sco");
            restored.FoundNameKind = "tag";
            Check(FlagCatalog.Resolve(c, restored) == FlagCatalog.Resolve(c, new Nation { Tag = "SCO" }) &&
                FlagCatalog.Resolve(c, restored).Length > 0, "a known historical identity takes its dated art");
            var local = new FlagDesign { Id = "flag_region_novgorod_1619" };
            FlagDesignCatalog.Put(local);
            Check(FlagCatalog.Resolve(c, northwest) == local.Id &&
                !FlagCatalog.NeedsRegionalBanner(c, northwest, local.Id), "dated mod art replaces generated cloth");
            northwest.CustomFlag = "flag_fra";
            Check(FlagCatalog.Resolve(c, northwest) == "flag_fra", "explicit campaign flags still win");
            northwest.CustomFlag = "";
            c.HistoryFolder = "1854";
            Check(OpeningBanners.RegionalPeriod(c) == "1854" && !north.SequenceEqual(Draw(northwest)),
                "the industrial bookmark uses its own collection");
            c.HistoryFolder = "2024";
            Check(!OpeningBanners.TryResolve(c, northwest, out _) && state == c.Random.State,
                "modern resolver untouched and no game RNG consumed");
        }
        finally { FlagDesignCatalog.ResetCatalog(); }
    }

    [TestSuite("--allocated-flags-only", Order = 3147, IncludeInDefaultRun = true,
        Description = "A new secession cannot inherit the banner of another bookmark's movement by tag collision")]
    public static void Run()
    {
        SpriteCatalog.Load();
        FlagCatalog.ResetCatalog();
        FlagDesignCatalog.ResetCatalog();
        DemographyCatalog.ResetCatalog();
        var c = ExclaveSupplyTests.Rack();
        var before = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        // Exact identity fields from an observer campaign started in 1986.
        var n = new Nation
        {
            Id = 274, Tag = "BLA", Iso = "BLA", MapIndex = 1057, Name = "Republic of Belarus",
            FoundNameKind = "culture", FoundNameId = "belarusian",
            SecededFromId = 202, ReleasedFromId = 202, RevoltParentId = 202,
            DeclaredReligion = "orthodox", DeclaredCulture = "belarusian",
            Government = "one_party_state", Ideology = "communism"
        };
        var sprite = FlagCatalog.Resolve(c, n);
        Check(sprite == "flag_blr_communism", "BLA is Belarus under this government, got " + sprite);
        Check(FlagCatalog.ResolvePreview(c, n, "parliamentary_republic", "liberalism") == "flag_blr",
            "preview uses the same canonical country family");
        Check(!FlagCatalog.NeedsRegionalBanner(c, n, sprite), "authored national art reaches the screen");
        Check(FlagCatalog.Resolve(c, new Nation { Tag = "BLA", Movement = new MovementState { Id = "baloch_liberation_army" } }) == "flag_bla",
            "the real movement keeps its own banner");
        n.CustomFlag = "flag_bla";
        Check(FlagCatalog.Resolve(c, n) == "flag_bla", "explicit sprite wins");
        n.CustomFlag = "";
        n.FoundNameKind = "land";
        n.FoundNameId = "siberia";
        var fallback = FlagCatalog.Resolve(c, n);
        Check(!fallback.StartsWith("flag_bla", StringComparison.Ordinal) && FlagCatalog.NeedsRegionalBanner(c, n, fallback),
            "a regional secession gets its regional banner, got " + fallback);
        n.FoundNameKind = "culture";
        n.FoundNameId = n.DeclaredCulture = "ukrainian";
        Check(FlagCatalog.Resolve(c, n) == "flag_ukr_communism", "mapping is general across cultures");
        Check(before == CampaignFingerprint.Of(c) && random == c.Random.State && n.Tag == "BLA" && n.Ideology == "communism",
            "resolving and previewing do not mutate the country or campaign");
        try
        {
            var errors = new List<string>();
            SpriteCatalog.Merge("""{"flag_bla": "gfx/flags/custom.png"}""", "user://mods/example", "fixture", errors);
            Check(errors.Count == 0 && FlagCatalog.Resolve(c, n) == "flag_bla", "mod asset overrides remain usable");
        }
        finally { SpriteCatalog.Load(force: true); }
    }
}
