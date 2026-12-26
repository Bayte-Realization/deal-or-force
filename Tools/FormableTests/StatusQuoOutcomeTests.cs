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
            }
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
        Settle("SYR", "SDF", 36.1f);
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
    private static Campaign Fixture()
    {
        var c = new Campaign(730) { ScenarioId = "status_quo" };
        c.Defines.PeaceWholeRegions = true;
        c.Defines.PeaceRoundUpShare = c.Defines.PeaceRoundDownShare = .5f;
        foreach (var tag in new[] { "ONE", "TWO", "THR" })
        {
            int index = c.Nations.Count + 1;
            c.AddNation(new Nation { Tag = tag, Name = tag, MapIndex = index, Population = 100_000,
                WarSupport = .65f, CapitalStateMapIndex = index });
            c.States.Add(new ScenarioState { Id = "reg" + index, Name = tag, MapIndex = index,
                NationMapIndex = index, NationId = tag, Population = 100_000 });
        }
        c.Nations[1].SecededFromId = c.Nations[2].SecededFromId = 0;
        const int width = 11;
        var states = new ushort[width * 3];
        var pixels = new byte[states.Length * 3];
        for (byte p = 1; p <= 9; p++)
        {
            states[width + p] = (ushort)((p - 1) / 3 + 1);
            pixels[(width + p) * 3 + 2] = p;
        }
        c.AttachProvinceTopology(ProvinceTopology.FromColorRaster(states, (ushort[])states.Clone(), width, 3,
            new RgbDataMap(width, 3, pixels), Enumerable.Range(1, 9).ToDictionary(p => p)));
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
        var demand = new PeaceDemand { WarId = war.Id, ProposerId = war.DefenderId, LongTruce = true };
        war.WarScore = -40f;
        var written = PeaceOutcome.Written(c, war, demand);
        var white = PeaceOutcome.WhitePeace(c, war);
        Check(written.Changes.Count == 0 && white.Changes.Count == 0,
            "neither preview promises control that belongs to a different war or a third title");
        Check(PeaceConference.Resolve(c, war, demand) && war.PeaceProposerId == war.DefenderId &&
              war.WinnerId == war.DefenderId && !other.Ended && c.ProvinceController[1] == 3 && c.ProvinceController[7] == 3,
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
