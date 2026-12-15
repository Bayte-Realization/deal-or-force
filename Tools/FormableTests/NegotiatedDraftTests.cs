using System;
using System.Linq;
using DealOrForce.Simulation;

static class NegotiatedDraftTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("negotiated draft: " + label);
        Console.WriteLine("PASS negotiated draft: " + label);
    }

    [TestSuite("--negotiated-draft-only", IncludeInDefaultRun = false,
        Description = "AI border alternatives, ally awards and priced civilian terms")]
    public static void Run()
    {
        var c = World(out var war);
        var map = c.ProvinceMap;
        int P(int region) => map.ProvincesOfState(region)[0];
        var us = c.Nations[0];
        var enemy = c.Nations[1];
        var partner = c.Nations[2];
        var target = P(2);
        var front = P(3);
        var neighbour = P(5);
        var goal = c.StateByMapIndex(2);
        var allyGoal = c.StateByMapIndex(5);
        PeaceDemand Draft(float limit = 60f)
        {
            var before = CampaignFingerprint.Of(c);
            var ledger = new PeaceLedger(c, war, us.Id);
            var d = new PeaceDemand { WarId = war.Id, ProposerId = us.Id };
            AiStatecraft.WriteDemand(c, us, war, ledger, d, limit);
            var rounded = PeaceConference.Round(c, war, d);
            Check(CampaignFingerprint.Of(c) == before, "drafting changes neither campaign nor random state");
            Check(!d.Unconditional && !d.HasOffers && ledger.Cost(rounded) <= Math.Min(ledger.Budget, limit),
                "ordinary proposals pay for the rounded territory and every clause");
            return d;
        }

        war.ClaimedStateMapIndex = 2;
        var land = Draft();
        Check(land.Provinces.SetEquals(new[] { target }) && c.ProvinceController[target] == enemy.MapIndex,
            "a declared border objective can be bought without prior occupation");
        Check(PeaceConference.BlockReason(c, war, land).Length == 0, "a proposal must pass ordinary peace rules");
        Check(!Draft(.1f).Provinces.Any(), "insufficient leverage cannot buy the objective");
        c.Defines.PeaceShapeReachUnheld = false;
        Check(!Draft().Provinces.Any(), "the reach setting is respected");
        c.Defines.PeaceShapeReachUnheld = true;
        c.SetProvinceController(front, (ushort)us.MapIndex);
        c.ProvinceOccupation[front] = 1f;
        var broad = Draft();
        Check(broad.Provinces.Contains(target) && broad.Provinces.Contains(front),
            "a strong position can add the objective to occupied land");
        war.Limited = true;
        var narrow = Draft();
        Check(narrow.Provinces.SetEquals(new[] { target }) && narrow.LongTruce,
            "a limited settlement can exchange an occupation for a different border and a long truce");
        c.SetProvinceController(front, (ushort)enemy.MapIndex);
        c.ProvinceOccupation[front] = 0f;
        war.ClaimedStateMapIndex = -1;
        war.Limited = false;
        war.AttackerAllies.Add(partner.Id);
        allyGoal.CoreTags.Add(partner.Tag);
        var allied = Draft();
        Check(allied.BeneficiaryId == partner.Id && allied.Provinces.SetEquals(new[] { neighbour }),
            "an eligible ally can obtain its adjacent homeland rather than the leader taking it");
        Check(PeaceConference.BlockReason(c, war, allied).Length == 0, "allied terms survive ordinary validation");
        partner.IsHuman = true;
        Check(Draft().BeneficiaryId == -1, "an AI leader does not impose an acquisition on a human partner");
        partner.IsHuman = false;
        c.Defines.PeaceAlliedBenefits = false;
        Check(Draft().BeneficiaryId == -1, "the campaign can forbid allied awards");
        c.Defines.PeaceAlliedBenefits = true;
        allyGoal.CoreTags.Clear();
        war.AttackerAllies.Clear();
        us.TradePartners[enemy.Id] = us.ImportValue = 15;
        var trade = Draft(14f);
        Check(trade.TradeConcessions && !trade.Reparations && trade.Provinces.Count == 0,
            "a trading partner values market access first");
        us.TradePartners.Clear();
        us.ImportValue = 0;
        var money = Draft(14f);
        Check(money.Reparations && !money.TradeConcessions, "a cash settlement fits the same budget");
        war.Stalled = true;
        var truce = Draft(14f);
        Check(truce.LongTruce && truce.Provinces.Count == 0, "a stalemate favours a longer truce");
        war.Stalled = false;
        war.AttackerId = enemy.Id;
        war.DefenderId = us.Id;
        war.WarScore = -70;
        goal.Claims.Add(us.Tag);
        Check(Draft().Provinces.Contains(target), "the same rule lets a successful defender recover a claim");
    }

    static Campaign World(out StrategicWar war)
    {
        var c = new Campaign(9001);
        c.Defines.PeaceWholeRegions = true;
        c.Defines.PeaceShapeReachUnheld = true;
        c.Defines.PeaceAlliedBenefits = true;
        c.Defines.PeaceCostReparations = 14;
        c.Defines.PeaceCostTradeConcessions = 11;
        c.Defines.PeaceCostLongTruce = 9;
        var tags = new[] { "ONE", "TWO", "PAL" };
        for (var i = 0; i < tags.Length; ++i)
            c.AddNation(new Nation { Tag = tags[i], Name = tags[i], MapIndex = i + 1, Treasury = 100,
                Gdp = 100, Population = 1_000_000, WarSupport = 1, CapitalStateMapIndex = i == 0 ? 1 : i == 1 ? 4 : 6 });
        // Both border states 2 and 3 touch 1. State 5 neighbours the partner's 6.
        var regions = new ushort[] { 1,2,4,5,6, 1,3,4,5,6 };
        var owners = new ushort[] { 1,2,2,2,3, 1,2,2,2,3 };
        const int width = 8, height = 4;
        var cells = new ushort[width * height];
        var ground = new ushort[cells.Length];
        for (var i = 0; i < regions.Length; ++i)
        {
            var p = (1 + i / 5) * width + 1 + i % 5;
            cells[p] = regions[i];
            ground[p] = owners[i];
        }
        foreach (var id in regions.Distinct())
        {
            var owner = owners[Array.IndexOf(regions, id)];
            c.States.Add(new ScenarioState { Id = "reg" + id, MapIndex = id, NationMapIndex = owner,
                NationId = tags[owner - 1], Population = 10_000 });
        }
        var map = ProvinceTopology.Build(cells, ground, width, height, _ => false);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceMap)).SetValue(c, map);
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceController)).SetValue(c, (ushort[])map.ProvinceToNation.Clone());
        typeof(Campaign).GetProperty(nameof(Campaign.ProvinceOccupation)).SetValue(c, new float[map.ProvinceCount + 1]);
        war = new StrategicWar { Id = 7, AttackerId = 0, DefenderId = 1, WarScore = 70,
            AttackerWarSupport = 1f, DefenderWarSupport = 1f, ClaimedStateMapIndex = -1 };
        c.Wars.Add(war);
        return c;
    }
}
