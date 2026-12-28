// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class SyriaGeographyTests
{
    [TestSuite("--syria-geography-only", Order = 3426, IncludeInDefaultRun = false,
        Description = "Checks 2024 control in northern Syria and both land borders of the Syrian Interim Government.")]
    public static void Run()
    {
        var previous = MapCatalog.ActiveMapId;
        try
        {
            foreach (var id in new[] { MapCatalog.CompactId, MapCatalog.TacticalId, MapCatalog.StandardId })
            {
                if (!MapCatalog.SetActiveMap(id)) throw new Exception($"Missing map {id}");
                ProvinceOwnership.ResetCatalog();
                var campaign = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 42);
                new ModLoader().ApplyCampaignData(campaign);
                if (!ScenarioWorldCheck.AttachMap(campaign, out var error)) throw new Exception($"{id} {error}");
                CheckCities(campaign, id);
                CheckOpening(campaign, id);
                Console.WriteLine($"PASS {id} Syria 2024, 14 cities and land routes");
            }
        }
        finally
        {
            MapCatalog.SetActiveMap(previous);
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ProvinceOwnership.ResetCatalog();
            new ModLoader().ApplyCampaignData(Campaign.CreateBootstrap(42));
        }
    }

    private static void CheckOpening(Campaign c, string id)
    {
        var government = c.NationByTag("SYR");
        var north = c.NationByTag("SDF");
        var interim = c.NationByTag("SIG");
        var idlib = c.NationByTag("HTS");
        foreach (var party in new[] { north, interim, idlib })
        {
            var pair = CampaignDiplomacy.Peek(c, party.Id, government.Id);
            if (pair is null || pair.TruceUntil > c.ElapsedDays || CampaignDiplomacy.AtWar(c, party.Id, government.Id))
                throw new Exception($"{id} {party.Tag} entered a war or a calendar lock with Damascus");
            if (!Reintegration.IsBreakawayOf(party, government) || CultureUnion.BornInPlay(party) ||
                Consolidation.IsSplinterOrShard(c, party))
                throw new Exception($"{id} {party.Tag} lost its status as a historical faction");
            if (!CampaignDiplomacy.CanDeclareWar(c, party.Id, government.Id, out var reason) ||
                !CampaignDiplomacy.CanDeclareWar(c, government.Id, party.Id, out reason))
                throw new Exception($"{id} {party.Tag} cannot reopen its own front in both directions. {reason}");
        }
        float Tension(Nation a, Nation b) => CampaignDiplomacy.Peek(c, a.Id, b.Id)?.Tension ?? -1f;
        if (Tension(idlib, government) < c.Defines.TensionClashesAt ||
            Tension(interim, north) < c.Defines.TensionClashesAt ||
            Tension(interim, government) < c.Defines.TensionCrisisAt ||
            Tension(north, government) >= c.Defines.TensionCrisisAt ||
            Tension(north, government) < c.Defines.TensionFrictionAt)
            throw new Exception($"{id} distinct contact lines collapsed to one escalation level");
        if (interim.IsSubject || !Factions.Of(interim).Patrons.Contains("TUR") || !Factions.Of(north).Patrons.Contains("USA"))
            throw new Exception($"{id} starting patrons and political independence diverged");
        Console.WriteLine($"PASS {id} Syria 2024, six declaration paths, independent factions and separate tensions");
    }

    private static void CheckCities(Campaign campaign, string id)
    {
        var map = campaign.ProvinceMap;
        // Test the city pixel itself. A nearest-province fallback can cross the frontier.
        int City(string name, double longitude, double latitude, string tag)
        {
            int x = (int)((longitude + 180) * map.Width / 360);
            int y = (int)((90 - latitude) * map.Height / 180);
            int p = map.CellToProvince[y * map.Width + x];
            var expected = campaign.NationByTag(tag)?.MapIndex;
            if (p == 0 || map.IsWater(p) || map.ProvinceToNation[p] != expected || campaign.ProvinceController[p] != expected)
                throw new Exception($"{id} {name} province {p} must be owned and controlled by {tag}");
            return p;
        }

        // UN A/HRC/55/64, annex II. The Turkish-backed areas are separated by Kobani.
        var west = Area(map, City("Azaz", 37.040, 36.590, "SIG"));
        var east = Area(map, City("Tell Abyad", 38.953, 36.697, "SIG"));
        var turkey = campaign.NationByTag("TUR").MapIndex;
        bool BordersTurkey(HashSet<int> area) =>
            area.Any(p => map.LandNeighbors[p].Any(n => !map.IsWater(n) && map.ProvinceToNation[n] == turkey));
        if (west.Overlaps(east) || !BordersTurkey(west) || !BordersTurkey(east))
            throw new Exception($"{id} both separate SIG areas must have a land border with Turkey");
        if (!west.Contains(City("Afrin", 36.870, 36.510, "SIG")) ||
            !west.Contains(City("Al-Bab", 37.517, 36.370, "SIG")) ||
            !west.Contains(City("Jarabulus", 38.012, 36.818, "SIG")) ||
            !east.Contains(City("Ras al-Ayn", 40.074, 36.850, "SIG")))
            throw new Exception($"{id} SIG border districts are disconnected");
        var sdf = Area(map, City("Kobani", 38.353, 36.890, "SDF"));
        if (!sdf.Contains(City("Manbij", 37.953, 36.524, "SDF")) ||
            !sdf.Contains(City("Raqqa", 39.010, 35.950, "SDF")) ||
            !sdf.Contains(City("Ayn Issa", 38.860, 36.385, "SDF")) ||
            !sdf.Contains(City("Tall Tamr", 40.370, 36.660, "SDF")))
            throw new Exception($"{id} the SDF corridor south of Tell Abyad is broken");
        City("Idlib", 36.630, 35.931, "HTS");
        if (!Area(map, City("Aleppo", 37.157, 36.203, "SYR")).Contains(City("Damascus", 36.290, 33.510, "SYR")))
            throw new Exception($"{id} Aleppo lost its land route to Damascus");
    }

    private static HashSet<int> Area(ProvinceTopology map, int start)
    {
        var found = new HashSet<int> { start };
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.TryDequeue(out var p))
            foreach (var next in map.LandNeighbors[p])
                if (!map.IsWater(next) && map.ProvinceToNation[next] == map.ProvinceToNation[start] && found.Add(next))
                    queue.Enqueue(next);
        return found;
    }
}
