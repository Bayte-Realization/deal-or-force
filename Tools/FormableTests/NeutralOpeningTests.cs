using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class NeutralOpeningTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL neutral opening " + detail);
        Console.WriteLine("PASS neutral opening " + detail);
    }

    [TestSuite("--neutral-opening-only", IncludeInDefaultRun = false,
        Description = "Neutral 1986 and 2024, saved diplomacy and historical restart.")]
    public static void Run()
    {
        var ids = ScenarioLibrary.Discover(Array.Empty<string>(), null).Select(e => e.Id).ToArray();
        Check(ids.FirstOrDefault() == "2024", "the default opening stays first");
        foreach (var year in new[] { "2024", "1986" })
        {
            var index = Array.IndexOf(ids, year);
            Check(index >= 0 && ids.ElementAtOrDefault(index + 1) == year + "_neutral",
                year + " is immediately followed by its neutral start");
        }
        VerifyYear("1986");
        VerifyYear("2024");
    }

    private static void VerifyYear(string year)
    {
        var root = Path.Combine(Path.GetTempPath(), "dof-neutral-" + Guid.NewGuid().ToString("N"));
        try
        {
            var entry = ScenarioLibrary.Find(year + "_neutral");
            Check(entry?.Manifest?.NeutralStart == true && entry.Manifest.Listed, "scenario is playable from the library");
            var control = Historical(year);
            var world = ScenarioLibrary.Create(entry, 42);
            Check(world.ScenarioId == entry.Id && world.Date.Year.ToString() == year &&
                world.Player?.Tag == control.Player?.Tag, year + " date, scenario identity and player");
            if (year == "1986")
                Check(world.NationByTag("SOV") is not null && world.NationByTag("DDR") is not null &&
                    world.NationByTag("DEU") is not null, "1986 keeps the Soviet Union and both German states");
            Check(ScenarioCatalog.LastWorldErrors.Count == 0, "valid history layers " + string.Join(", ", ScenarioCatalog.LastWorldErrors.Take(3)));
            Console.WriteLine($"NEUTRAL before map nations={world.Nations.Count}/{control.Nations.Count} " +
                $"armies={world.Armies.Count}/{control.Armies.Count} capitals={world.Nations.Count(n => n.CapitalName?.Length > 0)}/" +
                $"{control.Nations.Count(n => n.CapitalName?.Length > 0)}");
            Check(world.Nations.Select(n => n.Tag).SequenceEqual(control.Nations.Select(n => n.Tag)),
                "preserves the country roster");
            Check(world.Armies.Count > 0 && world.Armies.Count == control.Armies.Count,
                "preserves starting armies before deployment");
            CheckNeutral(world, "before attaching the map");
            Attach(world);
            CheckNeutral(world, "after deployment");
            Check(world.Nations.All(n => string.IsNullOrEmpty(n.FactionId)), "no factions imported by the map");
            Check(world.ProvinceController.SequenceEqual(world.ProvinceMap.ProvinceToNation) &&
                world.ProvinceOccupation.All(v => v == 0), "owners control their own provinces");
            Check(world.NationByTag("POL") is { } pol && world.ProvinceMap.ProvinceToNation.Contains((ushort)pol.MapIndex),
                "country selection includes Poland and its territory");
            var a = world.NationByTag("KOR").Id;
            var b = world.NationByTag("JPN").Id;
            CampaignDiplomacy.Get(world, a, b).NonAggressionPact = true;
            SaveSystem.Save(root, "first", world, "");
            var restored = SaveSystem.Load(root, "first", "", world.ProvinceMap.ProvinceCount);
            Check(restored.Campaign is not null, "day zero save loads " + restored.Warning);
            Attach(restored.Campaign);
            Check(CampaignDiplomacy.Get(restored.Campaign, a, b).NonAggressionPact, "new pact survives even a same-day reload");
            Check(restored.Campaign.Wars.Count == 0, "history is not seeded twice on load");
            world.IsPaused = false;
            for (var day = 0; day < 14; day++) world.TickDay();
            Check(world.SimulationFault.Length == 0 && world.ElapsedDays == 14, "two weeks advance without a simulation fault");
            Check(world.Relations.Count > 1, "countries are free to establish new relations");
            var historical = Historical(year);
            Check(historical.Wars.Count > 0 && historical.Organizations.Count > 0 &&
                  historical.Nations.Count(n => n.IsSubject) == control.Nations.Count(n => n.IsSubject),
                year + " historical restart restores wars, organizations and the original subject count");
            if (year == "2024") Check(historical.Nations.Any(n => n.IsSubject), "2024 retains subjects");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static Campaign Historical(string year) => year == "2024" ? Campaign.CreateBootstrap(42) :
        ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);

    private static void Attach(Campaign campaign)
    {
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var message), "province topology " + message);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var water, out _))
            map.AttachHydrology(water);
        campaign.AttachProvinceTopology(map);
    }

    private static void CheckNeutral(Campaign world, string phase)
    {
        Check(world.Wars.Count == 0 && world.Battles.Count == 0 && world.Sponsorships.Count == 0, phase + " without war");
        Check(world.Organizations.Count == 0 && world.Nations.All(n => !n.IsSubject) &&
            world.LandArrangements.Count == 0, phase + " without blocs, leases or subjects");
        Check(world.Relations.Values.All(r => r.Stance == DiplomaticStance.Neutral && !r.NonAggressionPact &&
            !r.GuaranteeByA && !r.GuaranteeByB && !r.TradeAgreement) && world.DormantRelations.Count == 0,
            phase + " without inherited diplomatic commitments");
    }
}
