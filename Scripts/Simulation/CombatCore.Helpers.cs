using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public static partial class Warfare
{
    /// <summary>Everyone standing in one province who could still join the fight next door.</summary>
    private static void Consider(Campaign campaign, LandBattle battle, int provinceId)
    {
        foreach (var army in InProvince(provinceId))
        {
            if (army.InBattle || army.AssignedWarId != battle.WarId ||
                battle.WithdrawnAttackers.Contains(army.Id) || battle.WithdrawnDefenders.Contains(army.Id) ||
                army.ReadyDay > campaign.ElapsedDays) continue;
            Reinforcements.Add(army);
        }
    }

    // Strongest first, and by id where two are equally strong: a battle joined in a
    // different order on two machines is a battle that ends differently on them.
    private static void GatherReinforcements(Campaign campaign, LandBattle battle)
    {
        Reinforcements.Clear();
        Consider(campaign, battle, battle.ProvinceId);
        Reinforcements.Sort(static (left, right) =>
        {
            var byPower = right.Power.CompareTo(left.Power);
            return byPower != 0 ? byPower : left.Id.CompareTo(right.Id);
        });
    }

    private static StrategicWar FindLiveWar(Campaign campaign, int warId)
    {
        foreach (var candidate in Warfare.OpenWars(campaign))
            if (candidate.Id == warId && !candidate.Ended) return candidate;
        return null;
    }

    /// <summary>
    /// Fills this battle's line, reserve and reinforcement scratch. It does not join,
    /// shoot, or write the battle. The day's fighting uses the same lists and then goes
    /// on to the losses. A second campaign's look cannot clear them. Another battle of
    /// this campaign clears only its own.
    /// </summary>
    internal static void FillBattleBuckets(Campaign campaign, LandBattle battle)
    {
        if (campaign is null || battle is null) return;
        UseBattleBuckets(campaign);
        var war = FindLiveWar(campaign, battle.WarId);
        if (war is null) return;
        UseBattleRows(campaign, battle);
        EnsureIndexed(campaign);

        Present.Clear();
        foreach (var other in InProvince(battle.ProvinceId))
            if (war.Opposes(battle.AttackerId, other.NationId) && other.Divisions >= 0.1f) Present.Add(other);

        GatherReinforcements(campaign, battle);
        var attacking = Side(war, battle, true, AttackingSide);
        var defending = Side(war, battle, false, DefendingSide);
        var defines = campaign.Defines;
        var terrain = campaign.ProvinceMap?.TerrainAt(battle.ProvinceId) ?? TerrainCatalog.Get("plains");
        var baseWidth = defines.CombatWidth * terrain.CombatWidth;
        var directions = CountAttackDirections(attacking);
        var usableWidth = baseWidth + defines.CombatWidthPerDirection * terrain.CombatWidth *
            M.Clamp(directions - 1, 0, M.Max(0, defines.MaxAttackDirections - 1));
        FrontageReady(attacking, usableWidth, AttackerLine, AttackerReserve, defines.BattleBreakOrganisation, campaign, battle, true);
        FrontageReady(defending, baseWidth, DefenderLine, DefenderReserve, defines.BattleBreakOrganisation, campaign, battle, false);
    }

    [ThreadStatic] private static HashSet<int> _attackDirectionSet;

    private static int CountAttackDirections(List<Army> attacking)
    {
        if (attacking.Count <= 1) return attacking.Count;
        var set = _attackDirectionSet ??= new HashSet<int>();
        set.Clear();
        for (var i = 0; i < attacking.Count; i++) set.Add(attacking[i].ProvinceId);
        return set.Count;
    }

    private static int CountAggressive(List<Army> armies)
    {
        var count = 0;
        for (var i = 0; i < armies.Count; i++)
            if (armies[i].Stance == ArmyStance.Aggressive) count++;
        return count;
    }

    // One division at 70% with a 5% break point can still spend 0.65.
    // A broken division contributes nothing and cannot cancel a ready neighbour.
    private static float OrganisationAboveBreak(List<Army> side, float threshold)
    {
        var total = 0f;
        for (var i = 0; i < side.Count; i++)
        {
            var army = side[i];
            total += M.Max(0f, army.Organisation - threshold) * army.Divisions;
        }
        return total;
    }

    private static void ReinforceBattle(Campaign campaign, LandBattle battle)
    {
        if (campaign.ProvinceMap is null) return;
        var war = FindLiveWar(campaign, battle.WarId);
        if (war is null) return;
        UseBattleRows(campaign, battle);
        EnsureIndexed(campaign);
        var attackerAdded = 0;
        var defenderAdded = 0;

        // Reinforcements come only from the province being fought over.
        GatherReinforcements(campaign, battle);

        foreach (var army in Reinforcements)
        {
            // A formation under a direct order joins the battle it was sent to and no
            // other - being dragged into a fight next door is exactly what a player who
            // pointed at a province did not ask for.
            //
            // A marching formation may still support the neighbouring assault, but an
            // explicitly paused offensive and a formation below the live assault minimum
            // are not free reserves for it. The same readout gates starting and joining,
            // rather than allowing a second path to override the staff's waiting decision.
            var assessment = AssaultReadiness.Assess(campaign, army);
            var attackerReady = assessment.Ready ||
                (assessment.Reason == AssaultReadiness.Reason.PlanPaused &&
                 army.FrontLineId < 0 && army.Planning > 0f &&
                 !campaign.IsHumanControlled(campaign.NationById(army.NationId)) &&
                 assessment.Organisation > assessment.MinimumOrganisation &&
                 assessment.Supply > assessment.MinimumSupply);
            if (WarCoalition.SameSide(war, army.NationId, battle.AttackerId) &&
                (army.OrderKind == ArmyOrder.AdvanceFront || army.OrderKind == ArmyOrder.Spearhead) &&
                attackerReady &&
                (!army.DirectOrder ||
                 (army.PlannedRoute.Count > 0 ? army.PlannedRoute[0] : army.OrderProvinceId) == battle.ProvinceId) &&
                attackerAdded < 2)
            {
                Join(battle, army, true);
                attackerAdded++;
                battle.AttackerReinforcements++;
            }
            else if (WarCoalition.SameSide(war, army.NationId, battle.DefenderId) &&
                     (army.OrderKind == ArmyOrder.DefendFront || army.OrderKind == ArmyOrder.ReserveFront) &&
                     // Defensive reserves need condition, not an active offensive plan.
                     army.Organisation > .16f && army.SupplyLevel > .20f && defenderAdded < 2)
            {
                Join(battle, army, false);
                defenderAdded++;
                battle.DefenderReinforcements++;
            }
        }
    }

    /// <summary>
    /// The formations on one side of a battle, in the order the battle listed them.
    ///
    /// This used to resolve every id with a linear search of the whole army list, once per
    /// side per battle per day: three hundred and sixty battles times fourteen hundred
    /// divisions times the ids on each side. It is a dictionary lookup now, and the result
    /// goes into a buffer the caller owns rather than a fresh list.
    /// </summary>
    private static List<Army> Side(StrategicWar war, LandBattle battle, bool attacker, List<Army> into)
    {
        var ids = attacker ? battle.Attackers : battle.Defenders;
        int nationId = attacker ? battle.AttackerId : battle.DefenderId;
        into.Clear();
        var byId = ArmiesById();
        for (var i = 0; i < ids.Count; i++)
            if (byId.TryGetValue(ids[i], out var army) && army.BattleId == battle.Id &&
                WarCoalition.SameSide(war, army.NationId, nationId) && army.Divisions >= 0.1f)
                into.Add(army);
        return into;
    }

    private static void ComputeLineProfile(List<Army> side, out float hardness, out float armour,
        out float piercing, out float supply, out float recon)
    {
        var count = side.Count;
        if (count == 0)
        {
            hardness = armour = piercing = supply = recon = 0f;
            return;
        }
        if (count >= 8 &&
            Kernels.NativeKernelsLoader.EnableEconCombatDefault &&
            Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapEconCombat))
        {
            var tPackLp = Kernels.KernelTelemetry.Begin();
            var scratch = _battleSoAScratch ??= new BattleSoAScratch();
            scratch.EnsureCapacity(count);
            for (var i = 0; i < count; i++)
            {
                var army = side[i];
                var unit = UnitTypeCatalog.Get(army.TemplateId);
                scratch.Divisions[i] = army.Divisions;
                scratch.Hardness[i] = unit.Hardness;
                scratch.Armour[i] = unit.Armour;
                scratch.Piercing[i] = unit.Piercing;
                scratch.Supply[i] = army.SupplyLevel;
                scratch.Recon[i] = army.Recon;
            }
            Kernels.KernelTelemetry.EndPack(Kernels.KernelId.CombatLineProfile, tPackLp);
            if (Kernels.NativeCombatSupportKernels.TryNativeCombatLineProfile(
                scratch.Divisions.AsSpan(0, count),
                scratch.Hardness.AsSpan(0, count),
                scratch.Armour.AsSpan(0, count),
                scratch.Piercing.AsSpan(0, count),
                scratch.Supply.AsSpan(0, count),
                scratch.Recon.AsSpan(0, count),
                out hardness, out armour, out piercing, out supply, out recon))
            {
                return;
            }
        }
        var divisions = 0f;
        for (var i = 0; i < count; i++) divisions += M.Max(0.01f, side[i].Divisions);
        if (divisions <= 0f)
        {
            hardness = armour = piercing = supply = recon = 0f;
            return;
        }
        var sumHardness = 0f;
        var sumArmour = 0f;
        var sumPiercing = 0f;
        var sumSupply = 0f;
        var sumRecon = 0f;
        for (var i = 0; i < count; i++)
        {
            var army = side[i];
            var w = M.Max(0.01f, army.Divisions);
            var unit = UnitTypeCatalog.Get(army.TemplateId);
            sumHardness += unit.Hardness * w;
            sumArmour += unit.Armour * w;
            sumPiercing += unit.Piercing * w;
            sumSupply += M.Clamp01(army.SupplyLevel) * w;
            sumRecon += army.Recon * w;
        }
        hardness = sumHardness / divisions;
        armour = sumArmour / divisions;
        piercing = sumPiercing / divisions;
        supply = sumSupply / divisions;
        recon = sumRecon / divisions;
    }

    private static void Join(LandBattle battle, Army army, bool attacker)
    {
        var list = attacker ? battle.Attackers : battle.Defenders;
        // A formation that has returned is no longer in the withdrawn roster.
        var absent = attacker ? battle.WithdrawnAttackers : battle.WithdrawnDefenders;
        if (absent.Count != 0) absent.Remove(army.Id);
        if (!list.Contains(army.Id)) list.Add(army.Id);
        army.BattleId = battle.Id;
        army.Route.Clear();
        army.MoveProgress = 0f;
    }

    private static void Close(Campaign campaign, LandBattle battle, int winnerId, string outcome)
    {
        if (DiagnosticLogs.Enabled)
            DiagnosticLogs.Write("simulation", $"BATTLE_END battle={battle.Id} war={battle.WarId} province={battle.ProvinceId} winner={winnerId} outcome={outcome}");
        Tally(battle.WarId, outcome);
        battle.Ended = true;
        if (ArmyIndexes.TryGetValue(campaign, out var index)) index.ActiveBattlesDirty = true;
        battle.WinnerId = winnerId;
        battle.Outcome = outcome;
        FieldVictory.Record(campaign, battle, winnerId);
        // Who won it, who lost it, and whether the world will remember its name (Generals).
        Generals.AfterBattle(campaign, battle, winnerId,
            outcome.StartsWith("Defenders broke", StringComparison.Ordinal) || outcome.StartsWith("Attack repelled", StringComparison.Ordinal));
        var armies = campaign.Armies;
        for (var i = 0; i < armies.Count; i++)
            if (armies[i].BattleId == battle.Id) armies[i].BattleId = -1;
    }

    private struct BattleNationFactors
    {
        public Nation Nation;
        public float Munitions;
        public float Spirit;
        public float AtkRes;
        public float DefRes;
    }

    private struct BattleLineUnit
    {
        public float Power;
        public float Enc;
        public float DefRes;
        public float Spirit;
        public float CmdDef;
    }

    private sealed class BattleSoAScratch
    {
        public float[] Divisions = Array.Empty<float>();
        public float[] Hardness = Array.Empty<float>();
        public float[] Armour = Array.Empty<float>();
        public float[] Piercing = Array.Empty<float>();
        public float[] Supply = Array.Empty<float>();
        public float[] Recon = Array.Empty<float>();

        public float[] RawPower = Array.Empty<float>();
        public float[] Offence = Array.Empty<float>();
        public float[] AtkTrain = Array.Empty<float>();
        public float[] AtkStance = Array.Empty<float>();
        public float[] AtkRes = Array.Empty<float>();
        public float[] Munitions = Array.Empty<float>();
        public float[] Enc = Array.Empty<float>();
        public float[] Spirit = Array.Empty<float>();
        public float[] CmdAtk = Array.Empty<float>();
        public float[] DefStat = Array.Empty<float>();
        public float[] DefTrain = Array.Empty<float>();
        public float[] DefStance = Array.Empty<float>();
        public float[] DefRes = Array.Empty<float>();
        public float[] CmdDef = Array.Empty<float>();
        public float[] Entrenchment = Array.Empty<float>();
        public readonly double[] Totals = new double[9];

        public void EnsureCapacity(int count)
        {
            if (Divisions.Length >= count) return;
            var cap = Math.Max(count, Math.Max(32, Divisions.Length * 2));
            Divisions = new float[cap];
            Hardness = new float[cap];
            Armour = new float[cap];
            Piercing = new float[cap];
            Supply = new float[cap];
            Recon = new float[cap];
            RawPower = new float[cap];
            Offence = new float[cap];
            AtkTrain = new float[cap];
            AtkStance = new float[cap];
            AtkRes = new float[cap];
            Munitions = new float[cap];
            Enc = new float[cap];
            Spirit = new float[cap];
            CmdAtk = new float[cap];
            DefStat = new float[cap];
            DefTrain = new float[cap];
            DefStance = new float[cap];
            DefRes = new float[cap];
            CmdDef = new float[cap];
            Entrenchment = new float[cap];
        }
    }

    [ThreadStatic] private static BattleSoAScratch _battleSoAScratch;
    [ThreadStatic] private static BattleNationFactors[] _battleFactorDense;
    [ThreadStatic] private static int[] _battleFactorGen;
    [ThreadStatic] private static int _battleFactorStamp;
    [ThreadStatic] private static Dictionary<int, BattleNationFactors> _battleFactorOverflow;
    [ThreadStatic] private static List<BattleLineUnit> _atkLineUnits;
    [ThreadStatic] private static List<BattleLineUnit> _defLineUnits;

    private static void ResetBattleNationFactors()
    {
        if (++_battleFactorStamp == int.MaxValue)
        {
            if (_battleFactorGen is not null) Array.Clear(_battleFactorGen);
            _battleFactorStamp = 1;
        }
        _battleFactorOverflow?.Clear();
    }

    private static BattleNationFactors GetBattleNationFactors(Campaign campaign, StrategicWar war, int nationId)
    {
        const int DenseCap = 4096;
        if ((uint)nationId < DenseCap)
        {
            var genArr = _battleFactorGen;
            if (genArr is null || nationId >= genArr.Length)
            {
                var next = Math.Max(nationId + 32, Math.Max(128, (genArr?.Length ?? 0) * 2));
                Array.Resize(ref _battleFactorGen, next);
                Array.Resize(ref _battleFactorDense, next);
                genArr = _battleFactorGen;
            }
            var dense = _battleFactorDense!;
            var stamp = _battleFactorStamp;
            if (genArr[nationId] == stamp) return dense[nationId];
            var nation = campaign.NationById(nationId);
            var computed = new BattleNationFactors
            {
                Nation = nation,
                Munitions = StrategicStockpiles.CombatMunitionsFactor(campaign, nation),
                Spirit = GuerrillaWar.Spirit(campaign, war, nation),
                AtkRes = NationalModifiers.Factor(nation, "army_attack"),
                DefRes = NationalModifiers.Factor(nation, "army_defense")
            };
            genArr[nationId] = stamp;
            dense[nationId] = computed;
            return computed;
        }
        var map = _battleFactorOverflow ??= new Dictionary<int, BattleNationFactors>(4);
        if (map.TryGetValue(nationId, out var cached)) return cached;
        var n = campaign.NationById(nationId);
        cached = new BattleNationFactors
        {
            Nation = n,
            Munitions = StrategicStockpiles.CombatMunitionsFactor(campaign, n),
            Spirit = GuerrillaWar.Spirit(campaign, war, n),
            AtkRes = NationalModifiers.Factor(n, "army_attack"),
            DefRes = NationalModifiers.Factor(n, "army_defense")
        };
        map[nationId] = cached;
        return cached;
    }

    private static readonly string[] DirectionWidensNotes =
    {
        "", "",
        "Attacking from 2 directions widens the front",
        "Attacking from 3 directions widens the front",
        "Attacking from 4 directions widens the front",
        "Attacking from 5 directions widens the front",
        "Attacking from 6 directions widens the front",
        "Attacking from 7 directions widens the front",
        "Attacking from 8 directions widens the front",
        "Attacking from 9 directions widens the front",
        "Attacking from 10 directions widens the front",
        "Attacking from 11 directions widens the front",
        "Attacking from 12 directions widens the front"
    };

    private static string DirectionWidensNote(int directions) =>
        (uint)directions < (uint)DirectionWidensNotes.Length
            ? DirectionWidensNotes[directions]
            : $"Attacking from {directions} directions widens the front";
}
