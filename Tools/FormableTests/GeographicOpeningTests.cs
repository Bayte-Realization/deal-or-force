// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Modding;

public static class GeographicOpeningTests
{
    [TestSuite("--geographic-opening-only", IncludeInDefaultRun = false,
        Description = "Check starting armies, detached garrisons and simultaneous fronts without advancing the campaign.")]
    public static void Run()
    {
        var previous = MapCatalog.ActiveMapId;
        try
        {
            foreach (var year in new[] { "1986", "2024" })
            {
                var reference = Roster(Open(year, MapCatalog.StandardId));
                var revised = Open(year, MapCatalog.GeographicId);
                Require(reference.SequenceEqual(Roster(revised)), $"{year} same countries, formations and personnel");
                CheckRegions(revised);
                CheckPosts(revised);
            }
        }
        finally
        {
            MapCatalog.SetActiveMap(previous);
            ProvinceOwnership.ResetCatalog();
        }
    }

    private static Campaign Open(string year, string map)
    {
        Require(MapCatalog.SetActiveMap(map), $"{year} map available: {map}");
        var optIn = map == MapCatalog.GeographicId;
        var pack = MapCatalog.ActiveEntry;
        Require(pack.PreferConnectedDeployment == optIn && pack.CoverOpeningFronts == optIn,
            $"{map} explicit opening policy");
        ProvinceOwnership.ResetCatalog();
        var scenario = ScenarioLibrary.Discover(Array.Empty<string>(), "", true).Single(s => s.Id == year);
        var world = ScenarioLibrary.Create(scenario, 42, 0, null, null);
        new ModLoader().ApplyCampaignData(world);
        if (!ScenarioWorldCheck.AttachMap(world, out var error)) throw new Exception(error);
        Require(world.ElapsedDays == 0 && world.MapId == map, $"{year} day zero on {map}");
        return world;
    }

    private static (string Tag, int Count, long Men)[] Roster(Campaign world)
    {
        var byNation = world.Armies.ToLookup(a => a.NationId);
        return world.Nations.OrderBy(n => n.Tag, StringComparer.Ordinal)
            .Select(n => (n.Tag, byNation[n.Id].Count(), byNation[n.Id].Sum(a => (long)a.Personnel))).ToArray();
    }

    private static void CheckRegions(Campaign world)
    {
        string Region(int province) => world.StateByMapIndex(world.ProvinceMap.ProvinceToState[province])?.Id;
        Require(Region(6094) == "nl_nb" && Region(6495) == "be_vbr", "Middelburg and the Belgian border retain their regions");
        Require(Region(9393) == "abk_x01" && Region(9407) == "abk_x01", "the explicit coastal corrections still apply");
        Require(Region(12140) == "af_bds", "Badakhshan remains part of its scenario region");
        var population = world.NationByTag("NLD").Population + world.NationByTag("BEL").Population;
        Require(population == (world.ScenarioId == "1986" ? 24430000 : 28816905), "a border does not add people to either country");
    }

    private static void CheckPosts(Campaign world)
    {
        foreach (var group in world.Armies.GroupBy(a => a.NationId))
        {
            var nation = world.NationById(group.Key);
            var wars = world.ActiveWars.Where(w => w.Involves(nation.Id)).ToArray();
            if (wars.Length == 0) CheckDetached(world, nation, group);
            if (wars.Length > 1) CheckCoverage(world, nation, group, wars);
        }
        Console.WriteLine($"PASS geographic opening: {world.ScenarioId} garrisons and simultaneous fronts");
    }

    private static void CheckDetached(Campaign world, Nation nation, IEnumerable<Army> armies)
    {
        var seat = CapitalCore.EffectiveProvinceId(world, nation);
        foreach (var post in armies.Where(a => a.ProvinceId != seat).GroupBy(a => a.ProvinceId))
        {
            if (post.Count() <= 1) continue;
            var adjacent = world.ProvinceMap.Neighbors[post.Key];
            if (adjacent.Length > 1 || adjacent.Any(p => world.ProvinceController[p] == nation.MapIndex)) continue;
            if (post.Any(a => a.TemplateId != MilitiaCore.TemplateId))
                throw new Exception($"Regulars stacked on detached post: {nation.Tag} {post.Key}");
        }
    }

    private static void CheckCoverage(Campaign world, Nation nation, IEnumerable<Army> armies, StrategicWar[] wars)
    {
        var positions = armies.Where(a => a.TemplateId != MilitiaCore.TemplateId).Select(a => a.ProvinceId).ToArray();
        if (positions.Length < wars.Length) return;
        foreach (var war in wars)
        {
            var line = war.FriendlyFront(nation.Id).Where(p => world.ProvinceController[p] == nation.MapIndex);
            if (line.Any() && !line.Intersect(positions).Any())
                throw new Exception($"Empty opening front: {nation.Tag} war {war.Id}");
        }
    }

    private static void Require(bool ok, string description)
    {
        if (!ok) throw new Exception("Geographic opening: " + description);
        Console.WriteLine("PASS geographic opening: " + description);
    }
}
