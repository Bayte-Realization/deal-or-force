using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// Proves that splitting <see cref="CampaignFingerprint"/> across domain partials
/// neither changed its deterministic output nor omitted any domain part.
/// </summary>
public static class FingerprintPartsTests
{
    // Printing is diagnostic only. Field sensitivity, ordering and simulation progress
    // must still fail loudly even when collecting candidate reference numbers.
    private static readonly bool PrintOnly = Environment.GetEnvironmentVariable("DOF_GOLDEN_PRINT") == "1";

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("fingerprint parts: " + label);
        Console.WriteLine("PASS fingerprint parts: " + label);
    }

    [TestSuite("--fingerprint-parts-only", Order = 2500, IncludeInDefaultRun = true,
        Description = "Verifies domain-partial fingerprint parity and mutation sensitivity across all five parts.")]
    public static void Run()
    {
        Check(CampaignFingerprint.Of(null) == 0, "null campaign hashes to 0");

        var c = Campaign.CreateBootstrap(42);
        var noMapBaseline = CampaignFingerprint.Of(c);
        Check(noMapBaseline != 0 && noMapBaseline == CampaignFingerprint.Of(c, longCampaignClock: false),
            "day-0 bootstrap produces stable non-zero hash");

        CheckPair(c, "unmapped seed 42, day 0", Scenario2024GoldenTests.UnmappedSeed42Day0, 4304898159922780459UL);

        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(
            WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var msg), msg);
        c.AttachProvinceTopology(map);

        var baseline = CampaignFingerprint.Of(c);
        Check(baseline != noMapBaseline, "attached province controllers alter fingerprint");
        CheckPair(c, "mapped seed 42, day 0", Scenario2024GoldenTests.Expected.Single(v => v.Seed == 42).Day0,
            595715852435845503UL);

        var nation = c.NationByTag("RUS");
        var state = c.StatesOf(nation).First();
        var army = c.Armies.First(a => a.NationId == nation.Id);
        var war = c.Wars.First(w => !w.Ended);
        var rel = c.Relations.Values.First();

        void AssertMutatedChanges(string part, Action mutate, Action restore)
        {
            mutate();
            var mutated = CampaignFingerprint.Of(c);
            restore();
            var restored = CampaignFingerprint.Of(c);
            Check(mutated != baseline, $"{part}: mutating field changes fingerprint");
            Check(restored == baseline, $"{part}: restoring field restores exact baseline");
        }

        // 1. World partial
        var prevCurse = c.Curse;
        AssertMutatedChanges("World.Curse", () => c.Curse = "test_curse", () => c.Curse = prevCurse);
        var prevScenario = c.ScenarioId;
        AssertMutatedChanges("World.ScenarioId", () => c.ScenarioId = "alt_scenario", () => c.ScenarioId = prevScenario);
        var prevDefcon = c.DefconLevel;
        AssertMutatedChanges("World.DefconLevel", () => c.DefconLevel = prevDefcon == 4 ? 3 : 4, () => c.DefconLevel = prevDefcon);
        var prevCustomName = nation.CustomName;
        AssertMutatedChanges("World.CustomName", () => nation.CustomName = "Probe Name", () => nation.CustomName = prevCustomName);
        var prevHeld = state.HeldById;
        AssertMutatedChanges("World.HeldById", () => state.HeldById = 999, () => state.HeldById = prevHeld);
        var prevCtrl = c.ProvinceController[1];
        AssertMutatedChanges("World.ProvinceController", () => c.ProvinceController[1] = (ushort)(prevCtrl ^ 1), () => c.ProvinceController[1] = prevCtrl);

        // 2. Economy partial
        var prevTreasury = nation.Treasury;
        AssertMutatedChanges("Economy.Treasury", () => nation.Treasury = prevTreasury + 123.5f, () => nation.Treasury = prevTreasury);
        var prevDebt = nation.PublicDebt;
        AssertMutatedChanges("Economy.PublicDebt", () => nation.PublicDebt = prevDebt + 42f, () => nation.PublicDebt = prevDebt);
        var prevGdp = nation.Gdp;
        AssertMutatedChanges("Economy.Gdp", () => nation.Gdp = prevGdp + 10f, () => nation.Gdp = prevGdp);
        var prevLev = c.WorldLeverage;
        AssertMutatedChanges("Economy.WorldLeverage", () => c.WorldLeverage = 0.5f, () => c.WorldLeverage = prevLev);
        var prevTradeDay = c.TradeRoutesDay;
        AssertMutatedChanges("Economy.TradeRoutesDay", () => c.TradeRoutesDay = 1, () => c.TradeRoutesDay = prevTradeDay);
        var prevNextDeal = c.NextDealOfferId;
        AssertMutatedChanges("Economy.NextDealOfferId", () => c.NextDealOfferId = prevNextDeal + 1, () => c.NextDealOfferId = prevNextDeal);

        // 3. Diplomacy partial
        var prevOpinion = rel.Opinion;
        AssertMutatedChanges("Diplomacy.RelationOpinion", () => rel.Opinion = prevOpinion + 5f, () => rel.Opinion = prevOpinion);
        var prevUltId = c.NextUltimatumId;
        AssertMutatedChanges("Diplomacy.NextUltimatumId", () => c.NextUltimatumId = prevUltId + 1, () => c.NextUltimatumId = prevUltId);
        var prevOrgId = c.NextOrganizationId;
        AssertMutatedChanges("Diplomacy.NextOrganizationId", () => c.NextOrganizationId = prevOrgId + 1, () => c.NextOrganizationId = prevOrgId);
        var prevEsteem = nation.DomesticImage.Esteem;
        AssertMutatedChanges("Diplomacy.DomesticImage", () => nation.DomesticImage.Esteem = prevEsteem + 0.25f, () => nation.DomesticImage.Esteem = prevEsteem);
        var prevPrestige = nation.Prestige;
        AssertMutatedChanges("Diplomacy.Prestige", () => nation.Prestige = prevPrestige + 25f, () => nation.Prestige = prevPrestige);

        // 4. Military partial
        var prevPersonnel = army.Personnel;
        AssertMutatedChanges("Military.ArmyPersonnel", () => army.Personnel = prevPersonnel + 100, () => army.Personnel = prevPersonnel);
        var prevStance = army.Stance;
        var nextStance = prevStance == ArmyStance.Aggressive ? ArmyStance.Cautious : ArmyStance.Aggressive;
        AssertMutatedChanges("Military.ArmyStance", () => army.Stance = nextStance, () => army.Stance = prevStance);
        var prevBattleScore = war.BattleScore;
        AssertMutatedChanges("Military.WarBattleScore", () => war.BattleScore = prevBattleScore + 2.5f, () => war.BattleScore = prevBattleScore);
        var prevArmyExp = nation.ArmyExperience;
        AssertMutatedChanges("Military.ArmyExperience", () => nation.ArmyExperience = prevArmyExp + 1.5f, () => nation.ArmyExperience = prevArmyExp);
        var prevCutoff = c.Defines.SupplyCutoffDays;
        AssertMutatedChanges("Military.SupplyCutoffDays", () => c.Defines.SupplyCutoffDays = prevCutoff + 1, () => c.Defines.SupplyCutoffDays = prevCutoff);

        // 5. Society partial
        var prevPop = state.Population;
        AssertMutatedChanges("Society.StatePopulation", () => state.Population = prevPop + 1000, () => state.Population = prevPop);
        var prevRad = state.Radicalism;
        AssertMutatedChanges("Society.StateRadicalism", () => state.Radicalism = prevRad + 0.1f, () => state.Radicalism = prevRad);
        var prevStab = nation.Stability;
        AssertMutatedChanges("Society.NationStability", () => nation.Stability = prevStab + 0.05f, () => nation.Stability = prevStab);
        var prevCourse = nation.NationalCourse.Dominant;
        AssertMutatedChanges("Society.NationalCourse", () => nation.NationalCourse.Dominant = "probe_course", () => nation.NationalCourse.Dominant = prevCourse);
        var prevCoup = nation.DomesticCrisis.CoupPressure;
        AssertMutatedChanges("Society.DomesticCrisis", () => nation.DomesticCrisis.CoupPressure = prevCoup + 0.2f, () => nation.DomesticCrisis.CoupPressure = prevCoup);

        // 6. longCampaignClock toggle
        var prevGone = nation.GoneSinceDay;
        nation.GoneSinceDay = 12;
        Check(CampaignFingerprint.Of(c, longCampaignClock: true) != baseline,
            "Society/World.GoneSinceDay changes fingerprint when longCampaignClock=true");
        Check(CampaignFingerprint.Of(c, longCampaignClock: false) == baseline,
            "Society/World.GoneSinceDay is ignored when longCampaignClock=false");
        nation.GoneSinceDay = prevGone;

        // 7. Order invariance across core collections
        CheckOrder(c, baseline);

        // 8. Seed 1, same hydrated map and settings as the 2024 reference. Each control
        // changes its own switches before ticking. The pre-Atlas reference and proof are
        // under reference/archive/2026-12-18-pre-atlas.
        CheckPair(Day30(), "full 2024", Scenario2024GoldenTests.Expected.Single(v => v.Seed == 1).Day30,
            7199780621597353829UL);

        static void BeforeElections(Defines d)
        {
            d.PartyElections = false;
            d.PoliticsStrikesPlayers = false;
            d.ForeignSwayEnabled = false;
        }
        var withoutMandate = Day30(d =>
        {
            BeforeElections(d);
            d.MandateFromPopularity = false;
        });
        CheckPair(withoutMandate, "step 4, outside parties", PoliticsStepFiveTests.StepFourDay30,
            15900761731154272570UL, parties: false);
        var withMandate = Day30(BeforeElections);
        CheckPair(withMandate, "step 5, before party elections", 10719556366305110410UL, 5513452305152687755UL);
        Check(withMandate.Defines.MandateFromPopularity &&
            CampaignFingerprint.Of(withMandate, true, false) != CampaignFingerprint.Of(withoutMandate, true, false),
            "changing only MandateFromPopularity affects the world outside parties");

        CheckPair(Day30(d => d.ForeignSwayEnabled = false), "before foreign sway",
            17062409225901903999UL, 440631864895739322UL);
        CheckPair(Day30(d => { d.SwayProgrammesEnabled = false; d.SwayThresholdsEnabled = false; }),
            "before sway programmes", 1446212595062817670UL, 15290621382967195823UL);
        CheckPair(Day30(d => { d.SwayPartiesEnabled = false; d.SwayThresholdsEnabled = false; }),
            "before party sway", 6218715275517731106UL, 12763228865508541119UL);
        CheckPair(Day30(d => d.SwayThresholdsEnabled = false), "before sway thresholds",
            6488503400625407007UL, 10392610764188339638UL);
    }

    private static Campaign Day30(Action<Defines> configure = null)
    {
        var c = Scenario2024GoldenTests.MappedBootstrap(1);
        configure?.Invoke(c.Defines);
        c.IsPaused = false;
        for (var day = 1; day <= 30; day++)
        {
            c.TickDay();
            if (c.SimulationFault.Length > 0 || c.ElapsedDays != day)
                throw new Exception($"fingerprint parts: stopped on day {day}: {c.SimulationFault}");
        }
        return c;
    }

    private static void CheckOrder(Campaign c, ulong baseline)
    {
        c.Nations.Reverse();
        c.States.Reverse();
        c.Armies.Reverse();
        c.Wars.Reverse();
        Check(CampaignFingerprint.Of(c) == baseline, "fingerprint is invariant to collection ordering");

        var campaign = new Campaign(42);
        int[] ids = { int.MaxValue, -1, 0, int.MinValue, 1 };
        var rows = Enumerable.Range(0, 67)
            .Select(i => new StrategicWar { Id = ids[i % ids.Length], Ended = true, BattleScore = i })
            .ToArray();
        campaign.Wars.AddRange(rows.OrderBy(war => war.Id));
        var expected = CampaignFingerprint.Of(campaign);

        campaign.Wars.Clear();
        campaign.Wars.AddRange(rows);
        Check(CampaignFingerprint.Of(campaign) == expected, "war ids use stable signed order across the full int range");
        Check(campaign.Wars.SequenceEqual(rows), "fingerprinting leaves war history in source order");

        (campaign.Wars[0], campaign.Wars[5]) = (campaign.Wars[5], campaign.Wars[0]);
        Check(CampaignFingerprint.Of(campaign) != expected, "different scores with equal war ids retain their input order");
    }

    private static void CheckPair(Campaign c, string label, ulong expected, ulong withoutCancel, bool parties = true)
    {
        var actual = CampaignFingerprint.Of(c, true, parties);
        var prior = WithoutDoctrineCancelHash(c, parties);
        Check(actual != prior && actual == CampaignFingerprint.Of(c, true, parties),
            $"{label}: doctrine metadata changes the fingerprint and restores exactly");
        if (PrintOnly)
            Console.WriteLine($"FPVAL fingerprint parts: {label} {actual} / {prior}");
        else
            Check(actual == expected && prior == withoutCancel,
                $"{label}: with and without the three doctrine-cancel bindings ({actual} / {prior})");
    }

    // These are synthetic campaigns, not bootstraps. Only the staffing marker changes
    // between the two readings. The catalogue rollbacks are cumulative and live on a
    // disposable fixture. Restore the one global registration even on a failed check.
    internal static void CheckCatalogue(Campaign c, Action<bool, string> check,
        (ulong Current, ulong Legacy) all, (ulong Current, ulong Legacy) noCancel,
        (ulong Current, ulong Legacy) noAutonomy, (ulong Current, ulong Legacy) noSeaLift,
        (ulong Current, ulong Legacy) noLand, (ulong Current, ulong Legacy) noCrisis)
    {
        check(c.HouseholdStaffingEnabled && !ServicePool.Enabled(c), "expected fixture staffing and service settings");
        void Expect(string label, (ulong Current, ulong Legacy) reference)
        {
            var current = CampaignFingerprint.Of(c);
            ulong legacy;
            c.HouseholdStaffingEnabled = false;
            try { legacy = CampaignFingerprint.Of(c); }
            finally { c.HouseholdStaffingEnabled = true; }
            check(current == reference.Current && legacy == reference.Legacy && current == CampaignFingerprint.Of(c),
                $"{label}, current / legacy staffing ({current:X16} / {legacy:X16})");
        }
        var commands = c.Defines.FeatureCommands;
        Expect("complete catalogue", all);
        commands.Remove("AbandonDoctrineCommand");
        commands.Remove("CancelDoctrineStudyCommand");
        commands.Remove("AbandonStrategicDoctrineCommand");
        Expect("without doctrine cancellation", noCancel);
        commands.Remove("GrantRegionalAutonomyCommand");
        commands.Remove("RevokeRegionalAutonomyCommand");
        Expect("without regional autonomy", noAutonomy);
        commands.Remove("SeaLiftCommand");
        Expect("without sea lift", noSeaLift);
        c.Defines.Features.Remove("land_arrangements");
        commands.Remove("LandArrangementCommand");
        commands.Remove("MergeFleetsCommand");
        commands.Remove("SplitFleetCommand");
        c.Defines.FeatureSystems.Remove("LandArrangementSystem");
        var registered = MechanicFeatures.BuiltIns.Remove("land_arrangements");
        try
        {
            Expect("without land and fleet registrations", noLand);
            c.Defines.Features.Remove("crisis_ladder");
            commands.Remove("MediateCrisisCommand");
            commands.Remove("InterveneCrisisCommand");
            Expect("without crisis registrations", noCrisis);
        }
        finally { if (registered) MechanicFeatures.BuiltIns.Add("land_arrangements"); }
    }

    private static ulong WithoutDoctrineCancelHash(Campaign campaign, bool parties = true)
    {
        var cmds = campaign.Defines.FeatureCommands;
        var had1 = cmds.TryGetValue("AbandonDoctrineCommand", out var v1);
        var had2 = cmds.TryGetValue("CancelDoctrineStudyCommand", out var v2);
        var had3 = cmds.TryGetValue("AbandonStrategicDoctrineCommand", out var v3);
        cmds.Remove("AbandonDoctrineCommand");
        cmds.Remove("CancelDoctrineStudyCommand");
        cmds.Remove("AbandonStrategicDoctrineCommand");
        try { return CampaignFingerprint.Of(campaign, longCampaignClock: true, parties); }
        finally
        {
            if (had1) cmds["AbandonDoctrineCommand"] = v1;
            if (had2) cmds["CancelDoctrineStudyCommand"] = v2;
            if (had3) cmds["AbandonStrategicDoctrineCommand"] = v3;
        }
    }
}
