using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class PeaceCoherenceTests
{
    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("FAIL peace coherence " + detail);
        Console.WriteLine("PASS peace coherence " + detail);
    }

    [TestSuite("--peace-coherence-only", IncludeInDefaultRun = false,
        Description = "AI prices partial occupations, islands, exclaves and war goals at the signing table.")]
    public static void Run()
    {
        // A small goal and a larger occupied region both fit. Taking one province of a
        // third region must not force its unoccupied remainder into the first draft.
        var c = World("12233344449", 2, 3, 4, 5, 6, 7);
        var war = c.Wars[0];
        war.ClaimedStateMapIndex = 2;
        c.StateByMapIndex(3).CoreTags.Add(c.Nations[0].Tag);
        var held = Bill(c, 2, 3, 4, 5, 6);
        var extended = Bill(c, 2, 3, 4, 5, 6, 7, 8, 9, 10);
        Check(held < extended && extended < new PeaceLedger(c, war, 0).Budget, "both price points are attainable");
        Check(Write(c, held).Provinces.SetEquals(new[] { 2, 3, 4, 5, 6 }),
            "an expensive partial occupation leaves every affordable whole occupation in the treaty");
        Check(Write(c, extended).Provinces.SetEquals(Enumerable.Range(2, 9)),
            "a quarter-held region is bought whole when its one ledger bill fits");
        c.Defines.PeaceWholeRegions = false;
        // A one-province salient is kept when it is the war goal.
        war.ClaimedStateMapIndex = 4;
        Check(Write(c, extended).Provinces.SetEquals(Enumerable.Range(2, 6)),
            "province mode keeps the occupied part of the goal without expanding it");
        c.Defines.PeaceWholeRegions = true;
        Check(Write(c, 0).IsEmpty, "no leverage buys no territory or terms");
        war.StartedDay = -3650;
        PeaceNegotiation.Resolve(c, war, 0, PeaceTerms.WhitePeace, requireAcceptance: false);
        Check(war.Ended && Enumerable.Range(2, 10).All(p =>
            c.ProvinceController[p] == 2 && c.ProvinceMap.ProvinceToNation[p] == 2),
            "an agreed white peace restores control without granting occupied land, " + war.LastNegotiation);

        foreach (var occupied in new[] { false, true })
        {
            var goal = World("122229", occupied ? new[] { 2 } : Array.Empty<int>());
            goal.Wars[0].ClaimedStateMapIndex = 2;
            goal.Defines.PeaceShapeReachUnheld = true;
            var price = Bill(goal, 2, 3, 4, 5);
            Check(Write(goal, .01f).Provinces.Count == 0, "an unaffordable goal is left out, occupied=" + occupied);
            Check(Write(goal, price).Provinces.SetEquals(new[] { 2, 3, 4, 5 }),
                "the rounded goal fits exactly, occupied=" + occupied);
        }

        // An existing exclave counts as home. A detached occupied island can be
        // purchased as a homeland, but receives no credit for a land connection.
        var overseas = World("12.13.49", 2, 4, 5);
        overseas.Defines.PeaceShapeAllowCoastalBridgeheads = true;
        overseas.Defines.PeaceShapeBridgeheadKm = 0f;
        overseas.StateByMapIndex(4).CoreTags.Add(overseas.Nations[0].Tag);
        Check(Write(overseas, Bill(overseas, 2, 4)).Provinces.SetEquals(new[] { 2, 4 }),
            "every home border counts while an island costs extra");
        Check(Write(overseas, Bill(overseas, 2, 4, 5)).Provinces.SetEquals(new[] { 2, 4, 5 }),
            "a paid overseas homeland remains eligible");

        // Region 2 also owns an island. Once it is removed, region 3 loses its
        // path to home through 2 even though every province of 3 is occupied.
        var split = World("1239.2", 2, 3, 5);
        Check(Write(split, .01f).Provinces.Count == 0,
            "a disconnected piece cannot carry another region into a free corridor");

        var narrow = World("12.13.14449", 2, 4, 6, 7, 8);
        narrow.Wars[0].ClaimedStateMapIndex = 2;
        narrow.StateByMapIndex(3).CoreTags.Add(narrow.Nations[0].Tag);
        narrow.StateByMapIndex(4).CoreTags.Add(narrow.Nations[0].Tag);
        var allowance = Bill(narrow, 2, 4);
        Check(allowance < Bill(narrow, 2, 4, 6, 7, 8) &&
            Write(narrow, allowance).Provinces.SetEquals(new[] { 2, 4 }),
            "a tight negotiation combines a goal and an affordable homeland without the rest of the front");
        narrow.Wars[0].Limited = true;
        Check(Write(narrow, allowance).Provinces.SetEquals(new[] { 2 }),
            "a limited war still asks only for the declared objective");
    }

    private static PeaceDemand Write(Campaign c, float budget)
    {
        var war = c.Wars[0];
        var d = new PeaceDemand { WarId = war.Id, ProposerId = 0 };
        var ledger = new PeaceLedger(c, war, 0);
        var before = CampaignFingerprint.Of(c);
        AiStatecraft.WriteDemand(c, c.Nations[0], war, ledger, d, budget);
        var rounded = PeaceConference.Round(c, war, d);
        var refusal = d.IsEmpty ? "" : PeaceConference.BlockReason(c, war, d);
        Check(CampaignFingerprint.Of(c) == before && ledger.Cost(rounded) <= budget && refusal.Length == 0,
            $"read-only, signable draft [{string.Join(",", rounded.Provinces)}] at {ledger.Cost(rounded):0.000}/{budget:0.000} {refusal}");
        return rounded;
    }

    private static float Bill(Campaign c, params int[] provinces)
    {
        var d = new PeaceDemand { WarId = c.Wars[0].Id, ProposerId = 0 };
        d.Provinces.UnionWith(provinces);
        return new PeaceLedger(c, c.Wars[0], 0).Cost(d);
    }

    // One row of numbered regions, one province per land cell. A dot is open sea.
    private static Campaign World(string layout, params int[] occupied)
    {
        var c = new Campaign(907) { ScenarioId = "peace_coherence" };
        c.Defines.PeaceWholeRegions = true;
        c.Defines.PeaceCostPerProvince = .5f;
        c.Defines.PeaceShapeReachUnheld = false;
        c.Defines.PeaceShapeAllowCoastalBridgeheads = false;
        c.AddNation(new Nation { Tag = "ONE", Name = "One", MapIndex = 1, Population = 10_000_000,
            Gdp = 100, Treasury = 100, CapitalStateMapIndex = 1, WarSupport = 1 });
        c.AddNation(new Nation { Tag = "TWO", Name = "Two", MapIndex = 2, Population = 20_000_000,
            Gdp = 100, Treasury = 100, CapitalStateMapIndex = 9, WarSupport = 1 });
        var width = layout.Length + 2;
        var states = new ushort[width * 3];
        var owners = new ushort[states.Length];
        var pixels = new byte[states.Length * 3];
        int count = 0;
        for (int i = 0; i < layout.Length; i++)
        {
            if (layout[i] == '.') continue;
            var at = width + i + 1;
            var region = states[at] = (ushort)(layout[i] - '0');
            var owner = owners[at] = (ushort)(region == 1 ? 1 : 2);
            pixels[at * 3 + 2] = (byte)++count;
            if (c.States.Any(s => s.MapIndex == region)) continue;
            c.States.Add(new ScenarioState { Id = "reg" + region, Name = "Region " + region, MapIndex = region,
                NationMapIndex = owner, NationId = c.Nations[owner - 1].Tag,
                Population = region switch { 2 => 1_000, 3 => 1_500_000, 9 => 15_000_000, _ => 1_000_000 } });
        }
        c.AttachProvinceTopology(ProvinceTopology.FromColorRaster(states, owners, width, 3,
            new RgbDataMap(width, 3, pixels), Enumerable.Range(1, count).ToDictionary(p => p)));
        var war = new StrategicWar { Id = 7, AttackerId = 0, DefenderId = 1, WarScore = 70,
            AttackerWarSupport = 1, DefenderWarSupport = 1, ClaimedStateMapIndex = -1 };
        c.Wars.Add(war);
        foreach (var p in occupied)
        {
            war.OriginalController[p] = 2;
            c.SetProvinceController(p, 1);
            c.ProvinceOccupation[p] = 1;
        }
        return c;
    }
}
