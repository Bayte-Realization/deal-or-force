// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

public static class SeparatePeaceScaleTests
{
    private sealed record Table(Campaign World, StrategicWar War, Nation Member, PeaceDemand Draft);

    [TestSuite("--separate-peace-scale-only", IncludeInDefaultRun = false,
        Description = "Large occupied coalition member, separate treaty prices, consent and continuing war")]
    public static void Run()
    {
        var table = OccupiedMember();
        CheckFronts(table);
        CheckTerms(table);
        CheckConsent(table);
        CompareConnection(table);
        Sign(table);
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Separate peace scale: " + detail);
        Console.WriteLine("PASS separate peace scale: " + detail);
    }

    private static Table OccupiedMember()
    {
        if (!MapCatalog.SetActiveMap(MapCatalog.StandardId)) throw new InvalidOperationException("The scale test requires Standard.");
        ProvinceOwnership.ResetCatalog();
        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var reason))
            throw new InvalidOperationException(reason);
        var c = Campaign.CreateBootstrap(20261207);
        c.AttachProvinceTopology(map);
        c.Defines.ForcePeaceOnTotalOccupationOrFullScore = true;
        var leader = c.NationByTag("DEU");
        var member = c.NationByTag("CAN");
        c.ConfigureSinglePlayer(leader.Id);
        var war = new StrategicWar { Id = 9901, Name = "Separate treaty", AttackerId = leader.Id,
            DefenderId = c.NationByTag("FRA").Id, StartedDay = c.ElapsedDays - 400, WarScore = 40f };
        war.AttackerAllies.Add(c.NationByTag("HUN").Id);
        war.DefenderAllies.Add(member.Id);
        c.Wars.Add(war);
        Oppose(c, war);
        var draft = new PeaceDemand { WarId = war.Id, ProposerId = leader.Id, SeparateMemberId = member.Id };
        for (int p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.ProvinceToNation[p] != member.MapIndex || map.IsWater(p)) continue;
            war.OriginalController[p] = c.ProvinceController[p];
            c.ProvinceController[p] = (ushort)leader.MapIndex;
            c.ProvinceOccupation[p] = 1f;
            draft.Provinces.Add(p);
        }
        return new Table(c, war, member, draft);
    }

    private static void Oppose(Campaign c, StrategicWar war)
    {
        foreach (var a in war.Side(true))
            foreach (var d in war.Side(false))
            {
                var relation = CampaignDiplomacy.Get(c, a, d);
                relation.Stance = DiplomaticStance.AtWar;
                relation.TruceUntil = 0;
            }
        c.MarkWarsChanged();
    }

    private static float Measure(Table table, string key)
    {
        var (c, war, member, demand) = table;
        var signed = SeparatePeace.Round(c, war, demand);
        var bill = SeparatePeace.Exchanged(c, war, signed);
        var allowance = SeparatePeace.Allowance(c, war, signed);
        var counted = MathF.Min(20, bill.HeldOfToOtherSide * .25f);
        var effective = bill.ToOtherSide - bill.HeldOfToOtherSide + counted;
        var net = SeparatePeace.Balance(c, war, signed);
        Console.WriteLine($"GATES {key} membership=[{SeparatePeace.Refusal(c, war, member.Id)}] legality=[{SeparatePeace.BlockReason(c, war, demand, false)}] delivery=[{PeaceOffers.DeliveryBlockReason(c, war, c.Player, member, demand)}]");
        var block = SeparatePeace.BlockReason(c, war, demand);
        var full = PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member);
        Console.WriteLine(FormattableString.Invariant($"SCALE {key} full={full} n={signed.Provinces.Count} gross={bill.ToOtherSide:R} offer={bill.ToMember:R} held={bill.HeldOfToOtherSide:R} counted={counted:R} effective={effective:R} allowance={allowance:R} balance={net:R} block=[{block}]"));
        Check(net == allowance + bill.ToMember - effective, key + " uses the actual concession and occupation credit");
        Check(block == PeaceConference.BlockReason(c, war, demand), key + " agrees with the conference");
        var quote = SeparatePeace.Quote(c, war, signed);
        Check((quote.MemberProposes, quote.TotalOccupationRule) == (false, full), key + " shows the correct occupation rule");
        Check((quote.Demand, quote.Offer) == (bill.ToOtherSide, bill.ToMember), key + " shows both sides of the exchange");
        Check((quote.Occupied, quote.CountedOccupied) == (bill.HeldOfToOtherSide, counted),
            key + " shows only base occupation credit");
        Check((quote.Allowance, quote.EffectiveDemand, quote.Balance) == (allowance, effective, net),
            key + " shows the exact decision");
        return net;
    }

    private static void CheckFronts(Table table)
    {
        var (c, war, member, draft) = table;
        var p = draft.Provinces.Min();
        c.ProvinceController[p] = (ushort)member.MapIndex;
        c.ProvinceOccupation[p] = 0f;
        Measure(table, "unheld");
        Check(SeparatePeace.Refusal(c, war, member.Id) == "", "the original wartime minimum is met");
        Check(!PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member), "one province is still free");
        var since = war.StartedDay;
        war.StartedDay = c.ElapsedDays;
        var early = SeparatePeace.Refusal(c, war, member.Id);
        Check(early.Length > 0 && SeparatePeace.BlockReason(c, war, draft, false) == early,
            "the minimum time still applies before willingness is considered");

        var outsider = c.NationByTag("ESP");
        var other = new StrategicWar { Id = war.Id + 1, AttackerId = outsider.Id, DefenderId = member.Id };
        c.Wars.Add(other);
        c.MarkWarsChanged();
        c.ProvinceController[p] = (ushort)outsider.MapIndex;
        c.ProvinceOccupation[p] = 1f;
        war.StartedDay = since;
        Measure(table, "foreign");
        Check(!PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member), "occupation by a third side does not qualify");
        Check(!SeparatePeace.Claimable(c, war, draft).Contains(p) &&
            !SeparatePeace.Round(c, war, draft).Provinces.Contains(p), "another war's occupation is excluded");

        c.Wars.Remove(other);
        c.MarkWarsChanged();
        c.ProvinceController[p] = (ushort)c.NationByTag("HUN").MapIndex;
        war.StartedDay = c.ElapsedDays;
        Check(PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member) && SeparatePeace.Refusal(c, war, member.Id) == "",
            "an ally in this war completes occupation even on day one");
        war.StartedDay = since;
        Measure(table, "ally");
        c.ProvinceController[p] = (ushort)c.Player.MapIndex;
    }

    private static void CheckTerms(Table table)
    {
        var (c, war, _, draft) = table;
        var signed = SeparatePeace.Round(c, war, draft);
        var exchange = SeparatePeace.Exchanged(c, war, signed);
        Check(signed.Provinces.SetEquals(draft.Provinces) && exchange.ToOtherSide > 1000, "the full claim exceeds 1,000");
        var balance = Measure(table, "full");
        draft.Reparations = true;
        var indemnity = Measure(table, "reparations");
        var priced = SeparatePeace.Exchanged(c, war, SeparatePeace.Round(c, war, draft));
        Console.WriteLine(FormattableString.Invariant($"SCALE rep_delta={(double)balance - indemnity:R} nominal={c.Defines.PeaceCostReparations:R}"));
        Check(priced.ToOtherSide == exchange.ToOtherSide + c.Defines.PeaceCostReparations,
            "reparations are charged outside the occupation discount");
        var quote = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, draft));
        Check((quote.DemandLand, quote.DiplomaticTerms) == (exchange.ToOtherSide, c.Defines.PeaceCostReparations),
            "the quote splits gross land and reparations");
        Check((quote.OtherLand, quote.Occupied, quote.CountedOccupied) == (0f, quote.DemandLand, 20f),
            "full occupation removes the detached surcharge and keeps the diplomatic discount");
        Check((quote.LandPoints > 100, quote.OverLandLimit, quote.LandLimit) == (true, true, 100),
            "the independent land limit still applies to an occupied country");
        draft.OfferReparations = true;
        Check(SeparatePeace.BlockReason(c, war, draft, false) == Loc.Get("peace.bilateral.err.contradictory_terms"),
            "opposite reparations are rejected before the land limit");
        draft.OfferReparations = draft.Reparations = false;
        draft.OfferLongTruce = true;
        Check(Measure(table, "concession") > balance, "offered concessions count in the opposite direction");
        draft.OfferLongTruce = false;
        var exit = new PeaceDemand { WarId = war.Id, ProposerId = draft.SeparateMemberId,
            SeparateMemberId = draft.SeparateMemberId, OfferLongTruce = true };
        var reverse = SeparatePeace.Round(c, war, exit);
        Check(SeparatePeace.Counterparty(c, war, exit) == c.Player &&
            SeparatePeace.Balance(c, war, reverse) == SeparatePeace.OtherSideBalance(c, war, reverse),
            "an exiting author's concessions are priced by the opposing leader");
        CheckReverseQuote(c, war, reverse);
    }

    private static void CheckReverseQuote(Campaign c, StrategicWar war, PeaceDemand reverse)
    {
        var counter = SeparatePeace.Quote(c, war, reverse);
        var trade = SeparatePeace.Exchanged(c, war, reverse);
        Check(counter.MemberProposes && !counter.TotalOccupationRule, "the author is the departing member");
        Check((counter.Demand, counter.Offer) == (trade.ToMember, trade.ToOtherSide), "the author sees their demands first");
        Check((counter.Occupied, counter.CountedOccupied, counter.EffectiveDemand) == (0f, 0f, counter.Demand),
            "the receiving leader has no occupation credit");
        Check(counter.Balance == SeparatePeace.OtherSideBalance(c, war, reverse), "the quote follows the receiving leader");
    }

    private static void CheckConsent(Table table)
    {
        var (c, war, member, full) = table;
        var blocked = SeparatePeace.BlockReason(c, war, full, false);
        Check(blocked.Length > 0 && SeparatePeace.BlockReason(c, war, full) == blocked,
            "the full claim exceeds the land limit regardless of willingness");
        c.AddHumanSeat(member.Id);
        Check(SeparatePeace.BlockReason(c, war, full) == blocked, "a human seat cannot waive the land limit");
        c.ConfigureSinglePlayer(full.ProposerId);

        // A legal paper still needs consent. Leave one unclaimed province free so that
        // occupation cannot force the answer. Indemnity, disarmament and humiliation cost 62.
        var part = SeparatePeace.AffordablePart(c, war, full);
        var free = full.Provinces.Except(part.Provinces).Min();
        c.SetProvinceController(free, (ushort)member.MapIndex);
        part.Reparations = part.Demilitarise = part.Humiliate = true;
        AskHuman(new Table(c, war, member, part));
        c.SetProvinceController(free, (ushort)c.Player.MapIndex);
        c.ProvinceOccupation[free] = 1f;
    }

    private static void AskHuman(Table table)
    {
        var (c, war, member, draft) = table;
        var computer = SeparatePeace.BlockReason(c, war, draft);
        Check(computer.Length > 0 && SeparatePeace.BlockReason(c, war, draft, false) == "",
            "only willingness blocks the legal but costly partial treaty");
        c.AddHumanSeat(member.Id);
        Check(SeparatePeace.BlockReason(c, war, draft) == "", "the human seat decides for itself");
        c.ObserverMode = true;
        Check(SeparatePeace.BlockReason(c, war, draft) == computer, "observation uses the computer's willingness");
        c.ObserverMode = false;
        var offer = BilateralPeaceCommand.From(draft);
        offer.Apply(c);
        Check(offer.Delivered && PeaceOffers.AwaitingAnswer(war, member.Id) && war.SeparatePeaces.Count == 0,
            "a human member receives a paper, never an automatic signature");
        Check(PeaceOffers.DeliveryBlockReason(c, war, c.Player, member, draft).Length > 0, "no pending paper replacement");
        Check(PeaceOffers.Answer(c, war, member.Id, false) && war.Involves(member.Id), "refusal leaves the member fighting");
        c.ConfigureSinglePlayer(draft.ProposerId);
    }

    private static void CompareConnection(Table table)
    {
        var (c, war, member, draft) = table;
        var detached = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, draft));
        var blocked = SeparatePeace.BlockReason(c, war, draft, false);
        Check(blocked.Length > 0 && PeaceOffers.DeliveryBlockReason(c, war, c.Player, member, draft) == "",
            "a valid addressee cannot legalise the oversized paper");
        var initial = BilateralPeaceCommand.From(draft);
        initial.Apply(c);
        Check((initial.Delivered, initial.Note, war.SeparatePeaces.Count) == (false, blocked, 0),
            "the command refuses the full paper for the same reason");
        Check(draft.Provinces.All(p => c.ProvinceMap.ProvinceToNation[p] == member.MapIndex),
            "an oversized order transfers no land");

        war.AttackerAllies.Add(c.NationByTag("USA").Id);
        Oppose(c, war);
        var connected = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, draft));
        Check(connected.Occupied == detached.Occupied && connected.DemandLand > 1000,
            "the occupied diplomatic weight is unchanged and remains larger than 1,000");
        Check((connected.LandPoints, connected.DemandLand) == (detached.LandPoints, detached.DemandLand),
            "a new land neighbour changes neither bill after full occupation");
        Check(Measure(table, "connected") > 0 && SeparatePeace.BlockReason(c, war, draft) == blocked,
            "even a favourable balance cannot bypass the land limit");
    }

    private static void Sign(Table table)
    {
        var (c, war, member, full) = table;
        var draft = SeparatePeace.AffordablePart(c, war, full);
        var signed = SeparatePeace.Round(c, war, draft);
        var price = SeparatePeace.Quote(c, war, signed);
        Check(price.LandPoints is > 0 and <= 100 && signed.Provinces.IsProperSubsetOf(full.Provinces),
            "the explicit counteroffer fits and leaves part of Canada intact");
        var offer = BilateralPeaceCommand.From(draft);
        c.Commands.Enqueue(offer);
        c.Commands.ApplyAll(c);
        Console.WriteLine($"SIGN delivered={offer.Delivered} stillFighting={war.Involves(member.Id)} ended={war.Ended} transfers={war.SeparatePeaces.Count}");
        Check(offer.Delivered && war.SeparatePeaces.Single().ProvincesCeded == signed.Provinces.Count,
            "the partial treaty is signed exactly once");
        Check(signed.Provinces.All(p => c.ProvinceMap.ProvinceToNation[p] == c.Player.MapIndex),
            "every quoted province changed title");
        Check(full.Provinces.Except(signed.Provinces).All(p =>
            (c.ProvinceMap.ProvinceToNation[p], c.ProvinceController[p]) == (member.MapIndex, member.MapIndex)),
            "unclaimed land and control return to the departing country");
        Check(!war.Ended && !war.Involves(member.Id) && war.Opposes(c.Player.Id, war.DefenderId),
            "the member leaves while both leaders keep fighting");
    }
}
