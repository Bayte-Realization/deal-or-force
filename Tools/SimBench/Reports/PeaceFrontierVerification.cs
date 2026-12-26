using System;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class PeaceFrontierVerification
{
    [SimBenchReport("--peace-frontier-fixtures", SimBenchPhase.PreCampaign, Order = 295,
        Description = "Prove the peace comparison rejects weak, unsigned, over-budget and unverified drafts.")]
    public static int Run(SimBenchContext ctx)
    {
        var failures = 0;
        void Expect(bool ok, string detail) =>
            failures += BenchChecks.Check("peace frontier " + detail, ok ? "" : "unexpected verdict");

        CheckDensity(Expect);
        CheckIsland(Expect);
        CheckOrder(Expect);
        CheckHeldGoal(Expect);
        CheckAllies(Expect);
        return failures == 0 ? 0 : 1;
    }

    private static PeaceDemand Demand(Campaign world, params int[] provinces)
    {
        var d = new PeaceDemand { WarId = world.Wars[0].Id, ProposerId = world.Nations[0].Id };
        d.Provinces.UnionWith(provinces);
        return d;
    }

    private static PeaceFrontierOracle Table(Campaign c) =>
        new(c, c.Wars[0], c.Nations[0], new PeaceLedger(c, c.Wars[0], c.Nations[0].Id));

    private static void CheckDensity(Action<bool, string> Expect)
    {
        var c = World();
        var table = Table(c);
        var (_, war, winner, ledger) = table;
        var fingerprint = CampaignFingerprint.Of(c);
        PeaceDemand Draft(params int[] provinces) => Demand(c, provinces);
        long Density(PeaceDemand d) => table.Population(d) / d.Provinces.Count;
        var goal = Draft(2);
        var attainable = Draft(2, 4);
        var whole = Draft(2, 4, 5);
        var fragments = Draft(2, 4, 5, 7);
        var cap = ledger.Cost(fragments);
        var target = Density(fragments);
        var feasible = Density(attainable);
        string Compare(PeaceDemand draft, long standard, int limit = 128) =>
            table.Check(draft, new(cap, 0, limit), standard, false);
        var result = table.Search(new(cap, 0, 128));
        Expect(ledger.Cost(whole) <= cap && cap < ledger.Cost(Draft(2, 7, 8, 9)) &&
            Density(goal) < feasible && feasible < Density(whole) && Density(whole) < target,
            "partial occupation buys a denser fragment than any affordable whole border");
        Expect(result.Incomplete.Length == 0 && result.Feasible == 2 &&
            result.Best?.Provinces.SequenceEqual(new[] { 2, 4, 5 }) == true,
            "the best legal quote includes the objective and a complete second region");
        Expect(Compare(whole, target).Length == 0, "matches a proved optimum below an impossible fragment target");
        Expect(Compare(goal, target).Contains("attainable"), "rejects a weak offer even when fragments are impossible");
        Expect(Compare(goal, feasible).Contains("attainable"), "rejects a weak offer against an attainable target");
        Expect(Compare(whole, feasible).Length == 0, "accepts a draft reaching the historical target");
        Expect(Compare(whole, target, 1).Contains("incomplete"), "an interrupted search cannot excuse a miss");
        var expensive = Draft(2, 4, 5);
        expensive.Reparations = true;
        Expect(ledger.Cost(expensive) > cap && Compare(expensive, target).Length > 0,
            "additional terms cannot be hidden outside the budget");
        Expect(Compare(expensive, feasible).Contains("invalid comparison draft"),
            "a high density cannot conceal a total bill above the cap");
        var exact = ledger.Cost(PeaceConference.Round(c, war, whole));
        Expect(table.Search(new(exact, 0, 128)).Best?.Density == Density(whole) &&
            table.Search(new(MathF.BitDecrement(exact), 0, 128)).Best?.Density == Density(goal),
            "one float below the signed price excludes that quote");
        var tiny = MathF.BitDecrement(ledger.Cost(goal));
        Expect(table.Check(goal, new(tiny, 0), target, false)
            .Contains("no signable"), "no affordable war goal gives no waiver");
        Expect(CampaignFingerprint.Of(c) == fingerprint, "search does not mutate the campaign");
        c.Defines.PeaceWholeRegions = false;
        Expect(Compare(whole, target).Contains("incomplete"), "a province peace cannot claim a whole-region bound");
        c.Defines.PeaceWholeRegions = true;
        c.Defines.AiPeaceBudgetShare = .05f;
        war.WarScore = 4;
        var capped = new PeaceLedger(c, war, winner.Id).Cost(whole);
        Expect(capped < exact && Table(c).Search(new(capped, 0, 128))
            .Best?.Density == Density(whole), "a reachable occupied-land cap keeps discounted territory in the search");
    }

    private static void CheckIsland(Action<bool, string> Expect)
    {
        var island = World();
        island.Wars[0].ClaimedStateMapIndex = 5;
        island.SetProvinceController(11, 1);
        island.ProvinceOccupation[11] = 1;
        var isolated = Demand(island, 11, 12);
        var islandPrice = new PeaceLedger(island, island.Wars[0], 0).Cost(isolated);
        var detached = Table(island).Search(new(islandPrice, 0, 128));
        Expect(detached.Incomplete.Length == 0 && detached.Tried > 0 && detached.Best is null &&
            PeaceConference.Round(island, island.Wars[0], isolated).Provinces.Count == 0,
            "a cheap two-province island does not prove a corridor to an occupied goal");
    }

    private static void CheckOrder(Action<bool, string> Expect)
    {
        var ordered = World();
        ordered.StateByMapIndex(2).Population = 1_002;
        var first = new PeaceLedger(ordered, ordered.Wars[0], 0);
        float Signed(params int[] p) => first.Cost(PeaceConference.Round(ordered, ordered.Wars[0], Demand(ordered, p)));
        var lastPrice = Signed(4, 5, 2);
        var alternate = Table(ordered).Search(new(lastPrice, 0, 128));
        Expect(Signed(2, 4, 5) > lastPrice && alternate.Incomplete.Length == 0 &&
            alternate.Best?.Provinces.SequenceEqual(new[] { 4, 5, 2 }) == true &&
            Signed(alternate.Best.Provinces) == lastPrice,
            "a one-ulp price boundary keeps a legal ordering and its replayable witness");
    }

    private static void CheckHeldGoal(Action<bool, string> Expect)
    {
        var partial = World();
        var conflict = partial.Wars[0];
        conflict.ClaimedStateMapIndex = 4;
        var table = Table(partial);
        var bill = table.Ledger;
        var substitute = Demand(partial, 2);
        var small = bill.Cost(substitute);
        var sufficient = bill.Cost(Demand(partial, 7, 8, 9));
        string Omitted(float allowance, PeaceDemand offer) => BenchChecks.CheckHeldPeaceGoal(
            table, offer, new(allowance, 0), 1);
        var proof = table.Search(new(small, 0, 128));
        Expect(proof.Incomplete.Length == 0 && proof.Best is null && proof.GoalFloor > small &&
            Omitted(small, substitute).Length == 0,
            "an impossible comparison still requires the occupied goal on the ordinary AI budget");
        Expect(Omitted(sufficient, substitute).Contains("attainable"),
            "omitting an affordable goal fails the original mandatory-goal check");
        Expect(Omitted(small, Demand(partial, 2, 4, 5)).Contains("invalid constrained draft"),
            "an impossible goal cannot excuse overspending on the smaller offer");
        partial.Defines.AiPeaceBudgetShare = .01f;
        Expect(Omitted(small, substitute).Contains("ordinary draft failed"),
            "an actual ordinary draft that misses the goal stays red");
    }

    private static void CheckAllies(Action<bool, string> Expect)
    {
        var alliance = World(alliedBorder: true);
        var partner = alliance.Nations[2];
        var warWithAlly = alliance.Wars[0];
        warWithAlly.ClaimedStateMapIndex = -1;
        alliance.StateByMapIndex(3).CoreTags.Add(partner.Tag);
        alliance.Defines.PeaceCostHomelandFactor = .1f;
        var grant = Demand(alliance, 4, 5);
        grant.BeneficiaryId = partner.Id;
        var allyBudget = new PeaceLedger(alliance, warWithAlly, 0, partner.Id).Cost(grant);
        var onlyAlly = Table(alliance).Search(new(allyBudget, 0, 128));
        alliance.Defines.PeaceAlliedBenefits = false;
        var alone = Table(alliance).Search(new(allyBudget, 0, 128));
        Expect(onlyAlly.Incomplete.Length == 0 && onlyAlly.Best?.Recipient == partner.Tag &&
            onlyAlly.Best.Provinces.SequenceEqual(new[] { 4, 5 }) && alone.Incomplete.Length == 0 && alone.Best is null,
            "an allied homeland has its own affordable quote only when allied awards are enabled");
    }

    // One province per digit. The winner's existing exclaves (1) touch a small
    // occupied goal (2), a whole occupation (3) and part of a rich region (4).
    // A disconnected island (5) and the enemy capital (9) remain with the loser.
    private static Campaign World(bool alliedBorder = false)
    {
        var layout = alliedBorder ? "12.633.14449.55" : "12.133.14449.55";
        var c = new Campaign(907) { ScenarioId = "peace_frontier" };
        c.Defines.PeaceWholeRegions = true;
        c.Defines.PeaceCostPerProvince = .5f;
        c.Defines.PeaceShapeAllowCoastalBridgeheads = false;
        c.AddNation(new Nation { Tag = "ONE", MapIndex = 1, Population = 10_000_000, CapitalStateMapIndex = 1, WarSupport = 1 });
        c.AddNation(new Nation { Tag = "TWO", MapIndex = 2, Population = 20_000_000, CapitalStateMapIndex = 9, WarSupport = 1 });
        if (alliedBorder)
        {
            c.Defines.PeaceAlliedBenefits = true;
            c.AddNation(new Nation { Tag = "PAL", MapIndex = 3, Population = 1_000_000, CapitalStateMapIndex = 6, WarSupport = 1 });
        }
        AttachMap(c, layout);
        var war = new StrategicWar { Id = 7, AttackerId = 0, DefenderId = 1, WarScore = 70,
            AttackerWarSupport = 1, DefenderWarSupport = 1, ClaimedStateMapIndex = 2 };
        if (alliedBorder) war.AttackerAllies.Add(c.Nations[2].Id);
        c.Wars.Add(war);
        foreach (var p in new[] { 2, 4, 5, 7 })
        {
            war.OriginalController[p] = 2;
            c.SetProvinceController(p, 1);
            c.ProvinceOccupation[p] = 1;
        }
        return c;
    }

    private static void AttachMap(Campaign c, string layout)
    {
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
            var owner = owners[at] = (ushort)(region == 1 ? 1 : region == 6 ? 3 : 2);
            pixels[at * 3 + 2] = (byte)++count;
            if (c.States.Any(s => s.MapIndex == region)) continue;
            c.States.Add(new ScenarioState { Id = "reg" + region, Name = "Region " + region, MapIndex = region,
                NationMapIndex = owner, NationId = c.Nations[owner - 1].Tag,
                Population = region switch { 2 => 1_000, 3 => 600_000, 4 => 3_000_000, 9 => 15_000_000, _ => 1_000_000 } });
        }
        c.AttachProvinceTopology(ProvinceTopology.FromColorRaster(states, owners, width, 3,
            new RgbDataMap(width, 3, pixels), Enumerable.Range(1, count).ToDictionary(p => p)));
    }
}
