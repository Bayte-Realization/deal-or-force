using System;
using System.Linq;
using DealOrForce.Simulation;

internal static partial class PeaceMilitarySettlementTests
{
    [TestSuite("--peace-military-settlement-only", Order = 2710,
        Description = "Actual occupation, paid concessions, liberation and both sides of a battlefield settlement.")]
    public static void Run()
    {
        var saved = Loc.Language;
        try
        {
            foreach (var attacking in new[] { true, false })
            {
                Front(attacking);
                Exchange(attacking);
                Sovereignty(attacking);
                Quotes(attacking);
                AllyPrice(attacking);
                AdverseTerms(attacking);
                CombinedClaims(attacking);
                VoluntaryTerms(attacking);
                ChangedFront(attacking);
                MutualTruce(attacking, offered: false);
                MutualTruce(attacking, offered: true);
                Field(attacking);
                VerifyReviews(attacking);
            }
            ActualConcessions();
            FalseWaivers();
            RevisedOffers();
            CounterofferFields(pending: true);
            CounterofferFields(pending: false);
            EarnedScore();
            ReturnHome();
            Unification();
        }
        finally { Loc.Language = saved; }
    }

    // Provinces 4..8 have fallen to the enemy. The proposer holds just 9
    // out of 9..12 in the first enemy region. Four provinces cost far less
    // than the ordinary conference budget even before the war drags on.
    private static Campaign World(bool attacking, bool counterattack = true, bool allied = false)
    {
        var c = new Campaign(730) { ScenarioId = "military_conference" };
        var rules = c.Defines;
        rules.PeaceWholeRegions = true;
        rules.PeaceRoundUpShare = rules.PeaceRoundDownShare = .5f;
        rules.PeaceCostPerProvince = .5f;
        rules.PeaceCostUnheldFactor = 2f;
        rules.PeaceCostWarGoalFactor = rules.PeaceCostHomelandFactor = rules.PeaceCostReunificationFactor = 1f;
        rules.PeaceCostPopulationScale = float.MaxValue;
        c.AddNation(new Nation { Tag = "ONE", Name = "West", MapIndex = 1, Population = 200_000,
            CapitalStateMapIndex = 1, Treasury = 10f, Gdp = 20f, WarSupport = .65f });
        c.AddNation(new Nation { Tag = "TWO", Name = "East", MapIndex = 2, Population = 300_000,
            CapitalStateMapIndex = 4, Treasury = 10f, Gdp = 20f, WarSupport = .65f });
        if (allied)
            c.AddNation(new Nation { Tag = "PAL", Name = "Ally", MapIndex = 3, Population = 100_000,
                CapitalStateMapIndex = 3, Treasury = 10f, Gdp = 20f, WarSupport = .65f });
        const string layout = "11111555222233334444";
        const int width = 22;
        var regions = new ushort[width * 3];
        var owners = new ushort[regions.Length];
        var pixels = new byte[regions.Length * 3];
        for (var i = 0; i < layout.Length; i++)
        {
            var at = width + i + 1;
            var region = regions[at] = (ushort)(layout[i] - '0');
            var owner = owners[at] = (ushort)(region is 1 or 5 ? 1 : allied && region == 3 ? 3 : 2);
            pixels[at * 3 + 2] = (byte)(i + 1);
            if (c.States.Any(s => s.MapIndex == region)) continue;
            c.States.Add(new ScenarioState { Id = "reg" + region, Name = "District " + region,
                MapIndex = region, NationId = c.Nations[owner - 1].Tag, NationMapIndex = owner, Population = 100_000 });
        }
        c.AttachProvinceTopology(ProvinceTopology.FromColorRaster(regions, owners, width, 3,
            new RgbDataMap(width, 3, pixels), Enumerable.Range(1, layout.Length).ToDictionary(p => p)));
        var war = new StrategicWar { Id = 17, AttackerId = attacking ? 0 : 1, DefenderId = attacking ? 1 : 0,
            WarScore = attacking ? 29f : -29f, ClaimedStateMapIndex = attacking ? 2 : 5,
            StartedDay = -1100, AttackerWarSupport = .1f, DefenderWarSupport = .1f };
        if (allied) (attacking ? war.DefenderAllies : war.AttackerAllies).Add(2);
        c.Wars.Add(war);
        c.MarkWarsChanged();
        if (counterattack) for (var p = 4; p <= 8; p++) Occupy(c, p, 2);
        Occupy(c, 9, 1);
        return c;
    }

    private static void Occupy(Campaign c, int province, ushort flag)
    {
        c.Wars[0].OriginalController.TryAdd(province, c.ProvinceController[province]);
        c.SetProvinceController(province, flag);
        c.ProvinceOccupation[province] = 1f;
    }

    private static PeaceDemand Paper(Campaign c, bool land = true)
    {
        var demand = new PeaceDemand { WarId = c.Wars[0].Id, ProposerId = 0 };
        if (land) demand.Provinces.UnionWith(Enumerable.Range(9, 4));
        return demand;
    }

    private static void Front(bool attacking)
    {
        var c = World(attacking);
        var war = c.Wars[0];
        var proposer = c.Nations[0];
        var ledger = new PeaceLedger(c, war, proposer.Id);
        var demand = Paper(c);
        c.StateByMapIndex(2).CoreTags.Add(proposer.Tag);
        Check(ledger.Cost(demand) < 29f && ledger.NetBalance(demand) < 0f,
            "a homeland claim cannot replace local control when the opponent occupies more");
        var ai = Paper(c, false);
        AiStatecraft.WriteDemand(c, proposer, war, ledger, ai, ledger.Budget);
        Check(ai.Provinces.Count == 0 && !ai.IsEmpty && PeaceConference.BlockReason(c, war, ai) == "",
            "the AI writes signable terms without the unsupported land");
        c.ConfigureSinglePlayer(proposer.Id);
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var why = PeaceConference.BlockReason(c, war, demand);
            Check(why.Contains("50") && why.Contains(language == "english" ? "occupy" : "занял") &&
                  !why.Contains("peace.err."), "the conference explains the control needed in " + language);
        }
        Check(!PeaceOffers.Put(c, war, proposer, c.Nations[1], demand) && !war.Ended,
            "a human proposal faces the same test");
        Occupy(c, 10, 1);
        Check(ledger.NetBalance(demand) >= 0f && PeaceConference.BlockReason(c, war, demand) == "",
            "the same open ledger recognises half a region held");
        c.Defines.PeaceWholeRegions = false;
        Check(PeaceConference.BlockReason(c, war, demand).Length > 0, "province mode grants no unheld rounding");
        demand.Provinces.RemoveWhere(p => p > 10);
        Check(PeaceConference.BlockReason(c, war, demand) == "", "the actual line remains affordable");
    }

    private static void Exchange(bool attacking)
    {
        var c = World(attacking);
        var war = c.Wars[0];
        var proposer = c.Nations[0];
        var other = c.Nations[1];
        c.ConfigureSinglePlayer(other.Id);
        var demand = Paper(c);
        demand.OfferReparations = true;
        if (attacking)
        {
            war.ClaimedStateMapIndex = 3;
            c.Armies.Add(new Army { Id = 801, NationId = proposer.Id, ProvinceId = 9,
                Divisions = 2, Equipment = 1f, Cohesion = 1f, Strength = 1f });
            demand.OfferTradeConcessions = demand.OfferDemilitarise = demand.OfferDropClaims = true;
        }
        var balance = other.Treasury;
        Check(PeaceOffers.Put(c, war, proposer, other, demand) && !war.Ended,
            "a paid compromise reaches a human addressee");
        var outcome = PeaceOutcome.Incoming(c, war);
        var amount = PeaceAnnexation.Indemnity(c, war, proposer, .03f);
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var body = PeaceOffers.Describe(c, war);
            var signed = PeaceOffers.DescribeForSigning(c, war, outcome);
            var cash = Loc.Format("peace.offer.payment", proposer.DisplayName, Fmt.Money(amount));
            Check(body.Contains(cash) && signed.Contains(cash) && !signed.Contains("peace.offer.") &&
                  (!attacking || signed.Contains(Loc.Get("peace.offer.trade")) &&
                   signed.Contains(Loc.Format("peace.offer.demobilise", proposer.DisplayName)) &&
                   signed.Contains(Loc.Format("peace.offer.renounce", proposer.DisplayName, c.StateByMapIndex(3).DisplayName))),
                "the human sees the actual payment and every counteroffer in " + language);
        }
        Check(outcome.Transfers.Keys.Order().SequenceEqual(Enumerable.Range(9, 4)) &&
              outcome.Changes[4].Kind == PeaceOutcome.Disposition.Return,
            "the pending treaty distinguishes the purchased border from the returned front");
        if (attacking)
        {
            war.ClaimedStateMapIndex = -1;
            Check(PeaceOffers.Describe(c, war).Contains(Loc.Get("peace.err.cannot_renounce")) &&
                  !PeaceOffers.Answer(c, war, other.Id, true) && !war.Ended,
                "a withdrawn objective is no longer advertised as a concession or signed");
            war.ClaimedStateMapIndex = 3;
            var army = c.Armies[0];
            army.Equipment = army.Cohesion = army.Strength = .4f;
            Check(PeaceOffers.Describe(c, war).Contains(Loc.Get("peace.err.cannot_disarm")) &&
                  !PeaceOffers.Answer(c, war, other.Id, true) && !war.Ended,
                "a disarmed force invalidates the displayed offer even when other terms cover its price");
            army.Equipment = army.Cohesion = army.Strength = 1f;
        }
        else
        {
            proposer.Treasury = .05f;
            Check(!PeaceOffers.Answer(c, war, other.Id, true) && !war.Ended && c.ProvinceMap.ProvinceToNation[9] == 2,
                "a depleted offer cannot pay for the same unheld region at signature");
            proposer.Treasury = 10f;
        }
        Check(PeaceOffers.Answer(c, war, other.Id, true) && war.Ended && MathF.Abs(other.Treasury - balance - amount) < .001f &&
              outcome.Transfers.All(p => c.ProvinceMap.ProvinceToNation[p.Key] == p.Value) && c.ProvinceController[4] == 1,
            "payment, land and returns match the human preview");
        if (attacking)
            Check(war.ClaimedStateMapIndex == -1 && c.Armies[0].Equipment == .45f && c.Armies[0].Strength == .72f,
                "the signed settlement actually renounces the separate objective and disarms the proposer");
    }

    private static void EarnedScore()
    {
        var c = World(true, counterattack: false);
        var war = c.Wars[0];
        var demand = Paper(c);
        war.WarScore = 1f;
        var ledger = new PeaceLedger(c, war, 0);
        Check(ledger.Budget > ledger.Cost(demand) && ledger.NetBalance(demand) < 0f &&
              PeaceConference.BlockReason(c, war, demand).Length > 0,
            "the duration and exhaustion bonus cannot buy unoccupied land");
        var unheld = ledger.Price(10).Cost + ledger.Price(11).Cost + ledger.Price(12).Cost;
        war.WarScore = MathF.BitDecrement(unheld);
        Check(PeaceConference.BlockReason(c, war, demand).Length > 0, "one float below the unoccupied bill is insufficient");
        war.WarScore = unheld;
        Check(PeaceConference.BlockReason(c, war, demand) == "", $"the exact earned score of {unheld:R} buys the unoccupied part");
        war.WarScore = 0f;
        war.StartedDay = c.ElapsedDays;
        war.DefenderWarSupport = 1f;
        var empty = Paper(c, false);
        var noBudget = new PeaceLedger(c, war, 0);
        AiStatecraft.WriteDemand(c, c.Nations[0], war, noBudget, empty, noBudget.Budget);
        Check(noBudget.Budget == 0 && empty.IsEmpty && !war.Ended &&
              PeaceNegotiation.HardBlockReason(c, war, 0, PeaceTerms.FieldVictory).Length > 0,
            "neither a draft nor a field verdict fabricates a result without evidence");
    }

    private static void ActualConcessions()
    {
        var c = World(true);
        var war = c.Wars[0];
        var proposer = c.Nations[0];
        var ledger = new PeaceLedger(c, war, proposer.Id);
        var offer = Paper(c);
        offer.OfferDemilitarise = true;
        Check(ledger.OfferCredit(offer) == 0f && PeaceConference.BlockReason(c, war, offer).Length > 0,
            "an empty army cannot buy territory by disarming");
        c.Armies.Add(new Army { Id = 94, NationId = proposer.Id, ProvinceId = 9,
            Divisions = 2, Equipment = .45f, Cohesion = .55f, Strength = .72f });
        Check(ledger.OfferCredit(offer) == 0f, "a previously disarmed army cannot pay twice");
        c.Armies[0].Equipment = .65f;
        Check(ledger.OfferCredit(offer) > 0f && c.Armies[0].Equipment == .65f, "quoting a genuine reduction applies no changes");

        c.ScenarioMeta = new() { EraSet = EraSets.DefaultSetId, Era = "confessional" };
        c.ScenarioFlags = new() { ScenarioWorld.AuthoritativeProvinces };
        LateModernEra.Start(c);
        war.Limited = true;
        war.Justification = "border_war";
        c.Defines.FrontierIndemnityCashLimit = .25f;
        proposer.Treasury = proposer.Gdp * .03f;
        offer.OfferDemilitarise = false;
        offer.OfferReparations = true;
        Check(PeaceAnnexation.LimitedFrontier(c, war) && MathF.Abs(ledger.OfferCredit(offer)
            - MathF.Max(6f, c.Defines.PeaceCostReparations) * .25f) < .001f,
            "a frontier settlement credits only the permitted quarter of the payment");
    }

    private static void FalseWaivers()
    {
        var c = World(true);
        var war = c.Wars[0];
        var demand = Paper(c);
        demand.OfferDropClaims = demand.OfferReparations = true;
        Check(PeaceConference.BlockReason(c, war, demand) == Loc.Get("peace.err.cannot_renounce") &&
              !PeaceConference.Resolve(c, war, demand) && !war.Ended && war.ClaimedStateMapIndex == 2,
            "a paid paper cannot demand and renounce the same region");
        var reply = Paper(c, false);
        reply.ProposerId = war.DefenderId;
        reply.OfferDropClaims = true;
        Check(PeaceConference.BlockReason(c, war, reply) == Loc.Get("peace.err.cannot_renounce") &&
              !PeaceConference.Resolve(c, war, reply) && !war.Ended && war.ClaimedStateMapIndex == 2,
            "the defender cannot waive the attacker's objective");
    }

    private static void RevisedOffers()
    {
        var c = World(true);
        var war = c.Wars[0];
        var sender = c.Nations[0];
        var other = c.Nations[1];
        c.ConfigureSinglePlayer(other.Id);
        Occupy(c, 10, 1);
        var original = Paper(c);
        Check(PeaceOffers.Put(c, war, sender, other, original) &&
              PeaceOffers.Answer(c, war, other.Id, false), "a human can turn down the original border offer");
        var revised = Paper(c);
        revised.OfferTradeConcessions = true;
        Check(!PeaceOffers.Put(c, war, sender, other, revised), "a new counteroffer still respects the interval");
        c.Defines.AiPeaceOfferToPlayerIntervalDays = 0;
        Check(!PeaceOffers.Put(c, war, sender, other, original), "the identical refused offer stays blocked");
        Check(PeaceOffers.Put(c, war, sender, other, revised) && war.PendingOffer.OfferTradeConcessions,
            "a newly offered trade concession makes this a different proposal");

        static bool Changed(PeaceDemand oldPaper, PeaceDemand newPaper) => PeaceOffers.MateriallyDifferent(
            true, oldPaper, default, true, newPaper, default, .5f);
        var previous = Paper(c);
        var next = Paper(c);
        previous.OfferProvinces.UnionWith(new[] { 5, 6, 7, 8 });
        next.OfferProvinces.UnionWith(new[] { 8, 7, 6, 5 });
        Check(!Changed(previous, next), "reordering the territorial offer alone makes no difference");
        next.OfferProvinces.Remove(5);
        Check(!Changed(previous, next), "offered land below the configured change threshold stays blocked");
        next.OfferProvinces.Remove(6);
        Check(Changed(previous, next) && Changed(next, previous), "the same threshold applies in either direction");
    }

    private static void CounterofferFields(bool pending)
    {
        var c = World(true);
        var war = c.Wars[0];
        var original = Paper(c);
        void Write(PeaceDemand offer)
        {
            if (pending)
            {
                war.PendingOffer = offer;
                war.PendingOfferFromId = offer.ProposerId;
                war.PendingOfferIsWritten = true;
            }
            else
            {
                war.RefusedOffer = offer;
                war.RefusedOfferDay = c.ElapsedDays;
                war.RefusedOfferWasWritten = true;
            }
        }

        Write(original);
        var baseline = CampaignFingerprint.Of(c);
        var fingerprints = new System.Collections.Generic.HashSet<ulong> { baseline };
        void Distinct(string label, Action<PeaceDemand> amend)
        {
            var next = Paper(c);
            amend(next);
            Write(next);
            var fingerprint = CampaignFingerprint.Of(c);
            Check(fingerprints.Add(fingerprint) &&
                  PeaceOffers.MateriallyDifferent(true, original, default, true, next, default, .5f),
                (pending ? "pending " : "refused ") + label + " changes both comparison and campaign state");
        }

        Distinct("payment", d => d.OfferReparations = true);
        Distinct("trade", d => d.OfferTradeConcessions = true);
        Distinct("disarmament", d => d.OfferDemilitarise = true);
        Distinct("renunciation", d => d.OfferDropClaims = true);
        Distinct("truce", d => d.OfferLongTruce = true);
        Distinct("territory", d => d.OfferProvinces.UnionWith(new[] { 6, 7, 8 }));
        var first = CampaignFingerprint.Of(c);
        var reordered = Paper(c);
        reordered.OfferProvinces.UnionWith(new[] { 8, 6, 7 });
        Write(reordered);
        Check(first == CampaignFingerprint.Of(c), "territory offered in a different order has the same fingerprint");
        Write(original);
        Check(CampaignFingerprint.Of(c) == baseline, "removing the concession restores the one-sided state");
    }

    private static void Sovereignty(bool attacking)
    {
        var c = World(attacking);
        var war = c.Wars[0];
        var proposer = c.Nations[0];
        var other = c.Nations[1];
        var demand = Paper(c, false);
        var kind = SubjectCatalog.Imposable.MinBy(x => x.DemandCost);
        var price = PeaceConference.SubjugationCost(c, proposer, other, kind.Id);
        war.WarScore = attacking ? price : -price;
        var ledger = new PeaceLedger(c, war, proposer.Id);
        AiStatecraft.ConsiderSubjugation(c, proposer, war, ledger, demand, ledger.Budget);
        Check(price > 0f && price < c.Defines.AiPeaceDecisiveScore && price <= ledger.Budget && demand.IsEmpty,
            "the AI cannot spend spare weariness points on subjugation while out-held");
        demand.Subjugate = kind.Id;
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            Check(PeaceConference.BlockReason(c, war, demand).Contains(language == "english" ? "submission" : "подчинения"),
                "the proposed dependency explains its military limit in " + language);
        }
        for (var p = 10; p <= 13; p++) Occupy(c, p, 1);
        Check(ledger.NetBalance(demand) >= 0f && PeaceConference.BlockReason(c, war, demand) == "",
            "a matching occupation and earned score can still impose the arrangement");
        war.WarScore = attacking ? price - 1f : 1f - price;
        Check(PeaceConference.BlockReason(c, war, demand).Length > 0, "time alone cannot finance a dependency");
        demand.OfferReparations = true;
        Check(PeaceConference.BlockReason(c, war, demand) == "", "a bilateral concession can close the gap");
    }

    private static void Quotes(bool attacking)
    {
        var c = World(attacking);
        var war = c.Wars[0];
        var ledger = new PeaceLedger(c, war, 0);
        var demand = Paper(c);
        var before = CampaignFingerprint.Of(c);
        var quoted = ledger.Quote(demand);
        var unheld = ledger.Price(10).Cost + ledger.Price(11).Cost + ledger.Price(12).Cost;
        Check(quoted.DemandCost == ledger.DemandCost(demand) && quoted.OfferCredit == 0f &&
              quoted.Cost == ledger.Cost(demand) && quoted.NetBalance == -unheld &&
              quoted.Shortfall is { Local: true, Dependency: false } && quoted.Shortfall.Points == unheld,
            "the first consolidated quote matches each displayed tariff and the unsupported territory");
        demand.OfferReparations = true;
        quoted = ledger.Quote(demand);
        Check(quoted.DemandCost == ledger.DemandCost(demand) && quoted.OfferCredit == ledger.OfferCredit(demand) &&
              quoted.Cost == ledger.Cost(demand) && quoted.NetBalance == ledger.Budget - quoted.Cost &&
              quoted.Shortfall == default && CampaignFingerprint.Of(c) == before,
            "a bilateral quote accounts for its offer once and preserves the campaign fingerprint");
        war.WarScore = attacking ? -8f : 8f;
        ledger = new PeaceLedger(c, war, 0);
        quoted = ledger.Quote(demand);
        Check(quoted.Cost == ledger.Cost(demand) && quoted.NetBalance == ledger.Budget - quoted.Cost - 8f * .65f,
            "losses apply the original enemy advantage floor to the bilateral display");
    }

    private static void AllyPrice(bool attacking)
    {
        var c = World(attacking, counterattack: false, allied: true);
        c.Defines.PeaceCostUntouchedAllyFactor = 2f;
        var ledger = new PeaceLedger(c, c.Wars[0], 0);
        var untouched = ledger.Price(16).Cost;
        Occupy(c, 13, 1);
        var quarter = ledger.Price(16).Cost;
        Check(quarter > 0f && untouched == quarter * 2f &&
              quarter == new PeaceLedger(c, c.Wars[0], 0).Price(16).Cost,
            "the same quote loses the untouched-ally surcharge at one occupied province of four");
        Occupy(c, 13, 3);
        Check(ledger.Price(16).Cost == untouched, "the surcharge returns when the ally retakes that province");
    }

    private static void AdverseTerms(bool attacking)
    {
        var c = World(attacking);
        var war = c.Wars[0];
        var proposer = c.Nations[0];
        var other = c.Nations[1];
        float Score(float score) => attacking ? score : -score;
        war.WarScore = Score(-1.82f);
        war.AttackerWarSupport = war.DefenderWarSupport = 0f;
        var draft = Paper(c, false);
        draft.Reparations = draft.TradeConcessions = draft.Demilitarise = true;
        var ledger = new PeaceLedger(c, war, proposer.Id);
        var price = ledger.Cost(draft);
        Check(price < ledger.Budget && ledger.NetBalance(draft) < 0f,
            "duration and exhaustion cannot buy damages, tariffs and disarmament from the advancing side");
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            var message = PeaceConference.BlockReason(c, war, draft);
            Check(message.Contains(language == "english" ? "occupy" : "занял") && !message.Contains("peace.err."),
                "the conference explains the unsupported penalties in " + language);
        }
        var ai = Paper(c, false);
        AiStatecraft.WriteDemand(c, proposer, war, ledger, ai, ledger.Budget);
        Check(!ai.ImposesTerms && (ai.IsEmpty || PeaceConference.BlockReason(c, war, ai) == ""),
            "a nonpositive score does not bypass the AI's settlement check");
        c.ConfigureSinglePlayer(proposer.Id);
        Check(!PeaceOffers.Put(c, war, proposer, other, draft) && !war.Ended,
            "a human cannot impose the same charges");
        war.WarScore = Score(MathF.BitDecrement(price));
        Check(PeaceConference.BlockReason(c, war, draft).Length > 0,
            "the combined penalties cannot use the same earned point twice");
        war.WarScore = Score(price);
        Check(PeaceConference.BlockReason(c, war, draft) == "", "the exact earned price still funds the terms");

        var deal = Paper(c, false);
        deal.Reparations = deal.OfferLongTruce = true;
        war.WarScore = Score(c.Defines.PeaceCostReparations - c.Defines.PeaceCostLongTruce);
        Check(PeaceConference.BlockReason(c, war, deal).Length > 0,
            "a longer mutual truce cannot be cashed out as unilateral reparations");
        deal.OfferLongTruce = false;
        deal.OfferTradeConcessions = true;
        war.WarScore = Score(c.Defines.PeaceCostReparations - c.Defines.PeaceCostTradeConcessions);
        var before = proposer.Treasury;
        Check(PeaceOffers.Put(c, war, proposer, other, deal) && war.Ended && war.WinnerId == proposer.Id &&
              war.PeaceProposerId == proposer.Id && proposer.Treasury > before && war.Reparations > 0f,
            "a real tariff concession and earned score can cover the payment");
    }

    private static void CombinedClaims(bool attacking)
    {
        var c = World(attacking);
        var war = c.Wars[0];
        Occupy(c, 10, 1);
        var ledger = new PeaceLedger(c, war, 0);
        var demand = Paper(c);
        demand.Reparations = true;
        var both = ledger.Price(11).Cost + ledger.Price(12).Cost + c.Defines.PeaceCostReparations;
        war.WarScore = attacking ? MathF.BitDecrement(both) : -MathF.BitDecrement(both);
        Check(PeaceConference.BlockReason(c, war, demand).Length > 0,
            "a locally secured region and a penalty share one earned allowance");
        war.WarScore = attacking ? both : -both;
        Check(PeaceConference.BlockReason(c, war, demand) == "",
            "the combined exact price pays for both unheld provinces and the indemnity");
    }

    private static void VoluntaryTerms(bool attacking)
    {
        var c = World(attacking);
        var war = c.Wars[0];
        var author = c.Nations[0];
        var recipient = c.Nations[1];
        c.ConfigureSinglePlayer(author.Id);
        c.AddHumanSeat(recipient.Id);
        war.WarScore = 0f;
        var excessive = Paper(c, false);
        excessive.Reparations = excessive.TradeConcessions = excessive.Demilitarise = excessive.Humiliate = true;
        Check(!PeaceOffers.Put(c, war, author, recipient, excessive) && !war.Ended,
            "even two human seats cannot bypass the existing settlement budget");
        var draft = Paper(c, false);
        draft.Reparations = true;
        Check(PeaceOffers.Put(c, war, author, recipient, draft) && !war.Ended && PeaceOffers.AwaitingAnswer(war, recipient.Id),
            "two human governments can voluntarily discuss a payment within their ordinary budget");
        Check(!PeaceOffers.Answer(c, war, author.Id, true) && PeaceOffers.Answer(c, war, recipient.Id, true) &&
              war.Ended && war.Reparations > 0f, "the payer still has to authorise its own concession");
    }

    private static void ChangedFront(bool attacking)
    {
        var c = World(attacking, counterattack: false);
        var war = c.Wars[0];
        var author = c.Nations[0];
        var recipient = c.Nations[1];
        c.ConfigureSinglePlayer(recipient.Id);
        war.WarScore = 0f;
        var draft = Paper(c, false);
        draft.Reparations = true;
        var open = new PeaceLedger(c, war, author.Id);
        _ = open.Price(10);
        Check(open.NetBalance(draft) >= 0f && PeaceOffers.Put(c, war, author, recipient, draft) && !war.Ended,
            "a holding side may negotiate an ordinary indemnity");
        var before = recipient.Treasury;
        c.SetProvinceController(4, 2);
        c.SetProvinceController(5, 2);
        Check(open.NetBalance(draft) < 0f && !PeaceOffers.Answer(c, war, recipient.Id, true) && !war.Ended &&
              recipient.Treasury == before, "both a warm ledger and a pending AI payment use today's actual control");
    }

    private static void MutualTruce(bool attacking, bool offered)
    {
        var c = World(attacking);
        var war = c.Wars[0];
        var author = c.Nations[0];
        var recipient = c.Nations[1];
        c.ConfigureSinglePlayer(recipient.Id);
        var draft = Paper(c, false);
        draft.LongTruce = !offered;
        draft.OfferLongTruce = offered;
        var titles = c.ProvinceMap.ProvinceToNation.ToArray();
        var cash = author.Treasury;
        Check(PeaceOffers.Put(c, war, author, recipient, draft) && !war.Ended &&
              PeaceOffers.Answer(c, war, recipient.Id, true) && war.Ended && war.PeaceProposerId == author.Id &&
              war.WinnerId == -1 && war.Reparations == 0 && cash == author.Treasury &&
              titles.SequenceEqual(c.ProvinceMap.ProvinceToNation) && titles.SequenceEqual(c.ProvinceController),
            "a longer truce on either side of a written offer records its author and no victor");
    }

    private static void Field(bool attacking)
    {
        var c = World(attacking, counterattack: false);
        var war = c.Wars[0];
        var winner = c.Nations[0];
        var loser = c.Nations[1];
        c.ConfigureSinglePlayer(winner.Id);
        war.AttackerStartStrength = war.DefenderStartStrength = 1;
        var title = c.ProvinceMap.ProvinceToNation.ToArray();
        var cash = winner.Treasury;
        var battle = new LandBattle { WarId = war.Id, AttackerId = loser.Id, DefenderId = winner.Id,
            AttackerLosses = 2000, DefenderLosses = 300, ProvinceId = 1 };
        foreach (var day in new[] { 47, 89, 96 })
        {
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, day * 24L);
            FieldVictory.Record(c, battle, winner.Id);
        }
        Check(FieldVictory.Read(c, war, winner.Id).Ready && !FieldVictory.Read(c, war, loser.Id).Ready,
            "only the proven winner can request a military victory");
        new ProposePeaceCommand { IssuerId = winner.Id, WarId = war.Id, Terms = PeaceTerms.FieldVictory }.Apply(c);
        Check(war.Ended && war.WinnerId == winner.Id && war.PeaceProposerId == winner.Id &&
              war.AnnexedProvinces == 0 && title.SequenceEqual(c.ProvinceMap.ProvinceToNation) &&
              title.SequenceEqual(c.ProvinceController) && war.Reparations == 0 && winner.Treasury == cash,
            "a signed battlefield victory credits either side without annexing territory");
    }

    private static void ReturnHome()
    {
        var c = World(false);
        var war = c.Wars[0];
        var winner = c.Nations[0];
        war.WarScore = -47f;
        var demand = Paper(c, false);
        Check(AiStatecraft.WriteDecisiveSettlement(c, winner, war, new PeaceLedger(c, war, 0), demand) &&
              demand.Provinces.SetEquals(Enumerable.Range(4, 5)), "repelling the invasion names the occupied home land");
        var rounded = PeaceConference.Round(c, war, demand);
        var outcome = PeaceOutcome.Written(c, war, rounded);
        Check(rounded.Provinces.Count == 0 && outcome.Transfers.Count == 0 &&
              outcome.Changes[4].Kind == PeaceOutcome.Disposition.Return,
            "liberation has no annexation bill or painted cession");
        demand.Provinces.Add(9);
        Check(PeaceConference.BlockReason(c, war, demand).Length > 0, "a mixed invalid claim cannot hide behind liberation");
        demand.Provinces.Remove(9);
        Check(PeaceOffers.Put(c, war, winner, c.Nations[1], demand) && war.WinnerId == winner.Id &&
              war.AnnexedProvinces == 0 && c.ProvinceController[4] == 1 && c.ProvinceController[9] == 2,
            "the repelled invasion actually signs and returns both occupations");
    }

    private static void Unification()
    {
        var c = World(true);
        var war = c.Wars[0];
        var winner = c.Nations[0];
        war.Justification = "reunification";
        war.WarScore = c.Defines.AiReunificationDecisiveScore;
        foreach (var state in c.StatesOf(c.Nations[1])) state.CoreTags.Add(winner.Tag);
        bool Decided(PeaceDemand draft) =>
            AiStatecraft.WriteDecisiveSettlement(c, winner, war, new PeaceLedger(c, war, winner.Id), draft);
        Check(Reintegration.IsReunificationTarget(c, war, winner, c.Nations[1]) && !Decided(Paper(c, false)),
            "titles and a score alone cannot turn one held province into an unconditional union");
        for (var p = 10; p <= 16; p++) Occupy(c, p, 1);
        var victorious = Paper(c, false);
        Check(Decided(victorious) && victorious.Unconditional && victorious.Provinces.Count == 12,
            "a decisive occupation can still reunify the country");
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("military settlement: " + detail);
        Console.WriteLine("PASS military settlement: " + detail);
    }
}
