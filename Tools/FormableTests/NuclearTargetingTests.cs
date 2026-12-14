using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

/// <summary>
/// Verifies PortAlpha 0.11.0.0 tactical &amp; strategic nuclear targeting overhaul:
/// - Backward-compatible NuclearPostureCommand (TargetId legacy vs TargetStateMapIndex/TargetArmyId/TargetProvinceId)
/// - Separate tactical (10d) &amp; strategic (25d) warhead stockpiles, cooldowns &amp; ReadinessOf
/// - Civil-war faction &amp; arbitrary foreign region/army targeting
/// - Peacetime preemptive strike requiring AllowPreemptiveWar, auto-declaring war, DEFCON 1, notoriety &amp; LoW retaliation
/// - Regional SAM/ABM interception mitigation logged in chronicle &amp; SaveSystem / CampaignFingerprint parity.
/// </summary>
static class NuclearTargetingTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("nuclear targeting: " + label);
        Console.WriteLine("PASS nuclear targeting: " + label);
    }

    static void SetDay(Campaign c, int day) =>
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, (long)day * 24);

    static (Campaign C, Nation Us, Nation Ru, Nation NonNuc, Nation CivilRebel, ScenarioState UsState, ScenarioState RuCap, ScenarioState RuSec, ScenarioState NonNucState, ScenarioState RebelState)
        BuildWorld(int seed = 77001)
    {
        var c = Campaign.CreateBootstrap(seed);
        c.Defines.AiNuclearPosture = false;
        c.Defines.NuclearIncidentChance = 0f;
        c.Wars.Clear();
        c.Armies.Clear();
        c.SupportFormations.Clear();
        c.SupportByNation.Clear();
        c.MarkWarsChanged();
        foreach (var r in c.Relations.Values)
        {
            r.Stance = DiplomaticStance.Neutral;
            r.NonAggressionPact = false;
            r.TruceUntil = 0;
            r.TensionStage = (int)TensionStage.Calm;
            r.CrisisOpenedDay = -1;
        }
        c.NoteAllianceChange();

        var us = c.NationByTag("USA")!;
        var ru = c.NationByTag("RUS")!;
        var nonNuc = c.NationByTag("BLR") ?? c.Nations.First(n => Deterrence.TierOf(c, n) == 0 && n.Population > 5_000_000 && !InternationalOrganizations.HasDefencePartner(c, us.Id, n.Id));
        us.IsHuman = true;
        ru.IsHuman = false;
        nonNuc.IsHuman = false;
        us.NuclearPosture = 1;
        ru.NuclearPosture = 2;
        us.PoliticalPoints = 500f;
        ru.PoliticalPoints = 500f;
        us.CapitalProvinceId = 1;
        ru.CapitalProvinceId = 2;

        // Add a civil-war rebel nation opposing USA to verify civil-war targeting.
        var rebel = c.AddNation(new Nation
        {
            Id = 99901, MapIndex = 9901, Tag = "RBL", Name = "Rebel Front",
            Population = 2_500_000, Gdp = 25f, OutputScale = 1f, Treasury = 5f, Stability = 0.6f, WarSupport = 0.8f
        });
        rebel.CapitalProvinceId = 5;

        var usState = c.StatesOf(us).First();
        var ruStates = c.StatesOf(ru);
        var ruCap = ruStates[0];
        var ruSec = ruStates.Length > 1 ? ruStates[1] : new ScenarioState
        {
            Id = "ru_sec_test", Name = "Siberian Works", MapIndex = 9902, NationId = "RUS",
            NationMapIndex = ru.MapIndex, Population = 3_000_000
        };
        if (ruStates.Length <= 1) { c.States.Add(ruSec); c.InvalidateStateIndex(); }

        var nonNucState = c.StatesOf(nonNuc).First();
        var rebelState = new ScenarioState
        {
            Id = "rbl_state_test", Name = "Rebel Basin", MapIndex = 9903, NationId = "RBL",
            NationMapIndex = rebel.MapIndex, Population = 2_500_000
        };
        c.States.Add(rebelState);
        c.InvalidateStateIndex();

        // 8x2 deterministic province grid:
        // prov 1: usState, prov 2: ruCap, prov 3: ruSec, prov 4: nonNucState, prov 5: rebelState
        var provToState = new ushort[16];
        var provToNation = new ushort[16];
        for (var i = 0; i < 16; i++)
        {
            var slot = i switch
            {
                0 => (usState.MapIndex, us.MapIndex),
                1 => (ruCap.MapIndex, ru.MapIndex),
                2 => (ruSec.MapIndex, ru.MapIndex),
                3 => (nonNucState.MapIndex, nonNuc.MapIndex),
                4 => (rebelState.MapIndex, rebel.MapIndex),
                _ => (usState.MapIndex, us.MapIndex)
            };
            provToState[i] = (ushort)slot.Item1;
            provToNation[i] = (ushort)slot.Item2;
        }
        c.AttachProvinceTopology(ProvinceTopology.Build(provToState, provToNation, 4, 4, _ => false));
        int FirstProv(int stateMap)
        {
            for (var p = 1; p <= c.ProvinceMap!.ProvinceCount; p++)
                if (c.ProvinceMap.ProvinceToState[p] == stateMap && !c.ProvinceMap.IsWater(p)) return p;
            return 1;
        }
        us.CapitalProvinceId = FirstProv(usState.MapIndex);
        ru.CapitalProvinceId = FirstProv(ruCap.MapIndex);
        nonNuc.CapitalProvinceId = FirstProv(nonNucState.MapIndex);
        rebel.CapitalProvinceId = FirstProv(rebelState.MapIndex);
        return (c, us, ru, nonNuc, rebel, usState, ruCap, ruSec, nonNucState, rebelState);
    }

    static int ProvOf(Campaign c, ScenarioState s)
    {
        for (var p = 1; p <= c.ProvinceMap!.ProvinceCount; p++)
            if (c.ProvinceMap.ProvinceToState[p] == s.MapIndex && !c.ProvinceMap.IsWater(p)) return p;
        return 1;
    }

    [TestSuite("--nuclear-targeting-only", Order = 2926, IncludeInDefaultRun = true,
        Description = "Arbitrary nuclear region/army targeting, separate tactical/strategic stocks & cooldowns, preemptive strikes, LoW & SAM interception.")]
    public static void Run()
    {
        BackwardCompatLegacyAndTargetSelection();
        SeparateTacticalAndStrategicCooldownsAndStockpiles();
        CivilWarAndArbitraryRegionOrArmyTargeting();
        PeacetimePreemptiveStrikeWithUmbrellaAndLaunchOnWarning();
        RegionalSamAbmInterceptionAndChronicle();
        SaveRoundtripAndFingerprintParity();
    }

    static void BackwardCompatLegacyAndTargetSelection()
    {
        var (c, us, ru, _, _, usState, ruCap, _, _, _) = BuildWorld(77010);
        SetDay(c, 50);
        c.Wars.Add(new StrategicWar { Id = 1, AttackerId = us.Id, DefenderId = ru.Id, StartedDay = 40 });
        c.MarkWarsChanged();

        var ruArmy = new Army
        {
            Id = 501, Name = "Red Guard", NationId = ru.Id, ProvinceId = ProvOf(c, ruCap),
            Divisions = 5f, Personnel = 50_000, Strength = 1f, Organisation = 1f
        };
        c.Armies.Add(ruArmy);

        // Stale explicit TargetId must never fall back to another target.
        var staleCmd = new NuclearPostureCommand { IssuerId = us.Id, Action = "strike", TargetId = 987654 };
        staleCmd.Apply(c);
        Check(!staleCmd.Changed && ruArmy.Personnel == 50_000, "stale explicit TargetId safely refused without fallback");

        // Legacy automatic selection (TargetId = -1) still strikes wartime army cleanly.
        var legacyCmd = new NuclearPostureCommand { IssuerId = us.Id, Action = "strike", TargetId = -1 };
        legacyCmd.Apply(c);
        Check(legacyCmd.Changed && ruArmy.Personnel < 50_000,
            $"legacy TargetId=-1 command strikes wartime army ({ruArmy.Personnel}/50000 left)");
    }

    static void SeparateTacticalAndStrategicCooldownsAndStockpiles()
    {
        var (c, us, ru, _, _, _, ruCap, ruSec, _, _) = BuildWorld(77011);
        SetDay(c, 100);
        c.Wars.Add(new StrategicWar { Id = 2, AttackerId = us.Id, DefenderId = ru.Id, StartedDay = 90 });
        c.MarkWarsChanged();
        ru.IsHuman = true; // disable auto-retaliation for clean cooldown isolation
        c.Armies.Add(new Army
        {
            Id = 601, Name = "1st Tank", NationId = ru.Id, ProvinceId = ProvOf(c, ruSec),
            Divisions = 4f, Personnel = 40_000, Strength = 1f, Organisation = 1f
        });

        var beforeRead = NuclearPosture.ReadinessOf(c, us);
        Check(beforeRead.Tactical > 1 && beforeRead.Strategic > 1 && beforeRead.TacticalCooldownLeft == 0 && beforeRead.StrategicCooldownLeft == 0,
            $"initial nuclear readiness populated ({beforeRead.Tactical} tactical / {beforeRead.Strategic} strategic)");

        // Tactical strike consumes 1 tactical warhead and blocks ONLY tactical for 10d, leaving strategic ready immediately!
        var tactCmd = new NuclearPostureCommand { IssuerId = us.Id, Action = "strike", TargetArmyId = 601 };
        tactCmd.Apply(c);
        Check(tactCmd.Changed, "tactical army strike accepted");
        var afterTact = NuclearPosture.ReadinessOf(c, us);
        Check(afterTact.Tactical == beforeRead.Tactical - 1 && afterTact.Strategic == beforeRead.Strategic,
            "tactical strike decrements only tactical stockpile");
        Check(afterTact.TacticalCooldownLeft == c.Defines.NuclearTacticalStrikeCooldownDays && afterTact.StrategicCooldownLeft == 0,
            $"separate tactical cooldown active ({afterTact.TacticalCooldownLeft}d), strategic cooldown unaffected ({afterTact.StrategicCooldownLeft}d)");
        Check(NuclearPosture.RefusalForTarget(c, us, "strike", targetArmyId: 601).Length > 0,
            "second tactical strike within 10d refused cleanly");
        Check(NuclearPosture.RefusalForTarget(c, us, "devastate", targetStateMapIndex: ruSec.MapIndex).Length == 0,
            "strategic strike still eligible immediately after tactical launch");

        // Launch strategic strike on specific non-capital region ruSec
        var popBefore = ruSec.Population;
        var stratCmd = new NuclearPostureCommand { IssuerId = us.Id, Action = "devastate", TargetStateMapIndex = ruSec.MapIndex };
        stratCmd.Apply(c);
        Check(stratCmd.Changed && ruSec.Population < popBefore && ruSec.WarDamage > 0f,
            $"strategic devastate hit chosen non-capital region ({ruSec.Name}: {popBefore:N0} -> {ruSec.Population:N0})");
        var afterStrat = NuclearPosture.ReadinessOf(c, us);
        Check(afterStrat.Strategic == beforeRead.Strategic - 1 &&
              afterStrat.StrategicCooldownLeft == c.Defines.NuclearStrategicStrikeCooldownDays,
            $"strategic strike sets separate strategic cooldown ({afterStrat.StrategicCooldownLeft}d)");

        // Advance past tactical cooldown (10d) while strategic cooldown (25d) still blocks strategic!
        SetDay(c, 111);
        var midRead = NuclearPosture.ReadinessOf(c, us);
        Check(midRead.TacticalCooldownLeft == 0 && midRead.StrategicCooldownLeft > 0,
            $"after 11 days tactical ready (0d left) while strategic still cooling ({midRead.StrategicCooldownLeft}d left)");
    }

    static void CivilWarAndArbitraryRegionOrArmyTargeting()
    {
        var (c, us, _, _, rebel, _, _, _, _, rebelState) = BuildWorld(77012);
        SetDay(c, 50);

        // Civil war between USA and RBL (WithoutNuclearUse == true on legacy wars, now explicitly permitted!)
        c.Wars.Add(new StrategicWar
        {
            Id = 3, AttackerId = rebel.Id, DefenderId = us.Id,
            StartedDay = 45, CivilConflict = true
        });
        c.MarkWarsChanged();

        var rebelArmy = new Army
        {
            Id = 701, Name = "Rebel Corps", NationId = rebel.Id, ProvinceId = ProvOf(c, rebelState),
            Divisions = 3f, Personnel = 30_000, Strength = 1f, Organisation = 1f
        };
        c.Armies.Add(rebelArmy);

        var targets = NuclearPosture.Targets(c, us);
        var eligibleArmies = NuclearPosture.EligibleArmies(c, us, includePeacetime: false);
        var eligibleRegions = NuclearPosture.EligibleRegions(c, us, includePeacetime: false);
        Check(targets.Any(t => t.Id == rebel.Id), "NuclearPosture.Targets includes civil-war opposing faction");
        Check(eligibleArmies.Any(a => a.Id == 701), "EligibleArmies includes civil-war army");
        Check(eligibleRegions.Any(s => s.MapIndex == rebelState.MapIndex), "EligibleRegions includes civil-war territory");

        var cmd = new NuclearPostureCommand { IssuerId = us.Id, Action = "strike", TargetArmyId = 701 };
        cmd.Apply(c);
        Check(cmd.Changed && rebelArmy.Personnel < 30_000,
            $"tactical strike against civil-war faction army executed ({rebelArmy.Personnel}/30000 remaining)");
    }

    static void PeacetimePreemptiveStrikeWithUmbrellaAndLaunchOnWarning()
    {
        var (c, us, ru, nonNuc, _, usState, ruCap, _, nonNucState, _) = BuildWorld(77013);
        SetDay(c, 80);

        // Peace: USA attacks BLR (non-nuclear), while RUS holds an active Nuclear Umbrella (Allied + DEFCON 2)!
        CampaignDiplomacy.Get(c, ru.Id, nonNuc.Id).Stance = DiplomaticStance.Allied;
        CampaignDiplomacy.Get(c, nonNuc.Id, ru.Id).Stance = DiplomaticStance.Allied;
        ru.NuclearPosture = 2; // alarmed umbrella patron
        c.DefconLevel = 4;

        c.Armies.Add(new Army { Id = 801, NationId = us.Id, ProvinceId = ProvOf(c, usState), Divisions = 4f, Personnel = 40_000, Strength = 1f, Organisation = 1f });
        c.Armies.Add(new Army { Id = 802, NationId = ru.Id, ProvinceId = ProvOf(c, ruCap), Divisions = 4f, Personnel = 40_000, Strength = 1f, Organisation = 1f });
        c.Armies.Add(new Army { Id = 803, NationId = nonNuc.Id, ProvinceId = ProvOf(c, nonNucState), Divisions = 3f, Personnel = 30_000, Strength = 1f, Organisation = 1f });

        // Without AllowPreemptiveWar, peacetime strike MUST be refused.
        var refusalNoConfirm = NuclearPosture.RefusalForTarget(
            c, us, "devastate", targetStateMapIndex: nonNucState.MapIndex, allowPreemptiveWar: false);
        Check(refusalNoConfirm.Length > 0,
            $"peacetime strategic strike without AllowPreemptiveWar refused: '{refusalNoConfirm}'");

        // Read-only peacetime EligibleRegions lists foreign peacetime regions when requested.
        var peacetimeRegions = NuclearPosture.EligibleRegions(c, us, includePeacetime: true);
        Check(peacetimeRegions.Any(s => s.MapIndex == nonNucState.MapIndex),
            "EligibleRegions(includePeacetime: true) discovers peacetime foreign targets");

        var notorietyBefore = us.Notoriety;
        var usForcesBefore = c.Armies.First(a => a.Id == 801).Personnel;
        var preemptCmd = new NuclearPostureCommand
        {
            IssuerId = us.Id,
            Action = "devastate",
            TargetStateMapIndex = nonNucState.MapIndex,
            AllowPreemptiveWar = true
        };
        preemptCmd.Apply(c);
        var preemptRefusal = preemptCmd.Changed
            ? ""
            : NuclearPosture.RefusalForTarget(c, us, "devastate", targetStateMapIndex: nonNucState.MapIndex, allowPreemptiveWar: true);
        Check(preemptCmd.Changed, "confirmed preemptive peacetime first strike executed (" + preemptRefusal + ")");
        Check(Warfare.OpenWars(c).Any(w => !w.Ended && w.Opposes(us.Id, nonNuc.Id)),
            "preemptive strike automatically declared war on victim before detonation");
        Check(c.DefconLevel == 1 && c.DefconPeakLevel == 1,
            "preemptive first strike drives global crisis immediately to DEFCON 1");
        Check(us.Notoriety >= notorietyBefore + c.Defines.NuclearFirstUseNotoriety + c.Defines.NuclearDevastationNotoriety + c.Defines.NuclearPreemptiveNotoriety - 0.1f,
            $"preemptive devastate levies full FirstUse + Devastation + Preemptive notoriety ({notorietyBefore:F0} -> {us.Notoriety:F0})");
        Check(Warfare.OpenWars(c).Any(w => !w.Ended && w.Opposes(us.Id, ru.Id)) && ru.NuclearPosture == 1,
            "nuclear umbrella protector enters war and escalates to DEFCON 1");
        Check(ru.NuclearStrikesLaunched >= 1 && c.Armies.First(a => a.Id == 801).Personnel < usForcesBefore,
            $"umbrella Launch-on-Warning retaliation fired immediately against aggressor ({usForcesBefore} -> {c.Armies.First(a => a.Id == 801).Personnel})");
    }

    static void RegionalSamAbmInterceptionAndChronicle()
    {
        float RunDamageTest(bool withSam, out int interceptions, out ulong fp, out bool hasInterceptChronicle)
        {
            var (c, us, ru, _, _, _, ruCap, _, _, _) = BuildWorld(77014);
            SetDay(c, 60);
            ru.IsHuman = true; // isolate incoming damage measurement from LoW return strike
            c.Wars.Add(new StrategicWar { Id = 4, AttackerId = us.Id, DefenderId = ru.Id, StartedDay = 50 });
            c.MarkWarsChanged();
            if (withSam)
            {
                var samType = SupportTypeCatalog.All.First(t => t.Kind == SupportKind.AirDefence && t.AirDefence > 0f);
                var list = new List<SupportFormation>();
                var ruCapProv = ProvOf(c, ruCap);
                for (var idx = 0; idx < 4; idx++)
                {
                    var sam = new SupportFormation
                    {
                        Id = 900 + idx, NationId = ru.Id, TypeId = samType.Id,
                        ProvinceId = ruCapProv, BaseProvinceId = ruCapProv, StateMapIndex = ruCap.MapIndex, Strength = 1f, Experience = 0.5f
                    };
                    c.SupportFormations.Add(sam);
                    list.Add(sam);
                }
                c.SupportByNation[ru.Id] = list;
            }
            var popBefore = ruCap.Population;
            new NuclearPostureCommand { IssuerId = us.Id, Action = "devastate", TargetStateMapIndex = ruCap.MapIndex }.Apply(c);
            interceptions = ru.NuclearInterceptions;
            hasInterceptChronicle = c.Chronicle.Entries.Any(e => e.Kind == "nuclear_intercepted" && e.ActorId == ru.Id);
            fp = CampaignFingerprint.Of(c);
            return popBefore - ruCap.Population;
        }

        var unshieldedLoss = RunDamageTest(false, out var int0, out var fpNoSam, out var chron0);
        var shieldedLoss = RunDamageTest(true, out var int1, out var fpSam, out var chron1);
        Check(int0 == 0 && !chron0 && int1 >= 1 && chron1,
            $"SAM/ABM network logs nuclear interception in nation & Chronicle (interceptions: {int0} -> {int1})");
        Check(shieldedLoss < unshieldedLoss * 0.85f,
            $"SAM/ABM screen mitigates nuclear devastation damage ({unshieldedLoss:N0} -> {shieldedLoss:N0})");
        Check(fpNoSam != fpSam, "SAM interception counter & damage delta differentiate CampaignFingerprint");
    }

    static void SaveRoundtripAndFingerprintParity()
    {
        var (c, us, ru, _, _, _, ruCap, _, _, _) = BuildWorld(77015);
        SetDay(c, 70);
        ru.IsHuman = true;
        c.Wars.Add(new StrategicWar { Id = 5, AttackerId = us.Id, DefenderId = ru.Id, StartedDay = 60 });
        c.MarkWarsChanged();
        var samType = SupportTypeCatalog.All.First(t => t.Kind == SupportKind.AirDefence && t.AirDefence > 0f);
        var ruCapProv = ProvOf(c, ruCap);
        var sam = new SupportFormation
        {
            Id = 950, NationId = ru.Id, TypeId = samType.Id,
            ProvinceId = ruCapProv, BaseProvinceId = ruCapProv, StateMapIndex = ruCap.MapIndex, Strength = 1f
        };
        c.SupportFormations.Add(sam);
        c.SupportByNation[ru.Id] = new List<SupportFormation> { sam };

        new NuclearPostureCommand { IssuerId = us.Id, Action = "devastate", TargetStateMapIndex = ruCap.MapIndex }.Apply(c);
        var fpBefore = CampaignFingerprint.Of(c);
        var tactBefore = us.TacticalWarheads;
        var stratBefore = us.StrategicWarheads;
        var lastStratBefore = us.LastStrategicStrikeDay;
        var launchedBefore = us.NuclearStrikesLaunched;
        var intBefore = ru.NuclearInterceptions;

        var tempDir = Path.Combine(Path.GetTempPath(), "dof-nuke-target-" + Guid.NewGuid().ToString("N"));
        try
        {
            SaveSystem.Save(tempDir, "nuke_target", c, "tests");
            var disk = SaveSystem.Load(tempDir, "nuke_target", "tests");
            Check(disk.Success, "save & load succeeded cleanly");
            var loaded = disk.Campaign!;
            loaded.AttachProvinceTopology(c.ProvinceMap!.CloneForOverrides());
            var loadedUs = loaded.NationByTag("USA")!;
            var loadedRu = loaded.NationByTag("RUS")!;

            Check(loadedUs.TacticalWarheads == tactBefore && loadedUs.StrategicWarheads == stratBefore &&
                  loadedUs.LastStrategicStrikeDay == lastStratBefore && loadedUs.NuclearStrikesLaunched == launchedBefore &&
                  loadedRu.NuclearInterceptions == intBefore,
                "new tactical/strategic stockpile, cooldown, launch, and interception fields roundtrip cleanly");
            Check(CampaignFingerprint.Of(loaded) == fpBefore,
                "CampaignFingerprint bit-for-bit identical after save & load");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
