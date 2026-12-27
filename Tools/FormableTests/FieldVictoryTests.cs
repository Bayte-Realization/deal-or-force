using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class FieldVictoryTests
{
    [TestSuite("--field-victory-only", Order = 3157, Description = "A contested home front can produce a military victory on either side of a declaration.")]
    public static void Run()
    {
        ScenarioHistory.UseBase();
        foreach (bool declared in new[] { false, true })
        foreach (bool civil in new[] { false, true })
        {
            var (c, a, b, war) = World(declared, civil);
            var (territory, control) = (c.ProvinceMap.ProvinceToNation.ToArray(), c.ProvinceController.ToArray());
            war.WarScore = declared ? -30 : 30;
            war.AiNegotiationUnlockDay = 1095;
            var order = Offer(a, war);
            Next(c, 95);
            order.Apply(c);
            Check(!war.Ended && war.WinnerId < 0, "time or score alone is insufficient");
            Three(c, a, b, war);
            Check(FieldVictory.Read(c, war, a.Id).Ready && !FieldVictory.Read(c, war, b.Id).Ready,
                "three hard-fought defenses qualify only their winner");
            var before = CampaignFingerprint.Of(c);
            war.FieldResults[1] = war.FieldResults[1] with { AttackerLosses = 2001 };
            Check(CampaignFingerprint.Of(c) != before, "the military record participates in the network checksum");
            war.FieldResults[1] = war.FieldResults[1] with { AttackerLosses = declared ? 300 : 2000 };
            var saved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "field"), "field");
            Check(saved.Success && !FieldVictory.Read(saved.Campaign, saved.Campaign.Wars.Single(), a.Id).Ready,
                "before the client attaches its map the victory command is unavailable");
            saved.Campaign.AttachProvinceTopology(c.ProvinceMap);
            Check(FieldVictory.Read(saved.Campaign, saved.Campaign.Wars.Single(), a.Id).Ready,
                "a snapshot retains military eligibility");
            order.Apply(c);
            Check(war.Ended && war.WinnerId == a.Id && war.PeaceProposerId == a.Id &&
                war.AnnexedProvinces == 0 && war.Reparations == 0, "victory restores the border without annexation or payment");
            Check(territory.SequenceEqual(c.ProvinceMap.ProvinceToNation) && control.SequenceEqual(c.ProvinceController) &&
                c.HasOwnedLand(a) && c.HasOwnedLand(b), "neither surviving state turns into an unpriced prize");
        }
        CounterExamples();
        HumanSeats();
        OpeningStrength();
        BusyFront();
    }

    private static void HumanSeats()
    {
        var (c, a, b, w) = World(false, false);
        c.AddHumanSeat(b.Id);
        Three(c, a, b, w);
        Offer(a, w).Apply(c);
        Check(!w.Ended && PeaceOffers.AwaitingAnswer(w, b.Id), "another human receives an offer rather than an imposed result");
        Check(!PeaceOffers.Answer(c, w, a.Id, true), "the issuer cannot sign for the opponent");
        Check(PeaceOffers.Answer(c, w, b.Id, true) && w.Ended && w.WinnerId == a.Id, "the recipient can accept the offer");

        var (world, strong, other, war) = World(true, true);
        world.ConfigureSinglePlayer(other.Id);
        Three(world, strong, other, war);
        AiStatecraft.Negotiate(world, strong, war);
        Check(!war.Ended && PeaceOffers.AwaitingAnswer(war, other.Id) && war.PendingOfferTerms == PeaceTerms.FieldVictory,
            "an AI leader can send the same terms to a player");
        PeaceOffers.Answer(world, war, other.Id, false);
        Check(!war.Ended, "a refusal continues the campaign");
    }

    private static void CounterExamples()
    {
        var (c, a, b, w) = World(false, true);
        var battle = Battle(c, a, b, w);
        for (int i = 0; i < 10; ++i) FieldVictory.Record(c, battle, -1);
        battle.AttackerLosses = 0;
        FieldVictory.Record(c, battle, a.Id);
        Check(w.FieldResults is null, "unopposed captures and unfinished fights are excluded");
        battle.AttackerLosses = 2000;
        Next(c, 91);
        for (int i = 0; i < 20; ++i) FieldVictory.Record(c, battle, a.Id);
        var rush = FieldVictory.Read(c, w, a.Id);
        Check(!rush.Ready && rush.Fought == 20 && rush.DaysHeld == 0 && w.FieldResults.Count == 1,
            "twenty engagements on one day count once each but cannot prove sustained defense");
        w.FieldResults.Clear();
        Three(c, a, b, w);
        var province = battle.ProvinceId;
        c.SetProvinceController(province, (ushort)b.MapIndex);
        Check(!FieldVictory.Read(c, w, a.Id).Ready, "losing the homeland cancels an earlier lead");
        c.SetProvinceController(province, (ushort)a.MapIndex);
        Check(FieldVictory.Read(c, w, a.Id).Ready, "a recovered province counts immediately");
        Next(c, 160);
        Check(!FieldVictory.Read(c, w, a.Id).Ready, "a stale record does not count forever");
        Next(c, 400);
        Check(FieldVictory.Read(c, w, a.Id).Fought == 0, "outdated battles leave the rolling count");
        w.FieldResults.Clear();
        battle.DefenderLosses = 2200;
        foreach (var day in new[] { 402, 444, 480 })
        {
            Next(c, day);
            FieldVictory.Record(c, battle, a.Id);
        }
        Check(!FieldVictory.Read(c, w, a.Id).Ready, "costlier tactical wins are insufficient");
    }

    private static void OpeningStrength()
    {
        var (c, a, b, war) = World(true, false);
        war.AttackerStartStrength = war.DefenderStartStrength = 0;
        var ally = c.AddNation(new Nation { Tag = "RCC", MapIndex = 503, Name = "C" });
        war.AttackerAllies.Add(ally.Id);
        c.Armies.Add(new Army { Id = 0, NationId = a.Id, Divisions = 10, Strength = .5f });
        c.Armies.Add(new Army { Id = 1, NationId = b.Id, Divisions = 24 });
        c.Armies.Add(new Army { Id = 2, NationId = ally.Id, Divisions = 3 });
        c.Armies.Add(new Army { Id = 3, NationId = a.Id, Divisions = 70, TemplateId = MilitiaCore.TemplateId });
        var before = CampaignFingerprint.Of(c);
        WarScoring.RecordOpeningForces(c, war);
        Check(war.AttackerStartStrength == 8 && war.DefenderStartStrength == 24,
            "opening forces include the ally and exclude militia before any territorial transfer");
        Check(before != CampaignFingerprint.Of(c), "opening strength affects peers even before the first result");
        var threshold = FieldVictory.Read(c, war, a.Id).RequiredLosses;
        c.Armies[0].Divisions = 70;
        WarScoring.Update(c, war);
        Check(threshold == 9600 && threshold == FieldVictory.Read(c, war, a.Id).RequiredLosses,
            "later recruitment and the first control update cannot move the opening threshold");
        war.AttackerStartStrength = 0;
        FieldVictory.Record(c, Battle(c, a, b, war), a.Id);
        Check(war.AttackerStartStrength == 38 && war.DefenderStartStrength == 24,
            "a restored battle closing before its next round fills only the missing baseline");
    }

    private static void BusyFront()
    {
        var (c, a, b, w) = World(false, false);
        var battle = Battle(c, a, b, w);
        Next(c, 50);
        FieldVictory.Record(c, battle, a.Id);
        Next(c, 99);
        for (int i = 0; i < 80; i++) FieldVictory.Record(c, battle, a.Id);
        for (int i = 0; i < 30; i++) FieldVictory.Record(c, battle, b.Id);
        var report = FieldVictory.Read(c, w, a.Id);
        Check(w.FieldResults.Count == 3 && report.Ready && report.Fought == 111 &&
              report.Wins == 81 && report.HomeWins == 81 && report.DaysHeld == 49,
            "a burst of results retains the earlier home victories across the full configured window");
        Check(report.OwnLosses == 33300 && report.EnemyLosses == 222000 &&
              FieldVictory.Read(c, w, b.Id).OwnLosses == 222000,
            "both leaders see the same losses, with no multiplication of daily totals");
        var snapshot = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "busy"), "busy");
        Check(snapshot.Success, "busy front save reload");
        snapshot.Campaign.AttachProvinceTopology(c.ProvinceMap);
        Check(FieldVictory.Read(snapshot.Campaign, snapshot.Campaign.Wars.Single(), a.Id) == report,
            "network snapshots keep counts, dates and losses of merged engagements");
        var before = CampaignFingerprint.Of(c);
        w.FieldResults[1] = w.FieldResults[1] with { AdditionalBattles = 78 };
        Check(CampaignFingerprint.Of(c) != before, "the checksum covers the number of engagements per day");
        w.FieldResults[1] = w.FieldResults[1] with { AdditionalBattles = 79 };
        for (int i = 0; i < 11; i++) FieldVictory.Record(c, battle, b.Id);
        Check(FieldVictory.Read(c, w, a.Id).Barrier == "field_victory.contests",
            "losing more than a third of all contests blocks the claim");
        c.Defines.FieldVictoryWindowDays = 49;
        Check(FieldVictory.Read(c, w, a.Id).Fought == 122, "a battle on the cutoff day is included");
        Next(c, 100);
        FieldVictory.Record(c, battle, a.Id);
        Check(w.FieldResults.Count == 3 && w.FieldResults[0].Day == 99 &&
              FieldVictory.Read(c, w, a.Id).DaysHeld == 1,
            "a custom window expires only older dates on the next engagement");
    }

    private static ProposePeaceCommand Offer(Nation n, StrategicWar w) =>
        new() { IssuerId = n.Id, WarId = w.Id, Terms = PeaceTerms.FieldVictory };

    private static void Three(Campaign c, Nation a, Nation b, StrategicWar w)
    {
        var battle = Battle(c, a, b, w);
        foreach (var day in new[] { 47, 89, 96 })
        {
            Next(c, day);
            FieldVictory.Record(c, battle, a.Id);
        }
    }

    private static LandBattle Battle(Campaign c, Nation a, Nation b, StrategicWar w) =>
        new() { WarId = w.Id, AttackerId = b.Id, DefenderId = a.Id, AttackerLosses = 2000, DefenderLosses = 300,
            ProvinceId = Array.IndexOf(c.ProvinceMap.ProvinceToNation, (ushort)a.MapIndex) };

    private static (Campaign, Nation, Nation, StrategicWar) World(bool declared, bool civil)
    {
        var (c, a, b) = TerritorialRecoveryTests.World();
        c.ConfigureSinglePlayer(a.Id);
        var war = new StrategicWar { Id = 0, AttackerId = declared ? a.Id : b.Id, DefenderId = declared ? b.Id : a.Id,
            CivilConflict = civil, AttackerStartStrength = 1, DefenderStartStrength = 1, AiNegotiationUnlockDay = 1095 };
        c.Wars.Add(war);
        c.MarkWarsChanged();
        return (c, a, b, war);
    }

    private static void Next(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException("field victory: " + reason);
        Console.WriteLine("PASS field victory: " + reason);
    }
}
