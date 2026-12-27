using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DotNext.Buffers;
using SimdLinq;

namespace DealOrForce.Simulation;

public sealed partial class StrategicWar
{
    /// <summary>The share of the defending side's worth the attackers stand on, and the other way round.</summary>
    public float DefenderOccupiedValue;
    public float AttackerOccupiedValue;

    /// <summary>How much of each leader's capital region the other side holds.</summary>
    public float CapitalScore;

    /// <summary>What is left of each side's field army against what it went to war with.</summary>
    public float ArmyScore;
    public float AttackerStartStrength;
    public float DefenderStartStrength;
    public float AttackerStrengthLeft = 1f;
    public float DefenderStrengthLeft = 1f;

    /// <summary>
    /// The war's momentum: a point a month to whoever holds the war goal, and to the defender
    /// once the attacker has held nothing of it for half a year. Kept between the bounds.
    /// </summary>
    public float TickingScore;
    public int LastTickDay = -1;

    /// <summary>+1 when the defending side has collapsed, -1 when the attacking side has, 0 otherwise.</summary>
    public int Collapsed;
}

public sealed partial class Defines
{
    public float WarScoreOccupation { get; set; } = 50f;
    public float WarScoreCapital { get; set; } = 12f;
    public float WarScoreArmies { get; set; } = 15f;
    public float WarScoreBattles { get; set; } = 12f;
    public float WarScoreObjectiveMin { get; set; } = -10f;
    public float WarScoreObjectiveMax { get; set; } = 20f;
    public float WarScoreHomeFront { get; set; } = 10f;
    public float WarScoreTickingPerMonth { get; set; } = 1f;
    public float WarScoreTickingMax { get; set; } = 15f;
    public int WarScoreTickingGraceDays { get; set; } = 180;

    /// <summary>A side whose worth is occupied at least this far has collapsed.</summary>
    public float WarScoreCollapseOccupation { get; set; } = 0.9f;

    /// <summary>Or occupied this far, with no more than <see cref="WarScoreCollapseArmy"/> of its army left.</summary>
    public float WarScoreCollapseOccupationBroken { get; set; } = 0.6f;

    public float WarScoreCollapseArmy { get; set; } = 0.15f;

    /// <summary>How a region's worth is split between its people and its industry.</summary>
    public float WarScorePeopleWeight { get; set; } = 0.5f;

    /// <summary>The public floor and ceiling of a war score, the same shape players know from other games.</summary>
    public float WarScoreMin { get; set; } = -100f;
    public float WarScoreMax { get; set; } = 100f;
}

/// <summary>
/// The war score, from everything a war is decided by.
///
/// It used to be the share of provinces taken (up to 65), the casualty ratio (25), the war goal
/// and home support: every province counted the same, a capital was a province, and a country
/// that had lost all its ground and most of its army was 71 points down rather than beaten. Now
/// it is seven parts, each worked out for both sides and netted, each one a define in
/// common/defines/16_war_score.json:
///
/// - occupation, by worth: a region counts by its people and its industry, not its province
///   count, so Donetsk outweighs a stretch of steppe, and in a coalition each member counts by
///   its GDP;
/// - the capitals: how much of each leader's capital region the other side holds;
/// - the armies: what is left of each side's field army against what it went to war with;
/// - the battles: the casualty ratio;
/// - the war goal: whoever holds the region the war was declared for;
/// - the home front: the two sides' war support;
/// - momentum: a point a month to whoever holds the war goal, and to the defender once the
///   attacker has held nothing of it for half a year, as in Europa Universalis.
///
/// A side whose worth is nearly all occupied - or much of it, with its army gone - has
/// collapsed, and the score goes to a hundred: the country that took all of Ukraine is not
/// seventy-one points ahead, it has won.
/// </summary>
public static class WarScoring
{
    // Score scratch and the province index, reused across the wars of ONE campaign.
    // These tables used to be one set for the process: the next campaign's score cleared
    // the side, worth and occupation dictionaries and replaced the province index, so the
    // first campaign's lists were gone. Each score now uses its own campaign's board.
    //
    // Each war used to scan all thirty-five thousand provinces three or four times: who owns
    // them, what the capitals are, and whether the war goal is held. Twenty wars on the same
    // morning were eighty scans of a question that does not change between them. The index
    // answers "which provinces are in this region" and "which provinces does this flag own".
    // Occupation still reads the live controller. Inside one campaign the index is reused
    // until the ownership revision changes, not MapRevision, which fires on every province
    // a battle takes while the ownership arrays these lists are built from stay as they were.
    private sealed class Scratch
    {
        public readonly Dictionary<int, float> ValuePerProvince = new();
        public readonly Dictionary<int, int> ProvincesOf = new();
        public readonly Dictionary<ushort, int> SideOf = new();
        public readonly Dictionary<ushort, float> Occupied = new();
        public readonly Dictionary<ushort, float> Worth = new();
        public ProvinceTopology IndexMap;
        public int IndexRevision = int.MinValue;
        public int[] StateStart = Array.Empty<int>();
        public int[] StateCount = Array.Empty<int>();
        public int[] StateProvinces = Array.Empty<int>();
        public Dictionary<int, int[]> ByOwner = new();
    }

    private static readonly ConditionalWeakTable<Campaign, Scratch> Boards = new();

    /// <summary>How many times the province lists have been rebuilt. The rule test reads it.</summary>
    private static int _stateIndexBuilds;
    internal static int StateIndexBuilds => System.Threading.Volatile.Read(ref _stateIndexBuilds);

    private static Scratch Board(Campaign campaign) =>
        campaign is not null && Boards.TryGetValue(campaign, out var board) ? board : null;

    /// <summary>Provinces in the score index, region by region. Empty when this campaign has not built one.</summary>
    internal static int[] IndexedProvinces(Campaign campaign) =>
        Board(campaign) is { } board ? board.StateProvinces : Array.Empty<int>();

    /// <summary>Where each region's run starts in <see cref="IndexedProvinces"/>. Empty when this campaign has not built one.</summary>
    internal static int[] IndexedStateStarts(Campaign campaign) =>
        Board(campaign) is { } board ? board.StateStart : Array.Empty<int>();

    /// <summary>How many provinces each region contributes. Empty when this campaign has not built one.</summary>
    internal static int[] IndexedStateCounts(Campaign campaign) =>
        Board(campaign) is { } board ? board.StateCount : Array.Empty<int>();

    /// <summary>Provinces each flag owns, for this campaign's score. Null when this campaign has not built an index.</summary>
    internal static Dictionary<int, int[]> IndexedOwners(Campaign campaign) => Board(campaign)?.ByOwner;

    /// <summary>Map flags on each side of the last score written for this campaign. Null when it has not scored.</summary>
    internal static Dictionary<ushort, int> ScoreSides(Campaign campaign) => Board(campaign)?.SideOf;

    /// <summary>Worth of each flag on that score. Another campaign cannot clear the dictionary.</summary>
    internal static Dictionary<ushort, float> ScoreWorth(Campaign campaign) => Board(campaign)?.Worth;

    /// <summary>Occupied worth of each flag on that score. Another campaign cannot clear the dictionary.</summary>
    internal static Dictionary<ushort, float> ScoreOccupied(Campaign campaign) => Board(campaign)?.Occupied;

    /// <summary>Worth of one province in each region on that score.</summary>
    internal static Dictionary<int, float> ScoreValuePerProvince(Campaign campaign) => Board(campaign)?.ValuePerProvince;

    /// <summary>How many of a region's provinces belong to the belligerents on that score.</summary>
    internal static Dictionary<int, int> ScoreProvinceCounts(Campaign campaign) => Board(campaign)?.ProvincesOf;

    private static Scratch EnsureProvinceIndex(Campaign campaign, ProvinceTopology map)
    {
        var board = Boards.GetOrCreateValue(campaign);
        if (ReferenceEquals(board.IndexMap, map) && board.IndexRevision == campaign.OwnershipRevision)
            return board;
        var pCount = map.ProvinceCount;
        var pts = map.ProvinceToState;
        var ptn = map.ProvinceToNation;
        var maxState = 0;
        var maxOwner = 0;
        for (var province = 1; province <= pCount; province++)
        {
            var st = pts[province];
            if (st > maxState) maxState = st;
            var owner = ptn[province];
            if (owner > maxOwner) maxOwner = owner;
        }
        var stateSlots = maxState + 1;
        var counts = new int[stateSlots];
        var start = new int[stateSlots];

        var ownerSlots = maxOwner + 1;
        using var ownerCounts = new MemoryOwner<int>(ArrayPool<int>.Shared, ownerSlots);
        using var ownerWrite = new MemoryOwner<int>(ArrayPool<int>.Shared, ownerSlots);
        using var fill = new MemoryOwner<int>(ArrayPool<int>.Shared, stateSlots);
        ownerCounts.Span.Clear();
        ownerWrite.Span.Clear();
        fill.Span.Clear();
        var ocSpan = ownerCounts.Span;
        var owSpan = ownerWrite.Span;
        var fSpan = fill.Span;
        for (var province = 1; province <= pCount; province++)
        {
            counts[pts[province]]++;
            ocSpan[ptn[province]]++;
        }
        var totalStateProvinces = counts.AsSpan(0, stateSlots).Sum();
        var cursor = 0;
        for (var state = 0; state < stateSlots; state++)
        {
            start[state] = cursor;
            cursor += counts[state];
        }
        System.Diagnostics.Debug.Assert(cursor == totalStateProvinces);
        var provinces = new int[cursor];
        var ownerBuckets = 0;
        for (var owner = 0; owner < ownerSlots; owner++)
            if (ocSpan[owner] > 0) ownerBuckets++;
        var byOwner = new Dictionary<int, int[]>(ownerBuckets);
        for (var owner = 0; owner < ownerSlots; owner++)
        {
            var oc = ocSpan[owner];
            if (oc > 0) byOwner[owner] = new int[oc];
        }
        for (var province = 1; province <= pCount; province++)
        {
            var state = pts[province];
            provinces[start[state] + fSpan[state]++] = province;
            var owner = (int)ptn[province];
            byOwner[owner][owSpan[owner]++] = province;
        }
        board.ByOwner = byOwner;
        board.StateStart = start;
        board.StateCount = counts;
        board.StateProvinces = provinces;
        board.IndexMap = map;
        board.IndexRevision = campaign.OwnershipRevision;
        System.Threading.Interlocked.Increment(ref _stateIndexBuilds);
        return board;
    }

    private static bool StateProvinces(Scratch board, int state, out int start, out int count)
    {
        start = 0;
        count = 0;
        if ((uint)state >= (uint)board.StateStart.Length) return false;
        count = board.StateCount[state];
        if (count <= 0) return false;
        start = board.StateStart[state];
        return true;
    }

    public static void Update(Campaign campaign, StrategicWar war)
    {
        var topology = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        var attacker = campaign.NationById(war.AttackerId);
        var defender = campaign.NationById(war.DefenderId);
        if (topology is null || controllers is null || attacker is null || defender is null) return;
        var defines = campaign.Defines;
        var board = EnsureProvinceIndex(campaign, topology);
        var sides = board.SideOf;
        var provincesOf = board.ProvincesOf;
        var valuePerProvince = board.ValuePerProvince;
        var regions = topology.ProvinceToState;

        // ---- occupation, by worth ------------------------------------------------------
        sides.Clear();
        foreach (var id in war.Side(true)) if (campaign.NationById(id) is { } n) sides[(ushort)n.MapIndex] = 1;
        foreach (var id in war.Side(false)) if (campaign.NationById(id) is { } n) sides[(ushort)n.MapIndex] = -1;

        // What each member's regions are worth to it, per province.
        // Only the provinces those flags own: a neutral province inside a split region
        // is not part of the denominator, which is what the full scan used to skip.
        provincesOf.Clear();
        foreach (var (owner, _) in sides)
        {
            if (!board.ByOwner.TryGetValue(owner, out var owned)) continue;
            foreach (var province in owned)
            {
                if (province >= controllers.Length) break;
                System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(provincesOf, regions[province], out _)++;
            }
        }
        valuePerProvince.Clear();
        foreach (var (map, _) in sides)
        {
            var member = campaign.NationByMapIndex(map);
            if (member is null) continue;
            var states = campaign.StatesOf(member);
            long people = 0;
            var industry = 0;
            foreach (var state in states)
            {
                people += Math.Max(0, state.Population);
                foreach (var count in state.Buildings.Values) industry += Math.Max(0, count);
            }
            var peopleWeight = industry > 0 ? M.Clamp01(defines.WarScorePeopleWeight) : 1f;
            foreach (var state in states)
            {
                var provinces = provincesOf.GetValueOrDefault(state.MapIndex);
                if (provinces <= 0) continue;
                var built = 0;
                foreach (var count in state.Buildings.Values) built += Math.Max(0, count);
                var worth = (people > 0 ? peopleWeight * state.Population / (float)people : 0f) +
                            (industry > 0 ? (1f - peopleWeight) * built / (float)industry : 0f);
                valuePerProvince[state.MapIndex] = worth / provinces;
            }
        }

        board.Occupied.Clear();
        board.Worth.Clear();
        foreach (var (owner, side) in sides)
        {
            if (!board.ByOwner.TryGetValue(owner, out var owned) || owned.Length == 0 || owned[0] >= controllers.Length) continue;
            var ownerWorth = 0f;
            var occupiedWorth = 0f;
            var occupied = false;
            var previousRegion = -1;
            var value = 0f;
            foreach (var province in owned)
            {
                if (province >= controllers.Length) break;
                var region = regions[province];
                if (region != previousRegion)
                {
                    previousRegion = region;
                    value = valuePerProvince.GetValueOrDefault(region);
                }
                // Add each province in its existing order to preserve the score's rounding.
                ownerWorth += value;
                var holder = controllers[province];
                if (holder != owner && sides.TryGetValue(holder, out var holderSide) && holderSide != side)
                {
                    occupiedWorth += value;
                    occupied = true;
                }
            }
            board.Worth[owner] = ownerWorth;
            if (occupied) board.Occupied[owner] = occupiedWorth;
        }
        war.DefenderOccupiedValue = SideShare(campaign, war.Side(false), board);
        war.AttackerOccupiedValue = SideShare(campaign, war.Side(true), board);
        war.OccupationScore = (war.DefenderOccupiedValue - war.AttackerOccupiedValue) * defines.WarScoreOccupation;

        // ---- the capitals ---------------------------------------------------------------
        war.CapitalScore = (CapitalHeld(campaign, defender, board, 1) - CapitalHeld(campaign, attacker, board, -1)) *
                           defines.WarScoreCapital;

        // ---- the armies -----------------------------------------------------------------
        var (attackerStrength, defenderStrength) = MeasureForces(campaign, war);
        war.AttackerStrengthLeft = M.Clamp01(attackerStrength / war.AttackerStartStrength);
        war.DefenderStrengthLeft = M.Clamp01(defenderStrength / war.DefenderStartStrength);
        war.ArmyScore = (war.AttackerStrengthLeft - war.DefenderStrengthLeft) * defines.WarScoreArmies;

        // ---- the battles ----------------------------------------------------------------
        var totalLosses = war.AttackerLosses + war.DefenderLosses;
        war.BattleScore = totalLosses < 1f ? 0f :
            (war.DefenderLosses - war.AttackerLosses) / totalLosses * defines.WarScoreBattles;

        // ---- the war goal and the momentum -----------------------------------------------
        war.ObjectiveScore = 0f;
        var goalHeld = -1f;
        if (war.ClaimedStateMapIndex >= 0 && StateProvinces(board, war.ClaimedStateMapIndex, out var goalStart, out var goalCount))
        {
            var total = 0;
            var held = 0;
            for (var index = 0; index < goalCount; index++)
            {
                var province = board.StateProvinces[goalStart + index];
                if (province >= controllers.Length) continue;
                total++;
                if (sides.TryGetValue(controllers[province], out var side) && side > 0) held++;
            }
            if (total > 0)
            {
                goalHeld = held / (float)total;
                war.ObjectiveScore = M.Lerp(defines.WarScoreObjectiveMin, defines.WarScoreObjectiveMax, goalHeld);
            }
        }
        Tick(campaign, war, goalHeld);

        // ---- the home front ---------------------------------------------------------------
        war.SupportScore = (war.AttackerWarSupport - war.DefenderWarSupport) * defines.WarScoreHomeFront;

        var score = war.OccupationScore + war.CapitalScore + war.ArmyScore + war.BattleScore +
                    war.ObjectiveScore + war.TickingScore + war.SupportScore;

        // ---- collapse ---------------------------------------------------------------------
        if (WarScoreRulesHook.TryEvaluate(
                war.OccupationScore, war.CapitalScore, war.ArmyScore,
                war.BattleScore, war.ObjectiveScore, war.TickingScore, war.SupportScore,
                war.DefenderOccupiedValue, war.DefenderStrengthLeft,
                war.AttackerOccupiedValue, war.AttackerStrengthLeft,
                defines.WarScoreCollapseOccupation, defines.WarScoreCollapseOccupationBroken, defines.WarScoreCollapseArmy,
                defines.WarScoreMin, defines.WarScoreMax,
                out var collapsed, out var finalScore))
        {
            war.Collapsed = collapsed;
            war.WarScore = finalScore;
            return;
        }

        war.Collapsed = HasCollapsed(defines, war.DefenderOccupiedValue, war.DefenderStrengthLeft) ? 1 :
                        HasCollapsed(defines, war.AttackerOccupiedValue, war.AttackerStrengthLeft) ? -1 : 0;
        // A collapse is the ceiling or the floor, whichever the campaign declares. Ordinary
        // scores stay inside the same bounds, so a peace budget and the interface agree.
        var low = MathF.Min(defines.WarScoreMin, defines.WarScoreMax);
        var high = MathF.Max(defines.WarScoreMin, defines.WarScoreMax);
        war.WarScore = war.Collapsed > 0 ? high : war.Collapsed < 0 ? low : ClampScore(defines, score);
    }

    /// <summary>The same bound the score display and a demand budget read, exposed for the rule tests.</summary>
    public static float ClampScore(Defines defines, float score)
    {
        if (defines is null || !float.IsFinite(score)) return 0f;
        var low = MathF.Min(defines.WarScoreMin, defines.WarScoreMax);
        var high = MathF.Max(defines.WarScoreMin, defines.WarScoreMax);
        return M.Clamp(score, low, high);
    }

    /// <summary>The parts of a war's score, attacker-positive, as a localisation format and its value.</summary>
    public static IEnumerable<(string Name, float Value)> Parts(StrategicWar war)
    {
        yield return ("occupation {0}", war.OccupationScore);
        yield return ("capitals {0}", war.CapitalScore);
        yield return ("armies {0}", war.ArmyScore);
        yield return ("battles {0}", war.BattleScore);
        yield return ("objective {0}", war.ObjectiveScore);
        yield return ("momentum {0}", war.TickingScore);
        yield return ("home support {0}", war.SupportScore);
    }

    /// <summary>
    /// The largest piece of <see cref="Parts"/>, in the war ledger's own words.
    /// Attacker-positive, the same sign as <see cref="StrategicWar.WarScore"/>.
    /// A flat ledger says so, so a menu does not have to show a bare percent.
    /// </summary>
    public static string LeadingCause(StrategicWar war)
    {
        if (war is null) return "";
        string name = null;
        var value = 0f;
        foreach (var part in Parts(war))
        {
            if (name is not null && Math.Abs(part.Value) <= Math.Abs(value)) continue;
            name = part.Name;
            value = part.Value;
        }
        if (name is null || Math.Abs(value) < 0.05f)
            return Loc.Get("No part of the war ledger is moving the score.");
        return Loc.Format(name, value.ToString("+0.0;-0.0;0.0"));
    }

    private static bool HasCollapsed(Defines defines, float occupied, float strengthLeft) =>
        occupied >= defines.WarScoreCollapseOccupation ||
        (occupied >= defines.WarScoreCollapseOccupationBroken && strengthLeft <= defines.WarScoreCollapseArmy);

    /// <summary>The share of a side's worth under the other side's flag, each member weighted by its GDP.</summary>
    private static float SideShare(Campaign campaign, IEnumerable<int> side, Scratch board)
    {
        var weight = 0f;
        var taken = 0f;
        foreach (var id in side)
        {
            if (campaign.NationById(id) is not { } member) continue;
            var map = (ushort)member.MapIndex;
            var worth = board.Worth.GetValueOrDefault(map);
            if (worth <= 0f) continue;
            var gdp = MathF.Max(0.01f, member.Gdp);
            weight += gdp;
            taken += gdp * M.Clamp01(board.Occupied.GetValueOrDefault(map) / worth);
        }
        return weight <= 0f ? 0f : taken / weight;
    }

    /// <summary>How much of this leader's capital region the side opposite to it holds.</summary>
    private static float CapitalHeld(Campaign campaign, Nation leader, Scratch board, int enemySide)
    {
        if (leader is null || leader.CapitalStateMapIndex <= 0) return 0f;
        var controllers = campaign.ProvinceController;
        if (controllers is null || !StateProvinces(board, leader.CapitalStateMapIndex, out var start, out var count)) return 0f;
        var total = 0;
        var held = 0;
        for (var index = 0; index < count; index++)
        {
            var province = board.StateProvinces[start + index];
            if (province >= controllers.Length) continue;
            total++;
            if (board.SideOf.TryGetValue(controllers[province], out var side) && side == enemySide) held++;
        }
        return total == 0 ? 0f : held / (float)total;
    }

    // A front can fight for months before a change of controller triggers a score update.
    // Preserve a previously recorded side when resuming an older campaign.
    internal static void RecordOpeningForces(Campaign campaign, StrategicWar war)
    {
        if (war.AttackerStartStrength <= 0f || war.DefenderStartStrength <= 0f)
            MeasureForces(campaign, war);
    }

    private static (float Attack, float Defence) MeasureForces(Campaign campaign, StrategicWar war)
    {
        var attack = war.Side(true);
        var defence = war.Side(false);
        float a = 0, b = 0;
        foreach (var army in campaign.Armies)
        {
            if (army.TemplateId == MilitiaCore.TemplateId) continue;
            bool attacking = attack.Contains(army.NationId);
            if (!attacking && !defence.Contains(army.NationId)) continue;
            float strength = MathF.Max(0f, army.Divisions) * M.Clamp01(army.Strength);
            if (attacking) a += strength;
            else b += strength;
        }
        if (war.AttackerStartStrength <= 0f) war.AttackerStartStrength = MathF.Max(1f, a);
        if (war.DefenderStartStrength <= 0f) war.DefenderStartStrength = MathF.Max(1f, b);
        return (a, b);
    }

    /// <summary>A point a month to whoever holds the war goal, and to the defender once the attacker has held nothing for long.</summary>
    private static void Tick(Campaign campaign, StrategicWar war, float goalHeld)
    {
        var defines = campaign.Defines;
        if (war.LastTickDay < 0) { war.LastTickDay = campaign.ElapsedDays; return; }
        var months = (campaign.ElapsedDays - war.LastTickDay) / 30;
        if (months <= 0) return;
        war.LastTickDay += months * 30;
        var step = 0f;
        if (goalHeld >= 0.5f) step = defines.WarScoreTickingPerMonth;
        else if (goalHeld >= 0f && goalHeld < 0.1f && war.DefenderOccupiedValue < 0.02f &&
                 campaign.ElapsedDays - war.StartedDay >= defines.WarScoreTickingGraceDays)
            step = -defines.WarScoreTickingPerMonth;
        else if (goalHeld < 0f && campaign.ElapsedDays - war.StartedDay >= defines.WarScoreTickingGraceDays)
            step = war.DefenderOccupiedValue < 0.02f ? -defines.WarScoreTickingPerMonth :
                   war.DefenderOccupiedValue > 0.25f ? defines.WarScoreTickingPerMonth : 0f;
        war.TickingScore = M.Clamp(war.TickingScore + step * months, -defines.WarScoreTickingMax, defines.WarScoreTickingMax);
    }
}


public static class WarScoreRulesHook
{
    public delegate bool Evaluator(
        float occupationScore, float capitalScore, float armyScore,
        float battleScore, float objectiveScore, float tickingScore, float supportScore,
        float defenderOccupied, float defenderStrengthLeft,
        float attackerOccupied, float attackerStrengthLeft,
        float collapseOccupation, float collapseOccupationBroken, float collapseArmy,
        float minScore, float maxScore,
        out int collapsed, out float finalScore);

    private static Evaluator _hook;
    public static void Install(Evaluator hook) => _hook = hook;
    public static void Uninstall() => _hook = null;
    public static bool IsInstalled => _hook is not null;

    public static bool TryEvaluate(
        float occupationScore, float capitalScore, float armyScore,
        float battleScore, float objectiveScore, float tickingScore, float supportScore,
        float defenderOccupied, float defenderStrengthLeft,
        float attackerOccupied, float attackerStrengthLeft,
        float collapseOccupation, float collapseOccupationBroken, float collapseArmy,
        float minScore, float maxScore,
        out int collapsed, out float finalScore)
    {
        if (_hook is null)
        {
            collapsed = 0;
            finalScore = 0f;
            return false;
        }
        return _hook(
            occupationScore, capitalScore, armyScore,
            battleScore, objectiveScore, tickingScore, supportScore,
            defenderOccupied, defenderStrengthLeft,
            attackerOccupied, attackerStrengthLeft,
            collapseOccupation, collapseOccupationBroken, collapseArmy,
            minScore, maxScore,
            out collapsed, out finalScore);
    }
}
