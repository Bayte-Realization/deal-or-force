// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class FederalExitTests
{
    [TestSuite("--federal-exit-only", IncludeInDefaultRun = false,
        Description = "A federal crisis needs domestic unrest, a real constituency and room for the ordinary process.")]
    public static void Run()
    {
        var cultures = new DemographyCatalog.PrimarySnapshot();
        var reports = SecessionEvents.Recent.ToArray();
        try
        {
            QuietYear("presidential_republic");
            QuietYear("federation");
            Recovery();
            ChronicGrievance();
            ZeroReserve();
            Institutions();
            Origins();
            ProtectedGround();
            OrdinaryFirst();
            SmallCountry();
            SustainedCrisis(true);
            SustainedCrisis(false);
            Proclaimed();
        }
        finally
        {
            cultures.Restore();
            SecessionEvents.Recent.Clear();
            SecessionEvents.Recent.AddRange(reports);
        }
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Federal exit: " + detail);
        Console.WriteLine("PASS federal exit: " + detail);
    }

    // Six neighbouring regions, no foreign minority or political split unless a test introduces one.
    private static Campaign World(string form = "federation", int millions = 30)
    {
        var c = new Campaign(679, new Defines()) { ScenarioId = "federal_exit_fixture" };
        var n = c.AddNation(new Nation { Tag = "FEX", Name = "Fixture", MapIndex = 501, Government = form,
            Population = millions * 1_000_000L, Gdp = 100, OutputScale = 1f, Treasury = 30, DebtInitialized = true,
            ManpowerReserve = 300_000, Stability = .2f, StandardOfLiving = .7f, CapitalStateMapIndex = 3001 });
        n.FoundedCultures.Add("federal_fixture_people");
        DemographyCatalog.Declare(n.Tag, n.FoundedCultures);
        for (int i = 0; i < 6; i++)
        {
            var s = new ScenarioState { Id = "federal_test_" + i, Name = "District " + i, MapIndex = 3001 + i,
                NationMapIndex = n.MapIndex, NationId = n.Tag, Population = n.Population / 6,
                Radicalism = .01f, Stability = .9f, StandardOfLiving = .7f, PoliticalDivergence = .1f,
                GovernmentApproval = .8f, LawApproval = .8f };
            s.PopulationGroups.Add(new PopulationGroup { Culture = "federal_fixture_people", Size = s.Population });
            c.States.Add(s);
        }
        var cells = Enumerable.Range(0, 120).Select(i => (ushort)(3001 + i % 30 / 5)).ToArray();
        c.AttachProvinceTopology(ProvinceTopology.Build(cells, Enumerable.Repeat((ushort)501, 120).ToArray(), 30, 4, _ => false));
        c.ConfigureSinglePlayer(n.Id);
        SovereignFinance.NormalizeAccounts(c);
        n.CapitalStateMapIndex = 3001;
        n.CapitalProvinceId = c.ProvinceMap.ProvincesOfState(3001)[0];
        (n.CapitalLatitude, n.CapitalLongitude) = c.ProvinceMap.CenterOf(n.CapitalProvinceId);
        return c;
    }

    private static void Day(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours)).SetValue(c, (long)day * 24);

    private static void Review(Campaign c, int from, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Day(c, from + i);
            UnionCohesion.Tick(c);
        }
    }

    private static ScenarioState Stir(Campaign c, int index = 1)
    {
        var state = c.States[index];
        state.Radicalism = .9f;
        state.Stability = .15f;
        return state;
    }

    private static ScenarioState Choice(Campaign c) => UnionCohesion.AngriestRegion(c, c.Nations[0]);

    private static void QuietYear(string form)
    {
        var c = World(form);
        var control = World(form);
        var n = c.Nations[0];
        Review(c, 1, 365);
        Day(control, 365);
        Check(c.Nations.Count == 1 && n.UnionCohesion == 1f && n.UnionLastSecessionDay == -9999,
            form + " stays intact despite low national stability with quiet regions");
        Check(CampaignFingerprint.ForNetwork(c) == CampaignFingerprint.ForNetwork(control) &&
            c.Random.State == control.Random.State, "unchanged synthetic world and random state at the same clock");
    }

    private static void Recovery()
    {
        var c = World();
        var n = c.Nations[0];
        n.UnionCohesion = .1f;
        n.Stability = .8f;
        Stir(c);
        Review(c, 100, 7);
        Check(MathF.Abs(n.UnionCohesion - (.1f + c.Defines.UnionCohesionRecoveryWeekly)) < .00001f,
            "a quiet government recovers a measured week even from below the floor");
        n.Stability = .1f;
        c.States[1].Radicalism = .02f;
        c.States[1].Stability = .95f;
        c.States[1].SecessionPressure = .9f;
        var before = n.UnionCohesion;
        Review(c, 107, 7);
        Check(n.UnionCohesion > before && Choice(c) is null, "old pressure without current anger does not force a break");
    }

    private static void ChronicGrievance()
    {
        var c = World();
        var n = c.Nations[0];
        n.Stability = .1f;
        var state = c.States[1];
        state.Radicalism = .04f;
        state.Stability = .1f;
        state.SecessionPressure = .9f;
        Check(Choice(c) == state, "severe local hardship can sustain an existing grievance without high radicalism");
        state.SecessionPressure = .1f;
        Check(Choice(c) is null, "low stability alone is insufficient even in a local crisis");
        state.SecessionPressure = .9f;
        for (int day = 1; day <= 365 && c.Nations.Count == 1; day++)
        {
            Day(c, day);
            SecessionEvents.Tick(c);
            UnionCohesion.Tick(c);
        }
        Check(c.Nations.Count == 2 && n.UnionLastSecessionDay == c.ElapsedDays,
            "a chronic grievance can outlast ordinary weekly pressure decay");
    }

    private static void ZeroReserve()
    {
        var c = World();
        var n = c.Nations[0];
        n.UnionCohesion = 0f;
        Stir(c);
        Review(c, 300, 1);
        Check(c.Nations.Count == 2 && n.UnionCohesion >= c.Defines.UnionCohesionFloor + .25f,
            "even exhausted cohesion clears the floor on a real exit");
    }

    private static void Institutions()
    {
        var c = World("presidential_republic");
        var n = c.Nations[0];
        var region = Stir(c);
        Check(Choice(c) is null, "one local grievance does not federalize a central presidential republic");
        foreach (var id in new[] { "administration_federal_compact", "nationalities_regional_federation" })
        {
            var law = PoliticalPolicyCatalog.Find(id) ?? throw new Exception("missing federal law " + id);
            n.Laws[PoliticalPolicies.Slot(law)] = new AdoptedLaw { Id = id };
            Check(Choice(c) == region, "effective national law " + id);
            c.FeatureOverrides["laws"] = false;
            Check(Choice(c) is null, "disabled laws confer no institutions");
            c.FeatureOverrides.Remove("laws");
            n.Laws.Clear();
        }
        c.States[2].AutonomousSinceDay = 0;
        Check(Choice(c) is null, "one isolated autonomy is not a federal system");
        c.States[3].AutonomousSinceDay = 0;
        Check(Choice(c) == region, "several autonomous regions count as decentralized institutions");
        c.FeatureOverrides["federal_fracture"] = false;
        Check(Choice(c) is null, "the federal switch is respected");
    }

    private static void Origins()
    {
        var c = World("presidential_republic");
        var first = Stir(c);
        var second = Stir(c, 2);
        second.Radicalism = .8f;
        second.ParentMapIndex = first.MapIndex;
        Check(Choice(c) is null, "fragments sharing one origin count only once");
        second.ParentMapIndex = 0;
        Check(Choice(c) == first, "two distinct aggrieved regions can challenge the centre");
        c.Nations[0].Government = "absolute_monarchy";
        Check(Choice(c) is null, "unrelated institutions retain their own paths");
    }

    private static void ProtectedGround()
    {
        var c = World("confederation");
        var n = c.Nations[0];
        var regional = Stir(c);
        Stir(c, 0).Radicalism = 1f;
        var people = regional.Population;
        regional.Population = SecessionCore.Weights.MinimumPopulation - 1;
        Check(Choice(c) is null, "the capital and a small fragment are excluded");
        regional.Population = people;
        regional.SecessionPressure = -.01f;
        Check(Choice(c) is null, "negative crushed pressure is still protected");
        regional.SecessionPressure = 0;
        RevoltRecovery.Protect(c, n, regional, 0);
        Day(c, c.Defines.ReintegrationRecoveryDays - 1);
        Check(Choice(c) is null, "recovery survives thawed pressure");
        Day(c, c.Defines.ReintegrationRecoveryDays);
        Check(Choice(c) == regional, "no extra regional immunity is introduced");
    }

    private static void Ripe(Campaign c)
    {
        var state = Stir(c);
        state.PoliticalDivergence = .8f;
        state.GovernmentApproval = .2f;
        state.SecessionPressure = .8f;
        c.Nations[0].ShortageIndex = .5f;
        Check(SecessionCore.Pressure(c, c.Nations[0], state) > 0 && Choice(c) is null,
            "pressure still building in the regular channel is not accelerated by cohesion");
        state.SecessionPressure = 1.2f;
        Day(c, 700);
        SecessionEvents.Tick(c);
        Check(c.Nations.Count == 2 && c.Nations[0].LastSecessionDay == 700, "ordinary weekly exit still runs");
    }

    private static void OrdinaryFirst()
    {
        var c = World();
        c.Nations[0].UnionCohesion = 0;
        Ripe(c);
        var n = c.Nations[0];
        Stir(c, 2);
        UnionCohesion.Tick(c);
        Check(c.Nations.Count == 2 && n.UnionLastSecessionDay == -9999, "no second exit in the same step");
        Day(c, 700 + SecessionCore.Weights.CooldownDays - 1);
        Check(Choice(c) is null, "the regular process retains its own cooldown");
    }

    private static void SmallCountry()
    {
        var c = World("federation", 12);
        c.Nations[0].UnionCohesion = 0;
        Ripe(c);
        Check(c.Nations[0].UnionLastSecessionDay == -9999, "ordinary secession remains open to a smaller country");
    }

    private static int ReviewUntilExit(Campaign c, int start)
    {
        int initial = c.Nations.Count;
        int day = start;
        while (day - start < 700 && c.Nations.Count == initial) Review(c, ++day, 1);
        return day;
    }

    private static void SustainedCrisis(bool human)
    {
        var c = World();
        var n = c.Nations[0];
        n.IsHuman = human;
        n.Stability = .12f;
        var region = Stir(c);
        var next = Stir(c, 2);
        next.Radicalism = .8f;
        int day = ReviewUntilExit(c, 0);
        Check(c.Nations.Count == 2 && region.NationMapIndex != n.MapIndex, "a lasting crisis can break the federation");
        Check(n.UnionLastSecessionDay == day && n.UnionCohesion > c.Defines.UnionCohesionFloor,
            "the successful exit takes cohesion above the floor");
        int wait = c.Defines.UnionSecessionCooldownDays;
        Review(c, day + 1, wait);
        Check(c.Nations.Count == 2 && n.UnionLastSecessionDay == day,
            "expiry alone cannot take a second region, human=" + human);
        n.Stability = .12f;
        ReviewUntilExit(c, day + wait);
        Check(c.Nations.Count == 3 && next.NationMapIndex != n.MapIndex, "persistent stress remains dangerous after recovery");
    }

    private static void Proclaimed()
    {
        var c = World("absolute_monarchy", 12);
        var n = c.Nations[0];
        n.FormedNationId = "fixture_union";
        n.FormedNationDay = 0;
        n.UnionCohesion = .1f;
        c.FeatureOverrides["federal_fracture"] = false;
        c.States[1].Radicalism = .35f;
        Day(c, c.Defines.UnionGraceDays - 1);
        UnionCohesion.Tick(c);
        Check(n.UnionCohesion == .1f && c.Nations.Count == 1, "the proclamation grace period is unchanged");
        Review(c, c.Defines.UnionGraceDays, 1);
        Check(c.Nations.Count == 2, "a proclaimed union still uses its own rules");
    }
}
