using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class StatusQuoOutcomeTests
{
    [TestSuite("--status-quo-outcome-only", Order = 2711, IncludeInDefaultRun = false,
        Description = "A settled front, a surviving government and overlapping civil wars on the 2024 and fixture maps.")]
    public static void Run()
    {
        var old = Loc.Language;
        try
        {
            foreach (var attackerSigns in new[] { true, false })
            {
                Loc.Language = attackerSigns ? "english" : "russian";
                ExistingConflicts(attackerSigns);
                BothRemain(attackerSigns);
                LastTerritory(attackerSigns, 0);
                LastTerritory(attackerSigns, 1, sharedHomeland: true);
                LastTerritory(attackerSigns, 1, sharedHomeland: false);
                RivalOccupation(attackerSigns, tracked: true);
                RivalOccupation(attackerSigns, tracked: false);
                ProvinceLine(attackerSigns);
                WrittenRival(attackerSigns, separate: false);
                WrittenRival(attackerSigns, separate: true);
            }
            AlternatingReviews();
            SideWarTakeover();
            RepricedRemainder();
            UnrelatedReturns();
            foreach (var terms in new[] { PeaceTerms.EnforceWarGoal, PeaceTerms.EnforceDemands, PeaceTerms.Capitulate,
                         PeaceTerms.WarReparations, PeaceTerms.TradeConcessions, PeaceTerms.DemilitarizedSettlement,
                         PeaceTerms.WhitePeace, PeaceTerms.Ceasefire })
                ProtectOtherWar(terms);
            LimitedVictory();
        }
        finally { Loc.Language = old; }
    }

    private static void ExistingConflicts(bool attackerSigns)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"), 730);
        Check(ScenarioWorldCheck.AttachMap(c, out var error), "2024 " + error);
        void Settle(string first, string second, float score)
        {
            var a = c.NationByTag(first);
            var b = c.NationByTag(second);
            var w = c.Wars.Single(x => !x.Ended && x.AttackerId == a.Id && x.DefenderId == b.Id);
            var titles = c.ProvinceMap.ProvinceToNation.ToArray();
            var controllers = c.ProvinceController.ToArray();
            var others = c.Wars.Where(x => x != w && !x.Ended && x.Involves(a.Id)).ToArray();
            var name = b.Name;
            var faction = b.FactionId;
            Check(w.CivilConflict && c.HasOwnedLand(a) && c.HasOwnedLand(b), "both governments have territory " + first);
            w.StartedDay = c.ElapsedDays - 1500;
            w.WarScore = score;
            Sign(c, w, attackerSigns);
            Check(w.WinnerId == -1 && w.AnnexedProvinces == 0 &&
                  titles.SequenceEqual(c.ProvinceMap.ProvinceToNation) && controllers.SequenceEqual(c.ProvinceController),
                first + "/" + second + " cannot acquire victory or land through proposer choice");
            Check(name == b.Name && faction == b.FactionId && c.HasOwnedLand(a) && c.HasOwnedLand(b) &&
                  others.All(x => !x.Ended), "surviving titles and independent fronts remain intact " + second);
        }
        Settle("COD", "TWR", -26.6f);
        var syria = c.NationByTag("SYR");
        var north = c.NationByTag("SDF");
        Check(CampaignDiplomacy.DeclareWar(c, syria.Id, north.Id) is { CivilConflict: true },
            "a newly opened Syrian front preserves the civil conflict rules");
        Settle("SYR", "SDF", 36.1f);
        ContestedRegion(c, attackerSigns);
    }

    // Two provinces missed by the signing war's log on day 1098 of seed 1.
    // Exercise both the map-painted claim and a whole-region AI draft.
    private static void ContestedRegion(Campaign c, bool human)
    {
        var a = c.NationByTag("RUS");
        var b = c.NationByTag("UKR");
        var third = c.NationByTag("POL");
        var war = c.Wars.Single(w => !w.Ended && w.Opposes(a.Id, b.Id));
        var map = c.ProvinceMap;
        var rival = new StrategicWar { Id = 84721, AttackerId = b.Id, DefenderId = third.Id, StartedDay = -1200 };
        c.Wars.Add(rival);
        c.MarkWarsChanged();
        int[] contested = { 14897, 15131 };
        int region = map.ProvinceToState[contested[0]];
        Check(!war.Involves(third.Id) && contested.All(p => map.ProvinceToNation[p] == b.MapIndex &&
            map.ProvinceToState[p] == region), "2024 contested provinces share a Ukrainian title before negotiation");
        var eligible = map.ProvincesOfState(region).ToArray().Except(contested).ToArray();
        Check(eligible.Length > 0 && eligible.All(p => map.ProvinceToNation[p] == b.MapIndex),
            "the rest of the district belongs to a signatory");
        foreach (var p in contested)
        {
            war.OriginalController.Remove(p);
            Occupy(c, rival, p, (ushort)third.MapIndex);
        }
        foreach (var p in eligible) Occupy(c, war, p, (ushort)a.MapIndex);
        a.IsHuman = human;
        war.WarScore = war.AttackerId == a.Id ? 100f : -100f;
        war.ClaimedStateMapIndex = region;
        var draft = new PeaceDemand { WarId = war.Id, ProposerId = a.Id };
        draft.Provinces.UnionWith(eligible);
        if (!human) draft.Provinces.UnionWith(contested);
        var signed = PeaceConference.Round(c, war, draft);
        var preview = PeaceOutcome.Written(c, war, signed);
        Check(signed.Provinces.SetEquals(eligible) && contested.All(p => !preview.Changes.ContainsKey(p)),
            "a 2024 district award and preview exclude two untracked rival occupations");
        Check(PeaceConference.Resolve(c, war, draft) && war.AnnexedProvinces == eligible.Length &&
              eligible.All(p => map.ProvinceToNation[p] == a.MapIndex) &&
              contested.All(p => map.ProvinceToNation[p] == b.MapIndex && c.ProvinceController[p] == third.MapIndex) &&
              !rival.Ended, "the 2024 signed district leaves both outside occupations untouched " + war.LastNegotiation);
    }

    private static void Sign(Campaign c, StrategicWar war, bool attackerSigns)
    {
        var signer = attackerSigns ? war.AttackerId : war.DefenderId;
        var recipient = c.NationById(war.EnemyLeaderOf(signer));
        c.ConfigureSinglePlayer(recipient.Id);
        Check(PeaceOffers.Put(c, war, c.NationById(signer), recipient, PeaceTerms.StatusQuo) && !war.Ended,
            "a live offer reaches the opposing leader");
        var owners = c.ProvinceMap.ProvinceToNation.ToArray();
        var controls = c.ProvinceController.ToArray();
        var before = CampaignFingerprint.Of(c);
        var preview = PeaceOutcome.Incoming(c, war);
        var text = PeaceOffers.DescribeForSigning(c, war, preview);
        Check(preview is not null && CampaignFingerprint.Of(c) == before && !text.Contains("peace.status."),
            "a localized occupation forecast is read-only");
        if (preview.StatusQuoWinnerId >= 0)
            Check(text.Contains(Loc.Format("peace.status.last_offer", c.NationById(preview.StatusQuoWinnerId).DisplayName)),
                "the recipient sees the risk of losing the last territory before accepting");
        Check(PeaceOffers.Answer(c, war, recipient.Id, true) && war.Ended && war.PeaceProposerId == signer &&
              !war.PeaceSummary.Contains("peace.status."),
            "status quo signed by " + signer + " " + war.LastNegotiation);
        VerifyForecast(c, war, preview, (owners, controls));
    }

    private static void VerifyForecast(Campaign c, StrategicWar war, PeaceOutcome preview,
        (ushort[] Owners, ushort[] Controllers) original)
    {
        Check(war.WinnerId == preview.StatusQuoWinnerId && war.AnnexedProvinces == preview.Transfers.Count,
            "the recorded result agrees with the territorial forecast");
        for (int p = 1; p <= c.ProvinceMap.ProvinceCount; p++)
        {
            bool altered = preview.Changes.TryGetValue(p, out var change);
            int owner = altered ? change.NewOwner : original.Owners[p];
            int control = altered ? change.NewController : original.Controllers[p];
            if (owner != c.ProvinceMap.ProvinceToNation[p] || control != c.ProvinceController[p])
                throw new InvalidOperationException($"forecast mismatch in province {p} for war {war.Id}");
        }
    }

    // West (1..3) and East (4..6) have one region each. Another movement (7..9)
    // can contest a province of West during its separate war.
    private static Campaign Fixture(int countries = 3)
    {
        var c = new Campaign(730) { ScenarioId = "status_quo" };
        c.Defines.PeaceWholeRegions = true;
        c.Defines.PeaceRoundUpShare = c.Defines.PeaceRoundDownShare = .5f;
        foreach (var tag in new[] { "ONE", "TWO", "THR", "FOU", "FIV" }.Take(countries))
        {
            int index = c.Nations.Count + 1;
            c.AddNation(new Nation { Tag = tag, Name = tag, MapIndex = index, Population = 100_000,
                WarSupport = .65f, CapitalStateMapIndex = index });
            c.States.Add(new ScenarioState { Id = "reg" + index, Name = tag, MapIndex = index,
                NationMapIndex = index, NationId = tag, Population = 100_000 });
        }
        c.Nations[1].SecededFromId = c.Nations[2].SecededFromId = 0;
        int width = c.Nations.Count * 3 + 2;
        var states = new ushort[width * 3];
        var pixels = new byte[states.Length * 3];
        for (byte p = 1; p <= width - 2; p++)
        {
            states[width + p] = (ushort)((p - 1) / 3 + 1);
            pixels[(width + p) * 3 + 2] = p;
        }
        c.AttachProvinceTopology(ProvinceTopology.FromColorRaster(states, (ushort[])states.Clone(), width, 3,
            new RgbDataMap(width, 3, pixels), Enumerable.Range(1, width - 2).ToDictionary(p => p)));
        c.Wars.Add(new StrategicWar { Id = 7, AttackerId = 0, DefenderId = 1, CivilConflict = true,
            WarScore = 36f, StartedDay = -1200, ClaimedStateMapIndex = 2 });
        c.MarkWarsChanged();
        return c;
    }

    private static void Occupy(Campaign c, StrategicWar war, int province, ushort code)
    {
        war.OriginalController.TryAdd(province, c.ProvinceController[province]);
        c.SetProvinceController(province, code);
        c.ProvinceOccupation[province] = 1f;
    }

    private static void AlternatingReviews()
    {
        var west = Fixture();
        var east = Fixture(5);
        var a = west.Wars[0];
        var b = east.Wars[0];
        for (int p = 4; p <= 6; p++) Occupy(west, a, p, 1);
        for (int p = 1; p <= 3; p++) Occupy(east, b, p, 2);
        var first = CampaignFingerprint.Of(west);
        var second = CampaignFingerprint.Of(east);
        var rng = west.Random.State;
        for (int i = 0; i < 3; i++)
        {
            Check(PeaceNegotiation.StatusQuoLeavesNothing(west, a, west.Nations[1]) &&
                  !PeaceNegotiation.StatusQuoLeavesNothing(west, a, west.Nations[0]), "west keeps its ground");
            Check(PeaceNegotiation.StatusQuoLeavesNothing(east, b, east.Nations[0]) &&
                  !PeaceNegotiation.StatusQuoLeavesNothing(east, b, east.Nations[1]), "east keeps its ground");
        }
        Check(first == CampaignFingerprint.Of(west) && second == CampaignFingerprint.Of(east) &&
              rng == west.Random.State, "alternating reviews preserve both campaigns");
        for (int p = 4; p <= 6; p++) west.SetProvinceController(p, 2);
        Check(!PeaceNegotiation.StatusQuoLeavesNothing(west, a, west.Nations[1]),
            "a changed front on the same day replaces the previous forecast");
    }

    private static void BothRemain(bool attackerSigns)
    {
        var c = Fixture();
        var war = c.Wars[0];
        Occupy(c, war, 4, 1);
        var before = CampaignFingerprint.Of(c);
        Check(!PeaceNegotiation.StatusQuoLeavesNothing(c, war, c.Nations[1]) && CampaignFingerprint.Of(c) == before,
            "a minority occupation returns without eliminating the other side");
        Sign(c, war, attackerSigns);
        Check(war.WinnerId == -1 && war.AnnexedProvinces == 0 && c.ProvinceController[4] == 2 &&
              c.ProvinceMap.ProvinceToNation[4] == 2 && c.Nations[1].Population > 0,
            "a political winner cannot silently absorb a surviving civil opponent");
    }

    private static void LastTerritory(bool attackerSigns, int winner, bool sharedHomeland = false)
    {
        var c = Fixture();
        var war = c.Wars[0];
        var beaten = c.Nations[1 - winner];
        var victor = c.Nations[winner];
        if (winner == 1)
        {
            // The synthetic breakaway starts in a separate homeland. Only a
            // domestic claimant is entitled to succeed the former government.
            if (sharedHomeland) c.StateByMapIndex(2).CoreTags.Add(beaten.Tag);
            Check(Factions.RoseOnHomelandOf(c, victor, beaten) == sharedHomeland,
                "the claimant has the expected homeland before any transfer");
        }
        war.WarScore = winner == 0 ? -12f : 12f;
        var first = winner == 0 ? 4 : 1;
        for (int p = first; p < first + 3; p++) Occupy(c, war, p, (ushort)victor.MapIndex);
        Check(PeaceNegotiation.StatusQuoLeavesNothing(c, war, beaten), "the full occupation removes the last title");
        Sign(c, war, attackerSigns);
        Check(war.WinnerId == winner && war.AnnexedProvinces == 3 && !c.HasOwnedLand(beaten) &&
              c.HasOwnedLand(victor) && Enumerable.Range(first, 3).All(p => c.ProvinceMap.ProvinceToNation[p] == victor.MapIndex),
            "the last territorial survivor is credited regardless of who asked or led on points");
        if (winner == 1 && sharedHomeland)
            Check(victor.SecededFromId == -1 && victor.FoundNameId == beaten.Tag && victor.FoundNameKind == "tag",
                "a claimant who actually succeeds the former government inherits its title");
        if (winner == 1 && !sharedHomeland)
            Check(victor.FoundNameId != beaten.Tag && victor.Name != beaten.Name,
                "a foreign occupation cannot confer an unrelated country's title");
    }

    private static void RivalOccupation(bool attackerSigns, bool tracked)
    {
        var c = Fixture();
        var war = c.Wars[0];
        var other = new StrategicWar { Id = 8, AttackerId = 0, DefenderId = 2, CivilConflict = true, StartedDay = -1100 };
        c.Wars.Add(other);
        c.MarkWarsChanged();
        war.WarScore = -36;
        if (tracked) war.OriginalController[1] = 1;
        Occupy(c, other, 1, 3);
        Occupy(c, war, 2, 2);
        Occupy(c, war, 3, 2);
        Check(!PeaceNegotiation.StatusQuoLeavesNothing(c, war, c.Nations[0]),
            "a rival's occupation cannot be rounded into this peace");
        Sign(c, war, attackerSigns);
        Check(!other.Ended && other.OriginalController[1] == 1 && c.ProvinceController[1] == 3 &&
              c.ProvinceMap.ProvinceToNation[1] == 1 && c.HasOwnedLand(c.Nations[0]),
            "the second front and the original title survive the settlement");
        Check(war.WinnerId == -1 && c.Nations[1].SecededFromId == 0 && war.AnnexedProvinces == 2 &&
              c.ProvinceMap.ProvinceToNation[2] == 2 && c.ProvinceMap.ProvinceToNation[3] == 2,
            "one side retains the occupied section without replacing a government still at war");
    }

    private static void ProvinceLine(bool attackerSigns)
    {
        var c = Fixture();
        c.Defines.PeaceWholeRegions = false;
        var war = c.Wars[0];
        Occupy(c, war, 2, 2);
        Occupy(c, war, 3, 2);
        var before = CampaignFingerprint.Of(c);
        Check(!PeaceNegotiation.StatusQuoLeavesNothing(c, war, c.Nations[0]) && CampaignFingerprint.Of(c) == before,
            "province-mode forecast leaves the unoccupied part with its owner");
        Sign(c, war, attackerSigns);
        Check(war.WinnerId == -1 && war.AnnexedProvinces == 2 && c.ProvinceMap.ProvinceToNation[1] == 1 &&
              c.ProvinceMap.ProvinceToNation[2] == 2 && c.ProvinceMap.ProvinceToNation[3] == 2,
            "a connected province-mode occupation keeps its two provinces without the third");
    }

    private static void UnrelatedReturns()
    {
        var c = Fixture();
        var war = c.Wars[0];
        var other = new StrategicWar { Id = 8, AttackerId = 0, DefenderId = 2, CivilConflict = true, StartedDay = -1100 };
        c.Wars.Add(other);
        c.MarkWarsChanged();
        war.OriginalController[1] = war.OriginalController[7] = 1;
        Occupy(c, other, 1, 3);
        c.Nations[war.AttackerId].Treasury = 10f;
        var demand = new PeaceDemand { WarId = war.Id, ProposerId = war.DefenderId,
            LongTruce = true, Reparations = true };
        war.WarScore = -40f;
        var written = PeaceOutcome.Written(c, war, demand);
        var white = PeaceOutcome.WhitePeace(c, war);
        Check(written.Changes.Count == 0 && white.Changes.Count == 0,
            "neither preview promises control that belongs to a different war or a third title");
        Check(PeaceConference.Resolve(c, war, demand) && war.PeaceProposerId == war.DefenderId &&
              war.WinnerId == war.DefenderId && war.Reparations > 0f &&
              !other.Ended && c.ProvinceController[1] == 3 && c.ProvinceController[7] == 3,
            "the written treaty credits its actual author and leaves unrelated control untouched");
    }

    private static void ProtectOtherWar(PeaceTerms terms)
    {
        var c = Fixture();
        var war = c.Wars[0];
        var rival = new StrategicWar { Id = 8, AttackerId = 1, DefenderId = 2,
            StartedDay = -1200, CivilConflict = true };
        c.Wars.Add(rival);
        c.MarkWarsChanged();
        Occupy(c, war, 4, 1);
        Occupy(c, war, 5, 1);
        war.OriginalController[6] = 2;
        Occupy(c, rival, 6, 3);
        var capitulation = terms == PeaceTerms.Capitulate;
        PeaceNegotiation.Resolve(c, war, capitulation ? war.DefenderId : war.AttackerId, terms, requireAcceptance: false);
        Check(war.Ended && !rival.Ended && rival.OriginalController[6] == 2 &&
              c.ProvinceController[6] == 3 && c.ProvinceMap.ProvinceToNation[6] == 2 &&
              c.HasOwnedLand(c.Nations[1]) && c.Nations[1].Population > 0,
            terms + " preserves the rival's active occupation and the surviving legal title");
        var keeps = capitulation || terms is PeaceTerms.EnforceWarGoal or PeaceTerms.EnforceDemands;
        int owner = keeps ? 1 : 2;
        Check(war.AnnexedProvinces == (keeps ? 2 : 0) && c.ProvinceMap.ProvinceToNation[4] == owner &&
              c.ProvinceMap.ProvinceToNation[5] == owner,
            terms + " applies its own ownership rule only to the two eligible provinces");
    }

    private static void WrittenRival(bool human, bool separate)
    {
        var c = Fixture(separate ? 4 : 3);
        var war = c.Wars[0];
        c.Nations[0].IsHuman = human;
        war.WarScore = 100f;
        war.CivilConflict = false;
        if (separate)
        {
            c.Defines.SeparatePeaceEnabled = true;
            war.DefenderId = 3;
            war.DefenderAllies.Add(1);
            war.OriginalController[6] = 2;
        }
        var rival = new StrategicWar { Id = 8, AttackerId = 1, DefenderId = 2, StartedDay = -1200 };
        c.Wars.Add(rival);
        c.MarkWarsChanged();
        Occupy(c, war, 4, 1);
        Occupy(c, war, 5, 1);
        Occupy(c, rival, 6, 3);
        var draft = new PeaceDemand { WarId = war.Id, ProposerId = 0, SeparateMemberId = separate ? 1 : -1 };
        draft.Provinces.Add(6);
        var prefix = (separate ? "separate " : "whole-war ") + (human ? "human " : "AI ");
        var claimable = separate ? SeparatePeace.Claimable(c, war, draft) : PeaceConference.Claimable(c, war, 0);
        Check(claimable.Contains(4) && !claimable.Contains(6) &&
              PeaceConference.Round(c, war, draft).Provinces.Count == 0 &&
              PeaceConference.BlockReason(c, war, draft) == Loc.Get("peace.err.other_front"),
            prefix + "a rival occupation alone cannot buy the rest of the goal or an empty withdrawal");

        var payment = new PeaceDemand { WarId = war.Id, ProposerId = 1, SeparateMemberId = draft.SeparateMemberId };
        payment.OfferProvinces.Add(6);
        var ledger = new PeaceLedger(c, war, 1);
        Check(ledger.OfferProvinceCredit(6) == 0f && PeaceConference.Round(c, war, payment).OfferProvinces.Count == 0 &&
              PeaceConference.BlockReason(c, war, payment) == Loc.Get("peace.err.other_front"),
            prefix + "no credit or silent signing for a concession occupied in another war");
        draft.Provinces.Clear();
        draft.Provinces.Add(4);
        draft.Provinces.Add(5);
        var signed = PeaceConference.Round(c, war, draft);
        Check(signed.Provinces.SetEquals(new[] { 4, 5 }) &&
              PeaceConference.Round(c, war, signed).Provinces.SetEquals(signed.Provinces),
            prefix + "re-pricing a negotiated district keeps exactly its available ground");
        Check(PeaceOccupation.CoversAvailable(c, war, 2, signed.Provinces) &&
              !PeaceOccupation.CoversAvailable(c, war, 2, new() { 4 }),
            prefix + "one tap can withdraw a complete eligible claim or extend an incomplete claim");
        bool ok = separate ? SeparatePeace.SignWritten(c, war, draft, checkWillingness: false)
                           : PeaceConference.Resolve(c, war, draft);
        Check(ok && (separate ? !war.Ended && !war.Involves(1) : war.Ended) &&
              c.ProvinceMap.ProvinceToNation[4] == 1 && c.ProvinceMap.ProvinceToNation[5] == 1 &&
              c.ProvinceMap.ProvinceToNation[6] == 2 && c.ProvinceController[6] == 3 && !rival.Ended,
            prefix + "signature transfers only the two eligible provinces " + war.LastNegotiation);
    }

    private static void RepricedRemainder()
    {
        var c = Fixture(4);
        var war = c.Wars[0];
        war.DefenderAllies.Add(3);
        war.ClaimedStateMapIndex = -1;
        var rival = new StrategicWar { Id = 8, AttackerId = 1, DefenderId = 2 };
        c.Wars.Add(rival);
        c.MarkWarsChanged();
        c.Nations[0].IsHuman = true;
        Occupy(c, rival, 5, 3);
        Occupy(c, rival, 6, 3);
        var draft = new PeaceDemand { WarId = war.Id, ProposerId = 0 };
        draft.Provinces.UnionWith(new[] { 4, 10, 11, 12 });
        var signed = PeaceConference.Round(c, war, draft);
        Check(signed.Provinces.SetEquals(draft.Provinces) &&
              PeaceConference.Round(c, war, signed).Provinces.SetEquals(signed.Provinces),
            "an entire available remainder survives a second pricing alongside another region");
        rival.Ended = true;
        c.MarkWarsChanged();
        Check(PeaceConference.Round(c, war, draft).Provinces.SetEquals(new[] { 10, 11, 12 }),
            "a stale foreign flag without an active war retains ordinary minority rounding");
    }

    [TestSuite("--coalition-takeover-only", Order = 2712, IncludeInDefaultRun = false,
        Description = "A regional ally occupying its former capital in a foreign war.")]
    private static void CoalitionTakeover()
    {
        // The breakaway owns one region, shares its parent's culture and now
        // controls the capital and two thirds of the land for its patron.
        foreach (var seat in new[] { 0, 1, 2, 4 })
        {
            var c = Fixture(5);
            c.ConfigureSinglePlayer(seat);
            var parent = c.Nations[0];
            var republic = c.Nations[1];
            var patron = c.Nations[2];
            patron.SecededFromId = -1;
            republic.OverlordId = patron.Id;
            republic.SubjectType = "puppet";
            republic.FoundedCultures.Add("shared");
            c.States[0].PopulationGroups.Add(new PopulationGroup { Culture = "shared", Size = 100_000 });
            parent.CapitalProvinceId = 1;
            parent.GovernmentSeatProvinceId = 3;
            var foreign = c.Wars[0];
            foreign.AttackerId = patron.Id;
            foreign.DefenderId = parent.Id;
            foreign.AttackerAllies.Add(republic.Id);
            foreign.CivilConflict = false;
            foreign.Justification = "annexed_by_referendum";
            Occupy(c, foreign, 1, 2);
            Occupy(c, foreign, 2, 2);
            var side = new StrategicWar { Id = 8, AttackerId = 3, DefenderId = parent.Id };
            c.Wars.Add(side);
            c.MarkWarsChanged();
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 4 * 24L);
            Check(Factions.HoldsTheState(c, republic, parent) && Reintegration.ClaimsParentState(c, foreign, republic, parent),
                "the junior has both the capital and enough shared culture to trigger the old takeover");
            Factions.Tick(c);
            Check(!foreign.Ended && !side.Ended && c.HasOwnedLand(parent) && c.ProvinceController[3] == 1 &&
                  c.ProvinceMap.ProvinceToNation[1] == 1 && republic.SecededFromId == parent.Id,
                "a regional ally cannot take over in its patron's war, seat " + seat);

            // A second direct contest in an older save still gets its own review.
            republic.OverlordId = -1;
            republic.SubjectType = "";
            var civil = new StrategicWar { Id = 9, AttackerId = republic.Id, DefenderId = parent.Id, CivilConflict = true };
            c.Wars.Add(civil);
            c.MarkWarsChanged();
            Factions.Tick(c);
            Check(civil.Ended && civil.WinnerId == republic.Id && !c.HasOwnedLand(parent) &&
                  foreign.Ended && foreign.WinnerId < 0 && side.Ended && republic.SecededFromId < 0,
                "the direct civil war can still replace the government and end side wars, seat " + seat);
        }
    }

    private static void SideWarTakeover()
    {
        var c = Fixture(5);
        var main = c.Wars[0];
        var secondary = new StrategicWar { Id = 8, AttackerId = 0, DefenderId = 2, CivilConflict = true };
        var rival = new StrategicWar { Id = 9, AttackerId = 1, DefenderId = 2, CivilConflict = true };
        var middle = new StrategicWar { Id = 10, AttackerId = 0, DefenderId = 3 };
        var last = new StrategicWar { Id = 11, AttackerId = 0, DefenderId = 4 };
        var unrelated = new StrategicWar { Id = 12, AttackerId = 2, DefenderId = 3 };
        c.Wars.Add(secondary);
        c.Wars.Add(middle);
        c.Wars.Add(last);
        c.Wars.Add(rival);
        c.Wars.Add(unrelated);
        c.MarkWarsChanged();
        secondary.OriginalController[4] = 2;
        middle.OriginalController[10] = 4;
        Occupy(c, secondary, 7, 1);
        Occupy(c, rival, 4, 3);
        Occupy(c, unrelated, 10, 3);
        Occupy(c, last, 13, 1);
        Factions.TakeOver(c, c.Nations[1], c.Nations[0], main);
        Check(main.Ended && secondary.Ended && !rival.Ended && main.WinnerId == 1 &&
              c.Nations[1].FoundNameId == "ONE" && c.ProvinceMap.ProvinceToNation[1] == 2,
            "a successful takeover still inherits the defeated state and closes its secondary war");
        Check(c.ProvinceController[7] == 3 && c.ProvinceMap.ProvinceToNation[4] == 2 && c.ProvinceController[4] == 3,
            "a takeover restores the outgoing front and leaves the successor's independent opponent in place");
        Check(middle.Ended && last.Ended && !unrelated.Ended &&
              c.ProvinceController[10] == 3 && c.ProvinceController[13] == 5,
            "a live-war cache refresh during the middle exit cannot skip the final government war");
    }

    private static void LimitedVictory()
    {
        var c = Fixture();
        var war = c.Wars[0];
        war.Ended = true;
        war.WinnerId = war.AttackerId;
        c.MarkWarsChanged();
        var titles = c.ProvinceMap.ProvinceToNation.ToArray();
        Factions.SettleCivilWarSurvivors(c, war, preserveRemnant: true);
        Check(titles.SequenceEqual(c.ProvinceMap.ProvinceToNation) && c.Nations[1].Population > 0 &&
              c.Nations[1].SecededFromId == 0,
            "a limited victory cannot automatically annex the surviving country");
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("status quo " + detail);
        Console.WriteLine("PASS status quo " + detail);
    }
}
