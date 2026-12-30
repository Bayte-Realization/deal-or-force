// SPDX-License-Identifier: GPL-3.0-only
using DealOrForce.Simulation;
using System;
using System.Linq;

public static class SeparatePeaceDirectionTests
{
    [TestSuite("--separate-peace-directions-only", IncludeInDefaultRun = false,
        Description = "Two-way territorial limits, separate concessions, command authority and restoration")]
    public static void Run()
    {
        foreach (bool attacks in new[] { true, false })
        {
            var board = new Table(attacks);
            board.TestDirection(memberWrites: false, asks: true);
            board.TestDirection(memberWrites: true, asks: false);
            board.TestDirection(memberWrites: false, asks: false);
            board.TestDirection(memberWrites: true, asks: true);
            board.TestExchange();
            board.TestAuthority();
            board.TestRestoration();
        }
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Separate directions: " + detail);
        Console.WriteLine("PASS separate directions: " + detail);
    }

    private sealed class Table
    {
        private readonly Campaign _campaign = new Campaign(594);
        private readonly Nation _head, _member, _ally;
        private readonly StrategicWar _war;
        private readonly int[] _ground;

        internal Table(bool attacks)
        {
            _head = Add("LEA", 501, 111);
            _member = Add("EXT", 502, 111);
            var anchor = Add("OTH", 503, 1);
            _ally = Add("MIN", 504, 1);
            _ground = PrepareGround();
            _head.CapitalStateMapIndex = 1001;
            _member.CapitalStateMapIndex = 1006;
            _campaign.Defines.PeaceWholeRegions = false;
            _campaign.Defines.SeparatePeaceEnabled = true;
            _war = new StrategicWar { Id = 594, AttackerId = attacks ? anchor.Id : _head.Id,
                DefenderId = attacks ? _head.Id : anchor.Id, StartedDay = -500 };
            (attacks ? _war.AttackerAllies : _war.DefenderAllies).Add(_member.Id);
            (attacks ? _war.DefenderAllies : _war.AttackerAllies).Add(_ally.Id);
            _campaign.Wars.Add(_war);
            _campaign.MarkWarsChanged();
            _campaign.ConfigureSinglePlayer(_head.Id);
        }

        private Nation Add(string tag, int mapIndex, int millions)
        {
            var n = new Nation { Tag = tag, Name = tag, MapIndex = mapIndex, Population = millions * 1_000_000L };
            _campaign.AddNation(n);
            return n;
        }

        // A small local map has no world scale. Each party keeps its capital of one million.
        private int[] PrepareGround()
        {
            int[] people = { 1, 60, 50, 50, 60, 1, 1, 1 };
            ushort[] owners = { 501, 501, 501, 502, 502, 502, 503, 504 };
            var states = Enumerable.Range(1001, people.Length).Select(i => (ushort)i).ToArray();
            for (int i = 0; i < people.Length; i++)
                _campaign.States.Add(new ScenarioState { Name = $"s{i}", Id = $"s{i}", MapIndex = states[i],
                    NationMapIndex = owners[i], Population = people[i] * 1_000_000L });
            _campaign.AttachProvinceTopology(ProvinceTopology.Build(states, owners, states.Length, 1, _ => false));
            return states.Select(state => _campaign.ProvinceMap.ProvincesOfState(state)[0]).ToArray();
        }

        private PeaceDemand Paper(bool memberWrites) => new()
        {
            WarId = _war.Id, SeparateMemberId = _member.Id, ProposerId = memberWrites ? _member.Id : _head.Id
        };

        private SeparatePeace.SettlementQuote Price(PeaceDemand draft) =>
            SeparatePeace.Quote(_campaign, _war, SeparatePeace.Round(_campaign, _war, draft));

        internal void TestDirection(bool memberWrites, bool asks)
        {
            var draft = Paper(memberWrites);
            int i = memberWrites == asks ? 1 : 3;
            var land = asks ? draft.Provinces : draft.OfferProvinces;
            land.UnionWith(new[] { _ground[i + 1], _ground[i] });
            var quote = Price(draft);
            Check((quote.LandPoints, quote.OverLandLimit, quote.ShowingLandOffer) == (110, true, !asks),
                $"the same 110 points for author={memberWrites}, asks={asks}");
            var reason = SeparatePeace.BlockReason(_campaign, _war, draft, false);
            Check(reason == Loc.Format("peace.separate.land_limit", 110, 100), "the territorial gate decides before consent");
            Reject(draft);
            var part = SeparatePeace.AffordablePart(_campaign, _war, draft);
            var chosen = asks ? part.Provinces : part.OfferProvinces;
            Check(land.Count == 2 && chosen.IsProperSubsetOf(land) && Price(part).LandPoints is 50 or 60,
                "only a proper part fits and the original paper remains intact");
            Check(SeparatePeace.BlockReason(_campaign, _war, part, false) == "", "smaller paper is legal");
        }

        private void Reject(PeaceDemand draft)
        {
            var command = BilateralPeaceCommand.From(draft);
            command.Apply(_campaign);
            Check(!command.Delivered && _war.PendingOffer is null, "an oversized command cannot reach a human or sign");
            Check(!SeparatePeace.SignWritten(_campaign, _war, draft, false) && _war.SeparatePeaces.Count == 0,
                "prior acceptance grants no additional capacity");
        }

        internal void TestExchange()
        {
            var trade = Paper(false);
            trade.Provinces.Add(_ground[3]);
            trade.OfferProvinces.Add(_ground[1]);
            Check(Price(trade).LandPoints == 50 && SeparatePeace.BlockReason(_campaign, _war, trade, false) == "",
                "a 60-point payment neither consumes nor refunds a 50-point demand");
            trade.OfferProvinces.Add(_ground[2]);
            Check(Price(trade).ShowingLandOffer && Price(trade).OverLandLimit, "an oversized payment is named");
            var one = SeparatePeace.AffordablePart(_campaign, _war, trade);
            Check(one.Provinces.SetEquals(trade.Provinces) && !Price(one).OverLandLimit, "the legal claim remains intact");
            trade.Provinces.Add(_ground[4]);
            Reject(trade);
            var both = SeparatePeace.AffordablePart(_campaign, _war, trade);
            Check((both.Provinces.Count, both.OfferProvinces.Count) == (1, 1) && !Price(both).OverLandLimit,
                "neither 110-point transfer cancels the other");
        }

        internal void TestAuthority()
        {
            _campaign.AddHumanSeat(_member.Id);
            new SeparatePeaceCommand { IssuerId = _ally.Id, MemberId = _member.Id, WarId = _war.Id,
                Terms = SeparatePeaceTerms.Concede }.Apply(_campaign);
            Check(!_campaign.PendingEvents.SelectMany(e => e.Options).Any(o => o.SeparatePeaceWarId == _war.Id),
                "an ally cannot issue the leader's standing surrender offer");
            _campaign.ConfigureSinglePlayer(_head.Id);
        }

        internal void TestRestoration()
        {
            int p = _ground[1];
            var owner = (ushort)_head.MapIndex;
            _war.OriginalController[p] = owner;
            _campaign.SetProvinceController(p, (ushort)_member.MapIndex);
            _campaign.ProvinceOccupation[p] = 1f;
            var leave = Paper(false);
            Check(Price(leave).LandPoints == 0, "returning control without a title transfer costs zero");
            Check(SeparatePeace.SignWritten(_campaign, _war, leave, false), "the withdrawal is signed");
            Check((_campaign.ProvinceMap.ProvinceToNation[p], _campaign.ProvinceController[p]) == (owner, owner),
                "the owner recovers possession");
            var record = _war.SeparatePeaces.Single();
            Check((record.ProvincesCeded, record.ProvincesGained, record.Payment) == (0, 0, 0f),
                "nothing was purchased, lost or ceded for recovered ground");
        }
    }
}
