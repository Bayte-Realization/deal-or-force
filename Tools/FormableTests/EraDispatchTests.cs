// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class EraDispatchTests
{
    private const string Charter = "post_war_reconstruction_charter";
    private const string Chips = "semiconductor_supply_race";
    private const string Topic = "world_situation.reconstruction_charter.name";

    [TestSuite("--era-dispatch-only", IncludeInDefaultRun = false,
        Description = "Dated stories, language switches, old captions, intervention budgets and date gates.")]
    public static void Run()
    {
        var before = Loc.Language;
        try
        {
            WorldSituationCatalog.ResetCatalog();
            CheckDateGate();
            CheckSmallTreasury();
            CheckConcession();
            CheckNews();
        }
        finally
        {
            WorldSituationCatalog.ResetCatalog();
            Loc.Language = before;
        }
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException($"Dispatch {Loc.Language}: {detail}");
    }

    private static Campaign Realm(int year)
    {
        var world = Campaign.CreateBootstrap(5711);
        world.Date = new GameDate(year, 9, 27);
        var ruler = world.Nations.First(n => n.Movement is null && n.Population > 0);
        world.ConfigureSinglePlayer(ruler.Id);
        ruler.Gdp = .044378225f;
        ruler.Treasury = .000804487f;
        ruler.PoliticalPoints = 60f;
        return world;
    }

    private static void CheckDateGate()
    {
        var c = Realm(1619);
        foreach (var year in new[] {1619, 1854, 1949})
        {
            c.Date = new GameDate(year, 1, 1);
            Check(WorldSituations.TryTriggerOrganic(c, Chips, true) == null, "premature electronics");
        }
        c.Date = new GameDate(1950, 1, 1);
        Check(WorldSituations.TryTriggerOrganic(c, Chips, true) != null, "first eligible year");
        var def = WorldSituationCatalog.Find(Chips);
        def.MaxYear = 1970;
        Check(SituationEra.Available(c, def), "mod window");
        c.Date = new GameDate(1971, 1, 1);
        Check(!SituationEra.Available(c, def), "mod end");
        WorldSituationCatalog.ResetCatalog();
    }

    private static void CheckSmallTreasury()
    {
        var c = Realm(1622);
        var n = c.Player;
        var item = WorldSituations.TryTriggerOrganic(c, Charter, true);
        Check(item != null, "reconstruction applies");
        Check(c.Chronicle.Entries.Last().Subject == Topic, "new records store a key");
        const SituationActionKind give = SituationActionKind.FundStabilizationPackage;
        WorldSituations.ActionCost(c, n, item, give, out float cash, out float pp);
        Check(cash > 0 && cash < n.Treasury && pp <= n.PoliticalPoints, "period budget");
        n.Treasury = MathF.BitDecrement(cash);
        Check(!WorldSituations.Intervene(c, n, item.Id, give), "no implicit credit");
        n.Treasury = cash;
        Check(WorldSituations.Intervene(c, n, item.Id, give) && n.Treasury == 0, "exact funds");
        var def = WorldSituationCatalog.Find("global_energy_chokepoint_shock");
        Check(SituationEra.Consensus(c, def) == def.EarlyConsensusEffects, "early freight");
        c.Date = new GameDate(2024, 1, 1);
        Check(SituationEra.Consensus(c, def) == def.ConsensusEffects, "modern fuel");
    }

    private static void CheckConcession()
    {
        var c = Realm(1854);
        var item = WorldSituations.TryTriggerOrganic(c, Charter, true);
        var n = c.Player;
        var cash = n.Treasury;
        Check(WorldSituations.Intervene(c, n, item.Id, SituationActionKind.ExploitStrategicLeverage), "concession");
        Check(n.Treasury > cash && n.Treasury <= cash + n.Gdp * .004f, "gain fits country income");
    }

    private static void CheckNews()
    {
        Loc.Language = "english";
        var c = Realm(1622);
        const string oldTitle = "Post-War Reconstruction & Integration Charter";
        var reader = c.Player;
        foreach (var ending in new[] { "multipolar", "consensus", "escalation" })
            c.Chronicle.Record(c, "world_situation_resolved_" + ending, reader.Id, -1, oldTitle);
        var lines = NewsFeed.Lines(c, take: 3).ToArray();
        var original = CampaignFingerprint.Of(c);
        Check(lines.Length == 3, "visible archive");
        foreach (var language in Loc.Languages)
        {
            Loc.Language = language;
            var expected = Loc.TextIn(language, Topic + ".early");
            Check(!string.IsNullOrEmpty(expected), "period topic available");
            foreach (var line in lines)
            {
                var displayed = DispatchText.Present(c, line);
                Check(displayed == Loc.Format("chronicle." + line.Kind, "", "", expected, ""), "same item in new language");
                Check(!displayed.Contains("chronicle.") && !displayed.Contains(oldTitle), "no raw key or stale title");
            }
            foreach (var row in CampaignChronicle.Read(c, reader).Take(3))
                Check(row.Text.Contains(expected) && !row.Text.Contains(oldTitle), "archive uses historical headline");
        }
        Check(CampaignFingerprint.Of(c) == original, "display leaves the world alone");
        Console.WriteLine($"ERA_DISPATCH languages={Loc.Languages.Count} outcomes={lines.Length}");
    }
}
