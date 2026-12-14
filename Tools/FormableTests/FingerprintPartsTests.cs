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
    /// <summary>
    /// DOF_GOLDEN_PRINT=1, as in Scenario2024GoldenTests: a failing check prints its label (which carries
    /// the value read) as an FPVAL line and the suite goes on, so one run shows every number to re-bless.
    /// </summary>
    private static readonly bool PrintOnly = Environment.GetEnvironmentVariable("DOF_GOLDEN_PRINT") == "1";

    private static void Check(bool ok, string label)
    {
        if (!ok && PrintOnly)
        {
            Console.WriteLine("FPVAL fingerprint parts (differs): " + label);
            return;
        }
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

        MapRasterCatalog.ResetCatalog();
        TerrainCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(
            WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var map, out var msg), msg);
        c.AttachProvinceTopology(map);

        var baseline = CampaignFingerprint.Of(c);
        Check(baseline != noMapBaseline, "attached province controllers alter fingerprint");
        // 27 November: AbandonDoctrineCommand, CancelDoctrineStudyCommand, and AbandonStrategicDoctrineCommand
        // joined Defines.FeatureCommands; removing only those three restores the exact prior baselines below.
        // Moved on 8 December 2026 (bug hunt, list item 6): Kosovo's politics row was filed under XKX and read as an unknown
        // country, so Kosovo opened with no government or ideology; it is KOS now (proved by reverting 20_politics.json: the old values return).
        // Merged work/bughunt-0101 batches 1-3 on 8 December 2026. Old values here: unmapped day 0 without the bindings 6196944549897098019,
        // mapped 9207163350358937043, unmapped 3274945665040818386, mapped 45990602334619442; s1Off 3302964451289992503 / 14553655953334052682,
        // s1Five 10348559004683638175 / 18077124714446462954, seed 1 day 30 529888457675872659 / 1222823905567967662. The day-0 move is Kosovo's
        // politics row (XKX renamed KOS: Kosovo now opens with a government and an ideology); day 30 adds the border-recognition price (a cheque to a
        // human seat is priced, Deals.cs / AiDealTerms.cs). With those files and the HOU ruler duplicate put back to work/cores, the old values return bit for bit.
        var noMapBefore = WithoutDoctrineCancelHash(Campaign.CreateBootstrap(42));
        // Moved on 7 December 2026 (0.10.0.5): the base scenario opens as Serbia instead of South Korea
        // (game/scenarios/2024/scenario.json), and the human seat is part of the fingerprint.
        // Moved again on 7 December 2026 (work/conflicts-2024) by the conflicts of 1 January 2024: thirteen armed
        // movements (common/movements/43_conflicts_2024.json) move the unmapped world too; the Gaza faction, Idlib
        // under its 2020 ceasefire and the frozen conflicts' tensions move the mapped one. work/cores without them
        // gives the values these replaced bit for bit (docs/CONFLICTS_2024_AUDIT_RU.md).
        // The mapped values moved once more on 8 December with the Turkish-held north of Syria under a ceasefire,
        // an associated state of Turkey rather than its client.
        // Berlin cut into two provinces of the base map (34,140; work/berlin-1986, merged 8 December 2026) moved every mapped
        // value: mapped day 0 were 10936409292885004112 / 6254468247282616409, seed 1 day 30 s1Off 3217514492171427460 /
        // 16182551455323867221, s1Five 17918603645641098620 / 6845563275393232093, without the bindings 7564504596371179796,
        // with them 2688928515768307357. With the pre-Berlin map files the old values come back (proof in the merge commit message).
        // PortAlpha 0.11.0.0 (14 December 2026): Value-Added/Services GDP, adaptive building scale, 2024 KOR taxes, Ganghwa Island (20893), nuclear warhead stocks.
        // Prior 0.10.2.2 values: noMapBefore 16358392338544047946, mappedBefore 4821883522500341442, noMapBaseline 15578630980274374763, baseline 2172464687444251871.
        Check(noMapBefore == 2076585488638888957UL, $"unmapped day-0 seed 42 without 3 doctrine-cancel bindings restores prior baseline ({noMapBefore})");
        var mappedBefore = WithoutDoctrineCancelHash(c);
        Check(mappedBefore == 17536330139961166517UL, $"mapped day-0 seed 42 without 3 doctrine-cancel bindings restores prior baseline ({mappedBefore})");
        Check(noMapBaseline == 14506536813504070092UL, $"unmapped day-0 seed 42 matches baseline ({noMapBaseline})");
        Check(baseline == 11798142742401322728UL, $"mapped day-0 seed 42 matches baseline ({baseline})");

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
        c.Nations.Reverse();
        c.States.Reverse();
        c.Armies.Reverse();
        c.Wars.Reverse();
        Check(CampaignFingerprint.Of(c) == baseline, "fingerprint is invariant to collection ordering");

        // 8. 30-day Seed 1 baseline parity (PortAlpha 0.8.8.6, post-warfare-core combat/retreat/occupation/frontline fixes, verified bit-exact across runs).
        //    Moved again the same day: the base scenario opens as Serbia, not South Korea (the seat is fingerprinted).
        //    Moved on 7 December 2026 (0.9.4.4): a peace now carries its share of the loser's debt and the memory of the
        //    land taken (PeaceTransfers). With PeaceTransfers.After disabled the old values came back bit for bit.
        //    Moved again on 7 December 2026 by two things, measured apart. First the merges into work/cores (deals,
        //    languages, RC2): work/cores on its own gives 3654188621646124964 / 17437512791421251909 against the
        //    values its own test still names (8128265241135771982 / 8140049569677816263) - that move is being
        //    investigated elsewhere and is not the front planner's. Then the fronts are redrawn at the start of a day
        //    when the map moved under them without a capture (Warfare.FrontsBehind, work/fronts-0101): with
        //    Defines.FrontsFollowTheMap = false this branch gives the work/cores values above bit for bit, so the
        //    rest of the move below is the redraw alone.
        //    Moved on 8 December 2026 (bug hunt, list item 7): a cheque to a human seat was priced at nothing (CashToBalance read the
        //    refused table as already standing), so computer countries offered Serbia 0.01 for a claim; they now pay what it is worth.
        //    Proved by reverting Deals.cs and AiDealTerms.cs: the previous values (2901309444514637469 / 5469026306452717140) came back.
        //    And on 7 December 2026 by the conflicts of 1 January 2024 (see the day-0 note above).
        //    Moved again on 7 December 2026 by step 2 of the parties design: the weekly review of
        //    GovernanceEvents rolls Escalation.Roll of the country and the day instead of drawing
        //    campaign.Random once or twice for every eligible country, so the shared stream every
        //    later system draws from no longer shifts with it. With the two old draws put back (and the
        //    rest of step 2 kept) this test gives 6041990355024039324 / 15383027920163059497 bit for bit;
        //    the other two items of the step (an ultimatum's PoliticsChangedDay, helped_us_to_power)
        //    leave SimBench --fingerprint 365 of seeds 1-5 unchanged when reverted one at a time.
        var s1 = Campaign.CreateBootstrap(1);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(
            WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var s1Map, out var s1Msg), s1Msg);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var hydrology, out _))
            s1Map.AttachHydrology(hydrology);
        s1.AttachProvinceTopology(s1Map);
        s1.IsPaused = false;
        for (var d = 0; d < 30; d++) s1.TickDay();
        // The same world with the governing mandate read as before the parties (MandateFromPopularity off).
        var s1Off = Campaign.CreateBootstrap(1);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(
            WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var s1OffMap, out var s1OffMsg), s1OffMsg);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var offHydrology, out _))
            s1OffMap.AttachHydrology(offHydrology);
        s1Off.AttachProvinceTopology(s1OffMap);
        s1Off.Defines.MandateFromPopularity = false;
        s1Off.Defines.PartyElections = false;
        s1Off.Defines.PoliticsStrikesPlayers = false;
        s1Off.Defines.ForeignSwayEnabled = false;
        s1Off.IsPaused = false;
        for (var d = 0; d < 30; d++) s1Off.TickDay();
        // The same world as step 5 left it: elections from parties off, the player's country (Serbia)
        // spared the computer's politics as before step 6.
        var s1Five = Campaign.CreateBootstrap(1);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(
            WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var s1FiveMap, out var s1FiveMsg), s1FiveMsg);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var fiveHydrology, out _))
            s1FiveMap.AttachHydrology(fiveHydrology);
        s1Five.AttachProvinceTopology(s1FiveMap);
        s1Five.Defines.PartyElections = false;
        s1Five.Defines.PoliticsStrikesPlayers = false;
        s1Five.Defines.ForeignSwayEnabled = false;
        s1Five.IsPaused = false;
        for (var d = 0; d < 30; d++) s1Five.TickDay();
        // The same world as step 8 left it: no foreign sway (step 9 of the influence design).
        var s1NoSway = Campaign.CreateBootstrap(1);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(
            WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var s1NoSwayMap, out var s1NoSwayMsg), s1NoSwayMsg);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var noSwayHydrology, out _))
            s1NoSwayMap.AttachHydrology(noSwayHydrology);
        s1NoSway.AttachProvinceTopology(s1NoSwayMap);
        s1NoSway.Defines.ForeignSwayEnabled = false;
        s1NoSway.IsPaused = false;
        for (var d = 0; d < 30; d++) s1NoSway.TickDay();
        // The same world as step 9 left it: foreign sway without programmes (step 10 of the influence design).
        var s1NoProgrammes = Campaign.CreateBootstrap(1);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(
            WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var s1NoProgrammesMap, out var s1NoProgrammesMsg), s1NoProgrammesMsg);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var noProgrammesHydrology, out _))
            s1NoProgrammesMap.AttachHydrology(noProgrammesHydrology);
        s1NoProgrammes.AttachProvinceTopology(s1NoProgrammesMap);
        s1NoProgrammes.Defines.SwayProgrammesEnabled = false;
        s1NoProgrammes.Defines.SwayThresholdsEnabled = false;
        s1NoProgrammes.IsPaused = false;
        for (var d = 0; d < 30; d++) s1NoProgrammes.TickDay();
        // The same world as step 10 left it: programmes without the seam with the parties (step 11 of the influence design).
        var s1NoSeam = Campaign.CreateBootstrap(1);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(
            WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var s1NoSeamMap, out var s1NoSeamMsg), s1NoSeamMsg);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var noSeamHydrology, out _))
            s1NoSeamMap.AttachHydrology(noSeamHydrology);
        s1NoSeam.AttachProvinceTopology(s1NoSeamMap);
        s1NoSeam.Defines.SwayPartiesEnabled = false;
        s1NoSeam.Defines.SwayThresholdsEnabled = false;
        s1NoSeam.IsPaused = false;
        for (var d = 0; d < 30; d++) s1NoSeam.TickDay();
        // The same world as step 11 left it: the seam without what the thresholds do (step 12 of the influence design).
        var s1NoThresholds = Campaign.CreateBootstrap(1);
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        Check(MapRasterCatalog.TryBuildProvinceTopology(
            WorldMapSource.States, WorldMapSource.Control,
            WorldMapSource.Width, WorldMapSource.Height, out var s1NoThresholdsMap, out var s1NoThresholdsMsg), s1NoThresholdsMsg);
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var noThresholdsHydrology, out _))
            s1NoThresholdsMap.AttachHydrology(noThresholdsHydrology);
        s1NoThresholds.AttachProvinceTopology(s1NoThresholdsMap);
        s1NoThresholds.Defines.SwayThresholdsEnabled = false;
        s1NoThresholds.IsPaused = false;
        for (var d = 0; d < 30; d++) s1NoThresholds.TickDay();
        //    Moved again on 7 December 2026 by step 4 of the parties design: the fingerprint takes in the
        //    popularity of ideologies (Campaign.PartyIdeologyOrder and each country's kept shares,
        //    CampaignFingerprint.MixNationParties). Nothing else moved: without the popularity this test
        //    gives the step-3 values 6482109321895862427 / 2714336462383325198 bit for bit, because no
        //    other system reads it yet (SimBench --fingerprint 365, seeds 1-5, says the same at every 30 days).
        //    Moved again on 8 December 2026 by step 5 of the parties design, two things measured apart.
        //    First the fingerprint takes in each country's parties (CampaignFingerprint.MixNationParties
        //    after the popularity: ids, names, standing, support, momentum, organisation and cohesion to
        //    0.001). Then the governing mandate reads the kept popularity (MandateFromPopularity, I.3.1),
        //    which moves the regions' radicalism and the world with it. With the switch off and the
        //    popularity and parties left out, seed 1 day 30 is the step-3/4 world bit for bit (below).
        //    The first step-5 build claimed that nothing else moved; that held at day 30 only: its party
        //    lines pushed older lines out of the 2,048-line chronicle, from which the movements counted
        //    their crackdowns, and the world parted from step 4 at day 90. The movements now count their
        //    own crackdowns (MovementState.CrackdownDays), and PoliticsStepFiveTests --parties-world-only
        //    holds the world outside the parties the same with and without party life for 150 days, and
        //    equal to step 4 at days 30-90 with the switch off (from day 120 the full year of crackdowns
        //    the clipped chronicle had let go of counts again).
        //    The step-5 review (8 December 2026) moved the baselines from 8780261774401414445 /
        //    4291390978743023364 to the values below, by two causes and nothing else: the calibrated
        //    parties (PartyTemperature, OrganisationWeight, incumbency, SeedParties 5 and the seeded
        //    cohesion; 80_parties.json) change only the party numbers in the mix, and the switch
        //    MandateFromPopularity, on by default, moves the world. Proof: with the switch off and the
        //    parties left out the step-3 values come back bit for bit (the first check), and with it on
        //    the world outside the parties is no longer the step-3 world (the second).
        //    Moved again on 8 December 2026 by step 6 of the parties design (elections from parties), by
        //    two switches and nothing else. Elections from parties (Defines.PartyElections) seat every
        //    multi-party country from its support on its first review and put a coalition round its ruling
        //    party; the chamber reads the seats (ParliamentaryPolitics) and the fingerprint mixes them
        //    (CampaignFingerprint.MixNationParties, "party_seats"). The same politics for the player's
        //    country (Defines.PoliticsStrikesPlayers, on by default) lets GovernanceEvents and a successor's
        //    drift reach Serbia, the seat of this world. Proof: with both switches off this test gives the
        //    step-5 values 8580423870838423300 / 13597406334046197089 bit for bit (s1Five below), and with
        //    the mandate off too the step-3 values (s1Off). The step-6 values: 8880382549695960005 /
        //    12841277968399112140 (PartnerIncumbencyShare 0.25 included).
        //    The step-6 review (8 December 2026) moved them to the values below by the same two switches
        //    and nothing else: the reach of a coalition 0.2 and the elected fatigue (0.01 · years² up to
        //    0.7, 80_parties.json), the chamber's caucus taken from where its doves sit, and the
        //    government voted out neither mended nor seeking partners while its hand-over is pending.
        //    With both switches off the step-5 values still come back bit for bit (s1Five).
        var s1Day30 = CampaignFingerprint.Of(s1);
        var s1Day30Before = WithoutDoctrineCancelHash(s1);
        // Moved on 7 December 2026 by the outlet rule (ProductionOutlet: national stocks, plants held at
        // their rating for export). With "OutletEnabled": false in common/defines/04_country.json both
        // day-30 values return exactly to the conflicts-of-2024 values 15396604004160027987 and
        // 13602217931798198990 (checked at the merge on 8 December 2026; before those conflicts the outlet
        // rule's own proof returned them to 6041990355024039324 and 15383027920163059497).
        // Merged into work/cores on 8 December 2026 with the outlet rule and the conflicts of 2024: every
        // value below was read again on the merged world (FPVAL). The parties' own proofs above hold in it:
        // the switches give the merged step-3 world (s1Off: 3217514492171427460 / 16182551455323867221) and
        // the merged step-5 world (s1Five: 17918603645641098620 / 6845563275393232093). Before the merge the
        // same values were 6482109321895862427 / 2714336462383325198, 8580423870838423300 /
        // 13597406334046197089 and, for the full world, 4116788509406441406 / 2857547260915218531.
        // PortAlpha 0.11.0.0 (14 December 2026): re-blessed after Value-Added/Services GDP, building scale, KOR taxes, Ganghwa Island, nuclear warheads, and JoinWar WarRevision sync.
        Check(WithoutDoctrineCancelHash(s1Off, parties: false) == 15828449237283593109UL &&
              CampaignFingerprint.Of(s1Off, longCampaignClock: true, parties: false) == 5427282953551726980UL,
            $"seed 1 day 30 with the mandate read as before, without elections from parties and without the popularity of ideologies restores the step-3 baselines exactly ({WithoutDoctrineCancelHash(s1Off, parties: false)} / {CampaignFingerprint.Of(s1Off, longCampaignClock: true, parties: false)})");
        Check(CampaignFingerprint.Of(s1, longCampaignClock: true, parties: false) != 5427282953551726980UL,
            "with MandateFromPopularity on, the world outside the parties moves (the cause of the step-5 baseline)");
        Check(CampaignFingerprint.Of(s1Five) == 17123275134696841018UL && WithoutDoctrineCancelHash(s1Five) == 8993010219618964615UL,
            $"seed 1 day 30 without elections from parties and with the player's politics spared restores the step-5 baselines exactly ({CampaignFingerprint.Of(s1Five)} / {WithoutDoctrineCancelHash(s1Five)})");
        // Merged into work/cores on 8 December 2026 (eb218548 of work/influence-0103 into the world with the scale
        // wave, eras E0-R1, Berlin, the 1854/1619 data): every value of this chain was read again on the merged world.
        // The first proof holds exactly: with ForeignSwayEnabled false the merged world gives the pre-merge values
        // 11252956574531188775 / 721445433103878362. The chain moved because the world under it moved:
        // step-9 6371780695636100241 / 1102110041187080692 (was 14428214732943893347 / 3893216703140192250 on the branch),
        // step-10 9084769383446072386 / 9209760609774939463 (was 13655618110515678287 / 17276233856359077418),
        // step-11 646271301358556852 / 3186997850833069449 (was 9071570803258426946 / 12604606913112316455),
        // the full world 12430191692511361224 / 9309849019984112901 (was 6024404283920315441 / 14774262215280604396 on the branch).
        Check(CampaignFingerprint.Of(s1NoSway) == 11807792064480282291UL && WithoutDoctrineCancelHash(s1NoSway) == 15329822365671396002UL,
            $"seed 1 day 30 without foreign sway restores the step-8 baselines exactly ({CampaignFingerprint.Of(s1NoSway)} / {WithoutDoctrineCancelHash(s1NoSway)})");
        // Moved on 8 December 2026 by step 9 of the influence design (foreign sway, work/influence-0103),
        // by one switch and nothing else. Every country keeps the stakes of foreign powers with their
        // passive base, filled on the first day (CampaignFingerprint.MixNationSway, "sway_version"), and
        // the pair's term of opinion enters the batch settle and Explain (ForeignSway.OpinionTerm; the
        // relation mixes it as "sway_opinion"), which moves the opinions and the world with them. Proof:
        // with Defines.ForeignSwayEnabled false this test gives the step-8 values 2688928515768307357 /
        // 7564504596371179796 bit for bit (s1NoSway above); s1Off and s1Five turn it off too, so their
        // older proofs hold unchanged. The values below were read on this branch (FPVAL).
        Check(CampaignFingerprint.Of(s1NoProgrammes) == 7229576221277917247UL && WithoutDoctrineCancelHash(s1NoProgrammes) == 243410404230992658UL,
            $"seed 1 day 30 without the programmes of foreign sway restores the step-9 baselines exactly ({CampaignFingerprint.Of(s1NoProgrammes)} / {WithoutDoctrineCancelHash(s1NoProgrammes)})");
        // Moved on 8 December 2026 by step 10 of the influence design (the programmes of foreign sway,
        // work/influence-0103), by one switch and nothing else. The computer starts programmes once a
        // month on its own day through SwayCommand and pays for them each week (treasury, political
        // credit, the investment's half in the target's treasury), they grow the stakes and take from
        // the others' (CampaignFingerprint.MixNationSway, "sway_programmes"), presence lifts the
        // target's image of the power and advisers its army's experience, and with no place left the
        // computer runs public campaigns, which now give their sponsor a stake. Proof: with
        // Defines.SwayProgrammesEnabled false this test gives the step-9 values 14428214732943893347 /
        // 3893216703140192250 bit for bit (s1NoProgrammes above). The values below were read on this
        // branch (FPVAL), again after the computer's weights for the kinds were set to the kinds' band
        // (presence 0.75, investment 0.85, the irredentist's taste for presence 1.85): the switch's proof
        // is the same.
        Check(CampaignFingerprint.Of(s1NoSeam) == 14277791700600404142UL && WithoutDoctrineCancelHash(s1NoSeam) == 1948593030360288991UL,
            $"seed 1 day 30 without the seam of foreign sway with the parties restores the step-10 baselines exactly ({CampaignFingerprint.Of(s1NoSeam)} / {WithoutDoctrineCancelHash(s1NoSeam)})");
        // Moved on 8 December 2026 by step 11 of the influence design (the seam of foreign sway with the
        // parties, work/influence-0103), by one switch and nothing else. Every programme is found out with
        // its weekly chance (a die of the pair, the day and the kind: the stake cut, a reason remembered,
        // a public line, half a year of backlash, mixed as "sway_backlash"), culture and media pull the
        // target's ideologies through the parties' review, the computer backs parties (support of a party,
        // covert funding) with the countries of its networks among its candidates, and a backed party's
        // attraction, organisation and share from abroad move ("party_foreign"). Proof: with
        // Defines.SwayPartiesEnabled false this test gives the step-10 values 13655618110515678287 /
        // 17276233856359077418 bit for bit (s1NoSeam above). The values below were read on this branch (FPVAL).
        Check(CampaignFingerprint.Of(s1NoThresholds) == 12744746972161632244UL && WithoutDoctrineCancelHash(s1NoThresholds) == 15915753539546025077UL,
            $"seed 1 day 30 without what the thresholds of foreign sway do restores the step-11 baselines exactly ({CampaignFingerprint.Of(s1NoThresholds)} / {WithoutDoctrineCancelHash(s1NoThresholds)})");
        // Moved on 8 December 2026 by step 12 of the influence design (what the thresholds of foreign sway do,
        // work/influence-0103), by one switch and nothing else. Inside 30 days: the investment's half paid into
        // a treasury is now a debt, repaid a share a week and read with the arms leverage (advisers, a leased
        // base) on the month's passive review, which raises the stake's level (mixed as "sway_thresholds");
        // subjects' wish to be free, the price of war ("sway_weight", "sphere"), the willingness to ally and the
        // political branch of submission read the stakes; the officers read a backed party. Proof: with
        // Defines.SwayThresholdsEnabled false this test gives the step-11 values 9071570803258426946 /
        // 12604606913112316455 bit for bit (s1NoThresholds above); the older proofs turn it off too (s1NoSeam,
        // s1NoProgrammes). The values below were read on this branch (FPVAL).
        Check(s1Day30Before == 16123424317398135599UL, $"seed 1 day 30 without 3 doctrine-cancel bindings restores exact prior baseline ({s1Day30Before})");
        Check(s1Day30 == 4616977844476413906UL, $"seed 1 day 30 matches current baseline ({s1Day30})");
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
