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
        Check(!FieldVictory.Read(c, w, a.Id).Ready && w.FieldResults.Count == 16,
            "one swarm of fights in a single day cannot prove sustained defense");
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
