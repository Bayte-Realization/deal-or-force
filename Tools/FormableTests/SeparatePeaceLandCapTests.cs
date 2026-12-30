// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

public static class SeparatePeaceLandCapTests
{
    private sealed record Table(Campaign World, StrategicWar War, Nation Member, PeaceDemand Draft);

    [TestSuite("--separate-peace-cap-only", IncludeInDefaultRun = false,
        Description = "Separate war surrender, territorial cap, deterministic counterproposal and withdrawals")]
    public static void Run() => CheckMap("world_standard");

    internal static void CheckMap(string mapId)
    {
        CheckUnits();
        var table = OccupiedMember(mapId);
        CheckConsent(table);
        CheckRounding(table);
        CheckPartialPopulation(table);
        CheckBloc(table);
        CheckReverse(table);
        CheckConnection(table);
        CheckSurrender(table);
        CheckSmallAlly(table);
        CheckLimited(table);
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException("Separate land cap: " + description);
        Console.WriteLine("PASS separate land cap: " + description);
    }

    private static void CheckUnits()
    {
        var exact = new SeparateLandSize(1_250_000_000_000, 50_000_000);
        Check(exact.Points == 100 && !exact.Over && exact.Add(new(1, 0)).Points == 101 &&
            exact.Add(new(0, 1)).Over, "one final ceiling, inclusive 100 and no discarded fraction");
        Check(new SeparateLandSize(12_500_000_000, 500_000).Points == 1, "two half points cost one");
        Check(SeparateLandArea.CellArea((5760, 2880), 0) == 26343 &&
            SeparateLandArea.CellArea((5760, 2880), 2879) == 26343, "the polar rows are symmetric");
        var old = new PeaceDemand { SeparateMemberId = 1 };
        old.Provinces.Add(1);
        Check(SeparateLandBudget.Measure(null, old) == default &&
            SeparatePeace.AffordablePart(null, null, old).Provinces.SetEquals(old.Provinces),
            "an unavailable map cannot fabricate land or discard demands");
    }

    private static Table OccupiedMember(string mapId)
    {
        MapCatalog.SetModRoots(Array.Empty<string>());
        if (!MapCatalog.SetActiveMap(mapId)) throw new InvalidOperationException(mapId);
        ProvinceOwnership.ResetCatalog();
        var entry = ScenarioLibrary.Discover(Array.Empty<string>(), "", true).Single(e => e.Id == "2024");
        var c = ScenarioLibrary.Create(entry, 42);
        new DealOrForce.Modding.ModLoader().ApplyCampaignData(c);
        if (!ScenarioWorldCheck.AttachMap(c, out var reason)) throw new InvalidOperationException(reason);
        c.Wars.Clear();
        var leader = c.NationByTag("DEU");
        var member = c.NationByTag("IRN");
        c.ConfigureSinglePlayer(leader.Id);
        c.Defines.ForcePeaceOnTotalOccupationOrFullScore = true;
        c.Defines.PeaceWholeRegions = true;
        c.Defines.PeaceAlliedBenefits = true;
        var war = new StrategicWar { Id = 9902, Name = "Territorial limit", AttackerId = leader.Id,
            DefenderId = c.NationByTag("FRA").Id, StartedDay = c.ElapsedDays - 400, WarScore = 40f };
        war.DefenderAllies.Add(member.Id);
        c.Wars.Add(war);
        c.MarkWarsChanged();
        foreach (int defender in war.Side(false))
            CampaignDiplomacy.Get(c, leader.Id, defender).Stance = DiplomaticStance.AtWar;
        var map = c.ProvinceMap;
        for (int p = 1; p <= map.ProvinceCount; p++)
        {
            if (map.ProvinceToNation[p] != member.MapIndex || map.IsWater(p)) continue;
            war.OriginalController[p] = c.ProvinceController[p];
            c.SetProvinceController(p, (ushort)leader.MapIndex);
            c.ProvinceOccupation[p] = 1f;
        }
        var draft = SeparatePeace.Draft(c, war, member.Id, SeparatePeaceTerms.Concede);
        return new(c, war, member, draft);
    }

    private static void CheckConsent(Table table)
    {
        var (c, war, member, draft) = table;
        var quote = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, draft));
        Console.WriteLine(FormattableString.Invariant($"CAP {c.MapId} full={quote.LandPoints} area={quote.LandKm2:F2} people={quote.LandPeople}"));
        Check((quote.LandPoints, quote.LandLimit) == (148, 100), "Iran costs 148 of 100 points");
        Check(quote.OverLandLimit, "Iran exceeds the land cap");
        Check(quote.OtherLand == 0, "overseas occupation has no unoccupied markup");
        Check(quote.TotalOccupationRule, "the ally is fully occupied");
        var blocked = SeparatePeace.BlockReason(c, war, draft);
        Check(blocked.Length > 0, "the cap explains refusal");
        Check(blocked == SeparatePeace.BlockReason(c, war, draft, false), "the reason is independent of willingness");
        Check(blocked == PeaceConference.BlockReason(c, war, draft), "the conference gives the same reason");
        Check(!SeparatePeace.SignWritten(c, war, draft, false), "the written demand cannot bypass the cap");
        Check(!SeparatePeace.Sign(c, war, member.Id, SeparatePeaceTerms.Concede), "an earlier yes cannot waive the cap");
        CheckWrittenOrder(table);
    }

    private static void CheckWrittenOrder(Table table)
    {
        var (c, war, member, draft) = table;
        var command = BilateralPeaceCommand.From(draft);
        command.Apply(c);
        Check(!command.Delivered && war.SeparatePeaces.Count == 0, "oversized written orders are never trimmed");
        var ordinary = PeaceConference.CopyTerms(draft);
        ordinary.SeparateMemberId = -1;
        ordinary.Provinces.UnionWith(draft.Provinces);
        Check(SeparateLandBudget.Measure(c, ordinary) == default, "ordinary peace has no separate cap");
        SeparatePeace.Tick(c);
        Check(!c.PendingEvents.SelectMany(e => e.Options).Any(o => o.SeparatePeaceWarId == war.Id &&
            o.SeparatePeaceMemberId == member.Id), "no stale surrender-all prompt for the human recipient");
    }

    private static void CheckRounding(Table table)
    {
        var (c, war, _, draft) = table;
        var paper = PeaceConference.CopyTerms(draft);
        var regionIds = "01 02 03 04 05 06 08 10 11 13 14 15 16 17 18 19 20 21 22 23 24 26 27 28"
            .Split(' ').Select(key => "ir_" + key).ToHashSet();
        foreach (var state in c.States.Where(s => regionIds.Contains(s.Id)))
            paper.Provinces.UnionWith(c.ProvinceMap.ProvincesOfState(state.MapIndex).ToArray());
        var quote = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, paper));
        Check((quote.LandPoints, quote.LandPeople) == (100, 53_575_949), "24 regions, exact residents and cost");
        Check(!quote.OverLandLimit, "the ceiling is inclusive");
        Check(SeparatePeace.BlockReason(c, war, paper).Length == 0, "the exact budget can be signed");
        var added = c.States.Single(s => s.Id == "ir_31");
        war.ClaimedStateMapIndex = added.MapIndex;
        paper.Provinces.Add(c.ProvinceMap.ProvincesOfState(added.MapIndex)[0]);
        var final = SeparatePeace.Round(c, war, paper);
        Check(SeparatePeace.Quote(c, war, final).LandPoints == 102 &&
            SeparatePeace.BlockReason(c, war, paper, false).Length > 0, "war-goal rounding is priced before signing");
        war.ClaimedStateMapIndex = -1;
    }

    private static void CheckPartialPopulation(Table table)
    {
        var (c, _, member, draft) = table;
        var state = c.StateByMapIndex(member.CapitalStateMapIndex);
        var all = c.ProvinceMap.ProvincesOfState(state.MapIndex).ToArray();
        if (all.Length < 2) return;
        var part = all.Take(all.Length / 2).ToArray();
        var offer = PeaceConference.CopyTerms(draft);
        offer.Provinces.UnionWith(part);
        float share = StatePartition.PeopleShare(c, c.ProvinceMap, state, part, all);
        var bill = SeparateLandBudget.Measure(c, offer);
        Check(bill.People == Math.Min(state.Population, (long)MathF.Round(state.Population * share)),
            "a partial state's residents follow the scenario's own urban and rural weights");
    }

    private static void CheckBloc(Table table)
    {
        var (c, war, member, draft) = table;
        var subject = c.NationByTag("KRG");
        var holder = c.NationByTag("HUN");
        var old = (subject.OverlordId, subject.SubjectType);
        subject.OverlordId = member.Id;
        subject.SubjectType = "puppet";
        war.DefenderAllies.Add(subject.Id);
        war.AttackerAllies.Add(holder.Id);
        c.MarkWarsChanged();
        var added = Enumerable.Range(1, c.ProvinceMap.ProvinceCount)
            .Where(p => c.ProvinceMap.ProvinceToNation[p] == subject.MapIndex && !c.ProvinceMap.IsWater(p))
            .ToDictionary(p => p, p => c.ProvinceController[p]);
        foreach (int p in added.Keys) c.SetProvinceController(p, (ushort)holder.MapIndex);
        var all = SeparatePeace.Draft(c, war, member.Id, SeparatePeaceTerms.Concede);
        var signed = SeparatePeace.Round(c, war, all);
        Check(SeparatePeace.Quote(c, war, signed).LandPoints == 158, "one bloc bill includes dependent ground");
        Check(signed.Provinces.IsProperSupersetOf(draft.Provinces), "dependent provinces joined the terms");
        Check(SeparatePeace.Receivers(c, war, signed).Values.Distinct().Count() == 2, "two distinct recipients");
        Check(SeparatePeace.BlockReason(c, war, all, false).Length > 0, "no second allowance");
        foreach (var (p, before) in added) c.SetProvinceController(p, before);
        (subject.OverlordId, subject.SubjectType) = old;
        war.DefenderAllies.Remove(subject.Id);
        war.AttackerAllies.Remove(holder.Id);
        c.MarkWarsChanged();
    }

    private static void CheckReverse(Table table)
    {
        var (c, war, member, draft) = table;
        var offer = new PeaceDemand { WarId = war.Id, ProposerId = member.Id,
            SeparateMemberId = member.Id, OfferLongTruce = true, Reparations = true };
        offer.OfferProvinces.UnionWith(draft.Provinces.Where(p =>
            c.ProvinceMap.ProvinceToState[p] != member.CapitalStateMapIndex));
        var quoted = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, offer));
        Check(quoted.MemberProposes, "the member proposes the agreement");
        Check(quoted.OverLandLimit, "offered land and diplomatic offsets do not waive the limit");
        Check(!SeparatePeace.SignWritten(c, war, offer, false), "do not sign an oversized offer");
        var part = SeparatePeace.AffordablePart(c, war, offer);
        var price = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, part));
        Check(price.LandPoints is > 0 and <= 100, "the member's own offer respects the same cap");
        Check(part.OfferProvinces.IsProperSubsetOf(offer.OfferProvinces), "trim only the oversized offer");
        Check((part.Reparations, part.OfferLongTruce) == (true, true), "retain reparations and the longer truce");
        Check(SeparatePeace.BlockReason(c, war, part, false).Length == 0, "the reverse proposal remains signable");
    }

    private static void CheckConnection(Table table)
    {
        var (c, war, _, draft) = table;
        var first = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, draft));
        var pakistan = c.NationByTag("PAK");
        war.AttackerAllies.Add(pakistan.Id);
        c.MarkWarsChanged();
        var joined = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, draft));
        Check((first.DemandLand, first.LandPoints, first.Balance) == (joined.DemandLand, joined.LandPoints, joined.Balance),
            "alliance adjacency changes neither of the occupied prices");
        war.AttackerAllies.Remove(pakistan.Id);
        c.MarkWarsChanged();
    }

    private static void CheckSurrender(Table table)
    {
        var (c, war, member, full) = table;
        var fitted = SeparatePeace.AffordablePart(c, war, full);
        var reverseOrder = PeaceConference.CopyTerms(full);
        reverseOrder.Provinces.UnionWith(full.Provinces.OrderByDescending(p => p));
        var repeated = SeparatePeace.AffordablePart(c, war, reverseOrder);
        var price = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, fitted));
        Console.WriteLine($"CAP {c.MapId} selected={price.LandPoints} ids={fitted.Provinces.Count}/{full.Provinces.Count}");
        Check(price.LandPoints is > 0 and <= 100, "counterproposal is within budget");
        Check(fitted.Provinces.IsProperSubsetOf(full.Provinces), "counterproposal gives up some demands");
        Check(fitted.Provinces.SetEquals(repeated.Provinces), "same counterproposal in reverse input order");
        Check(Connected(c.ProvinceMap, fitted.Provinces), "one component by regional land borders");
        c.ConfigureSinglePlayer(war.DefenderId);
        var left = full.Provinces.Except(fitted.Provinces).ToArray();
        war.OriginalController.Remove(left[0]);
        SeparatePeace.Tick(c);
        Check(!war.Ended, "the main war continues after the AI surrender");
        Check(!war.Involves(member.Id), "the separate member is no longer at war");
        Check(war.SeparatePeaces.Count == 1, "the AI signed one separate peace");
        Check(fitted.Provinces.All(p => c.ProvinceMap.ProvinceToNation[p] == c.NationById(war.AttackerId).MapIndex),
            "the AI receives the land in its counterproposal");
        Check(left.All(p => (c.ProvinceMap.ProvinceToNation[p], c.ProvinceController[p], c.ProvinceOccupation[p]) ==
            (member.MapIndex, member.MapIndex, 0f)), "all other occupation ends even without controller history");
    }

    private static void CheckSmallAlly(Table table)
    {
        var (c, war, _, _) = table;
        var small = c.NationByTag("KRG");
        var leader = c.NationById(war.AttackerId);
        c.ConfigureSinglePlayer(leader.Id);
        war.DefenderAllies.Add(small.Id);
        c.MarkWarsChanged();
        CampaignDiplomacy.Get(c, leader.Id, small.Id).Stance = DiplomaticStance.AtWar;
        var land = Reintegration.Everything(c, small);
        foreach (var p in land)
        {
            war.OriginalController[p] = c.ProvinceController[p];
            c.SetProvinceController(p, (ushort)leader.MapIndex);
            c.ProvinceOccupation[p] = 1f;
        }
        var draft = SeparatePeace.Draft(c, war, small.Id, SeparatePeaceTerms.Concede);
        var quote = SeparatePeace.Quote(c, war, SeparatePeace.Round(c, war, draft));
        Check(quote.LandPoints == 10 && SeparatePeace.BlockReason(c, war, draft) == "",
            "an occupied small member remains affordable after another member left");
        var order = BilateralPeaceCommand.From(draft);
        order.Apply(c);
        Check(order.Delivered && land.All(p => c.ProvinceMap.ProvinceToNation[p] == leader.MapIndex),
            "all Kurdistan provinces are transferred on the real command");
        Check(!war.Ended && !war.Involves(small.Id), "the two leaders keep fighting");
        c.ConfigureSinglePlayer(war.DefenderId);
    }

    private static void CheckLimited(Table table)
    {
        var (c, first, member, full) = table;
        c.ScenarioMeta = new() { EraSet = EraSets.DefaultSetId, Era = "confessional" };
        c.ScenarioFlags = new() { ScenarioWorld.AuthoritativeProvinces };
        LateModernEra.Start(c);
        c.Defines.PreIndustrialBorderWarPreserveLastRegion = true;
        var war = new StrategicWar { Id = 9903, AttackerId = first.DefenderId, DefenderId = first.AttackerId,
            Justification = "border_war", Limited = true, StartedDay = c.ElapsedDays - 400 };
        war.DefenderAllies.Add(member.Id);
        var demand = new PeaceDemand { WarId = war.Id, ProposerId = war.AttackerId, SeparateMemberId = member.Id };
        demand.Provinces.UnionWith(full.Provinces.Where(p => c.ProvinceMap.ProvinceToNation[p] == member.MapIndex));
        var final = SeparatePeace.Round(c, war, SeparatePeace.AffordablePart(c, war, demand));
        Check(PeaceAnnexation.LimitedFrontier(c, war), "the frontier rule applies");
        Check(final.Provinces.IsProperSubsetOf(demand.Provinces), "limited frontier leaves a region");
        Check(!SeparatePeace.Quote(c, war, final).OverLandLimit, "land is priced after the frontier limit");
    }

    private static bool Connected(ProvinceTopology map, HashSet<int> land)
    {
        var groups = land.ToLookup(p => map.ProvinceToState[p]);
        var queue = new Queue<ushort>();
        var seen = new HashSet<ushort> { groups.First().Key };
        queue.Enqueue(groups.First().Key);
        while (queue.TryDequeue(out var state))
            foreach (int neighbor in groups[state].SelectMany(p => map.LandNeighbors[p]).Where(land.Contains))
                if (seen.Add(map.ProvinceToState[neighbor])) queue.Enqueue(map.ProvinceToState[neighbor]);
        return seen.Count == groups.Count;
    }
}
