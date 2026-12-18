using System;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>Exercise the live commands and weekly passes. No changes to the global catalog.</summary>
static class ServiceFlowTests
{
    [TestSuite("--service-flows-only", IncludeInDefaultRun = false,
        Description = "Reserve, service, volunteer and prisoner balances before and after the service-pool switch.")]
    public static void Run()
    {
        foreach (var enabled in new[] { false, true })
        {
            DesertAndRepatriate(enabled);
            TwoClients(enabled);
            StandDown(enabled, atSea: false);
            StandDown(enabled, atSea: true);
            Emergency(enabled);
            Draft(enabled, full: false);
        }
        Draft(true, full: true);
        ForeignService();
        Console.WriteLine("PASS service flows");
    }

    private static void Check(bool condition, string note)
    {
        if (!condition) throw new Exception("Service flows: " + note);
    }

    private static Campaign World(bool enabled, int day, bool war = true)
    {
        var c = new Campaign(29, new Defines { ServicePoolEnabled = enabled });
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, day * 24L);
        foreach (var tag in new[] { "POL", "UKR", "ROU" })
        {
            var id = c.Nations.Count;
            c.Nations.Add(new Nation
            {
                Id = id, MapIndex = id + 1, Tag = tag, Name = tag, IsHuman = true,
                Population = 40_000_000, WorkingShare = 0.62f, Gdp = 400, Treasury = 100, ArmyExperience = 100,
                PoliticalPoints = 100, ManpowerReserve = 0, Stability = 0.6f, WarSupport = 0.5f
            });
        }
        if (war) c.Wars.Add(new StrategicWar { Id = 4, AttackerId = 0, DefenderId = 1, Name = "Border war" });
        Check(ServicePool.Enabled(c) == enabled, "switch");
        return c;
    }

    private static Army Unit(Campaign c, int men, float strength, int establishment = 15_000)
    {
        var army = new Army
        {
            Id = c.Armies.Count + 10, NationId = 0, Name = "Test",
            Personnel = men, MaxPersonnel = establishment, Strength = strength,
            Divisions = establishment / MilitaryBootstrap.DivisionSize,
            Organisation = 0.2f, SupplyLevel = 1f
        };
        c.Armies.Add(army);
        return army;
    }

    private static void DesertAndRepatriate(bool enabled)
    {
        var c = World(enabled, 3);
        var war = c.Wars[0];
        var n = c.Nations[0];
        var enemy = c.Nations[1];
        var unit = Unit(c, 1600, 1f, 1600);
        unit.AssignedWarId = war.Id;
        n.WarSupport = unit.Cohesion = unit.SupplyLevel = unit.Organisation = 0f;
        c.Defines.DesertionBaseWeekly = 1f;
        c.Defines.DesertionCapWeekly = 0.25f;
        c.Defines.DesertionToEnemy = c.Defines.DesertionToEnemyKin = 0.25f;
        c.Defines.DesertionHomeReturn = 0.5f;
        c.Defines.PrisonersRepatriatedShare = 1f;
        WarLosses.Record(war, 0, 0, 0, 8);
        Desertion.Tick(c);
        Check(unit.Personnel == 1200 && war.AttackerLosses == 408, "400 left the line");
        Check(n.ManpowerReserve == 150 && enemy.ManpowerReserve == 100, "disjoint home and foreign shares");
        Check(WarLosses.HeldFrom(war, 0) == (enabled ? 8 : 408), "existing prisoners are preserved");
        war.Ended = true;
        WarLosses.Repatriate(c);
        WarLosses.Repatriate(c);
        Check(n.ManpowerReserve == (enabled ? 158 : 558), "peace returns only actual captives once under the switch");
        if (enabled)
            Check(unit.Personnel + n.ManpowerReserve + enemy.ManpowerReserve + 150 == 1608,
                "serving + both reserves + civilians after peace");
    }

    private static void ForeignService()
    {
        var c = World(true, 3);
        var hired = Unit(c, 6000, 1f, 6000);
        hired.ContractUntilDay = 100;
        var cmd = new DisbandArmiesCommand { IssuerId = 0, ArmyIds = new[] { hired.Id } };
        cmd.Apply(c);
        Check(cmd.StoodDown == 1 && c.Nations[0].ManpowerReserve == 0, "ending a contract creates no national reservists");
        var lent = Unit(c, 1600, 1f, 1600);
        lent.AssignedWarId = c.Wars[0].Id;
        lent.LentById = 2;
        lent.Cohesion = lent.SupplyLevel = lent.Organisation = 0f;
        c.Defines.DesertionBaseWeekly = 1f;
        c.Defines.DesertionCapWeekly = 0.25f;
        c.Defines.DesertionToEnemy = c.Defines.DesertionToEnemyKin = 0f;
        c.Defines.DesertionHomeReturn = 1f;
        Desertion.Tick(c);
        Check(c.Nations[0].ManpowerReserve == 0 && c.Nations[2].ManpowerReserve == 400 && lent.Personnel == 1200,
            "loaned soldiers return to their sender");
    }

    private static void TwoClients(bool enabled)
    {
        var c = World(enabled, 4, war: false);
        var sponsor = c.Nations[0];
        sponsor.Gdp = 2000f;
        sponsor.ManpowerReserve = 7;
        c.Defines.ProxyReviewDays = 7;
        c.Defines.ProxyVolunteersCap = 5;
        c.Defines.ProxyVolunteerShare = 0.01f;
        foreach (var id in new[] { 1, 2 })
            c.Sponsorships.Add(new Sponsorship { Id = id, SponsorId = 0, ClientId = id, Level = 3 });
        ProxyWars.Tick(c);
        Check(c.Nations[1].ManpowerReserve == 5 && c.Nations[2].ManpowerReserve == (enabled ? 2 : 5),
            "second client draws only what is left");
        Check(sponsor.ManpowerReserve == (enabled ? 0 : 7), "sponsor pays for volunteers under the switch");
        if (enabled)
        {
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, 11L * 24);
            ProxyWars.Tick(c);
            Check(c.Nations.Sum(n => n.ManpowerReserve) == 7, "an empty sponsor supplies no new volunteers");
        }
    }

    private static void StandDown(bool enabled, bool atSea)
    {
        var c = World(enabled, 1, war: false);
        c.Defines.ArmyStandDownReturn = 0.75f;
        var unit = Unit(c, atSea ? 15_000 : 7500, atSea ? 1f : 0.5f);
        if (atSea)
        {
            var fleet = new Fleet { Id = 8, NationId = 0, Hulls = 2 };
            fleet.Carried.Add(unit.Id);
            NavalInvasion.DrownWithHulls(c, fleet, 0.5f);
            fleet.Carried.Clear();
            Check(unit.Personnel == 15_000 && unit.Strength == 0.5f, "actual strength-only naval loss");
        }
        else unit.Recovering = 600;
        var command = new DisbandArmiesCommand { IssuerId = 0, ArmyIds = new[] { unit.Id, unit.Id } };
        command.Apply(c);
        command.Apply(c);
        Check(command.StoodDown == 1 && c.Armies.Count == 0, "disband once");
        Check(c.Nations[0].ManpowerReserve == (enabled || atSea ? 5625f : 2812.5f),
            "75% of standing survivors, no second strength discount or return of the drowned");
    }

    private static void Emergency(bool enabled)
    {
        var c = World(enabled, 1);
        var n = c.Nations[0];
        n.ManpowerReserve = 1250;
        var isolated = Unit(c, 7500, 0.5f);
        isolated.CutOff = true;
        var a = Unit(c, 7500, 0.5f);
        var b = Unit(c, 7500, 0.5f);
        var total = c.Armies.Sum(x => x.Personnel) + n.ManpowerReserve;
        var cmd = new TakeDecisionCommand { IssuerId = 0, DecisionId = "emergency_mobilisation" };
        cmd.Apply(c);
        Check(n.DecisionAvailableDay.ContainsKey(cmd.DecisionId) && isolated.Organisation > 0.2f, "readiness benefit applied");
        if (!enabled)
        {
            Check(n.ManpowerReserve == 1250 && a.Personnel == 7500 && a.Strength == 0.5f + 0.08f,
                "legacy strength bonus");
            return;
        }
        Check(isolated.Strength == 0.5f && isolated.Personnel == 7500, "cut-off unit receives no people");
        Check(a.Personnel == 8700 && b.Personnel == 7550 && n.ManpowerReserve == 0, "one reserve, two draws");
        Check(MathF.Abs(b.Strength - (0.5f + 50f / 15_000f)) < 0.000001f, "partial strength follows paid replacements");
        Check(c.Armies.Sum(x => x.Personnel) + n.ManpowerReserve == total, "emergency call conserves soldiers");
        cmd.Apply(c);
        Check(b.Personnel == 7550 && n.ManpowerReserve == 0, "cooldown prevents double payment");
    }

    private static void Draft(bool enabled, bool full)
    {
        var c = World(enabled, 1);
        var n = c.Nations[0];
        n.Population = 100_000;
        var draft = DecisionCatalog.Find("conscription_drive") ?? throw new Exception("Missing base draft.");
        if (enabled)
        {
            var room = ServicePool.Room(c, n);
            Check(room >= 23 && room < 180000, "small nation has a finite pool");
            n.ManpowerReserve = room - (full ? 0 : 23);
        }
        var previous = (n.ManpowerReserve, n.Treasury, n.PoliticalPoints, n.ArmyExperience, n.Stability, n.WarSupport);
        var fingerprint = CampaignFingerprint.Of(c);
        Check(DecisionCatalog.IsBlocked(c, n, draft) == full &&
            (DecisionCatalog.BlockReason(c, n, draft).Length != 0) == full, "cabinet and command agree");
        Check(CampaignFingerprint.Of(c) == fingerprint, "reading refusal does not change the world");
        new TakeDecisionCommand { IssuerId = 0, DecisionId = draft.Id }.Apply(c);
        if (full)
        {
            Check(previous == (n.ManpowerReserve, n.Treasury, n.PoliticalPoints, n.ArmyExperience, n.Stability, n.WarSupport) &&
                  !n.DecisionAvailableDay.ContainsKey(draft.Id) && CampaignFingerprint.Of(c) == fingerprint,
                  "no room means no cost, no cooldown, no other effects");
            return;
        }
        Check(n.ManpowerReserve - previous.ManpowerReserve == (enabled ? 23f : 180_000f),
            "the scripted grant respects headroom only under the switch");
        Check(n.Treasury < previous.Treasury && n.Stability < previous.Stability && n.WarSupport < previous.WarSupport,
            "other effects of a paid decision still apply");
    }
}
