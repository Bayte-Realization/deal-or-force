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
