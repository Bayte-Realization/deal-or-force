using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public static partial class Warfare
{
    // One campaign's army index, reused per campaign across ticks. Single-threaded.
    private sealed class ArmyIndex
    {
        public readonly Dictionary<int, List<Army>> ByWar = new();
        public List<Army>[] ByProvince = Array.Empty<List<Army>>();
        public readonly List<int> ProvincesHeld = new();
        public readonly Dictionary<int, Army> ById = new();
        public readonly List<Army> IndexedArmies = new();
        public readonly Dictionary<int, StrategicWar> WarById = new();
        public readonly Dictionary<ushort, int> HomeProvinces = new();
        public readonly Dictionary<long, int> OccupiedPairs = new();
        public readonly HashSet<ushort> AttackerMaps = new();
        public readonly HashSet<ushort> DefenderMaps = new();
        public readonly HashSet<ushort> BelligerentMaps = new();
        // One membership snapshot for the failed searches of this campaign's current pass.
        // Another campaign keeps its own and cannot replace this one.
        public ushort[] BelligerentSnapshot;
        public readonly Dictionary<long, (float Power, float Weight)> CoverCache = new();
        public long CoverStep = -1;
        public int CoverWarId = -1;
        public int CoverMapRevision = -1;
        // Whether a war's enemy holds a defending country's own ground, per war and country,
        // for one step (CombatOpportunitySelection.GroundToTakeBack).
        public readonly Dictionary<long, bool> LostGround = new();
        public long LostGroundStep = -1;
        public int LostGroundRevision = -1;
        public readonly Dictionary<(int WarId, int ProvinceId), LandBattle> ActiveBattlesByKey = new();
        public int ActiveBattlesCount = -1;
        public bool ActiveBattlesDirty = true;
        public readonly Dictionary<int, FailedOperationalRoute> NoRoute = new();
        public readonly Dictionary<int, HeldAdvanceRoute> AdvanceRoutes = new();
        public readonly List<StrategicWar> Stale = new();
        public readonly HashSet<int> Moved = new();
        public bool ByIdStale = true;
        public bool ProvinceStale = true;
        // While the day's battles are reading occupancy, a capture must not rebuild
        // the war buckets and every province slot. Province slots are patched instead.
        public bool DeferProvinceRebuild;
        public bool ProvinceSlotsCurrent;
        public int FullRebuilds;
        public readonly Dictionary<int, List<Army>> ProvinceScratch = new();
        public readonly HashSet<int> ProvinceScratchFilled = new();
        // The current thread can keep this index after a campaign closes.
        // Comparing the map's identity leaves the closed raster collectible.
        public object LastOccupationMapIdentity;
        public int LastOccupationCount = -1;
        public int LastOccupationMapRevision = int.MinValue;
        public ushort[] LastOccupationControllers = Array.Empty<ushort>();
    }

    private static readonly ConditionalWeakTable<Campaign, ArmyIndex> ArmyIndexes = new();
    // Set at the start of a step and read later in the same step, so it belongs to the stepping thread:
    // two campaigns stepping on two threads must not overwrite each other's index.
    [ThreadStatic] private static ArmyIndex ActiveIndex;
    private static readonly Dictionary<int, Army> NoArmyById = new();

    private static ArmyIndex UseArmyIndex(Campaign campaign)
    {
        var index = ArmyIndexes.GetOrCreateValue(campaign);
        if (!ReferenceEquals(index, ActiveIndex)) ThreadBindingVersion++;
        return ActiveIndex = index;
    }

    private static ArmyIndex IndexOf(Campaign campaign) =>
        campaign is not null && ArmyIndexes.TryGetValue(campaign, out var index) ? index : null;

    /// <summary>A capture moved formations in this campaign. Another campaign's capture does not set the flag.</summary>
    internal static void MarkIndexStale(Campaign campaign)
    {
        if (campaign is not null && ArmyIndexes.TryGetValue(campaign, out var index))
        {
            index.ProvinceStale = true;
            index.ProvinceSlotsCurrent = false;
            index.ActiveBattlesDirty = true;
        }
    }

    // Battle buckets, reused across the battles of ONE campaign. The sides and the
    // presence list are still one set for that campaign: the next battle clears them.
    // The line, the reserve, the reinforcement queue, the frontage scratch and the
    // damage rows are not. Those live on a scratch keyed by battle id, the same way
    // the country sets do. The next battle clears its own scratch. Another campaign's
    // board cannot clear this one. These lists used to be one set for the process.
    // The live tick stays single-threaded. ActiveBuckets names the board of the path
    // now running. ActiveRows names that path's battle, and nothing else.
    private sealed class BattleScratch
    {
        public readonly List<Army> Reinforcements = new();
        public readonly List<Army> LineCandidates = new();
        public readonly List<Army> AttackerLine = new();
        public readonly List<Army> AttackerReserve = new();
        public readonly List<Army> DefenderLine = new();
        public readonly List<Army> DefenderReserve = new();
        public readonly List<(float Personnel, float Casualties)> Damage = new();
    }

    private sealed class BattleBuckets
    {
        public readonly List<Army> Present = new();
        public readonly List<Army> Attacking = new();
        public readonly List<Army> Defending = new();
        // One scratch per battle id. The next battle of this campaign does not clear it.
        public readonly Dictionary<int, BattleScratch> ByBattle = new();
        // Countries standing in one battle. Keyed by battle id so the next battle of this
        // campaign clears its own pair, and another campaign's board cannot clear this one.
        public readonly Dictionary<int, HashSet<int>> AttackerNations = new();
        public readonly Dictionary<int, HashSet<int>> DefenderNations = new();
        public readonly List<int> DroppedNationSets = new();
    }

    private static readonly ConditionalWeakTable<Campaign, BattleBuckets> BattleBoards = new();
    [ThreadStatic] private static BattleBuckets ActiveBuckets;
    [ThreadStatic] private static BattleScratch ActiveRows;

    // The iterator can yield thousands of times inside one call to StepFor.
    // Rebind on entry, or if another campaign changed this thread's scratch
    // during a nested call. No thread-local reference to the campaign itself.
    [ThreadStatic] internal static long ThreadBindingVersion;

    /// <summary>
    /// A step is resumed chunk by chunk, and a chunk can run on another thread than the one before it
    /// (a save, a command or the console finishes the step on the main thread). The thread-static
    /// boards belong to the thread now stepping, so every resume points them at this campaign again.
    /// </summary>
    internal static long BindThread(Campaign campaign)
    {
        ArmyDisposition.Bind(campaign);
        Attrition.Bind(campaign);
        ActiveIndex = campaign is not null && ArmyIndexes.TryGetValue(campaign, out var index) ? index : null;
        ActiveBuckets = campaign is not null && BattleBoards.TryGetValue(campaign, out var board) ? board : null;
        return ++ThreadBindingVersion;
    }

    private static void UseBattleBuckets(Campaign campaign)
    {
        var board = BattleBoards.GetOrCreateValue(campaign);
        if (!ReferenceEquals(board, ActiveBuckets)) ThreadBindingVersion++;
        ActiveBuckets = board;
    }

    private static BattleBuckets Board(Campaign campaign) =>
        campaign is not null && BattleBoards.TryGetValue(campaign, out var board) ? board : null;

    private static BattleScratch RowsOf(BattleBuckets board, int battleId)
    {
        if (!board.ByBattle.TryGetValue(battleId, out var rows))
            board.ByBattle[battleId] = rows = new BattleScratch();
        return rows;
    }

    // Points the line, reserve, reinforcement and damage properties at this battle.
    // It does not clear another battle's scratch, and it does not shoot.
    private static void UseBattleRows(Campaign campaign, LandBattle battle)
    {
        UseBattleBuckets(campaign);
        ActiveRows = RowsOf(ActiveBuckets, battle.Id);
    }

    private static BattleScratch Rows(Campaign campaign, int battleId)
    {
        var board = Board(campaign);
        return board is not null && board.ByBattle.TryGetValue(battleId, out var rows) ? rows : null;
    }

    private static List<Army> Present => ActiveBuckets.Present;
    private static List<Army> AttackingSide => ActiveBuckets.Attacking;
    private static List<Army> DefendingSide => ActiveBuckets.Defending;
    private static List<Army> Reinforcements => ActiveRows.Reinforcements;
    private static List<Army> LineCandidates => ActiveRows.LineCandidates;
    private static List<Army> AttackerLine => ActiveRows.AttackerLine;
    private static List<Army> AttackerReserve => ActiveRows.AttackerReserve;
    private static List<Army> DefenderLine => ActiveRows.DefenderLine;
    private static List<Army> DefenderReserve => ActiveRows.DefenderReserve;

    /// <summary>Armies the last battle look found standing against the attacker in this campaign. Empty when it has not looked.</summary>
    internal static IReadOnlyList<Army> BattlePresent(Campaign campaign) =>
        Board(campaign) is { } board ? board.Present : Array.Empty<Army>();

    /// <summary>Armies the last battle look placed on the attacking side. Empty when it has not looked.</summary>
    internal static IReadOnlyList<Army> BattleAttackers(Campaign campaign) =>
        Board(campaign) is { } board ? board.Attacking : Array.Empty<Army>();

    /// <summary>Armies the last battle look placed on the defending side. Empty when it has not looked.</summary>
    internal static IReadOnlyList<Army> BattleDefenders(Campaign campaign) =>
        Board(campaign) is { } board ? board.Defending : Array.Empty<Army>();

    /// <summary>Armies the last look at this battle found waiting in its province, not yet in the battle.</summary>
    internal static IReadOnlyList<Army> BattleReinforcements(Campaign campaign, int battleId) =>
        Rows(campaign, battleId) is { } rows ? rows.Reinforcements : Array.Empty<Army>();

    /// <summary>The last side this battle's frontage split sorted. Empty when this battle has not split a side.</summary>
    internal static IReadOnlyList<Army> BattleLineCandidates(Campaign campaign, int battleId) =>
        Rows(campaign, battleId) is { } rows ? rows.LineCandidates : Array.Empty<Army>();

    /// <summary>Attackers standing in this battle's line. The same battle reuses the list. Another battle does not clear it.</summary>
    internal static IReadOnlyList<Army> BattleAttackerLine(Campaign campaign, int battleId) =>
        Rows(campaign, battleId) is { } rows ? rows.AttackerLine : Array.Empty<Army>();

    /// <summary>Attackers waiting behind this battle's line. Another campaign cannot clear the list.</summary>
    internal static IReadOnlyList<Army> BattleAttackerReserve(Campaign campaign, int battleId) =>
        Rows(campaign, battleId) is { } rows ? rows.AttackerReserve : Array.Empty<Army>();

    /// <summary>Defenders standing in this battle's line.</summary>
    internal static IReadOnlyList<Army> BattleDefenderLine(Campaign campaign, int battleId) =>
        Rows(campaign, battleId) is { } rows ? rows.DefenderLine : Array.Empty<Army>();

    /// <summary>Defenders waiting behind this battle's line.</summary>
    internal static IReadOnlyList<Army> BattleDefenderReserve(Campaign campaign, int battleId) =>
        Rows(campaign, battleId) is { } rows ? rows.DefenderReserve : Array.Empty<Army>();

    private static readonly IReadOnlyList<(float Personnel, float Casualties)> NoDamageRows =
        Array.Empty<(float Personnel, float Casualties)>();

    /// <summary>Damage rows sampled for this battle and not yet replaced by its next pass. Empty when it has not sampled.</summary>
    internal static IReadOnlyList<(float Personnel, float Casualties)> BattleDamageRows(Campaign campaign, int battleId) =>
        Rows(campaign, battleId) is { } rows ? rows.Damage : NoDamageRows;

    private static readonly HashSet<int> NoBattleNations = new();

    /// <summary>Countries on the attacking side of this battle, from the last fill. Empty when this campaign has not filled it.</summary>
    internal static IReadOnlySet<int> BattleAttackerNations(Campaign campaign, int battleId)
    {
        var board = Board(campaign);
        if (board is not null && board.AttackerNations.TryGetValue(battleId, out var set)) return set;
        return NoBattleNations;
    }

    /// <summary>Countries on the defending side of this battle. Another campaign's fill cannot clear the set.</summary>
    internal static IReadOnlySet<int> BattleDefenderNations(Campaign campaign, int battleId)
    {
        var board = Board(campaign);
        if (board is not null && board.DefenderNations.TryGetValue(battleId, out var set)) return set;
        return NoBattleNations;
    }

    /// <summary>
    /// Writes the countries standing in this battle onto this campaign's board, under this
    /// battle's id. The next battle clears its own pair. Another campaign cannot clear
    /// this one. It does not join a formation, shoot, or rewrite an order.
    /// </summary>
    internal static void FillBattleNationSets(Campaign campaign, LandBattle battle,
        IReadOnlyList<Army> attacking, IReadOnlyList<Army> defending)
    {
        if (campaign is null || battle is null || attacking is null || defending is null) return;
        UseBattleBuckets(campaign);
        var board = Board(campaign);
        var attackerNations = Nations(board.AttackerNations, battle.Id);
        attackerNations.Clear();
        for (var i = 0; i < attacking.Count; i++) attackerNations.Add(attacking[i].NationId);
        var defenderNations = Nations(board.DefenderNations, battle.Id);
        defenderNations.Clear();
        for (var i = 0; i < defending.Count; i++) defenderNations.Add(defending[i].NationId);
    }

    private static HashSet<int> Nations(Dictionary<int, HashSet<int>> table, int battleId)
    {
        if (!table.TryGetValue(battleId, out var set))
            table[battleId] = set = new HashSet<int>();
        return set;
    }

    // Ended battles leave the campaign after a month. Their country sets and their
    // line, reserve, reinforcement and damage scratch leave with them. A day whose
    // tables still name a live battle does not walk them.
    private static void ForgetEndedBattleNations(Campaign campaign)
    {
        var board = Board(campaign);
        if (board is null) return;
        var battles = campaign.Battles;
        if (board.AttackerNations.Count > battles.Count || board.DefenderNations.Count > battles.Count)
        {
            DropMissing(board.AttackerNations, battles, board.DroppedNationSets);
            DropMissing(board.DefenderNations, battles, board.DroppedNationSets);
        }
        if (board.ByBattle.Count > battles.Count)
            DropMissing(board.ByBattle, battles, board.DroppedNationSets);
    }

    private static void DropMissing<T>(Dictionary<int, T> table, List<LandBattle> battles, List<int> dropped)
    {
        dropped.Clear();
        foreach (var id in table.Keys)
        {
            var live = false;
            for (var i = 0; i < battles.Count; i++)
                if (battles[i].Id == id) { live = true; break; }
            if (!live) dropped.Add(id);
        }
        for (var i = 0; i < dropped.Count; i++) table.Remove(dropped[i]);
    }

    /// <summary>
    /// This campaign's index. Rebuilt only when a capture in this campaign has moved
    /// someone, which keeps it as truthful as walking every division and costs one pass
    /// over the army list instead of one per battle. Another campaign's rebuild does not
    /// clear these containers. A fresh index starts stale, so the first look builds it.
    /// While the day's battles are still reading occupancy, a stale index patches the
    /// province slots instead of rebuilding the war buckets and every other list.
    /// </summary>
    private static void EnsureIndexed(Campaign campaign)
    {
        var index = UseArmyIndex(campaign);
        if (!index.ProvinceStale) return;
        if (index.DeferProvinceRebuild)
        {
            if (!index.ProvinceSlotsCurrent) SyncProvinceMembership(campaign, index);
            index.ProvinceSlotsCurrent = true;
            return;
        }
        IndexArmies(campaign);
    }

    // The provinces formations actually left or entered, in the order the army list
    // would give a full rebuild. Other province lists are left alone, so a later battle
    // of this day still reads the same slot it would have read after a rebuild.
    private static void SyncProvinceMembership(Campaign campaign, ArmyIndex index)
    {
        foreach (var list in index.ProvinceScratch.Values) list.Clear();
        index.ProvinceScratchFilled.Clear();
        var armies = campaign.Armies;
        for (var i = 0; i < armies.Count; i++)
        {
            var army = armies[i];
            var province = army.ProvinceId;
            if (province <= 0) continue;
            if (!index.ProvinceScratch.TryGetValue(province, out var desired))
                index.ProvinceScratch[province] = desired = new List<Army>();
            if (desired.Count == 0) index.ProvinceScratchFilled.Add(province);
            desired.Add(army);
        }

        foreach (var province in index.ProvinceScratchFilled)
        {
            var desired = index.ProvinceScratch[province];
            if (province >= index.ByProvince.Length)
                Array.Resize(ref index.ByProvince, Math.Max(province + 1, (campaign.ProvinceMap?.ProvinceCount ?? 0) + 1));
            var here = index.ByProvince[province] ??= new List<Army>();
            if (!SameSlot(here, desired))
            {
                here.Clear();
                for (var i = 0; i < desired.Count; i++) here.Add(desired[i]);
            }
            if (here.Count > 0 && !index.ProvincesHeld.Contains(province)) index.ProvincesHeld.Add(province);
        }

        for (var i = index.ProvincesHeld.Count - 1; i >= 0; i--)
        {
            var province = index.ProvincesHeld[i];
            if (index.ProvinceScratchFilled.Contains(province)) continue;
            if ((uint)province < (uint)index.ByProvince.Length && index.ByProvince[province] is { } slot)
                slot.Clear();
            index.ProvincesHeld.RemoveAt(i);
        }
    }

    private static bool SameSlot(List<Army> live, List<Army> desired)
    {
        if (live.Count != desired.Count) return false;
        for (var i = 0; i < live.Count; i++)
            if (!ReferenceEquals(live[i], desired[i])) return false;
        return true;
    }

    private static Dictionary<(int WarId, int ProvinceId), LandBattle> EnsureActiveBattles(Campaign campaign)
    {
        var index = UseArmyIndex(campaign);
        var battles = campaign.Battles;
        if (!index.ActiveBattlesDirty && index.ActiveBattlesCount == battles.Count)
            return index.ActiveBattlesByKey;
        var map = index.ActiveBattlesByKey;
        map.Clear();
        for (var i = 0; i < battles.Count; i++)
        {
            var candidate = battles[i];
            if (!candidate.Ended) map.TryAdd((candidate.WarId, candidate.ProvinceId), candidate);
        }
        index.ActiveBattlesCount = battles.Count;
        index.ActiveBattlesDirty = false;
        return map;
    }

    // Per-campaign occupation census and battle scratch.
    // Filled and emptied around one synchronous call, so it belongs to the stepping thread.
    [ThreadStatic] private static Army[] _singleAdvancing;
    private static Army[] SingleAdvancing => _singleAdvancing ??= new Army[1];

    [ThreadStatic] private static int[] _homeCountsScratch;

    internal static void MeasureOccupation(Campaign campaign)
    {
        if (campaign is null) return;
        var index = UseArmyIndex(campaign);
        var topology = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        if (topology is null || controllers is null)
        {
            index.HomeProvinces.Clear();
            index.OccupiedPairs.Clear();
            return;
        }
        var count = topology.ProvinceCount;
        if (ReferenceEquals(index.LastOccupationMapIdentity, topology.CacheIdentity) &&
            index.LastOccupationCount == count &&
            index.LastOccupationMapRevision == campaign.MapRevision &&
            index.LastOccupationControllers.Length > count &&
            controllers.Length > count &&
            controllers.AsSpan(1, count).SequenceEqual(index.LastOccupationControllers.AsSpan(1, count)))
        {
            return;
        }
        index.HomeProvinces.Clear();
        index.OccupiedPairs.Clear();
        var homeToNation = topology.ProvinceToNation;
        if (index.LastOccupationControllers.Length <= count)
            index.LastOccupationControllers = new ushort[count + 1];
        Array.Copy(controllers, 1, index.LastOccupationControllers, 1, count);
        index.LastOccupationMapIdentity = topology.CacheIdentity;
        index.LastOccupationCount = count;
        index.LastOccupationMapRevision = campaign.MapRevision;
        if (Kernels.NativeProvinceGraph.ForMap(topology)?.TryOccupationCensus(
                homeToNation, controllers, count,
                out var homeKeys, out var homeCounts, out var occPairs, out var occCounts) == true)
        {
            index.HomeProvinces.EnsureCapacity(homeKeys.Length);
            for (var i = 0; i < homeKeys.Length; i++)
                index.HomeProvinces[homeKeys[i]] = homeCounts[i];
            index.OccupiedPairs.EnsureCapacity(occPairs.Length);
            for (var i = 0; i < occPairs.Length; i++)
            {
                var pair = occPairs[i];
                var key = ((long)(pair >> 16) << 32) | (pair & 0xFFFFu);
                index.OccupiedPairs[key] = occCounts[i];
            }
            return;
        }
        var maxOrig = 0;
        for (var p = 1; p <= count; p++)
        {
            var orig = homeToNation[p];
            if (orig > maxOrig) maxOrig = orig;
        }
        var homes = _homeCountsScratch;
        if (homes is null || homes.Length <= maxOrig)
            _homeCountsScratch = homes = new int[Math.Max(maxOrig + 1, 2048)];
        else
            Array.Clear(homes, 0, maxOrig + 1);
        for (var province = 1; province <= count; province++)
        {
            var original = homeToNation[province];
            if (original == 0) continue;
            homes[original]++;
            var controller = controllers[province];
            if (controller == 0 || controller == original) continue;
            var key = ((long)original << 32) | controller;
            index.OccupiedPairs[key] = index.OccupiedPairs.GetValueOrDefault(key) + 1;
        }
        for (var orig = 1; orig <= maxOrig; orig++)
            if (homes[orig] > 0) index.HomeProvinces[(ushort)orig] = homes[orig];
    }

    private static int Occupied(Campaign campaign, ushort original, ushort by) =>
        IndexOf(campaign)?.OccupiedPairs.GetValueOrDefault(((long)original << 32) | by) ?? 0;

    private static void IndexWars(Campaign campaign)
    {
        var index = UseArmyIndex(campaign);
        index.WarById.Clear();
        var live = LiveWars(campaign);
        for (var indexWar = 0; indexWar < live.Count; indexWar++)
        {
            var war = live[indexWar];
            if (war.Ended) continue;
            index.WarById[war.Id] = war;
        }
    }

    private static void IndexArmies(Campaign campaign)
    {
        var index = UseArmyIndex(campaign);
        InvalidateCoverCache(campaign);
        for (var pi = 0; pi < index.ProvincesHeld.Count; pi++)
            index.ByProvince[index.ProvincesHeld[pi]].Clear();
        index.ProvincesHeld.Clear();
        foreach (var list in index.ByWar.Values) list.Clear();
        index.IndexedArmies.Clear();
        index.ByIdStale = true;
        index.ActiveBattlesDirty = true;
        var armies = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(campaign.Armies);
        var defaultCap = (campaign.ProvinceMap?.ProvinceCount ?? 0) + 1;
        for (var i = 0; i < armies.Length; i++)
        {
            var army = armies[i];
            index.IndexedArmies.Add(army);
            var province = army.ProvinceId;
            if (province > 0)
            {
                if (province >= index.ByProvince.Length)
                    Array.Resize(ref index.ByProvince, Math.Max(province + 1, defaultCap));
                var here = index.ByProvince[province] ??= new List<Army>();
                if (here.Count == 0) index.ProvincesHeld.Add(province);
                here.Add(army);
            }
            if (army.AssignedWarId < 0) continue;
            if (!index.ByWar.TryGetValue(army.AssignedWarId, out var fighting))
                index.ByWar[army.AssignedWarId] = fighting = new List<Army>();
            fighting.Add(army);
        }
        index.ProvinceStale = false;
        index.ProvinceSlotsCurrent = true;
        index.FullRebuilds++;
    }

    /// <summary>
    /// Rebuilds this campaign's army index. It does not move a formation or rewrite an
    /// order. A second campaign's rebuild cannot clear these lists.
    /// </summary>
    internal static void RebuildArmyIndex(Campaign campaign)
    {
        if (campaign is null) return;
        IndexArmies(campaign);
        IndexWars(campaign);
    }

    /// <summary>How many times this campaign's whole army index has been rebuilt.</summary>
    internal static int ArmyIndexRebuilds(Campaign campaign) => IndexOf(campaign)?.FullRebuilds ?? 0;

    /// <summary>
    /// The day's battles are about to read who stands where. A capture patches province
    /// slots and does not rebuild the whole index until <see cref="ReleaseBattleOccupancy"/>.
    /// </summary>
    internal static void HoldBattleOccupancy(Campaign campaign)
    {
        if (campaign is null) return;
        UseArmyIndex(campaign).DeferProvinceRebuild = true;
    }

    /// <summary>
    /// The day's battles have been read. A capture that was held back rebuilds the whole
    /// index once. It does not move a formation or rewrite an order.
    /// </summary>
    internal static void ReleaseBattleOccupancy(Campaign campaign)
    {
        if (campaign is null) return;
        var index = UseArmyIndex(campaign);
        index.DeferProvinceRebuild = false;
        if (index.ProvinceStale) IndexArmies(campaign);
    }

    /// <summary>A capture moved formations in this campaign. Another campaign's capture does not set the flag.</summary>
    internal static void NoteFormationsMoved(Campaign campaign) => MarkIndexStale(campaign);

    /// <summary>Who a battle of this day would see standing in the province, in index order.</summary>
    internal static int[] BattleOccupancy(Campaign campaign, int province)
    {
        if (campaign is null) return Array.Empty<int>();
        EnsureIndexed(campaign);
        var here = InProvince(province);
        var ids = new int[here.Count];
        for (var i = 0; i < here.Count; i++) ids[i] = here[i].Id;
        return ids;
    }

    /// <summary>Wars by id from the last rebuild of this campaign. Null when it has not rebuilt.</summary>
    internal static IReadOnlyDictionary<int, StrategicWar> IndexedWarById(Campaign campaign) => IndexOf(campaign)?.WarById;

    /// <summary>Home province counts by map index from the last occupation census of this campaign.</summary>
    internal static IReadOnlyDictionary<ushort, int> IndexedHomeProvinces(Campaign campaign) => IndexOf(campaign)?.HomeProvinces;

    /// <summary>Occupied province pair counts from the last occupation census of this campaign.</summary>
    internal static IReadOnlyDictionary<long, int> IndexedOccupiedPairs(Campaign campaign) => IndexOf(campaign)?.OccupiedPairs;

    /// <summary>Map flags on the attacking side of the last side-map fill for this campaign.</summary>
    internal static IReadOnlySet<ushort> IndexedAttackerMaps(Campaign campaign) => IndexOf(campaign)?.AttackerMaps;

    /// <summary>Map flags on the defending side of the last side-map fill for this campaign.</summary>
    internal static IReadOnlySet<ushort> IndexedDefenderMaps(Campaign campaign) => IndexOf(campaign)?.DefenderMaps;

    /// <summary>Map flags on either side of the last side-map fill for this campaign.</summary>
    internal static IReadOnlySet<ushort> IndexedBelligerentMaps(Campaign campaign) => IndexOf(campaign)?.BelligerentMaps;

    /// <summary>
    /// Whose ground counts as each side's, for this campaign and this war. The next war of
    /// this campaign reuses the sets. Another campaign's fill cannot clear them.
    /// </summary>
    internal static void IndexSideMaps(Campaign campaign, StrategicWar war)
    {
        if (campaign is null || war is null) return;
        var index = UseArmyIndex(campaign);
        index.AttackerMaps.Clear();
        index.DefenderMaps.Clear();
        WarCoalition.FillControllers(campaign, war, true, index.AttackerMaps);
        WarCoalition.FillControllers(campaign, war, false, index.DefenderMaps);
        // Added one by one in the same order UnionWith used: UnionWith walks its argument as an
        // IEnumerable and boxed an enumerator twice for every war in every step.
        var belligerents = index.BelligerentMaps;
        belligerents.Clear();
        foreach (var map in index.AttackerMaps) belligerents.Add(map);
        foreach (var map in index.DefenderMaps) belligerents.Add(map);
        index.BelligerentSnapshot = null;
    }

    /// <summary>War buckets from the last rebuild of this campaign. Null when it has not rebuilt.</summary>
    internal static Dictionary<int, List<Army>> IndexedWars(Campaign campaign) => IndexOf(campaign)?.ByWar;

    /// <summary>Armies the last rebuild placed in this war. Null when this campaign has no such bucket.</summary>
    internal static IReadOnlyList<Army> IndexedWarArmies(Campaign campaign, int warId)
    {
        var index = IndexOf(campaign);
        if (index is null || !index.ByWar.TryGetValue(warId, out var list)) return null;
        return list;
    }

    /// <summary>Province slots from the last rebuild. Null when this campaign has not rebuilt.</summary>
    internal static List<Army>[] IndexedProvinceSlots(Campaign campaign) => IndexOf(campaign)?.ByProvince;

    /// <summary>Armies the last rebuild placed in this province. Null when that slot was never filled.</summary>
    internal static IReadOnlyList<Army> IndexedProvinceArmies(Campaign campaign, int province)
    {
        var slots = IndexOf(campaign)?.ByProvince;
        if (slots is null || province <= 0 || province >= slots.Length) return null;
        return slots[province];
    }

    /// <summary>Divisions by id for this campaign. Null when it has not rebuilt. Fills the table on first ask.</summary>
    internal static Dictionary<int, Army> IndexedById(Campaign campaign)
    {
        var index = IndexOf(campaign);
        if (index is null) return null;
        FillById(index);
        return index.ById;
    }

}
