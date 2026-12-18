using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DealOrForce.Modding;
using DealOrForce.Simulation;

/// <summary>
/// Step E2b of docs/ERAS_AND_CHARACTERS_DESIGN_RU.md (8.2, 11): what only 2024 knows lives in
/// history/&lt;category&gt;/2024, and the 2024 world reads it there bit for bit.
///   - the nuclear club (was common/deterrence), the royal houses (was common/dynasties), the capitals
///     (was a table in CapitalCatalog) and the deposit-rich countries (were seven tag lists in
///     EconomyCore) are files of history/deterrence|dynasties|capitals|deposits/2024;
///   - the base world reads them, with the same values the code had (the capitals' points to the bit);
///   - a world with a history of its own that writes none of them and inherits none opens with none of
///     2024's, and one that inherits them reads exactly 2024's;
///   - rulers, factions, opening wars and fleets were moved before (the scenario pipeline), and their
///     folders are still the only place they are written;
///   - the 2024 references are unchanged (FingerprintPartsTests, Scenario2024GoldenTests, and here day 0).
/// </summary>
public static class History2024Tests
{
    // PortAlpha 0.11.0.0 (14 December 2026): Value-Added/Services GDP, adaptive building scale, KOR taxes, Ganghwa Island, nuclear warheads (zero-guard fix moved 17587860662808847500 -> 14506536813504070092UL; was 15578630980274374763UL).
    private const ulong Base2024Seed42DayZero = Scenario2024GoldenTests.UnmappedSeed42Day0;

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("history 2024: " + label);
        Console.WriteLine("PASS history 2024: " + label);
    }

    [TestSuite("--history-2024-only", Order = 3141, IncludeInDefaultRun = true,
        Description = "E2b: 2024's nuclear club, royal houses, capitals and deposit-rich countries live in history/*/2024; the base world reads them bit for bit, a world of its own reads them only if it inherits them")]
    public static void Run()
    {
        try
        {
            NothingOf2024LeftOutside();
            BaseWorldReadsThem();
            OwnWorldReadsItsOwn();
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261208));
        }
        Check(CampaignFingerprint.Of(Campaign.CreateBootstrap(42)) == Base2024Seed42DayZero,
            "2024 opens with its recorded day-0 fingerprint, read from history/*/2024");
    }

    private static void NothingOf2024LeftOutside()
    {
        foreach (var moved in new[] { "deterrence", "dynasties" })
            Check(GameDataLoader.DataFiles("common", moved).Count == 0, $"the base game ships nothing in common/{moved}: 2024's is history/{moved}/2024");
        foreach (var category in new[] { "deterrence", "dynasties", "capitals", "deposits", "countries", "factions", "conflicts", "units" })
            Check(GameDataLoader.DataFiles("history", category, ScenarioHistory.BaseFolder).Count > 0, $"history/{category}/2024 holds 2024's");
        var tagLists = typeof(EconomySystem).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(field => field.Name.EndsWith("RichTags", StringComparison.Ordinal)).Select(field => field.Name).ToList();
        Check(tagLists.Count == 0, "the economy keeps no list of tags in code: " + string.Join(", ", tagLists));
        var tables = typeof(CapitalCatalog).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(field => field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() == typeof(Dictionary<,>)).Select(field => field.Name).ToList();
        Check(tables.Count == 0, "the capitals keep no table in code: " + string.Join(", ", tables));
        var opening = File.ReadAllText(GameDataLoader.DataFiles("history", "conflicts", ScenarioHistory.BaseFolder)
            .First(f => Path.GetFileName(f) == "05_opening_wars.json"));
        Check(opening.Contains("Russo-Ukrainian War", StringComparison.Ordinal), "the Russo-Ukrainian war is a line of history/conflicts/2024");
    }

    private static void BaseWorldReadsThem()
    {
        ScenarioHistory.UseBase();
        Deterrence.ResetCatalog();
        DynastyCatalog.ResetCatalog();
        CapitalCatalog.ResetCatalog();
        var club = Deterrence.Holders;
        Check(club.Count == 9 && new[] { "USA", "RUS", "CHN", "GBR", "FRA", "IND", "PAK", "PRK", "ISR" }.All(club.ContainsKey),
            $"2024's nuclear club is the nine of history/deterrence/2024 ({string.Join(" ", club.Keys.OrderBy(k => k, StringComparer.Ordinal))})");
        Check(DynastyCatalog.DynastyOf("GBR") == "windsor" && DynastyCatalog.Shares("NOR", "DNK") && DynastyCatalog.DynastyOf("USA") == "",
            "2024's royal houses are history/dynasties/2024's: Windsor in London, Glucksburg in Oslo and Copenhagen, none in Washington");
        Check(CapitalCatalog.All.Count == 261, $"2024's capitals are the 261 of history/capitals/2024 ({CapitalCatalog.All.Count})");
        // The points the code had as float literals, compared to the bit.
        Check(CapitalCatalog.TryGet("NIU", out var alofi) && alofi.Name == "Alofi" && alofi.Latitude == -19.0554f && alofi.Longitude == -169.9187f &&
              CapitalCatalog.TryGet("pak", out var islamabad) && islamabad.Name == "Islamabad" && islamabad.Latitude == 33.7019f && islamabad.Longitude == 73.1647f &&
              CapitalCatalog.TryGet("SCR", out var reef) && reef.Latitude == 15.1540f && reef.Longitude == 117.7620f,
            "the capitals' points are the code's float literals to the bit, whatever the case of the tag");
        Check(EconomySystem.RichInDeposit("oil").Count == 15 && EconomySystem.RichInDeposit("oil").Contains("SAU") &&
              EconomySystem.RichInDeposit("uranium").Contains("KAZ") && EconomySystem.RichInDeposit("coal").Contains("POL") &&
              EconomySystem.RichInDeposit("no_such").Count == 0,
            "2024's deposit-rich countries are history/deposits/2024's: Saudi oil, Kazakh uranium, Polish coal");
    }

    private static void OwnWorldReadsItsOwn()
    {
        try
        {
            // A world with a history of its own that writes none of these and inherits none.
            ScenarioHistory.Use("e2b_probe_world");
            Check(Deterrence.Holders.Count == 0 && DynastyCatalog.DynastyOfTag.Count == 0 && CapitalCatalog.All.Count == 0 &&
                  EconomySystem.RichDepositKeys.All(deposit => EconomySystem.RichInDeposit(deposit).Count == 0),
                "a world that writes no nuclear club, houses, capitals or deposits and inherits none has none of 2024's");

            // The same world inheriting them reads exactly 2024's.
            ScenarioHistory.Use("e2b_probe_world", "", new Dictionary<string, string>
            {
                ["deterrence"] = "2024", ["dynasties"] = "2024", ["capitals"] = "2024", ["deposits"] = "2024"
            });
            var inheritedClub = Deterrence.Holders.OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
            var inheritedHouses = DynastyCatalog.DynastyOfTag.OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
            var inheritedCapitals = CapitalCatalog.All.OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
            var inheritedOil = EconomySystem.RichInDeposit("oil").OrderBy(t => t, StringComparer.Ordinal).ToList();
            ScenarioHistory.UseBase();
            Check(inheritedClub.SequenceEqual(Deterrence.Holders.OrderBy(p => p.Key, StringComparer.Ordinal)) &&
                  inheritedHouses.SequenceEqual(DynastyCatalog.DynastyOfTag.OrderBy(p => p.Key, StringComparer.Ordinal)) &&
                  inheritedCapitals.SequenceEqual(CapitalCatalog.All.OrderBy(p => p.Key, StringComparer.Ordinal)) &&
                  inheritedOil.SequenceEqual(EconomySystem.RichInDeposit("oil").OrderBy(t => t, StringComparer.Ordinal)),
                "inheriting them (history_inherits) reads exactly 2024's");
        }
        finally { ScenarioHistory.UseBase(); }

        // The 1986 skeleton writes its own club and inherits the rest: the Union holds the bomb, Russia does not exist.
        var skeleton = ScenarioLibrary.Find(ScenarioPipelineTests.SkeletonId);
        Check(skeleton is not null, "the 1986 skeleton is found");
        var world = ScenarioWorld.Read(skeleton!.ManifestFile);
        try
        {
            ScenarioHistory.Use(world.HistoryFolder, world.Root, world.Inherits);
            Check(Deterrence.Holders.ContainsKey("SOV") && !Deterrence.Holders.ContainsKey("RUS") &&
                  CapitalCatalog.TryGet("FRA", out var paris) && paris.Name == "Paris" && DynastyCatalog.DynastyOf("GBR") == "windsor",
                "the skeleton's club is its own, and its capitals and houses are 2024's by inheritance");
        }
        finally { ScenarioHistory.UseBase(); }
    }
}
