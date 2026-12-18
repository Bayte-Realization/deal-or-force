using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

// Narrow day-zero checks adapted from ca8f44c3, Scenario1986BaselineAuditTests.
// Run in a clean process with the unmodified 1986 scenario.
public static class Scenario1986PopulationParityTests
{
    private const long Population = 4_921_601_360L;
    private const int Seed = 42;

    [TestSuite("--scenario-1986-population-only", Order = 3343, IncludeInDefaultRun = false,
        Description = "Check all 205 authored populations before map attachment and population conservation on three maps.")]
    public static void Run()
    {
        var previous = MapCatalog.ActiveMapId;
        try
        {
            var path = Path.Combine(GameDataLoader.DataFolder("history", "countries", "1986") ?? "", "10_figures.json");
            using var data = StructuredData.ReadDocument(path);
            var figures = data.RootElement.EnumerateObject().ToDictionary(x => x.Name,
                x => (People: x.Value.GetProperty("population").GetInt64(),
                      Urban: x.Value.GetProperty("urbanisation").GetDouble()), StringComparer.OrdinalIgnoreCase);
            Require(figures.Count == 205 && figures.Values.Sum(f => f.People) == Population,
                "Unexpected 1986 baseline. Review the authored roster and figures before changing the expected total.");
            var urbanTarget = figures.Values.Sum(f => f.Urban * f.People) / Population;

            foreach (var map in new[] { MapCatalog.StandardId, MapCatalog.TacticalId, MapCatalog.CompactId })
            {
                Require(MapCatalog.SetActiveMap(map), $"Unavailable map {map}");
                ProvinceOwnership.ResetCatalog();
                var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "").First(e => e.Id == "1986");
                var world = ScenarioLibrary.Create(entry, Seed);
                new ModLoader().ApplyCampaignData(world);
                Require(ScenarioCatalog.LastWorldErrors.Count == 0, string.Join(" / ", ScenarioCatalog.LastWorldErrors.Take(5)));

                foreach (var (tag, figure) in figures)
                {
                    var country = world.NationByTag(tag) ?? throw new Exception($"{map} missing {tag}");
                    var sum = world.StatesOf(country).Sum(s => s.Population);
                    Require(country.Population == figure.People && sum == figure.People,
                        $"{map} {tag} before map: authored={figure.People} nation={country.Population} regions={sum}");
                }
                Require(world.States.Sum(s => s.Population) == Population &&
                        world.States.All(s => (!s.Unclaimed && s.Id != "hm_x01") || s.Population == 0),
                    $"{map} unexpected population in unclaimed or zero-weight regions before attachment");
                var urban = world.States.Sum(s => (double)s.Population * s.Urbanization) / Population;
                Require(Math.Abs(urban - urbanTarget) <= .002, $"{map} urban population share {urban:P4}, expected {urbanTarget:P4}");
                Console.WriteLine($"PASS 1986 {map} seed={Seed} before attachment: {figures.Count} countries, people={Population}, urban={urban:P4}");

                Require(ScenarioWorldCheck.AttachMap(world, out var error), $"{map} {error}");
                CheckAttached(world, map);
            }
        }
        finally
        {
            MapCatalog.SetActiveMap(previous);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(20261207));
        }
    }

    private static void CheckAttached(Campaign world, string map)
    {
        // Opening occupation and factions can redistribute residents. Add unclaimed
        // regions exactly once and do not count exiles or movement memberships twice.
        var owned = world.States.Where(s => !s.Unclaimed && s.NationMapIndex > 0).Sum(s => s.Population);
        var unclaimed = world.States.Where(s => s.Unclaimed).Sum(s => s.Population);
        var landed = world.Nations.Where(n => n.Movement is null && world.HasOwnedLand(n)).Sum(n => n.Population);
        Require(owned == landed && owned + unclaimed == Population && world.States.Sum(s => s.Population) == Population,
            $"{map} after map: owned={owned} landed={landed} unclaimed={unclaimed} expected={Population}");
        Require(world.States.All(s => s.Id != "hm_x01" || s.Population == 0), $"{map} hm_x01 gained residents");

        // A split may leave a dirty population list. Record the raw cache before
        // accessing any lists, then verify the exact per-state view used by saves.
        var store = world.Population;
        Require(store.IsBound, $"{map} population storage missing");
        var raw = ByRegion(store);
        var groups = world.States.ToDictionary(s => s.MapIndex, s => s.PopulationGroups.Sum(g => g.Size));
        var pending = groups.Count(p => p.Value != raw.GetValueOrDefault(p.Key));
        store.EnsureBound(world.States);
        store.FlushExposedStates(world.States);
        var saved = ByRegion(store);
        var mismatches = groups.Where(p => saved.GetValueOrDefault(p.Key) != p.Value).Take(5).ToArray();
        long grouped = groups.Values.Sum();
        Require(mismatches.Length == 0 && saved.Values.Sum() == grouped,
            $"{map} grouped residents differ from the save view: {string.Join(", ", mismatches.Select(p => p.Key))}");
        // StatePartition rounds each group independently. The 100-person bound
        // comes from the original audit, and is never applied to national totals.
        Require(Math.Abs(grouped - Population) <= 100,
            $"{map} excessive group rounding: groups={grouped} expected={Population}");
        Console.WriteLine($"PASS 1986 {map} after attachment: owned={owned} unclaimed={unclaimed} groups={grouped} pendingSlots={pending}");
    }

    private static Dictionary<int, long> ByRegion(PopulationSoA store)
    {
        var ids = store.StateMapIndex;
        var sizes = store.Size;
        var result = new Dictionary<int, long>();
        for (int i = 0; i < sizes.Length; ++i)
            if (sizes[i] > 0) result[ids[i]] = result.GetValueOrDefault(ids[i]) + sizes[i];
        return result;
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("1986 population: " + detail);
    }
}
