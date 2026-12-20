using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// What an awkward border is worth to the AI's judgement of a war with the neighbour on the
    /// other side of it (BorderShape.Grievance, 0..1). Both sides count it: the one whose land is
    /// a pocket wants a way through, the one around it wants the pocket.
    /// </summary>
    public float AiBorderAppetite { get; set; } = 0.35f;
    /// <summary>What a rump of a country we took ground from is worth to the AI's war judgement (AiJudgement "finish the rump").</summary>
    public float AiRumpAppetite { get; set; } = 0.45f;
    /// <summary>Tension a week between two countries per unit of their border grievance, up to the cap.</summary>
    public float BorderGrievanceTension { get; set; } = 0.6f;
    public float BorderGrievanceTensionCap { get; set; } = 45f;
    /// <summary>A region counts as wrapped by a neighbour when at least this share of its land border is that neighbour's.</summary>
    public float BorderWrapShare { get; set; } = 0.7f;
    /// <summary>
    /// A border exactly as the January 2024 map drew it is nobody's grievance: Alaska inside
    /// Canada's land border, Sabah and Sarawak against Kalimantan, Kaliningrad - states have lived
    /// with these shapes for generations, and the coarse region map makes many more of them than
    /// the real world has. Only a shape the campaign itself made - a war's new line, a secession,
    /// a sale - is resented. Off, every wrapped region counts, as before.
    /// </summary>
    public bool BorderShapeIgnoresDrawnBorders { get; set; } = true;
}

/// <summary>
/// Borders a government cannot live with: a region of the neighbour that juts into ours or sits
/// inside it (an enclave, a salient), and a region of ours that the neighbour has cut off from
/// the rest of the country or squeezed to a corridor. Real states fight over less - Nagorno-
/// Karabakh, the Fergana valley's enclaves, the Suwałki gap - and a map left with a corridor deep
/// into a neighbour after a war is a war waiting for its next round. Read from ownership only
/// (the map's administrative shape), counted for every pair the same way.
/// </summary>
public static class BorderShape
{
    // Grievances are a function of who owns each region, not of who is standing on a province
    // tonight. A long war changes the controller every day and used to rebuild this table,
    // including a walk of every province into a fresh list per region, for an answer that
    // had not changed. Owner changes invalidate grievances. Only a change in province
    // membership (including an in-place split or reunion) invalidates the region lists.
    // One board per campaign: the old static dictionaries were wiped by the next world.
    private sealed class Board
    {
        public object Membership;
        public int Revision = int.MinValue;
        public readonly Dictionary<long, float> Grievances = new();
        // The same sums before the cap at 1, so a hypothetical change can be added to them exactly.
        public readonly Dictionary<long, float> RawGrievances = new();
        public readonly Dictionary<int, int> OwnerOf = new();
        // Each region's provinces, and whether a region was a given country's on the 2024 map.
        public readonly Dictionary<int, List<int>> ProvincesOf = new();
        public readonly Dictionary<long, bool> DrawnFor = new();
        public readonly List<int> Stale = new();
    }

    private static readonly ConditionalWeakTable<Campaign, Board> Boards = new();

    /// <summary>How many times the province lists have been rebuilt. The rule test reads it.</summary>
    internal static int ShapeBuilds { get; private set; }

    /// <summary>This campaign's province lists, or null before the first ask.</summary>
    internal static Dictionary<int, List<int>> ProvinceLists(Campaign campaign) =>
        campaign is not null && Boards.TryGetValue(campaign, out var board) ? board.ProvincesOf : null;

    /// <summary>How much this country resents the shape of its border with that one, 0..1.</summary>
    public static float Grievance(Campaign c, Nation nation, Nation other)
    {
        if (c?.ProvinceMap is null || nation is null || other is null || nation.Id == other.Id) return 0f;
        var board = Ensure(c);
        return board.Grievances.GetValueOrDefault(Key(nation.MapIndex, other.MapIndex));
    }

    private static long Key(int a, int b) => ((long)a << 32) | (uint)b;

    private static Board Ensure(Campaign c)
    {
        var board = Boards.GetOrCreateValue(c);
        foreach (var _ in EnsureStages(c)) { }
        return board;
    }

    internal static IEnumerable<int> EnsureStages(Campaign c)
    {
        if (c?.ProvinceMap is null) yield break;
        var board = Boards.GetOrCreateValue(c);
        var map = c.ProvinceMap;
        var membership = map.StateMembershipKey;
        if (ReferenceEquals(board.Membership, membership) && board.Revision == c.OwnershipRevision) yield break;
        if (!ReferenceEquals(board.Membership, membership))
        {
            foreach (var list in board.ProvincesOf.Values) list.Clear();
            for (var p = 1; p <= map.ProvinceCount; p++)
            {
                int region = map.ProvinceToState[p];
                if (region == 0) continue;
                if (!board.ProvincesOf.TryGetValue(region, out var list))
                    board.ProvincesOf[region] = list = new List<int>();
                list.Add(p);
            }
            board.Stale.Clear();
            foreach (var (region, list) in board.ProvincesOf)
                if (list.Count == 0) board.Stale.Add(region);
            foreach (var region in board.Stale) board.ProvincesOf.Remove(region);
            board.Membership = membership;
            yield return 0;
        }
        ShapeBuilds++;
        board.Grievances.Clear();
        board.RawGrievances.Clear();
        board.OwnerOf.Clear();
        board.DrawnFor.Clear();
        foreach (var state in c.States)
            if (state.NationMapIndex > 0 && !state.Unclaimed && !LakeRegions.IsWaterState(state))
                board.OwnerOf[state.MapIndex] = state.NationMapIndex;
        var wrap = M.Clamp(c.Defines.BorderWrapShare, 0.5f, 1f);
        var lengths = new Dictionary<int, int>();
        var scanned = 0;
        foreach (var (region, owner) in board.OwnerOf)
        {
            if (++scanned % 256 == 0) yield return 0;
            // The region's land border, by owner.
            lengths.Clear();
            var total = 0; var own = 0;
            foreach (var (next, edges) in TerritorialCoherence.RegionBorders(c, region))
            {
                if (!board.OwnerOf.TryGetValue(next, out var by)) continue;   // sea, lakes, nobody's
                total += edges;
                if (by == owner) own += edges;
                else lengths[by] = lengths.GetValueOrDefault(by) + edges;
            }
            if (total <= 0) continue;
            foreach (var (neighbour, edges) in lengths)
            {
                var share = edges / (float)total;
                if (share < wrap) continue;
                if (AsDrawn(board, c, region, owner, neighbour, null)) continue;
                // Wrapped by the neighbour: the neighbour wants it, and if it hangs on to the rest
                // of its own country by a thread (or not at all) its owner wants a way through.
                Add(board, neighbour, owner, 1f / 3f);
                var thread = own / (float)total;
                if (thread < 0.2f) Add(board, owner, neighbour, thread <= 0f ? 1f / 3f : 1f / 6f);
            }
        }
        board.Revision = c.OwnershipRevision;
    }

    private static void Add(Board board, int nationMapIndex, int otherMapIndex, float amount)
    {
        var key = Key(nationMapIndex, otherMapIndex);
        board.Grievances[key] = MathF.Min(1f, board.Grievances.GetValueOrDefault(key) + amount);
        board.RawGrievances[key] = board.RawGrievances.GetValueOrDefault(key) + amount;
    }

    /// <summary>
    /// What one region adds to the grievance of <paramref name="nation"/> against <paramref name="other"/>
    /// (map indices), with ownership read through <paramref name="ownerOf"/> - today's map or a
    /// map with a few regions handed over. Exactly the two rules of <see cref="Ensure"/>: a region of
    /// the other's wrapped by ours, a region of ours wrapped by theirs and cut off from the rest.
    /// </summary>
    /// <summary>
    /// Whether a region was its owner's on the 2024 map, by its provinces (three in five), asked of
    /// the bookmark file the map was drawn with and kept until the map changes.
    /// </summary>
    private static bool Drawn(Board board, Campaign c, int region, int ownerMapIndex)
    {
        var key = Key(region, ownerMapIndex);
        if (board.DrawnFor.TryGetValue(key, out var known)) return known;
        var drawn = false;
        if (c.NationsByMapIndex().TryGetValue((ushort)ownerMapIndex, out var owner) && board.ProvincesOf.TryGetValue(region, out var provinces) && provinces.Count > 0)
        {
            var authored = ProvinceOwnership.ProvinceSetOf(owner.Tag);
            var held = 0;
            foreach (var province in provinces) if (authored.Contains(province)) held++;
            drawn = held * 5 >= provinces.Count * 3;
        }
        board.DrawnFor[key] = drawn;
        return drawn;
    }

    /// <summary>
    /// Whether a region wrapped by a neighbour is wrapped exactly as the 2024 map drew it: the
    /// region was its owner's then, and every neighbouring region the wrapper now holds was the
    /// wrapper's then. Such a shape is how the two states were drawn, not a wound.
    /// </summary>
    private static int OwnerOfRegion(Board board, Dictionary<int, int> moved, int region) =>
        moved is not null && moved.TryGetValue(region, out var to) ? to : board.OwnerOf.GetValueOrDefault(region);

    private static bool AsDrawn(Board board, Campaign c, int region, int owner, int wrapper, Dictionary<int, int> moved)
    {
        if (!c.Defines.BorderShapeIgnoresDrawnBorders || !Drawn(board, c, region, owner)) return false;
        foreach (var next in TerritorialCoherence.RegionBorders(c, region).Keys)
            if (OwnerOfRegion(board, moved, next) == wrapper && !Drawn(board, c, next, wrapper)) return false;
        return true;
    }

    private static float Contribution(Board board, Campaign c, int region, int nation, int other,
        Dictionary<int, int> moved, float wrap)
    {
        var owner = OwnerOfRegion(board, moved, region);
        if (owner != nation && owner != other) return 0f;
        var total = 0; var own = 0; var byOther = 0; var byNation = 0;
        foreach (var (next, edges) in TerritorialCoherence.RegionBorders(c, region))
        {
            var by = OwnerOfRegion(board, moved, next);
            if (by <= 0) continue;
            total += edges;
            if (by == owner) own += edges;
            else if (by == nation) byNation += edges;
            else if (by == other) byOther += edges;
        }
        if (total <= 0) return 0f;
        if (owner == other) return byNation / (float)total >= wrap && !AsDrawn(board, c, region, owner, nation, moved) ? 1f / 3f : 0f;
        if (byOther / (float)total < wrap || AsDrawn(board, c, region, owner, other, moved)) return 0f;
        var thread = own / (float)total;
        return thread >= 0.2f ? 0f : thread <= 0f ? 1f / 3f : 1f / 6f;
    }

    [ThreadStatic] private static Dictionary<int, int> _reliefMovedScratch;
    [ThreadStatic] private static HashSet<int> _reliefAffectedScratch;
    [ThreadStatic] private static Dictionary<int, int> _pocketByScratch;

    /// <summary>
    /// How much of its grievance against <paramref name="other"/> a country would be rid of if it
    /// gained <paramref name="gain"/> from it and gave it <paramref name="yield"/>: grievance now
    /// minus grievance after, -1..1. Negative when a package makes the border worse - a new pocket,
    /// a new salient. Only the regions handed over and their neighbours change shape, so only they
    /// are weighed again.
    /// </summary>
    public static float Relief(Campaign c, Nation nation, Nation other, IEnumerable<int> gain, IEnumerable<int> yield)
    {
        if (c?.ProvinceMap is null || nation is null || other is null || nation.Id == other.Id) return 0f;
        if ((gain is null || (gain is int[] ga && ga.Length == 0)) &&
            (yield is null || (yield is int[] ya && ya.Length == 0)))
            return 0f;
        var board = Ensure(c);
        var moved = _reliefMovedScratch ??= new Dictionary<int, int>();
        moved.Clear();
        if (gain is int[] gainArr)
        {
            for (var i = 0; i < gainArr.Length; i++)
            {
                var id = gainArr[i];
                if (board.OwnerOf.GetValueOrDefault(id) == other.MapIndex) moved[id] = nation.MapIndex;
            }
        }
        else if (gain is not null)
        {
            foreach (var id in gain)
                if (board.OwnerOf.GetValueOrDefault(id) == other.MapIndex) moved[id] = nation.MapIndex;
        }
        if (yield is int[] yieldArr)
        {
            for (var i = 0; i < yieldArr.Length; i++)
            {
                var id = yieldArr[i];
                if (board.OwnerOf.GetValueOrDefault(id) == nation.MapIndex) moved[id] = other.MapIndex;
            }
        }
        else if (yield is not null)
        {
            foreach (var id in yield)
                if (board.OwnerOf.GetValueOrDefault(id) == nation.MapIndex) moved[id] = other.MapIndex;
        }
        if (moved.Count == 0) return 0f;
        var affected = _reliefAffectedScratch ??= new HashSet<int>();
        affected.Clear();
        foreach (var id in moved.Keys)
        {
            affected.Add(id);
            foreach (var next in TerritorialCoherence.RegionBorders(c, id).Keys) affected.Add(next);
        }
        var wrap = M.Clamp(c.Defines.BorderWrapShare, 0.5f, 1f);
        var before = 0f; var after = 0f;
        foreach (var r in affected)
        {
            before += Contribution(board, c, r, nation.MapIndex, other.MapIndex, null, wrap);
            after += Contribution(board, c, r, nation.MapIndex, other.MapIndex, moved, wrap);
        }
        var raw = board.RawGrievances.GetValueOrDefault(Key(nation.MapIndex, other.MapIndex));
        return MathF.Min(1f, raw) - M.Clamp(raw - before + after, 0f, 1f);
    }

    /// <summary>
    /// The regions behind a grievance: <paramref name="wanted"/>, the other's regions wrapped by
    /// this country (the enclave, the salient it wants), and <paramref name="pockets"/>, this
    /// country's own regions wrapped by the other and cut off from the rest (the piece it cannot
    /// hold). Both ordered by region id.
    /// </summary>
    public static void Awkward(Campaign c, Nation nation, Nation other, List<int> wanted, List<int> pockets)
    {
        wanted.Clear(); pockets.Clear();
        if (c?.ProvinceMap is null || nation is null || other is null || nation.Id == other.Id) return;
        var board = Ensure(c);
        var wrap = M.Clamp(c.Defines.BorderWrapShare, 0.5f, 1f);
        foreach (var (region, owner) in board.OwnerOf)
        {
            if (owner != nation.MapIndex && owner != other.MapIndex) continue;
            if (Contribution(board, c, region, nation.MapIndex, other.MapIndex, null, wrap) <= 0f) continue;
            (owner == other.MapIndex ? wanted : pockets).Add(region);
        }
        wanted.Sort(); pockets.Sort();
    }

    /// <summary>Whether a region is a pocket: wrapped by one neighbour and all but cut off from its owner's other land.</summary>
    public static bool IsCutOffPocket(Campaign c, ScenarioState state)
    {
        if (c?.ProvinceMap is null || state is null) return false;
        var board = Ensure(c);
        if (!board.OwnerOf.TryGetValue(state.MapIndex, out var owner)) return false;
        var wrap = M.Clamp(c.Defines.BorderWrapShare, 0.5f, 1f);
        var total = 0; var own = 0;
        var by = _pocketByScratch ??= new Dictionary<int, int>();
        by.Clear();
        foreach (var (next, edges) in TerritorialCoherence.RegionBorders(c, state.MapIndex))
        {
            if (!board.OwnerOf.TryGetValue(next, out var holder)) continue;
            total += edges;
            if (holder == owner) own += edges; else by[holder] = by.GetValueOrDefault(holder) + edges;
        }
        if (total <= 0 || own / (float)total >= 0.2f) return false;
        foreach (var (holder, edges) in by)
            if (edges / (float)total >= wrap && !AsDrawn(board, c, state.MapIndex, owner, holder, null)) return true;
        return false;
    }

    /// <summary>Every pair with a grievance, as (nation map index, other map index, grievance) - for benches and readers.</summary>
    public static List<(int Nation, int Other, float Grievance)> Pairs(Campaign c)
    {
        var result = new List<(int, int, float)>();
        if (c?.ProvinceMap is null) return result;
        var board = Ensure(c);
        foreach (var (key, grievance) in board.Grievances)
            if (grievance > 0f) result.Add(((int)(key >> 32), (int)(key & 0xFFFFFFFF), grievance));
        result.Sort((a, b) => b.Item3 != a.Item3 ? b.Item3.CompareTo(a.Item3) : a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : a.Item2.CompareTo(b.Item2));
        return result;
    }

    /// <summary>The countries this one has a border grievance against, worst first.</summary>
    public static List<(int OtherMapIndex, float Grievance)> Against(Campaign c, Nation nation)
    {
        var result = new List<(int, float)>();
        if (c?.ProvinceMap is null || nation is null) return result;
        var board = Ensure(c);
        foreach (var (key, grievance) in board.Grievances)
            if (grievance > 0f && (int)(key >> 32) == nation.MapIndex) result.Add(((int)(key & 0xFFFFFFFF), grievance));
        result.Sort((a, b) => b.Item2 != a.Item2 ? b.Item2.CompareTo(a.Item2) : a.Item1.CompareTo(b.Item1));
        return result;
    }

    /// <summary>Weekly: a border nobody can live with keeps the two governments on edge.</summary>
    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    /// <summary>The same weekly grievance pass, yielded between batches of borders.</summary>
    public static IEnumerable<int> TickStages(Campaign c)
    {
        if (!c.StepOpensNewDay || c.ElapsedDays % 7 != 3 || c.Defines.BorderGrievanceTension <= 0f || c.ProvinceMap is null) yield break;
        var board = Ensure(c);
        var byIndex = c.NationsByMapIndex();
        var scanned = 0;
        foreach (var (key, grievance) in board.Grievances)
        {
            if (++scanned % 256 == 0) yield return 0;
            if (grievance <= 0f) continue;
            if (!byIndex.TryGetValue((ushort)(key >> 32), out var nation) || !byIndex.TryGetValue((ushort)(key & 0xFFFFFFFF), out var other)) continue;
            if (nation.Movement is not null || other.Movement is not null) continue;
            var relation = CampaignDiplomacy.Get(c, nation.Id, other.Id);
            if (relation is null || relation.Tension >= c.Defines.BorderGrievanceTensionCap) continue;
            relation.Tension = MathF.Min(c.Defines.BorderGrievanceTensionCap, relation.Tension + grievance * c.Defines.BorderGrievanceTension);
        }
    }
}
