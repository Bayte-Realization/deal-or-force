using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class EarlyBorderPeaceTests
{
    [TestSuite("--early-border-peace-only", Order = 3297, IncludeInDefaultRun = false,
        Description = "Limited pre-industrial frontier settlements preserve a viable region and account for indemnities.")]
    public static void Run()
    {
        FrontierStability();
        foreach (var human in new[] { false, true })
        foreach (var whole in new[] { false, true })
        {
            var (c, war, demand) = Fixture();
            c.Nations[0].IsHuman = human;
            c.Defines.PeaceWholeRegions = whole;
            if (whole) demand.Provinces.IntersectWith(new[] { demand.Provinces.Min() });
            var count = demand.Provinces.Count;
            var preview = PeaceConference.Round(c, war, demand, out var saved);
            Check(saved && preview.Provinces.Count == 0 && preview.Reparations &&
                  demand.Provinces.Count == count && !demand.Reparations && !war.Ended,
                $"preview is independent, human={human}, whole={whole}");
            Check(PeaceConference.Resolve(c, war, demand), war.LastNegotiation);
            Check(demand.Reparations && demand.Provinces.Count == 0, "signature matches preview");
            Verify(c, war, .0003f);
        }

        {
            var (c, war, demand) = Fixture();
            c.Nations[1].IsHuman = true;
            Check(PeaceOffers.Put(c, war, c.Nations[0], c.Nations[1], demand) &&
                  war.PendingOffer is { Reparations: true } && war.PendingOffer.Provinces.Count == 0 &&
                  !war.Ended && c.Nations[1].Treasury == .04f, "a human receives the priced terms before signing");
            Check(PeaceOffers.Answer(c, war, 1, accept: true), "recipient can sign the same terms");
            Verify(c, war, .0003f);
        }

        foreach (var terms in new[] { PeaceTerms.Capitulate, PeaceTerms.EnforceWarGoal,
                     PeaceTerms.EnforceDemands, PeaceTerms.StatusQuo })
        {
            var (c, war, _) = Fixture();
            var proposer = terms == PeaceTerms.Capitulate ? war.DefenderId : war.AttackerId;
            PeaceNegotiation.Resolve(c, war, proposer, terms, requireAcceptance: false);
            Check(war.PeaceProposerId == proposer, "actual signatory preserved for " + terms);
            Verify(c, war, terms == PeaceTerms.StatusQuo ? 0f : .0003f);
        }

        {
            var (c, war, demand) = Fixture();
            var payer = c.Nations[1];
            payer.Treasury = .0002f;
            var quote = PeaceAnnexation.Indemnity(c, war, payer, .03f);
            Check(MathF.Abs(quote - .00005f) < 1e-9f, "a limited indemnity leaves the treasury solvent");
            c.Defines.FrontierIndemnityCashLimit = .1f;
            Check(MathF.Abs(PeaceAnnexation.Indemnity(c, war, payer, .03f) - .00002f) < 1e-9f, "mod controls the indemnity cap");
            war.Limited = false;
            Check(PeaceAnnexation.Indemnity(c, war, payer, .03f) == payer.Treasury, "ordinary settlements unchanged");
            war.Limited = true;
            c.Nations[1].Treasury = 0f;
            Check(PeaceConference.Resolve(c, war, demand) && war.Reparations == 0 &&
                  c.Nations[0].Treasury == 2f && c.Nations[1].Treasury == 0, "empty treasury creates no money");
        }
        {
            var (c, war, demand) = Fixture();
            demand.OfferReparations = true;
            var offer = PeaceConference.Round(c, war, demand, out var saved);
            Check(saved && offer.OfferReparations && !offer.Reparations, "no contradictory bilateral payment");
            demand.OfferReparations = false;
            demand.TradeConcessions = true;
            var trade = PeaceConference.Round(c, war, demand);
            Check(trade.TradeConcessions && !trade.Reparations, "existing concessions stand alone");
        }
        {
            var (c, war, demand) = Fixture(regions: 2);
            var map = c.ProvinceMap;
            var preview = PeaceConference.Round(c, war, demand, out var saved);
            Check(saved && preview.Provinces.Count > 0 && preview.Provinces.All(p => map.ProvinceToState[p] == 2)
                  && !preview.Reparations, "a real frontier concession leaves the capital");
            demand.Provinces.RemoveWhere(p => map.ProvinceToState[p] == 3);
            var partial = PeaceConference.Round(c, war, demand, out saved);
            Check(!saved && partial.Provinces.SetEquals(demand.Provinces), "ordinary partial demand survives");
            c.StateByMapIndex(3).Population = 0;
            var wasteland = PeaceConference.Round(c, war, demand, out saved);
            Check(saved && wasteland.Provinces.Count == 0, "an empty province cannot replace a populated region");
        }
        foreach (var era in new[] { "industrial", "late_cold_war", "multipolar" })
        {
            var (c, war, demand) = Fixture(era);
            Check(c.HistoricalEra?.Id == era, "era configured");
            Unrestricted(c, war, demand);
        }
        {
            var (c, war, demand) = Fixture();
            var historical = c.HistoricalEra;
            c.HistoricalEra = null;
            Unrestricted(c, war, demand);
            c.HistoricalEra = historical;
            war.Limited = false;
            Unrestricted(c, war, demand);
            war.Limited = true;
            war.CivilConflict = true;
            Unrestricted(c, war, demand);
            war.CivilConflict = false;
            war.Justification = "conquest";
            Unrestricted(c, war, demand);
            war.Justification = "border_war";
            c.Defines.PreIndustrialBorderWarPreserveLastRegion = false;
            Unrestricted(c, war, demand);
        }
        Console.WriteLine("PASS early border peace");
    }

    private static void FrontierStability()
    {
        var (c, war, _) = Fixture();
        var home = c.Nations[0];
        var occupied = c.Nations[1];
        c.Defines.FrontierCrisisRestraint = .9f;
        home.Stability = .7f;
        Check(Escalation.FrontierInitiative(c, home, false) == 1f &&
              Escalation.FrontierInitiative(c, home, true) < 1f, "a second dispute is less likely");
        home.PaymentArrears = home.Gdp / 52f;
        var overdrawn = Escalation.FrontierInitiative(c, home, false);
        Check(overdrawn > 0f && overdrawn < .11f, "a week of arrears deters escalation");
        home.PaymentArrears = 0f;
        home.Stability = .3f;
        Check(Escalation.FrontierInitiative(c, home, false) < .3f, "internal crisis deters escalation");
        c.Defines.FrontierCrisisRestraint = 0f;
        Check(Escalation.FrontierInitiative(c, home, true) == 1f, "the old rule is available");
        war.StartedDay = c.ElapsedDays;
        home.WarSupport = .5f;
        var old = StabilityCore.Preview(c, home);
        var occupiedOld = StabilityCore.Preview(c, occupied);
        c.Defines.FrontierStabilityRelief = .65f;
        var local = StabilityCore.Preview(c, home);
        Check(local > old && StabilityCore.Preview(c, occupied) == occupiedOld,
            "a local dispute spares the unoccupied population, not an occupied principality");
        home.IsHuman = true;
        Check(local == StabilityCore.Target(c, home), "a human gets the same cost as AI and the preview");
        war.StartedDay -= 180;
        var months = StabilityCore.Preview(c, home);
        Check(months > old && months < local, "national burden grows as the dispute drags on");
        war.StartedDay -= 185;
        Check(StabilityCore.Preview(c, home) == old, "full cost after a year");
        war.StartedDay = c.ElapsedDays;
        war.Limited = false;
        Check(StabilityCore.Preview(c, home) == old, "escalation restores full cost");
        war.Limited = true;
        war.CivilConflict = true;
        Check(StabilityCore.Preview(c, home) == old, "civil conflict cannot qualify");
        war.CivilConflict = false;
        c.Wars.Add(new StrategicWar { Id = 2, AttackerId = 0, DefenderId = 1, Limited = true,
            Justification = "border_war", StartedDay = c.ElapsedDays });
        c.MarkWarsChanged();
        Check(StabilityCore.Preview(c, home) == old, "multiple disputes are a national burden");
        foreach (var era in new[] { "industrial", "late_cold_war" })
        {
            var (later, conflict, _) = Fixture(era);
            conflict.StartedDay = later.ElapsedDays;
            var before = StabilityCore.Preview(later, later.Nations[0]);
            later.Defines.FrontierStabilityRelief = .65f;
            later.Defines.FrontierCrisisRestraint = .9f;
            Check(Escalation.FrontierInitiative(later, later.Nations[0], true) == 1f, "ordinary initiative in " + era);
            Check(StabilityCore.Preview(later, later.Nations[0]) == before, "unchanged in " + era);
        }
    }

    private static void Unrestricted(Campaign c, StrategicWar war, PeaceDemand demand)
    {
        var preview = PeaceConference.Round(c, war, demand, out var saved);
        Check(!saved && !preview.Reparations && preview.Provinces.SetEquals(demand.Provinces),
            "other eras, escalated wars, civil conflicts and the disabled rule retain normal terms");
    }

    private static void Verify(Campaign c, StrategicWar war, float amount)
    {
        Check(war.Ended && war.AnnexedProvinces == 0 && c.HasOwnedLand(c.Nations[1]) &&
              war.OriginalController.All(pair => c.ProvinceController[pair.Key] == pair.Value &&
                    c.ProvinceMap.ProvinceToNation[pair.Key] == pair.Value), "title and control restored");
        Check(MathF.Abs(war.Reparations - amount) < .00001f &&
              MathF.Abs(c.Nations[0].Treasury - (2f + amount)) < .00001f &&
              MathF.Abs(c.Nations[1].Treasury - (.04f - amount)) < .00001f, "a single treasury-capped payment");
    }

    private static (Campaign, StrategicWar, PeaceDemand) Fixture(string era = "confessional", int regions = 1)
    {
        var c = new Campaign(7)
        {
            ScenarioMeta = new() { EraSet = EraSets.DefaultSetId, Era = era },
            ScenarioFlags = new() { ScenarioWorld.AuthoritativeProvinces }
        };
        LateModernEra.Start(c);
        c.Nations.Add(new Nation { Id = 0, MapIndex = 11, Tag = "BRA", Name = "Brandenburg",
            Population = 500000, Treasury = 2f, Gdp = 1f, CapitalStateMapIndex = 1 });
        c.Nations.Add(new Nation { Id = 1, MapIndex = 12, Tag = "ANH", Name = "Anhalt",
            Population = 50000 * regions, Treasury = .04f, Gdp = .01f, CapitalStateMapIndex = 1 + regions });
        var width = (regions + 1) * 8;
        var states = new ushort[width * 8];
        var owners = new ushort[states.Length];
        for (var i = 0; i <= regions; i++)
        {
            var n = c.Nations[i == 0 ? 0 : 1];
            c.States.Add(new ScenarioState { Id = "region_" + i, Name = "Region " + i, MapIndex = i + 1,
                NationId = n.Tag, NationMapIndex = n.MapIndex, Population = i == 0 ? 500000 : 50000 });
        }
        for (var i = 0; i < states.Length; i++)
        {
            states[i] = (ushort)(1 + (i % width) / 8);
            owners[i] = (ushort)(states[i] == 1 ? 11 : 12);
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(states, owners, width, 8, _ => false));
        // Attaching the map may choose a new geographic capital.
        c.Nations[0].CapitalStateMapIndex = 1;
        c.Nations[1].CapitalStateMapIndex = 1 + regions;
        var war = new StrategicWar { Id = 1, AttackerId = 0, DefenderId = 1, StartedDay = -500,
            Justification = "border_war", Limited = true, ClaimedStateMapIndex = 2, WarScore = 100f };
        c.Wars.Add(war);
        c.MarkWarsChanged();
        var demand = new PeaceDemand { WarId = war.Id, ProposerId = 0, Unconditional = true };
        for (var p = 1; p <= c.ProvinceMap.ProvinceCount; p++)
        {
            if (c.ProvinceMap.ProvinceToNation[p] != 12) continue;
            war.OriginalController[p] = 12;
            c.SetProvinceController(p, 11);
            c.ProvinceOccupation[p] = 1f;
            demand.Provinces.Add(p);
        }
        Check(demand.Provinces.Count > 0, "fixture has occupied ground");
        return (c, war, demand);
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new Exception("FAIL early border peace: " + detail);
    }
}
