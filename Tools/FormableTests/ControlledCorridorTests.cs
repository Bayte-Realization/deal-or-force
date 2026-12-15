using System;
using System.Linq;
using DealOrForce.Simulation;

static class ControlledCorridorTests
{
    [TestSuite("--controlled-corridor-only", Order = 2711, IncludeInDefaultRun = false,
        Description = "A live link over foreign land stops automatic disposal without blocking voluntary exchanges.")]
    public static void Run()
    {
        var c = new Campaign(81) { ScenarioId = "controlled_corridor_fixture" };
        Nation Add(int id, string tag, int capital)
        {
            var n = new Nation { Id = id, MapIndex = id + 1, Tag = tag, Name = tag, Treasury = 40,
                Population = 100, CapitalStateMapIndex = capital };
            c.Nations.Add(n);
            return n;
        }
        var a = Add(0, "AAA", 1);
        var b = Add(1, "BBB", 2);
        Add(2, "CCC", 5);
        ushort[] owners = [1, 2, 1, 2, 3, 2, 2, 2];
        var cells = Enumerable.Range(1, owners.Length).Select(i => (ushort)i).ToArray();
        var map = ProvinceTopology.Build(cells, owners, cells.Length, 1, _ => false);
        int P(int region) => map.ProvincesOfState(region)[0];
        // A's legal mainland 1 reaches its pocket 3 through foreign regions 5 and 6.
        // B surrounds 3 and holds its own pocket 4 inside A.
        int[][] edges = [[], [4,5], [3,7,8], [2,7,8,6], [1], [1,6], [5,3,7], [2,3,6], [2,3]];
        foreach (var id in cells)
        {
            map.Neighbors[P(id)] = map.LandNeighbors[P(id)] = edges[id].Select(P).ToArray();
            c.States.Add(new ScenarioState { Id = $"r{id}", Name = $"R{id}", MapIndex = id,
                NationMapIndex = owners[id - 1], Population = id is 3 or 4 ? 8 : 40 });
        }
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap))!.SetValue(c, map);
        var control = (ushort[])map.ProvinceToNation.Clone();
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController))!.SetValue(c, control);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation))!.SetValue(c, new float[control.Length]);
        bool Keep() => Corridors.KeepBorderRegion(c, a, 3);
        if (Keep()) throw new Exception("A detached opening enclave should still be eligible.");
        c.SetProvinceController(P(5), 1);
        c.SetProvinceController(P(6), 1);
        if (!Keep() || Corridors.Pieces(c, a).Count != 2) throw new Exception("Control and ownership were confused.");
        c.SetProvinceController(P(6), 2);
        if (Keep()) throw new Exception("A third party broke the land link.");
        c.SetProvinceController(P(6), 1);
        map.WaterByProvince[P(5)] = true;
        if (Keep()) throw new Exception("Water should interrupt a land route.");
        map.WaterByProvince[P(5)] = false;
        if (!Keep()) throw new Exception("Restored link was not detected.");
        if (!Corridors.TryReportSwap(c, a, out _)) throw new Exception("Exchange fixture is not negotiable.");
        if (Corridors.TryExchange(c, a) || Corridors.TryExchange(c, b) || c.DealOffers.Count != 0 ||
            map.ProvinceToNation[P(3)] != 1) throw new Exception("Automatic exchange ignored the controlled link.");
        if (!Corridors.TryReportPore(c, b, out _, out _) || Corridors.TryBuyPores(c, b))
            throw new Exception("A surrounded pocket must not be purchased automatically.");
        var neighbourPocket = c.StateByMapIndex(4);
        neighbourPocket.AcceptanceOf = b.Id;
        BorderDiplomacy.Approach(c, b, a, 1f);
        if (map.ProvinceToNation[P(3)] != 1 || c.DealOffers.Count != 0)
            throw new Exception("Automatic border negotiations ignored the link.");
        c.SetProvinceController(P(5), 3);
        c.SetProvinceController(P(6), 2);
        var state = c.StateByMapIndex(3);
        ConquestAcceptance.ChangedHands(c, state, c.NationById(2), a, asConquest: true, byConsent: false);
        if (!Keep() || Corridors.TryExchange(c, b)) throw new Exception("Detached acquired region was offered automatically.");
        var result = Corridors.ProposeSwap(c, a);
        if (result.Length != 0 || map.ProvinceToNation[P(3)] != 2 || map.ProvinceToNation[P(4)] != 1)
            throw new Exception("Explicit negotiated swap failed: " + result);
        Console.WriteLine("PASS controlled corridor: live control, interruptions, acquired region, both initiators, explicit swap.");
    }
}
