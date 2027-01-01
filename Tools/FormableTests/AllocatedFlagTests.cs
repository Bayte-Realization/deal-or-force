using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class AllocatedFlagTests
{
    private const string RebelFlag = "flag_formable_union_state_liberalism";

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
        var c = new Campaign(42)
        {
            HistoryFolder = "1619", Date = new GameDate(1623, 9, 1),
            ScenarioMeta = new() { EraSet = EraSets.DefaultSetId, Era = "confessional" },
            ScenarioFlags = new() { ScenarioWorld.AuthoritativeProvinces }
        };
        LateModernEra.Start(c);
        var rus = c.AddNation(new Nation { Tag = "RUS", MapIndex = 7 });
        var ott = c.AddNation(new Nation { Tag = "OTT", MapIndex = 8 });
        var eng = c.AddNation(new Nation { Tag = "ENG", MapIndex = 9 });
        var state = c.Random.State;
        try
        {
            var northwest = c.AddNation(Branch(rus, "BLA", "novgorod"));
            CountryNames.Remember(c);
            Check(northwest.StartGovernment == northwest.Government && northwest.Evolution is null &&
                OpeningBanners.PeriodFor(c, northwest) == "1619", "before assessment a new branch uses today's collection");
            var north = Draw(c, northwest);
            StateEvolution.Assess(northwest, 1, "confessional", 1, 0, false);
            Check(north.SequenceEqual(Draw(c, northwest)), "same origin, same rendering");
            Check(!north.SequenceEqual(Draw(c, Branch(rus, "PSK", "pskov"))), "neighbouring origins differ");
            var osman = Draw(c, Branch(ott, "TUR", "adrianople"));
            var british = Draw(c, Branch(eng, "GBR", "york"));
            Check(!osman.SequenceEqual(british) && !osman.SequenceEqual(north) && !british.SequenceEqual(north),
                "Ottoman, English and Muscovite branches have distinct standards");
            VerifyDatedArt(c, northwest, ott);
            Check(north.SequenceEqual(Draw(c, northwest)), "removing the workshop layer restores the same early pixels");
            var later = VerifyFoundingEra(c, northwest, north);
            var recent = Branch(rus, "BLA", "novgorod");
            Check(OpeningBanners.PeriodFor(c, recent) == "" && !OpeningBanners.TryResolve(c, recent, out _),
                "a newly born modern branch is not assigned the campaign's opening collection");

            // Standalone bookmarks have no continuous clock in this fallback probe.
            c.HistoricalEra = null;
            c.HistoryFolder = "1854";
            Check(OpeningBanners.RegionalPeriod(c) == "1854" && later.SequenceEqual(Draw(c, recent)),
                "the industrial bookmark uses its own collection");
            c.HistoryFolder = "2024";
            Check(!OpeningBanners.TryResolve(c, recent, out _), "modern branch leaves the historical resolver");
            Check(!OpeningBanners.TryResolve(c, northwest, out _), "modern bookmark skips dated art");
            Check(state == c.Random.State, "rendering consumes no game RNG");
        }
        finally { FlagDesignCatalog.ResetCatalog(); }
    }

    private static Nation Branch(Nation parent, string tag, string region) => new()
    {
        Tag = tag, MapIndex = 1220, Name = "rising:front:" + parent.Tag,
        SecededFromId = parent.Id, RevoltParentId = parent.Id, FoundedInRevolt = "civil_war",
        FoundNameKind = "region", FoundNameId = region,
        Ideology = "communism", Government = "one_party_state"
    };

    private static byte[] Draw(Campaign c, Nation n)
    {
        var sprite = FlagCatalog.Resolve(c, n);
        var direct = FlagCatalog.DisplayOverride(c, n, "flag_" + FlagCatalog.Slug(n.Tag), true, out var draw);
        Check(sprite == "" && draw && direct == "" && FlagCatalog.NeedsRegionalBanner(c, n, sprite),
            $"{n.Tag} uses regional art instead of a modern political or movement sprite ({sprite})");
        var art = OpeningBanners.Standard(c, n, OpeningBanners.PeriodFor(c, n)).Draw();
        return art.Render(64).Pixels;
    }

    private static void VerifyDatedArt(Campaign c, Nation northwest, Nation ott)
    {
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
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(3, 0, 0, 0, 0));
        StateEvolution.Assess(northwest, 2, "industrial", 1, 0, false);
        Check(OpeningBanners.RegionalPeriod(c) == "1854" && OpeningBanners.PeriodFor(c, northwest) == "1619" &&
            FlagCatalog.Resolve(c, northwest) == local.Id, "an older branch still looks up its original workshop art");
        FlagDesignCatalog.ResetCatalog();
    }

    private static byte[] VerifyFoundingEra(Campaign c, Nation northwest, byte[] north)
    {
        // Hold the origin and tag constant to isolate the effect of the founding era.
        var industrial = northwest.FlagPoliticsPreview("", "");
        industrial.Evolution = null;
        Check(industrial.StartGovernment == industrial.Government && OpeningBanners.PeriodFor(c, industrial) == "1854",
            "a new branch uses the available collection before its first assessment");
        var later = Draw(c, industrial);
        Check(!north.SequenceEqual(later), "founding a branch in the industrial era changes the design");
        StateEvolution.Assess(industrial, 3, "industrial", 1, 0, false);
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(5, 0, 0, 0, 0));
        StateEvolution.Assess(northwest, 4, "total_war", 1, 0, false);
        StateEvolution.Assess(industrial, 4, "total_war", 1, 0, false);
        Check(OpeningBanners.RegionalPeriod(c) == "", "total war has no current period collection");
        Check(OpeningBanners.PeriodFor(c, northwest) == "1619", "the early branch keeps its founding period");
        Check(OpeningBanners.PeriodFor(c, industrial) == "1854", "the industrial branch keeps its founding period");
        Check(north.SequenceEqual(Draw(c, northwest)), "the early pixels survive total war");
        Check(later.SequenceEqual(Draw(c, industrial)), "the industrial pixels survive total war");
        return later;
    }

    [TestSuite("--settled-regional-flags-only", Order = 3289, IncludeInDefaultRun = false,
        Description = "A settled regional state no longer inherits the former civil war flag")]
    public static void SettledRegionalFlags()
    {
        SpriteCatalog.Load();
        FlagCatalog.ResetCatalog();
        FlagDesignCatalog.ResetCatalog();
        DemographyCatalog.ResetCatalog();
        var c = new Campaign(42) { HistoryFolder = "2024" };
        var parent = c.AddNation(new Nation { Tag = "RUS", MapIndex = 7, Name = "Union State",
            FormedNationId = "union_state", Government = "provisional_government", Ideology = "libertarianism" }, player: true);
        var other = c.AddNation(new Nation { Tag = "CHN", Name = "China", MapIndex = 8 });
        var n = c.AddNation(new Nation
        {
            Tag = "R09", MapIndex = 1072, Name = "rising:council:RUS:Union State",
            FoundNameKind = "culture_adj", FoundNameId = "han", FoundNameForm = "federation",
            FoundNameBase = "Chinese", FoundedInRevolt = "discontent", Ideology = "libertarianism",
            Government = "federation", SecededFromId = parent.Id, ReleasedFromId = parent.Id, RevoltParentId = parent.Id
        });
        var before = FlagCatalog.VisualStateHash(c);
        var rebel = FlagCatalog.Resolve(c, n);
        Check(rebel == RebelFlag, "unsettled civil branch, got " + rebel);
        n.NameSettledDay = 0;
        var fingerprint = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        var sprite = FlagCatalog.Resolve(c, n);
        Check(FlagCatalog.CivilWarParentTag(n) == "rus", "the original rising key is preserved");
        Check(FlagCatalog.CivilWarParentTag(c, n) == "", "the settled state has no active civil parent");
        Check(sprite == "" && FlagCatalog.NeedsRegionalBanner(c, n, sprite), "no Union State or China alias");
        Check(FlagCatalog.ResolvePreview(c, n, "federation", "libertarianism") == sprite, "preview uses the same flag");
        Check(!FlagCatalog.UsesAllocatedFlagTag(n), "the state evolution predicate is unchanged");
        Check(before != FlagCatalog.VisualStateHash(c), "settlement invalidates the displayed flag");
        Check(random == c.Random.State, "resolving and previewing consume no game RNG");
        Check(fingerprint == CampaignFingerprint.Of(c), "the save fingerprint is unchanged");
        VerifyCivilOpposition(c, n, parent, other);
        VerifySettledBoundaries(c, n);
        VerifySettledOverrides(c, n);
    }

    private static void VerifyCivilOpposition(Campaign c, Nation n, Nation parent, Nation other)
    {
        var foreign = new StrategicWar { Id = 0, AttackerId = n.Id, DefenderId = other.Id };
        foreign.AttackerAllies.Add(parent.Id);
        c.Wars.Add(foreign);
        c.MarkWarsChanged();
        Check(FlagCatalog.Resolve(c, n) == "", "an unrelated war does not revive the parent");
        var civil = new StrategicWar { Id = 1, AttackerId = parent.Id, DefenderId = other.Id, CivilConflict = true };
        civil.DefenderAllies.Add(n.Id);
        c.Wars.Add(civil);
        c.MarkWarsChanged();
        var during = FlagCatalog.VisualStateHash(c);
        Check(FlagCatalog.Resolve(c, n) == RebelFlag, "civil opposition through an ally retains the rebel flag");
        civil.DefenderAllies.Clear();
        civil.DefenderId = n.Id;
        c.MarkWarsChanged();
        Check(FlagCatalog.Resolve(c, n) == RebelFlag, "direct civil opposition retains the rebel flag");
        civil.Ended = true;
        c.MarkWarsChanged();
        Check(FlagCatalog.Resolve(c, n) == "" && during != FlagCatalog.VisualStateHash(c),
            "peace with the parent invalidates the banner during a foreign war");
    }

    private static void VerifySettledBoundaries(Campaign c, Nation n)
    {
        bool Unchanged() => !FlagCatalog.UsesSettledRegionalBanner(c, n);
        n.Government = "provisional_government";
        Check(Unchanged(), "provisional authorities keep the original flag family");
        n.Government = "federation";
        n.FactionId = "fixture";
        Check(Unchanged(), "factions still use their own rules");
        n.FactionId = "";
        n.Movement = new MovementState { Id = "fixture" };
        Check(Unchanged(), "movements are unaffected");
        n.Movement = null;
        n.CustomFlagDesignJson = "{}";
        Check(Unchanged(), "a campaign design keeps priority");
        n.CustomFlagDesignJson = "";
        n.FormedNationId = "fixture";
        Check(Unchanged(), "proclaimed nations keep their flag family");
        n.FormedNationId = "";
        c.HistoryFolder = "1619";
        Check(Unchanged(), "historical banners remain in their own resolver");
        c.HistoryFolder = "2024";
        Check(!Unchanged(), "the modern independent state is eligible");
    }

    private static void VerifySettledOverrides(Campaign c, Nation n)
    {
        n.CustomName = "Custom";
        Check(!FlagCatalog.UsesSettledRegionalBanner(c, n), "custom naming stays outside the new rule");
        n.CustomName = "";
        n.SubjectType = "puppet";
        Check(!FlagCatalog.UsesSettledRegionalBanner(c, n), "subjects are excluded");
        n.SubjectType = "";
        n.CustomFlag = "flag_chn";
        Check(FlagCatalog.Resolve(c, n) == "flag_chn", "explicit sprite wins");
        n.CustomFlag = "";
        n.FoundNameKind = "region";
        n.FoundNameId = "fixture";
        Check(FlagCatalog.Resolve(c, n) == "" && FlagCatalog.NeedsRegionalBanner(c, n, ""),
            "a settled region follows the same regional fallback");
        n.FoundNameKind = "culture_adj";
        n.FoundNameId = "han";
        try
        {
            var errors = new List<string>();
            SpriteCatalog.Merge("""{"flag_culture_han":"gfx/flags/local.png"}""", "user://mods/example", "fixture", errors);
            Check(errors.Count == 0 && FlagCatalog.Resolve(c, n) == "flag_culture_han" &&
                !FlagCatalog.NeedsRegionalBanner(c, n, "flag_culture_han"), "mod culture art wins over geometry");
            SpriteCatalog.Merge("""{"flag_r09":"gfx/flags/custom.png"}""", "user://mods/example", "fixture", errors);
            Check(errors.Count == 0 && FlagCatalog.Resolve(c, n) == "flag_r09", "mod tag art wins");
        }
        finally { SpriteCatalog.Load(force: true); }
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
