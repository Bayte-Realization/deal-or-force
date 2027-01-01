// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;

internal static class PresenceAlertTests
{
    [TestSuite("--presence-alerts-only", IncludeInDefaultRun = false,
        Description = "Check the owner's peacetime presence warnings in both alert readers.")]
    public static void Run()
    {
        Readers();
        WaitingPeriod();
        PrivateSeat();
        MultipleAgreements();
        AfterWar();
        Console.WriteLine("PASS presence alerts");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Presence alerts: " + detail);
    }

    private static Campaign Owned()
    {
        var c = LandArrangementTests.Fixture();
        c.ConfigureSinglePlayer(c.Nations[1].Id);
        return c;
    }

    internal static Campaign Entered()
    {
        var c = Owned();
        Check(!LandArrangementSystem.SendTroops(c, c.Nations[0], c.StateByMapIndex(3003), out _),
            "human owner has not yet permitted entry");
        PresenceRequestTests.Allow(c);
        return c;
    }

    private static SituationItem[] Read(Campaign c) => SituationReport.Read(c, c.Player)
        .Where(i => i.Route == SituationRoute.Presence).ToArray();

    private static void Readers()
    {
        var c = Entered();
        var before = CampaignFingerprint.Of(c);
        var random = c.Random.State;
        var item = Read(c).Single();
        Check(item.TargetId == c.Nations[0].Id && item.Action == Loc.Get("Open diplomacy"), "holder, including id zero");
        Check(item.Priority == SituationPriority.Warning && item.DeadlineDay == -1, "warning without an expiry");
        var alert = CampaignAlerts.Read(c, c.Player).Single(a => a.Id == item.Id);
        Check(alert.Group == CampaignAlertGroup.Should && alert.Route == CampaignAlertRoute.Situation, "classic destination");
        foreach (var touch in new[] { false, true }) ShellRow(c, item, touch);
        Check(CampaignFingerprint.Of(c) == before && c.Random.State == random, "read-only at rest");
        var army = c.Armies[0];
        army.Divisions = 9876;
        army.ProvinceId = c.ProvinceMap.ProvincesOfState(3002)[0];
        var same = Read(c).Single();
        Check(item.Title == same.Title && item.Summary == same.Summary && item.Facts.SequenceEqual(same.Facts), "hidden army");
    }

    private static void ShellRow(Campaign c, SituationItem item, bool touch)
    {
        var list = ShellAlerts.BuildSnapshot(c, c.Player, false, false, touchMode: touch, moreOpen: true);
        var row = list.Alerts.Concat(list.Rest).Single(r => r.Id == item.Id);
        Check(row.TargetId == item.TargetId && row.RouteKind.Length == 0, "shell follows the same id");
        Check(row.DaysRemaining == -1 && row.DeadlineLabel == "" && row.Why == item.Summary, "no automatic deadline");
    }

    private static void Day(Campaign c, int day)
    {
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
        c.Date = new GameDate(2024, 2, 27);
        c.Date.Advance(day * 24);
    }

    private static void WaitingPeriod()
    {
        var c = Entered();
        c.Defines.PresenceReferendumDays = 2;
        Day(c, 0);
        var item = Read(c).Single();
        var holder = c.Nations[0].DisplayName;
        Check(item.Facts.Last().Value == new GameDate(2024, 2, 29).Display(c.Calendar), "leap day");
        Day(c, 1);
        Check(Read(c).Single().Summary == Loc.Format("presence.alert_wait", 1, holder), "last day");
        Day(c, 2);
        var now = Read(c).Single();
        Check(item.Id == now.Id && now.Summary == Loc.Format("presence.alert_elapsed", holder), "waiting period only");
        Check(now.Facts.Length == 2 && now.Consequences.Single() == Loc.Get("presence.alert_conditions"), "conditions still apply");
        c.LandArrangements.Single().StartDay = -3650;
        Check(Read(c).Single().Summary == now.Summary, "existing historical presence");
    }

    private static void PrivateSeat()
    {
        var c = Entered();
        var owner = c.Player;
        Check(!SituationReport.Read(c, owner, true).Any(i => i.Route == SituationRoute.Presence), "observer view");
        c.ObserverMode = true;
        Check(Read(c).Length == 0, "observer campaign");
        c.ObserverMode = false;
        c.AddHumanSeat(c.Nations[0].Id);
        c.TakeSeat(1);
        Check(Read(c).Length == 0, "holder's turn");
        Check(!SituationReport.Read(c, owner).Any(i => i.Route == SituationRoute.Presence), "inactive owner");
        c.TakeSeat(0);
        c.FeatureOverrides["land_arrangements"] = false;
        Check(Read(c).Length == 0, "mechanic off");
        c.FeatureOverrides.Clear();
        var pact = c.LandArrangements.Single();
        LandArrangementSystem.Withdraw(c, pact);
        Check(Read(c).Length == 0, "withdrawn");
    }

    private static void MultipleAgreements()
    {
        var c = Entered();
        var first = c.LandArrangements.Single();
        var second = new LandArrangement { Id = c.NextLandArrangementId++, OwnerId = first.OwnerId,
            HolderId = first.HolderId, Kind = LandArrangementSystem.Presence, Regions = { 3004, 3004 } };
        c.LandArrangements.Add(second);
        var rows = Read(c);
        Check(rows.Select(i => i.Id).Distinct().Count() == 2 && rows.Length == 2, "one per affected region");
        Check(rows.Count(i => i.Consequences.Single() == Loc.Get("presence.alert_capital_rule")) == 1, "capital only");
        second.Kind = LandArrangementSystem.Lease;
        Check(Read(c).Length == 1, "lease excluded");
        first.Regions.Add(3004);
        Check(Read(c).All(i => i.Consequences.Single() == Loc.Get("presence.alert_capital_rule")), "capital in package");
        c.StateByMapIndex(3003).NationMapIndex = c.Nations[0].MapIndex;
        Check(Read(c).Length == 1, "stale region excluded");
    }

    private static void AfterWar()
    {
        var c = Owned();
        var holder = c.Nations[0];
        var war = new StrategicWar { Id = 1, AttackerId = holder.Id, DefenderId = c.Player.Id };
        c.Wars.Add(war);
        c.MarkWarsChanged();
        foreach (var p in c.ProvinceMap.ProvincesOfState(3003))
        {
            war.OriginalController[p] = (ushort)c.Player.MapIndex;
            c.SetProvinceController(p, (ushort)holder.MapIndex);
        }
        Check(LandArrangementSystem.FreezeLine(c, war).Contains(3003), "front frozen");
        Check(Read(c).Length == 0, "still at war");
        war.Ended = true;
        c.MarkWarsChanged();
        Check(Read(c).Length == 1, "armistice now in force");
        CampaignDiplomacy.Get(c, c.Player.Id, holder.Id).Stance = DiplomaticStance.AtWar;
        Check(Read(c).Length == 0, "war stance before cleanup");
    }
}
