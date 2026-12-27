using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public static partial class Warfare
{
    private static IEnumerable<int> ResolveBattlesStages(Campaign campaign)
    {
        var battleCount = campaign.Battles.Count;
        if (battleCount == 0) yield break;
        UseBattleBuckets(campaign);
        // Per-battle scratch; live tick stays single-threaded.
        var battleIndex = UseArmyIndex(campaign);
        battleIndex.DeferProvinceRebuild = true;
        try
        {
        for (var bi = 0; bi < battleCount; bi++)
        {
            var battle = campaign.Battles[bi];
            if (battle.Ended) continue;
            var warsById = IndexedWarById(campaign);
            var war = warsById is not null && warsById.TryGetValue(battle.WarId, out var foundWar) ? foundWar : null;
            if (war is null || war.Ended) { Close(campaign, battle, -1, "War ended"); continue; }
            // A saved battle may refer to a province that disappeared when the
            // scenario was moved to a different map. Free the units before any
            // lookup or casualty roll. A missing battlefield grants no victory.
            if (campaign.ProvinceMap is { } map &&
                (battle.ProvinceId <= 0 || battle.ProvinceId > map.ProvinceCount ||
                 campaign.ProvinceController is null || battle.ProvinceId >= campaign.ProvinceController.Length))
            {
                Close(campaign, battle, -1, "Battlefield unavailable");
                continue;
            }

            // Each battle uses its own scratch; live tick stays single-threaded.
            UseBattleRows(campaign, battle);
            ReinforceBattle(campaign, battle);
            EnsureIndexed(campaign);
            foreach (var army in InProvince(battle.ProvinceId))
                if (!army.InBattle && WarCoalition.SameSide(war, army.NationId, battle.DefenderId) && army.Divisions >= 0.1f)
                    Join(battle, army, false);

            var attacking = Side(war, battle, true, AttackingSide);
            var defending = Side(war, battle, false, DefendingSide);
            if (attacking.Count == 0) { Close(campaign, battle, battle.DefenderId, "Attackers withdrew"); continue; }
            for (var i = defending.Count - 1; i >= 0; i--)
            {
                var army = defending[i];
                // A rising's formation among its own people with no ground of its side behind
                // it slips away past the enemy (Partisans.SlipAwayProvince): it stays in the
                // battle like any formation with a retreat and leaves when the province falls.
                if (army.Organisation <= 0.005f &&
                    WarCoalition.SpreadRetreatProvince(campaign, war, army, battle.ProvinceId, beaten: true, slipAway: true, out _) <= 0)
                {
                    // One with nowhere at all to slip to scatters instead (Partisans).
                    if (!Partisans.TryGoToGround(campaign, war, army, battle.ProvinceId))
                    {
                        if (DiagnosticLogs.Enabled)
                            DiagnosticLogs.Write("simulation", $"SURRENDER army={army.Id} nation={army.NationId} province={battle.ProvinceId} war={war.Id} reason=zero_morale_in_pocket");
                        WarLosses.Surrender(campaign, army);
                        Attrition.Destroy(campaign, army, "destroyed: zero morale in pocket");
                    }
                    defending.RemoveAt(i);
                    battle.Defenders.Remove(army.Id);
                }
            }
            if (defending.Count == 0)
            {
                var occupied = CaptureVerified(campaign, war, battle.ProvinceId, battle.AttackerId, attacking, defending,
                    "defenders left the province");
                Close(campaign, battle, battle.AttackerId, occupied ? "Province taken unopposed" : "Support ended; province not occupied");
                continue;
            }

            WarScoring.RecordOpeningForces(campaign, war);

            // Frontage filter: divisions past combat width stand in reserve.
            var defines = campaign.Defines;
            var terrain = campaign.ProvinceMap?.TerrainAt(battle.ProvinceId) ?? TerrainCatalog.Get("plains");
            var baseWidth = defines.CombatWidth * terrain.CombatWidth;
            var directions = CountAttackDirections(attacking);
            var usableWidth = baseWidth + defines.CombatWidthPerDirection * terrain.CombatWidth *
                M.Clamp(directions - 1, 0, M.Max(0, defines.MaxAttackDirections - 1));

            var attackerWantedWidth = WantedWidth(attacking);
            FrontageReady(attacking, usableWidth, AttackerLine, AttackerReserve, defines.BattleBreakOrganisation, campaign, battle, true);
            FrontageReady(defending, baseWidth, DefenderLine, DefenderReserve, defines.BattleBreakOrganisation, campaign, battle, false);

            // The ground each side actually holds, and how many formations hold it. The
            // report reads these; everything below is fought over the line rather than over
            // the province, so a reserve shoots at nothing and is shot at by almost nothing.
            battle.AttackerWidth = WantedWidth(AttackerLine);
            battle.DefenderWidth = WantedWidth(DefenderLine);
            battle.AttackerInLine = AttackerLine.Count;
            battle.DefenderInLine = DefenderLine.Count;
            var attackerEngagement = OverWidth(battle.AttackerWidth, usableWidth, defines);
            var defenderEngagement = OverWidth(battle.DefenderWidth, baseWidth, defines);

            // ----------------------------------------------------------------------
            // What each side is made of. Hardness decides which of an enemy's two
            // attack values it gets to use; armour against piercing decides how much
            // of that lands at all.
            // ----------------------------------------------------------------------
            ComputeLineProfile(AttackerLine, out var attackerHardness, out var attackerArmour, out var attackerPiercing, out var attackerSupply, out var attackerRecon);
            ComputeLineProfile(DefenderLine, out var defenderHardness, out var defenderArmour, out var defenderPiercing, out var defenderSupply, out var defenderRecon);
            var attackerPierces = ArmourFactor(attackerPiercing, defenderArmour, defines);
            var defenderPierces = ArmourFactor(defenderPiercing, attackerArmour, defines);

            var attackerPlanning = WeightedPlanning(AttackerLine);
            var riverAttackMultiplier = WaterConditions.AttackMultiplier(campaign, battle.RiverCrossingStrength, battle.ProvinceId);
            // An assault over a bridge is one column wide and one from ferries arrives by
            // boatloads. Charged on the share of the attack that is coming that way today,
            // from where the attackers stand, so nothing about it has to be saved.
            var straitAttackMultiplier = LandCrossings.AssaultMultiplier(campaign, battle.ProvinceId, AttackerLine);

            // Long-range support over the battle province.
            FillBattleNationSets(campaign, battle, attacking, defending);
            var nationBoard = Board(campaign);
            var attackerNations = nationBoard.AttackerNations[battle.Id];
            var defenderNations = nationBoard.DefenderNations[battle.Id];
            var (attackerFire, defenderFire, defenderStripped, attackerStripped,
                    attackerSupportShown, defenderSupportShown) =
                SupportCore.Engagement(campaign, battle.ProvinceId, attackerNations, defenderNations);
            battle.AttackerSupport = attackerSupportShown;
            battle.DefenderSupport = defenderSupportShown;

            var envelopmentBonus = CombatTempo.EnvelopmentFactor(defines, directions);
            var attackerCombinedArms = BattleTelemetry.CombinedArmsMultiplier(defines, AttackerLine, attackerFire);
            var defenderCombinedArms = BattleTelemetry.CombinedArmsMultiplier(defines, DefenderLine, defenderFire);
            battle.LastAttackDirections = directions;
            battle.LastAttackerCombinedArms = attackerCombinedArms;
            battle.LastDefenderCombinedArms = defenderCombinedArms;

            ResetBattleNationFactors();
            var useCombatSimd =
                Kernels.NativeKernelsLoader.EnableEconCombatDefault &&
                Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapEconCombat);

            double attackerOffenceSum = 0d;
            double atkPowerWeight = 0d, atkTrainSum = 0d, atkStanceSum = 0d, atkCmdSum = 0d, atkResSum = 0d, atkEncSum = 0d;
            double attackerProtectionSum = 0d;
            var atkCount = AttackerLine.Count;
            var atkDone = false;
            if (atkCount >= 8 && useCombatSimd)
            {
                var tPackAtk = Kernels.KernelTelemetry.Begin();
                var scratch = _battleSoAScratch ??= new BattleSoAScratch();
                scratch.EnsureCapacity(atkCount);
                for (var ai = 0; ai < atkCount; ai++)
                {
                    var army = AttackerLine[ai];
                    var nf = GetBattleNationFactors(campaign, war, army.NationId);
                    var enc = CombatTempo.EncirclementFactor(defines, army.CutOff, army.DaysCutOff);
                    var cmd = Generals.Factors(campaign, army);
                    scratch.RawPower[ai] = army.Power;
                    scratch.Offence[ai] = Offence(army, defenderHardness);
                    scratch.AtkTrain[ai] = DivisionRules.Attack(army);
                    scratch.AtkStance[ai] = MilitaryDoctrine.Attack(army.Stance);
                    scratch.AtkRes[ai] = nf.AtkRes;
                    scratch.Munitions[ai] = nf.Munitions;
                    scratch.Enc[ai] = enc;
                    scratch.Spirit[ai] = nf.Spirit;
                    scratch.CmdAtk[ai] = cmd.Attack;
                    scratch.DefStat[ai] = UnitTypeCatalog.Get(army.TemplateId).Breakthrough;
                    scratch.DefTrain[ai] = DivisionRules.Defense(army);
                    scratch.DefStance[ai] = MilitaryDoctrine.Defense(army.Stance);
                    scratch.DefRes[ai] = nf.DefRes;
                    scratch.CmdDef[ai] = cmd.Defence;
                    scratch.Entrenchment[ai] = army.Entrenchment;
                }
                Kernels.KernelTelemetry.EndPack(Kernels.KernelId.CombatSideTotals, tPackAtk);
                if (Kernels.NativeCombatSupportKernels.TryNativeCombatSideTotals(
                    scratch.RawPower.AsSpan(0, atkCount),
                    scratch.Offence.AsSpan(0, atkCount),
                    scratch.AtkTrain.AsSpan(0, atkCount),
                    scratch.AtkStance.AsSpan(0, atkCount),
                    scratch.AtkRes.AsSpan(0, atkCount),
                    scratch.Munitions.AsSpan(0, atkCount),
                    scratch.Enc.AsSpan(0, atkCount),
                    scratch.Spirit.AsSpan(0, atkCount),
                    scratch.CmdAtk.AsSpan(0, atkCount),
                    scratch.DefStat.AsSpan(0, atkCount),
                    scratch.DefTrain.AsSpan(0, atkCount),
                    scratch.DefStance.AsSpan(0, atkCount),
                    scratch.DefRes.AsSpan(0, atkCount),
                    scratch.CmdDef.AsSpan(0, atkCount),
                    scratch.Entrenchment.AsSpan(0, atkCount),
                    weightOffenceTelemetry: true,
                    scratch.Totals))
                {
                    attackerOffenceSum = scratch.Totals[0];
                    attackerProtectionSum = scratch.Totals[1];
                    atkPowerWeight = scratch.Totals[3];
                    atkTrainSum = scratch.Totals[4];
                    atkStanceSum = scratch.Totals[5];
                    atkCmdSum = scratch.Totals[6];
                    atkResSum = scratch.Totals[7];
                    atkEncSum = scratch.Totals[8];
                    atkDone = true;
                }
            }
            if (!atkDone)
            {
                var atkCache = _atkLineUnits ??= new List<BattleLineUnit>(16);
                atkCache.Clear();
                for (var ai = 0; ai < atkCount; ai++)
                {
                    var army = AttackerLine[ai];
                    var nf = GetBattleNationFactors(campaign, war, army.NationId);
                    var power = M.Max(0.01f, army.Power);
                    var train = DivisionRules.Attack(army);
                    var stance = MilitaryDoctrine.Attack(army.Stance);
                    var res = nf.AtkRes;
                    var mun = nf.Munitions;
                    var enc = CombatTempo.EncirclementFactor(defines, army.CutOff, army.DaysCutOff);
                    var spirit = nf.Spirit;
                    var cmd = Generals.Factors(campaign, army);
                    atkCache.Add(new BattleLineUnit
                    {
                        Power = power,
                        Enc = enc,
                        DefRes = nf.DefRes,
                        Spirit = spirit,
                        CmdDef = cmd.Defence
                    });
                    attackerOffenceSum += power * Offence(army, defenderHardness) * train * stance * res * mun * enc * spirit * cmd.Attack;
                    double w = power;
                    atkPowerWeight += w;
                    atkTrainSum += w * train;
                    atkStanceSum += w * stance;
                    atkCmdSum += w * cmd.Attack;
                    atkResSum += w * res;
                    atkEncSum += w * enc;
                }
                for (var ai = 0; ai < atkCount; ai++)
                {
                    var army = AttackerLine[ai];
                    var unit = atkCache[ai];
                    attackerProtectionSum += unit.Power *
                        UnitTypeCatalog.Get(army.TemplateId).Breakthrough * DivisionRules.Defense(army) *
                        MilitaryDoctrine.Defense(army.Stance) * unit.DefRes *
                        unit.Enc *
                        unit.Spirit *
                        unit.CmdDef;
                }
            }
            var attackerOffence = (float)attackerOffenceSum *
                attackerEngagement * attackerPierces * riverAttackMultiplier * straitAttackMultiplier * terrain.Attack *
                (1f + attackerPlanning * defines.MaxPlanningAttackBonus) * envelopmentBonus * attackerFire * attackerCombinedArms;

            double defenderOffenceSum = 0d;
            double defenderProtectionSum = 0d;
            double dugInSum = 0d;
            double defPowerWeight = 0d, defTrainSum = 0d, defStanceSum = 0d, defCmdSum = 0d, defResSum = 0d, defEncSum = 0d;
            var defCount = DefenderLine.Count;
            var defDone = false;
            if (defCount >= 8 && useCombatSimd)
            {
                var tPackDef = Kernels.KernelTelemetry.Begin();
                var scratch = _battleSoAScratch ??= new BattleSoAScratch();
                scratch.EnsureCapacity(defCount);
                for (var di = 0; di < defCount; di++)
                {
                    var army = DefenderLine[di];
                    var nf = GetBattleNationFactors(campaign, war, army.NationId);
                    var enc = CombatTempo.EncirclementFactor(defines, army.CutOff, army.DaysCutOff);
                    var cmd = Generals.Factors(campaign, army);
                    scratch.RawPower[di] = army.Power;
                    scratch.Offence[di] = Offence(army, attackerHardness);
                    scratch.AtkTrain[di] = DivisionRules.Attack(army);
                    scratch.AtkStance[di] = MilitaryDoctrine.Attack(army.Stance);
                    scratch.AtkRes[di] = nf.AtkRes;
                    scratch.Munitions[di] = nf.Munitions;
                    scratch.Enc[di] = enc;
                    scratch.Spirit[di] = nf.Spirit;
                    scratch.CmdAtk[di] = cmd.Attack;
                    scratch.DefStat[di] = UnitTypeCatalog.Get(army.TemplateId).Defense;
                    scratch.DefTrain[di] = DivisionRules.Defense(army);
                    scratch.DefStance[di] = MilitaryDoctrine.Defense(army.Stance);
                    scratch.DefRes[di] = nf.DefRes;
                    scratch.CmdDef[di] = cmd.Defence;
                    scratch.Entrenchment[di] = army.Entrenchment;
                }
                Kernels.KernelTelemetry.EndPack(Kernels.KernelId.CombatSideTotals, tPackDef);
                if (Kernels.NativeCombatSupportKernels.TryNativeCombatSideTotals(
                    scratch.RawPower.AsSpan(0, defCount),
                    scratch.Offence.AsSpan(0, defCount),
                    scratch.AtkTrain.AsSpan(0, defCount),
                    scratch.AtkStance.AsSpan(0, defCount),
                    scratch.AtkRes.AsSpan(0, defCount),
                    scratch.Munitions.AsSpan(0, defCount),
                    scratch.Enc.AsSpan(0, defCount),
                    scratch.Spirit.AsSpan(0, defCount),
                    scratch.CmdAtk.AsSpan(0, defCount),
                    scratch.DefStat.AsSpan(0, defCount),
                    scratch.DefTrain.AsSpan(0, defCount),
                    scratch.DefStance.AsSpan(0, defCount),
                    scratch.DefRes.AsSpan(0, defCount),
                    scratch.CmdDef.AsSpan(0, defCount),
                    scratch.Entrenchment.AsSpan(0, defCount),
                    weightOffenceTelemetry: false,
                    scratch.Totals))
                {
                    defenderOffenceSum = scratch.Totals[0];
                    defenderProtectionSum = scratch.Totals[1];
                    dugInSum = scratch.Totals[2];
                    defPowerWeight = scratch.Totals[3];
                    defTrainSum = scratch.Totals[4];
                    defStanceSum = scratch.Totals[5];
                    defCmdSum = scratch.Totals[6];
                    defResSum = scratch.Totals[7];
                    defEncSum = scratch.Totals[8];
                    defDone = true;
                }
            }
            if (!defDone)
            {
                var defCache = _defLineUnits ??= new List<BattleLineUnit>(16);
                defCache.Clear();
                for (var di = 0; di < defCount; di++)
                {
                    var army = DefenderLine[di];
                    var nf = GetBattleNationFactors(campaign, war, army.NationId);
                    var power = M.Max(0.01f, army.Power);
                    var enc = CombatTempo.EncirclementFactor(defines, army.CutOff, army.DaysCutOff);
                    var cmd = Generals.Factors(campaign, army);
                    defCache.Add(new BattleLineUnit
                    {
                        Power = power,
                        Enc = enc,
                        DefRes = nf.DefRes,
                        Spirit = nf.Spirit,
                        CmdDef = cmd.Defence
                    });
                    defenderOffenceSum += power *
                        Offence(army, attackerHardness) * DivisionRules.Attack(army) *
                        MilitaryDoctrine.Attack(army.Stance) * nf.AtkRes *
                        nf.Munitions *
                        enc *
                        nf.Spirit *
                        cmd.Attack;
                }
                for (var di = 0; di < defCount; di++) dugInSum += DefenderLine[di].Entrenchment;
                for (var di = 0; di < defCount; di++)
                {
                    var army = DefenderLine[di];
                    var unit = defCache[di];
                    var power = unit.Power;
                    var train = DivisionRules.Defense(army);
                    var stance = MilitaryDoctrine.Defense(army.Stance);
                    var res = unit.DefRes;
                    var enc = unit.Enc;
                    var spirit = unit.Spirit;
                    var cmd = unit.CmdDef;
                    defenderProtectionSum += power * UnitTypeCatalog.Get(army.TemplateId).Defense * train * stance * res * enc * spirit * cmd;
                    double w = power;
                    defPowerWeight += w;
                    defTrainSum += w * train;
                    defStanceSum += w * stance;
                    defCmdSum += w * cmd;
                    defResSum += w * res;
                    defEncSum += w * enc;
                }
            }
            var defenderOffence = (float)defenderOffenceSum *
                defenderEngagement * defenderPierces * defines.DefenderCounterFire * defenderFire * defenderCombinedArms;

            var dugIn = defCount > 0 ? (float)(dugInSum / defCount) : 0f;
            var attackerOrgBefore = AverageOrganisation(AttackerLine);
            var defenderOrgBefore = AverageOrganisation(DefenderLine);
            var attackBudget = OrganisationAboveBreak(attacking, defines.BattleBreakOrganisation);
            var defenceBudget = OrganisationAboveBreak(defending, defines.BattleBreakOrganisation);

            // The owner of a province is its country's map number; DefenderId is its place in the
            // nation list. Compared with each other they matched almost nowhere, so the homeland
            // bonus a defender is owed on its own soil was paid to nobody - or to whoever a
            // coincidence of numbers put on another country's ground.
            var defenderNation = campaign.NationById(battle.DefenderId);
            var isHomeProvince = defenderNation is not null && campaign.ProvinceMap?.ProvinceToNation != null &&
                battle.ProvinceId > 0 && battle.ProvinceId < campaign.ProvinceMap.ProvinceToNation.Length &&
                campaign.ProvinceMap.ProvinceToNation[battle.ProvinceId] == defenderNation.MapIndex;

            var isCapitalState = defenderNation != null && defenderNation.CapitalStateMapIndex >= 0 &&
                campaign.ProvinceMap?.ProvinceToState != null &&
                battle.ProvinceId > 0 && battle.ProvinceId < campaign.ProvinceMap.ProvinceToState.Length &&
                campaign.ProvinceMap.ProvinceToState[battle.ProvinceId] == defenderNation.CapitalStateMapIndex;

            var homelandBonus = isHomeProvince ? defines.HomelandDefenseBonus : 1f;
            if (isCapitalState) homelandBonus *= defines.CapitalDefenseBonus;
            var frontalBonus = directions == 1 ? defines.FrontalDefenseBonus : 1f;

            var effectiveDefenderStripped = M.Lerp(defenderStripped, 1f, dugIn * defines.EntrenchmentShellingResistance);

            var flankRetention = BattleTelemetry.FlankingEntrenchmentRetention(defines, directions);
            battle.LastFlankingBypass = 1f - flankRetention;
            var effectiveEntrenchmentBonus = 1f + dugIn * flankRetention * defines.EntrenchmentBonus;
            var defenderProtection = (float)defenderProtectionSum *
                defenderEngagement * defines.DefenderAdvantage * terrain.Defense *
                effectiveEntrenchmentBonus * effectiveDefenderStripped *
                homelandBonus * frontalBonus * defenderCombinedArms;

            var attackerProtection = (float)attackerProtectionSum *
                attackerEngagement * attackerStripped * attackerCombinedArms;

            // The war of the weak (GuerrillaWar): a rising or a small country defending rough
            // ground of its own against a far stronger enemy stays in the fight longer, and gives
            // ground without dying for it - it melts away and fights again.
            var guerrillaCover = GuerrillaWar.Cover(campaign, defenderNation, campaign.NationById(battle.AttackerId),
                battle.ProvinceId, terrain);
            defenderProtection *= 1f + defines.GuerrillaDefence * guerrillaCover;

            // Daily and per-battle fortune multipliers from campaign seed.
            var attackerFortune = Fortune(campaign, battle, 1);
            var defenderFortune = Fortune(campaign, battle, 2);
            attackerOffence *= attackerFortune; attackerProtection *= attackerFortune;
            defenderOffence *= defenderFortune; defenderProtection *= defenderFortune;

            // The day's manoeuvres (CombatTactics): each staff's answer to this morning,
            // drawn from the seed like fortune is and weighted by what its army is made
            // of, its doctrine book, and its recon/commander initiative.
            var attackerNation = campaign.NationById(battle.AttackerId);
            var attackerTactic = CombatTactics.Pick(campaign, battle.Id, true, campaign.ElapsedDays,
                attackerArmour, 0f, attackerOrgBefore, directions, terrain.Id, attackerPlanning,
                attackerNation, 0f, attackerRecon);
            var defenderTactic = CombatTactics.Pick(campaign, battle.Id, false, campaign.ElapsedDays,
                defenderArmour, dugIn, defenderOrgBefore, 1, terrain.Id, 0f,
                defenderNation, 0f, defenderRecon);
            battle.AttackerTactic = attackerTactic?.Id ?? "";
            battle.DefenderTactic = defenderTactic?.Id ?? "";
            attackerOffence *= CombatTactics.Attack(attackerTactic, defenderTactic, defines) *
                CombatTactics.EnemyAttack(defenderTactic);
            defenderProtection *= CombatTactics.Defence(defenderTactic) * CombatTactics.EnemyDefence(attackerTactic);
            defenderOffence *= CombatTactics.Attack(defenderTactic, attackerTactic, defines) *
                CombatTactics.EnemyAttack(attackerTactic);
            attackerProtection *= CombatTactics.Defence(attackerTactic) * CombatTactics.EnemyDefence(defenderTactic);

            // The reasons, for the report (CombatFactors): read back, never fed into the round.
            {
                var attack = battle.AttackFactors; attack.Clear();
                var defence = battle.DefenceFactors; defence.Clear();
                var attackerStats = GetBattleNationFactors(campaign, war, battle.AttackerId);
                var defenderStats = GetBattleNationFactors(campaign, war, battle.DefenderId);
                CombatFactors.Add(attack, "Terrain", terrain.Attack);
                CombatFactors.Add(attack, "River crossing", riverAttackMultiplier);
                CombatFactors.Add(attack, "Strait crossing", straitAttackMultiplier);
                CombatFactors.Add(attack, "Frontage", attackerEngagement);
                CombatFactors.Add(attack, "Armour and piercing", attackerPierces);
                CombatFactors.Add(attack, "Guns and aircraft", attackerFire);
                CombatFactors.Add(attack, "Combined arms", attackerCombinedArms);
                CombatFactors.Add(attack, "Plan prepared", 1f + attackerPlanning * defines.MaxPlanningAttackBonus);
                CombatFactors.Add(attack, "Attack from several sides", envelopmentBonus);
                CombatFactors.Add(attack, "Training and equipment", atkPowerWeight <= 0 ? 1f : (float)(atkTrainSum / atkPowerWeight));
                CombatFactors.Add(attack, "Stance", atkPowerWeight <= 0 ? 1f : (float)(atkStanceSum / atkPowerWeight));
                CombatFactors.Add(attack, "Commander", atkPowerWeight <= 0 ? 1f : (float)(atkCmdSum / atkPowerWeight));
                CombatFactors.Add(attack, "National modifiers", atkPowerWeight <= 0 ? 1f : (float)(atkResSum / atkPowerWeight));
                CombatFactors.Add(attack, "Munitions", attackerStats.Munitions);
                CombatFactors.Add(attack, "Encircled", atkPowerWeight <= 0 ? 1f : (float)(atkEncSum / atkPowerWeight));
                CombatFactors.Add(attack, "Fighting spirit", attackerStats.Spirit);
                CombatFactors.Add(attack, "Manoeuvre of the day", CombatTactics.Attack(attackerTactic, defenderTactic, defines) * CombatTactics.EnemyAttack(defenderTactic));
                CombatFactors.Add(attack, "Fortune", attackerFortune);

                CombatFactors.Add(defence, "Defender advantage", defines.DefenderAdvantage);
                CombatFactors.Add(defence, "Terrain", terrain.Defense);
                CombatFactors.Add(defence, "Entrenchment", effectiveEntrenchmentBonus);
                if (directions >= 2 && dugIn > 0.05f) CombatFactors.Add(defence, "Flanking bypass", flankRetention);
                CombatFactors.Add(defence, "Combined arms", defenderCombinedArms);
                CombatFactors.Add(defence, "Shelled", effectiveDefenderStripped);
                CombatFactors.Add(defence, "Homeland", isHomeProvince ? defines.HomelandDefenseBonus : 1f);
                CombatFactors.Add(defence, "Capital", isCapitalState ? defines.CapitalDefenseBonus : 1f);
                CombatFactors.Add(defence, "Attacked from one side", frontalBonus);
                CombatFactors.Add(defence, "Frontage", defenderEngagement);
                CombatFactors.Add(defence, "Training and equipment", defPowerWeight <= 0 ? 1f : (float)(defTrainSum / defPowerWeight));
                CombatFactors.Add(defence, "Stance", defPowerWeight <= 0 ? 1f : (float)(defStanceSum / defPowerWeight));
                CombatFactors.Add(defence, "Commander", defPowerWeight <= 0 ? 1f : (float)(defCmdSum / defPowerWeight));
                CombatFactors.Add(defence, "National modifiers", defPowerWeight <= 0 ? 1f : (float)(defResSum / defPowerWeight));
                CombatFactors.Add(defence, "Encircled", defPowerWeight <= 0 ? 1f : (float)(defEncSum / defPowerWeight));
                CombatFactors.Add(defence, "Fighting spirit", defenderStats.Spirit);
                CombatFactors.Add(defence, "Guerrilla country", 1f + defines.GuerrillaDefence * guerrillaCover);
                CombatFactors.Add(defence, "Manoeuvre of the day", CombatTactics.Defence(defenderTactic) * CombatTactics.EnemyDefence(attackerTactic));
                CombatFactors.Add(defence, "Fortune", defenderFortune);
            }

            var pressureOnDefender = M.Clamp(attackerOffence / M.Max(0.01f, defenderProtection), 0.05f, 14f);
            var pressureOnAttacker = M.Clamp(defenderOffence / M.Max(0.01f, attackerProtection), 0.05f, 14f);
            var ratio = pressureOnDefender;

            var terrainBreakthrough = 1f;
            if (string.Equals(terrain.Id, "urban", StringComparison.OrdinalIgnoreCase))
                terrainBreakthrough = defines.UrbanBreakthroughPenalty;
            else if (string.Equals(terrain.Id, "mountains", StringComparison.OrdinalIgnoreCase))
                terrainBreakthrough = 0.60f;
            else if (string.Equals(terrain.Id, "marsh", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(terrain.Id, "jungle", StringComparison.OrdinalIgnoreCase))
                terrainBreakthrough = 0.75f;

            var isDesperateDefense = isHomeProvince && defenderOrgBefore < 0.38f && defenderOrgBefore > defines.BattleBreakOrganisation;

            // A prepared, supplied attack can unhinge a line; a dug-in, supplied defence can
            // turn a spent one back. Both read only what the battle already knows.
            var breakthrough = CombatTempo.Breakthrough(defines, pressureOnDefender, attackerPlanning, attackerSupply,
                dugIn, directions, terrainBreakthrough);
            var counterattack = CombatTempo.Counterattack(defines, pressureOnAttacker, dugIn, defenderSupply,
                attackerOrgBefore, defenderOrgBefore, isDesperateDefense);

            var defenderOrgLoss = M.Clamp(defines.BaseOrganisationDamage * MathF.Sqrt(pressureOnDefender) *
                CombatTactics.OrgDamage(attackerTactic), defines.MinOrganisationDamage, defines.MaxOrganisationDamage);
            var attackerOrgLoss = M.Clamp(defines.BaseOrganisationDamage * MathF.Sqrt(pressureOnAttacker) *
                CombatTactics.OrgDamage(defenderTactic), defines.MinOrganisationDamage, defines.MaxOrganisationDamage);

            // Encircled zero-supply pocket collapse: trapped formations with exhausted depots lose
            // organisation decisively instead of stalling indefinitely as 1-man zombie stacks.
            var defCollapseCount = 0;
            for (var di = 0; di < DefenderLine.Count; di++)
                if (BattleTelemetry.IsInPocketCollapse(defines, DefenderLine[di])) defCollapseCount++;
            var defCollapseShare = DefenderLine.Count > 0 ? (float)defCollapseCount / DefenderLine.Count : 0f;
            if (defCollapseShare > 0f && defines.PocketCollapseOrgMultiplier > 1f)
            {
                var collapseMult = M.Lerp(1f, defines.PocketCollapseOrgMultiplier, defCollapseShare);
                defenderOrgLoss *= collapseMult;
                CombatFactors.Add(battle.DefenceFactors, "Pocket collapse", 1f / collapseMult);
            }
            var atkCollapseCount = 0;
            for (var ai = 0; ai < AttackerLine.Count; ai++)
                if (BattleTelemetry.IsInPocketCollapse(defines, AttackerLine[ai])) atkCollapseCount++;
            var atkCollapseShare = AttackerLine.Count > 0 ? (float)atkCollapseCount / AttackerLine.Count : 0f;
            if (atkCollapseShare > 0f && defines.PocketCollapseOrgMultiplier > 1f)
            {
                var collapseMult = M.Lerp(1f, defines.PocketCollapseOrgMultiplier, atkCollapseShare);
                attackerOrgLoss *= collapseMult;
                CombatFactors.Add(battle.AttackFactors, "Pocket collapse", 1f / collapseMult);
            }
            battle.LastPhase = BattleTelemetry.ClassifyPhase(terrain.Id, directions, defCollapseShare > 0.25f,
                attackerArmour, attackerPlanning, dugIn, attackerFire, defenderFire, breakthrough, counterattack);
            if (breakthrough > 0f)
            {
                defenderOrgLoss *= 1f + breakthrough * defines.BreakthroughOrganisationBonus;
                attackerOrgLoss *= 1f - breakthrough * defines.BreakthroughAttackerRelief;
            }
            if (counterattack > 0f)
            {
                attackerOrgLoss *= 1f + counterattack * defines.CounterattackOrganisationBonus;
                defenderOrgLoss *= 1f - counterattack * defines.CounterattackDefenderRelief;
            }
            // Ambushes: an attack into guerrilla cover is bled on its way in, by the side roads,
            // the mines and the villages it has to pass (GuerrillaWar).
            attackerOrgLoss *= 1f + defines.GuerrillaAmbush * guerrillaCover;
            // Exchange cap on daily organisation loss and casualty rate.
            LimitExchange(defines, ref attackerOrgLoss, ref defenderOrgLoss);
            ContinuousPressure(campaign, battle, ref attackerOrgLoss, ref defenderOrgLoss);
            // And the same for the dead. Thin templates, a broken line and an aggressive stance
            // each multiply a side's casualties after the cap above, so the share of its men a
            // side loses in a day is held to at most this many times the other side's share.
            var defenderScale = 1f - M.Clamp01(defines.GuerrillaEvasion * guerrillaCover);
            var attackerScale = defines.AttackerCasualtyMultiplier;
            var (defenderMen, defenderDead) = CasualtyTotals(campaign, DefenderLine, defenderOrgLoss, defenderScale);
            var (attackerMen, attackerDead) = CasualtyTotals(campaign, AttackerLine, attackerOrgLoss, attackerScale);
            var defenderRate = defenderMen > 1f ? defenderDead / defenderMen : 0f;
            var attackerRate = attackerMen > 1f ? attackerDead / attackerMen : 0f;
            var bleed = MathF.Max(1f, defines.MaxCasualtyRateRatio);
            if (attackerRate > defenderRate * bleed && attackerRate > 0f)
            {
                var cut = defenderRate * bleed / attackerRate;
                attackerScale *= cut; attackerDead *= cut;
            }
            else if (defenderRate > attackerRate * bleed && defenderRate > 0f)
            {
                var cut = attackerRate * bleed / defenderRate;
                defenderScale *= cut; defenderDead *= cut;
            }
            // The rate cap compares the lines actually trading fire. The absolute
            // exchange cap must include shelling behind both lines as well.
            var defenderReserveLoss = defenderOrgLoss *
                ReservePressure(DefenderReserve, battle.DefenderWidth, defines.ReserveExposure);
            var attackerReserveLoss = attackerOrgLoss *
                ReservePressure(AttackerReserve, battle.AttackerWidth, defines.ReserveExposure);
            if (defenderReserveLoss > 0f)
                defenderDead += CasualtyTotals(campaign, DefenderReserve, defenderReserveLoss, defenderScale).Dead;
            if (attackerReserveLoss > 0f)
                attackerDead += CasualtyTotals(campaign, AttackerReserve, attackerReserveLoss, attackerScale).Dead;
            var trade = MathF.Max(1f, defines.MaxCasualtyExchange);
            if (defenderDead > 0f && attackerDead > defenderDead * trade)
                attackerScale *= defenderDead * trade / attackerDead;
            else if (attackerDead > 0f && defenderDead > attackerDead * trade)
                defenderScale *= attackerDead * trade / defenderDead;
            var defenderDamage = new DamageOrder(defenderOrgLoss, defenderScale, LastStandAtHome(campaign, war, battle));
            var defenderLoss = ResolveDamage(campaign, DefenderLine, defenderDamage, out var defenderKilled);
            var attackerLoss = ApplyDamage(campaign, AttackerLine, attackerOrgLoss, attackerScale, out var attackerKilled);
            WorkUnderFire(defines, AttackerLine, attackerOrgLoss);
            WorkUnderFire(defines, DefenderLine, defenderOrgLoss);
            // Reserve takes a share of shelling exposure.
            if (DefenderReserve.Count > 0)
            {
                defenderLoss += ApplyDamage(campaign, DefenderReserve,
                    defenderReserveLoss, defenderScale, out var defenderReserveKilled);
                defenderKilled += defenderReserveKilled;
            }
            if (AttackerReserve.Count > 0)
            {
                attackerLoss += ApplyDamage(campaign, AttackerReserve,
                    attackerReserveLoss, attackerScale, out var attackerReserveKilled);
                attackerKilled += attackerReserveKilled;
            }
            // Planning is spent by the formations that attacked, and only by them: a reserve
            // that never left its start line still has its plan.
            foreach (var army in AttackerLine)
                army.Planning = M.Clamp01(army.Planning - campaign.Defines.PlanningBurnPerCombatDay);
            battle.AttackerLosses += attackerLoss;
            battle.DefenderLosses += defenderLoss;
            // And the ground they fought over: a day of battle wrecks a share of the region.
            WarDamage.Fought(campaign, battle.ProvinceId, attackerLoss + defenderLoss);

            // By side rather than by leader. This compared the battle's attacker with the
            // war's, so an ally's assault in a coalition war put each side's dead on the other.
            WarLosses.Record(war, battle.AttackerId, attackerKilled, attackerLoss - attackerKilled, 0f);
            WarLosses.Record(war, battle.DefenderId, defenderKilled, defenderLoss - defenderKilled, 0f);

            // Remember who fired, including a formation about to surrender.
            // Tomorrow's reinforcement roll needs the full previous line.
            var attackerOrg = AverageOrganisation(AttackerLine);
            var defenderOrg = AverageOrganisation(DefenderLine);
            var prior = battle.Rounds.Count > 0 ? battle.Rounds[^1] : null;
            battle.AttackerChange = BattleReadout.Change(battle.LastAttackerLine, AttackerLine,
                prior?.AttackerOrganisation ?? 1f, attackerOrg);
            battle.DefenderChange = BattleReadout.Change(battle.LastDefenderLine, DefenderLine,
                prior?.DefenderOrganisation ?? 1f, defenderOrg);
            battle.LastAttackerLine.Clear(); battle.LastDefenderLine.Clear();
            foreach (var army in AttackerLine) battle.LastAttackerLine.Add(army.Id);
            foreach (var army in DefenderLine) battle.LastDefenderLine.Add(army.Id);

            for (var i = defending.Count - 1; i >= 0; i--)
            {
                var army = defending[i];
                if (army.Organisation <= 0.005f &&
                    WarCoalition.SpreadRetreatProvince(campaign, war, army, battle.ProvinceId, beaten: true, slipAway: true, out _) <= 0)
                {
                    if (!Partisans.TryGoToGround(campaign, war, army, battle.ProvinceId))
                    {
                        if (DiagnosticLogs.Enabled)
                            DiagnosticLogs.Write("simulation", $"SURRENDER army={army.Id} nation={army.NationId} province={battle.ProvinceId} war={war.Id} reason=zero_morale_in_pocket");
                        WarLosses.Surrender(campaign, army);
                        Attrition.Destroy(campaign, army, "destroyed: zero morale in pocket");
                    }
                    defending.RemoveAt(i);
                    battle.Defenders.Remove(army.Id);
                    DefenderLine.Remove(army);
                    DefenderReserve.Remove(army);
                }
            }

            if (DefenderLine.Count != battle.DefenderInLine)
            {
                defenderOrg = AverageOrganisation(DefenderLine);
                battle.DefenderChange = BattleReadout.Change(battle.LastDefenderLine, DefenderLine,
                    prior?.DefenderOrganisation ?? 1f, defenderOrg);
            }
            var attackLeft = OrganisationAboveBreak(attacking, defines.BattleBreakOrganisation);
            var defenceLeft = OrganisationAboveBreak(defending, defines.BattleBreakOrganisation);
            battle.AttackerEndurance = battle.AttackerEndurance.Record(attackBudget, attackLeft);
            battle.DefenderEndurance = battle.DefenderEndurance.Record(defenceBudget, defenceLeft);
            if (DiagnosticLogs.VerboseSimulation)
                DiagnosticLogs.Write("simulation", $"BATTLE_ROUND battle={battle.Id} war={battle.WarId} province={battle.ProvinceId} attacker={battle.AttackerId} defender={battle.DefenderId} attack_power={DiagnosticLogs.N(attackerOffence)} defense_power={DiagnosticLogs.N(defenderProtection)} attack_org={DiagnosticLogs.N(attackerOrg)} defense_org={DiagnosticLogs.N(defenderOrg)} attack_losses={DiagnosticLogs.N(attackerLoss)} defense_losses={DiagnosticLogs.N(defenderLoss)} river={DiagnosticLogs.N(battle.RiverCrossingStrength)} planning={DiagnosticLogs.N(attackerPlanning)}");
            battle.Rounds.Add(new LandBattle.Round
            {
                Day = campaign.ElapsedDays,
                AttackerOrganisation = attackerOrg,
                DefenderOrganisation = defenderOrg,
                AttackerDamage = defenderOrgLoss,
                DefenderDamage = attackerOrgLoss,
                AttackerLosses = attackerLoss,
                DefenderLosses = defenderLoss,
                AttackerPower = attackerOffence,
                DefenderPower = defenderProtection,
                AttackerPlanning = attackerPlanning,
                AttackerOrganisationSpent = M.Max(0f, attackerOrgBefore - attackerOrg),
                HasOrganisationTelemetry = true,
                DefenderOrganisationSpent = M.Max(0f, defenderOrgBefore - defenderOrg),
                Note = breakthrough > .45f ? "Breakthrough: the prepared offensive is unhinging the line" :
                    counterattack > .45f ? (isDesperateDefense ? "Desperate counter-attack: defenders thrust into overextended assault" : "Counter-attack: the defence is punishing a spent assault") :
                    attackerPierces < 0.99f ? "Armour is shrugging off the attack" :
                    defenderPierces < 0.99f ? "Defenders cannot pierce the assault" :
                    attackerWantedWidth > usableWidth * 1.35f ? "Too many divisions for the frontage" :
                    directions > 1 ? DirectionWidensNote(directions) :
                    directions == 1 && dugIn > 0.5f ? "Entrenched defenders hold the narrow frontal approach" :
                    isCapitalState && isHomeProvince ? "Stubborn last stand for the capital" :
                    isHomeProvince && dugIn > 0.4f ? "Defenders stubbornly hold their homeland" :
                    attackerPlanning > 0.65f ? "Prepared offensive plan committed" :
                    battle.RiverCrossingStrength > 0.66f ? "Major river crossing favours the defenders" :
                    battle.RiverCrossingStrength > 0f ? "River crossing slows the assault" :
                    CountAggressive(attacking) * 2 >= attacking.Count
                        ? "Aggressive assault accepts heavier losses" :
                    dugIn > 0.55f ? "Defenders are entrenched" :
                    ratio > 1.6f ? "Attacker has local superiority" :
                    ratio < 0.65f ? "Attack is understrength" : "Contested fighting"
            });
            if (battle.Rounds.Count > 90) battle.Rounds.RemoveAt(0);

            // A broken neighbour can drag the average below the threshold while
            // a formation on the line can still fight. Count it just like a reserve.
            var defendersSpent = defenceLeft <= 0f;
            var pocketResists = defendersSpent && defending.Count > 0 &&
                PocketResistance.CanContinue(campaign, war, battle.ProvinceId, defending);
            if (pocketResists) battle.Rounds[^1].Note = PocketResistance.BattleNote;
            if (defendersSpent && !pocketResists)
            {
                var occupied = CaptureVerified(campaign, war, battle.ProvinceId, battle.AttackerId, attacking, defending,
                    "won the battle");
                Close(campaign, battle, battle.AttackerId, occupied ? "Defenders broke" : "Defenders broke; support did not occupy");
            }
            else if (attackLeft <= 0f)
                SpentAssault(campaign, war, battle, counterattack > 0.30f);
            if (bi + 1 < battleCount && Campaign.StageOverdue()) yield return 0;
        }
        }
        finally
        {
            battleIndex.DeferProvinceRebuild = false;
            if (battleIndex.ProvinceStale) IndexArmies(campaign);
        }
    }

    private static void SpentAssault(Campaign campaign, StrategicWar war, LandBattle battle, bool repelled)
    {
        var attacking = AttackingSide;
        var extraRest = repelled ? 2 : 0;
        var minRest = Math.Max(campaign.Defines.RestAfterSpentAttackDays, campaign.Defines.RetreatReorgMinDays);
        foreach (var army in attacking)
        {
            Regroup(campaign, army);
            army.ReadyDay = Math.Max(army.ReadyDay, campaign.ElapsedDays + minRest + extraRest);
            if (repelled)
            {
                army.Planning = 0f;
                army.Cohesion = M.Clamp01(army.Cohesion - 0.12f);
            }
        }
        var outcomeMsg = repelled ? "Attack repelled by counter-attack" : "Attack spent";
        Close(campaign, battle, battle.DefenderId, outcomeMsg);
        if (!repelled) return;

        // A counterattack pushes spent formations back across the line.
        // An exhausted attack without a counterattack stops where it stands.
        var map = campaign.ProvinceMap;
        var controls = campaign.ProvinceController;
        if (map is not null && controls is not null)
            foreach (var army in attacking)
            {
                if (army.ProvinceId != battle.ProvinceId) continue;
                var back = WarCoalition.RetreatProvince(campaign, war, army, battle.ProvinceId, lowestId: true);
                if (back <= 0 || back == battle.ProvinceId) continue;
                army.ProvinceId = back;
                army.StateMapIndex = map.ProvinceToState[back];
                (army.Latitude, army.Longitude) = map.CenterOf(back);
            }
        // The formations were pushed back. Patch the province slots they left
        // and entered. The whole index waits until this day's battles have
        // all been read.
        MarkIndexStale(campaign);
        EnsureIndexed(campaign);
    }
}
