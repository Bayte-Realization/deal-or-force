// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

static class PeaceAuthorityTests
{
    const int Winner = 0, Defender = 1, Ally = 2, Other = 3;

    static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("peace authority: " + detail);
        Console.WriteLine("PASS peace authority: " + detail);
    }

    // An occupied subject triggers the menu fallback because its separate
    // incorporation is not a valid written demand. The seat still has a say.
    static Campaign World(int player, bool movement = false)
    {
        var c = new Campaign(61113);
        var cells = new ushort[] { 1001, 1002, 1003, 1004 };
        var owners = new ushort[] { 501, 502, 503, 504 };
        for (int i = 0; i < cells.Length; i++)
        {
            var tag = "QA" + i;
            c.AddNation(new Nation { Tag = tag, MapIndex = owners[i], Name = tag, Population = 100_000, Gdp = 100 });
            c.States.Add(new ScenarioState { Id = tag, MapIndex = cells[i], NationId = tag,
                NationMapIndex = owners[i], Name = tag, Population = 100_000 });
        }
        if (movement)
        {
            c.Nations[Defender].Movement = new MovementState { Id = "camp", Landless = true };
            c.Nations[Defender].Population = 0;
            c.States[1].NationMapIndex = owners[1] = 501;
            c.States[1].NationId = c.Nations[Winner].Tag;
        }
        c.ConfigureSinglePlayer(player);
        c.AttachProvinceTopology(ProvinceTopology.Build(cells, owners, 4, 1, _ => false));
        c.Armies.Clear();
        var war = new StrategicWar { Id = 11, AttackerId = Winner, DefenderId = Defender, WarScore = 53f,
            LastPeaceProposalDay = -999 };
        c.Wars.Add(war);
        var p = Array.IndexOf(c.ProvinceMap.ProvinceToState, (ushort)1002);
        war.OriginalController[p] = 502;
        c.SetProvinceController(p, 501);
        c.Nations[Defender].SubjectType = "puppet";
        c.Nations[Defender].OverlordId = Other;
        c.Defines.ForcePeaceOnTotalOccupationOrFullScore = true;
        c.Defines.AiPeaceOfferToPlayerIntervalDays = 60;
        return c;
    }

    static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);

    static void Ask(Campaign c, int actor = Winner) => AiStatecraft.Negotiate(c, c.Nations[actor], c.Wars[0]);

    static bool Waiting(Campaign c)
    {
        var w = c.Wars[0];
        return !w.Ended && w.PendingOfferFromId == Winner && !w.PendingOfferIsWritten &&
               w.PendingOfferTerms == PeaceTerms.EnforceDemands && PeaceOffers.AwaitingAnswer(w, Defender);
    }

    static void Reserve(Campaign c) => c.Nations[Defender].FightersGoneToGround[1002] = 18_000f;

    static AnswerPeaceOfferCommand Answer(Campaign c, bool accept)
    {
        var w = c.Wars[0];
        return new AnswerPeaceOfferCommand { IssuerId = Defender, WarId = w.Id, Accept = accept,
            ReviewedBorder = PeaceReview.Read(c, w, Winner, w.PendingOfferTerms).Revision };
    }

    public static void Run()
    {
        var c = World(Defender);
        Reserve(c);
        var w = c.Wars[0];
        Check(Partisans.DetachmentsInHiding(c, c.Nations[Defender]) > 0, "the occupied seat can still resist");
        Ask(c);
        Check(Waiting(c), "a losing player receives the AI demand instead of signing a surrender");
        var old = Answer(c, true);
        Day(c, 59);
        PeaceOffers.Expire(c);
        Ask(c);
        Check(Waiting(c) && w.PendingOfferDay == 0, "another AI review leaves the live letter in place");
        Day(c, 60);
        PeaceOffers.Expire(c);
        old.Apply(c);
        Check(!w.Ended && w.PendingOfferFromId < 0 && w.RefusedOfferDay == 60, "a late reply cannot sign an expired offer");
        Day(c, 119);
        Ask(c);
        Check(!w.Ended && w.PendingOfferFromId < 0, "expiry still observes the player offer interval");
        Day(c, 120);
        Ask(c);
        Check(Waiting(c), "a new offer is possible after the interval");
        Answer(c, false).Apply(c);
        Check(!w.Ended && w.PendingOfferFromId < 0 && w.RefusedOfferDay == 120, "an explicit refusal stands");
        Day(c, 180);
        Ask(c);
        Check(Waiting(c), "renewed terms still require a decision");
        Answer(c, true).Apply(c);
        Check(w.Ended && w.WinnerId == Winner && w.PeaceProposerId == Winner, "the reviewed demand can be accepted");

        var field = World(Defender);
        field.Armies.Add(new Army { Id = 21, NationId = Defender, ProvinceId = 3, Divisions = 1, Strength = 1 });
        Ask(field);
        Check(Waiting(field), "a formation in the field protects the decision");
        var coalition = World(Defender);
        coalition.Wars[0].DefenderAllies.Add(Ally);
        Ask(coalition, Ally);
        Check(!coalition.Wars[0].Ended && coalition.Wars[0].PendingOfferFromId < 0, "a junior cannot offer the leader's surrender");
        Ask(coalition);
        Check(Waiting(coalition), "an ally still holding a region can raise forces");
        var movement = World(Defender, movement: true);
        Ask(movement);
        Check(!movement.Wars[0].Ended && movement.Nations[Defender].Landless, "a landless movement remains playable");

        var humanAlly = World(Ally);
        humanAlly.Wars[0].DefenderAllies.Add(Ally);
        Ask(humanAlly);
        Check(!humanAlly.Wars[0].Ended, "the AI cannot settle over a human ally's head");
        var opponents = World(Winner);
        opponents.AddHumanSeat(Defender);
        opponents.Wars[0].AttackerAllies.Add(Ally);
        Ask(opponents, Ally);
        Check(!opponents.Wars[0].Ended && opponents.Wars[0].PendingOfferFromId < 0, "two human leaders retain both signatures");

        var overrun = World(Defender);
        Ask(overrun);
        Check(overrun.Wars[0].Ended && overrun.Wars[0].WinnerId == Winner, "a complete military defeat still ends the war");
        var computers = World(Other);
        Reserve(computers);
        Ask(computers);
        Check(computers.Wars[0].Ended && computers.Wars[0].WinnerId == Winner, "unplayed belligerents still settle automatically");
        var victor = World(Winner);
        Ask(victor, Defender);
        Check(!victor.Wars[0].Ended && victor.Wars[0].PendingOfferFromId == Defender &&
            victor.Wars[0].PendingOfferTerms == PeaceTerms.Capitulate, "a human victor still receives the surrender");
        RemoteAnswer();
    }

    static void RemoteAnswer()
    {
        var host = World(Other);
        var peer = World(Other);
        foreach (var c in new[] { host, peer })
        {
            c.AddHumanSeat(Defender);
            Reserve(c);
            Ask(c);
            Check(c.IsHotseat && c.Player.Id == Other && Waiting(c), "the inactive second seat retains its right to decide");
        }
        peer.NextSeat();
        string type = "", json = "";
        peer.Commands.SubmitInterceptor = submitted => NetworkCommandCodec.TryEncode(submitted, out type, out json);
        peer.Commands.Enqueue(Answer(peer, true));
        peer.Commands.ApplyAll(peer);
        peer.Commands.SubmitInterceptor = null;
        Check(peer.Player.Id == Defender && Waiting(peer) && Waiting(host), "submission alone never signs on either peer");
        if (!NetworkCommandCodec.TryDecode(type, json, out var command)) throw new Exception("peace authority: decode");
        command.Apply(host);
        command.Apply(peer);
        Check(host.Wars[0].Ended && peer.Wars[0].Ended && host.Wars[0].WinnerId == peer.Wars[0].WinnerId &&
            host.ProvinceController.SequenceEqual(peer.ProvinceController) &&
            host.ProvinceMap.ProvinceToNation.SequenceEqual(peer.ProvinceMap.ProvinceToNation),
            "the decoded answer settles identical borders on both seats");
    }
}
