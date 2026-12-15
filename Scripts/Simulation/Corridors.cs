using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>How often a country looks at its detached pieces, in days (staggered by country).</summary>
    public int CorridorReviewDays { get; set; } = 60;
    /// <summary>A detached piece smaller than this many provinces is not worth a negotiation.</summary>
    public int CorridorMinimumProvinces { get; set; } = 3;
    /// <summary>The longest corridor, in foreign provinces, a country will try to buy.</summary>
    public int CorridorMaxProvinces { get; set; } = 14;
    /// <summary>How much of its treasury a country will spend on a corridor.</summary>
    public float CorridorTreasuryShare { get; set; } = 0.45f;
    /// <summary>A refused or failed approach is not repeated to the same country for this many days.</summary>
    public int CorridorRetryDays { get; set; } = 540;
    /// <summary>A detached scrap smaller than a corridor, and not the 2024 map, may still be sold.</summary>
    public int BorderTidyMaxProvinces { get; set; } = 2;
    /// <summary>The largest detached piece, in provinces, that may be traded for the neighbour's own.</summary>
    public int EnclaveSwapMaxProvinces { get; set; } = 4;
}

/// <summary>
/// A country cut in two tries to make itself whole again: buy the ground between, or sell the
/// piece that cannot be joined.
///
/// Wars and secessions leave countries in pieces - Turkey holding a district by Baku, a region
/// taken across a neighbour that never fell. A government does not leave that alone: the piece
/// cannot be supplied, defended or governed as the rest is, and every map it prints says so. So
/// every two months each country looks at its land for parts not joined to the rest by land,
/// and for each finds the shortest way through its neighbours' ground back to the rest. A
/// corridor short enough to buy is asked for at the price its holder would take
/// (Ultimatum.CashToBalance) - a player receives it in the diplomatic inbox, a government
/// answers at once. A piece too far to join is offered to the neighbour around it instead.
///
/// An automatic exchange or sale must also respect acquired land and a live land link
/// through occupied provinces. Explicit offers still follow the ordinary deal rules.
/// Only pieces the country did not hold in January 2024: Kaliningrad, Nakhchivan and Alaska
/// are how those states were drawn, not wounds to be closed.
/// </summary>
public static partial class Corridors
{
    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, List<Nation>> _tickNationsScratches = new();

    /// <summary>The same corridor pass, yielded between batches of countries.</summary>
    public static IEnumerable<int> TickStages(Campaign c)
    {
        if (c is null || !MechanicFeatures.SystemEnabled(c, nameof(Corridors))) yield break;
        if (c.ProvinceMap is null || c.ProvinceController is null) yield break;
        var every = Math.Max(7, c.Defines.CorridorReviewDays);
        var nations = _tickNationsScratches.GetOrCreateValue(c);
        nations.Clear();
        var src = c.Nations;
        for (var i = 0; i < src.Count; i++)
        {
            var n = src[i];
            if ((c.ElapsedDays + (long)n.Id * 11) % every != 0) continue;
            if (n.IsHuman && !Delegation.Holds(n, Delegation.Diplomacy)) continue;
            if (n.Movement is not null || n.IsSubject || n.Population <= 0) continue;
            nations.Add(n);
        }
        if (nations.Count == 0) yield break;
        try
        {
            foreach (var _ in EnsurePoresStages(c)) yield return 0;
            if (Campaign.StageOverdue()) yield return 0;
            for (var i = 0; i < nations.Count; i++)
            {
                if (i > 0 && Campaign.StageOverdue()) yield return 0;
                var nation = nations[i];
                foreach (var _ in EnsurePoresStages(c)) yield return 0;
                if (Campaign.StageOverdue()) yield return 0;
                foreach (var _ in ReviewStages(c, nation)) yield return 0;
            }
        }
        finally
        {
            nations.Clear();
        }
    }

    private static IEnumerable<int> ReviewStages(Campaign c, Nation nation)
    {
        var exchangeState = new ExchangeStageResult();
        foreach (var _ in TryExchangeStages(c, nation, exchangeState)) yield return 0;
        if (exchangeState.Submitted) yield break;
        if (Campaign.StageOverdue()) yield return 0;
        var parts = GetOrderedPieces(c, nation);
        if (parts.Count >= 2)
        {
            var authored = ProvinceOwnership.ProvinceSetOf(nation.Tag);
            var main = parts[0];
            var joinState = new JoinStageResult();
            for (var i = 1; i < parts.Count; i++)
            {
                if (i > 1 && Campaign.StageOverdue()) yield return 0;
                var piece = parts[i];
                if (Authored(piece, authored)) continue;
                var tidy = Math.Max(1, c.Defines.BorderTidyMaxProvinces);
                if (piece.Count < Math.Max(1, c.Defines.CorridorMinimumProvinces))
                {
                    if (piece.Count <= tidy)
                    {
                        joinState.Reset();
                        foreach (var _ in TrySellStages(c, nation, piece, joinState)) yield return 0;
                        if (joinState.Submitted) yield break;
                    }
                    continue;
                }
                joinState.Reset();
                foreach (var _ in TryJoinStages(c, nation, piece, main, joinState)) yield return 0;
                if (joinState.Submitted) yield break;
            }
        }
        if (Campaign.StageOverdue()) yield return 0;
        TryBuyPores(c, nation);
    }

    private static void Review(Campaign c, Nation nation)
    {
        foreach (var _ in ReviewStages(c, nation)) { }
    }

    /// <summary>
    /// An owner-only component is not proof of isolation. Do not trade away a region
    /// acquired in this campaign, or a pocket reached across land the owner controls.
    /// This is a policy for automatic proposals, never a veto on a negotiated deal.
    /// </summary>
    internal static bool KeepBorderRegion(Campaign c, Nation owner, int region)
    {
        if (c?.ProvinceMap is not { } map || owner is null ||
            c.StateByMapIndex(region) is not { } state || state.NationMapIndex != owner.MapIndex) return false;
        if (RevoltRecovery.DaysLeft(c, owner, state) > 0) return true;
        var parts = GetOrderedPieces(c, owner);
        if (parts.Count < 2) return false;
        var main = parts[0];
        var ground = map.ProvincesOfState(region);
        for (var i = 0; i < ground.Length; i++)
        {
            var p = ground[i];
            if (map.ProvinceToNation[p] != owner.MapIndex || map.IsWater(p) || main.Contains(p)) continue;
            // ChangedHands records the receiving country. Keep an outlying region
            // under its administration even after the initial recovery period ends.
            return state.AcceptanceOf == owner.Id || ControlledPath(c, owner, ground, main);
        }
        return false;
    }

    // The ownership index deliberately survives captures. Read control live here,
    // without modifying that index or teaching diplomacy to count ferries as land.
    private static bool ControlledPath(Campaign c, Nation owner, ReadOnlySpan<int> ground, HashSet<int> main)
    {
        var map = c.ProvinceMap;
        var control = c.ProvinceController;
        if (control is null) return false;
        var seen = new HashSet<int>();
        var queue = new Queue<int>();
        foreach (var start in ground)
        {
            if (start >= control.Length || control[start] != owner.MapIndex || map.IsWater(start) ||
                map.ProvinceToNation[start] != owner.MapIndex || main.Contains(start)) continue;
            if (seen.Add(start)) queue.Enqueue(start);
        }
        while (queue.TryDequeue(out var p))
        {
            foreach (var next in map.LandNeighbors[p])
            {
                if (next <= 0 || next > map.ProvinceCount || next >= control.Length ||
                    control[next] != owner.MapIndex || map.IsWater(next) || !seen.Add(next)) continue;
                if (main.Contains(next)) return true;
                queue.Enqueue(next);
            }
        }
        return false;
    }

    private static bool Authored(HashSet<int> piece, IReadOnlySet<int> authored)
    {
        if (piece.Count == 0) return false;
        var count = 0;
        foreach (var p in piece)
            if (authored.Contains(p))
                count++;
        return count * 10 >= piece.Count * 6;
    }

    /// <summary>One land province of this region, or 0 when the region is not on the map. The index is the same walk as the pores.</summary>
    internal static int FirstProvince(Campaign c, int stateMapIndex)
    {
        if (c?.ProvinceMap is null || stateMapIndex == 0) return 0;
        EnsurePores(c);
        return c.Caches.CorridorPores.FirstProvince.GetValueOrDefault(stateMapIndex);
    }

    [ThreadStatic] private static List<(HashSet<int> Piece, bool HasCapital)> _piecesScratch;
    [ThreadStatic] private static Dictionary<int, int> _describeByHolderScratch;
    [ThreadStatic] private static int[] _corrStampArray;
    [ThreadStatic] private static int[] _corrCost;
    [ThreadStatic] private static int[] _corrFrom;
    [ThreadStatic] private static int[] _corrDeque;
    [ThreadStatic] private static int _corrStamp;
    [ThreadStatic] private static Dictionary<int, HashSet<int>> _joinByHolder;
    [ThreadStatic] private static Stack<HashSet<int>> _joinSetPool;
    [ThreadStatic] private static List<(int Holder, HashSet<int> Regions, int Order)> _joinOrder;
    [ThreadStatic] private static List<int> _corridorPathScratch;
    [ThreadStatic] private static HashSet<int> _describeRegionsSetScratch;
    [ThreadStatic] private static List<int> _describeRegionsListScratch;
    [ThreadStatic] private static Dictionary<int, HashSet<int>> _proposeByHolderScratch;
    [ThreadStatic] private static Dictionary<int, int> _sellAround;
    [ThreadStatic] private static List<(int Buyer, int Count, int Order)> _sellOrder;
    [ThreadStatic] private static Dictionary<int, int> _wholeGroundCounts;
    [ThreadStatic] private static List<int> _wholeResult;

    private sealed class PiecesMemoCache
    {
        public readonly object Gate = new();
        public ProvinceTopology Map;
        public readonly Dictionary<int, (int Capital, List<HashSet<int>> Raw, List<HashSet<int>> Ordered)> ByMap = new();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, PiecesMemoCache> _piecesMemo = new();
    private static readonly IReadOnlyList<HashSet<int>> EmptyPiecesList = Array.Empty<HashSet<int>>();

    /// <summary>
    /// Returns cached capital-first / size-sorted land components for <paramref name="nation"/>.
    /// Keyed on map reference, raw component list instance from <see cref="CampaignCaches.CorridorPoreCache"/>,
    /// and the nation's capital region index so callers inside a single tick never re-sort repeatedly.
    /// </summary>
    internal static IReadOnlyList<HashSet<int>> GetOrderedPieces(Campaign c, Nation nation)
    {
        var map = c?.ProvinceMap;
        if (map is null || nation is null) return EmptyPiecesList;
        EnsurePores(c);
        var poreCache = c.Caches.CorridorPores;
        if (!poreCache.Components.TryGetValue(nation.MapIndex, out var raw) || raw.Count == 0)
            return EmptyPiecesList;
        var memo = _piecesMemo.GetOrCreateValue(c);
        var capital = nation.CapitalStateMapIndex;
        lock (memo.Gate)
        {
            if (!ReferenceEquals(memo.Map, map))
            {
                memo.ByMap.Clear();
                memo.Map = map;
            }
            if (memo.ByMap.TryGetValue(nation.MapIndex, out var entry) &&
                entry.Capital == capital && ReferenceEquals(entry.Raw, raw))
                return entry.Ordered;
        }

        var scratch = _piecesScratch ??= new List<(HashSet<int> Piece, bool HasCapital)>(raw.Count);
        scratch.Clear();
        for (var i = 0; i < raw.Count; i++)
        {
            var piece = raw[i];
            var hasCapital = false;
            foreach (var p in piece)
                if (map.ProvinceToState[p] == capital) { hasCapital = true; break; }
            scratch.Add((piece, hasCapital));
        }
        scratch.Sort(static (a, b) =>
        {
            if (a.HasCapital != b.HasCapital) return a.HasCapital ? -1 : 1;
            return b.Piece.Count.CompareTo(a.Piece.Count);
        });
        var ordered = new List<HashSet<int>>(scratch.Count);
        for (var i = 0; i < scratch.Count; i++) ordered.Add(scratch[i].Piece);
        scratch.Clear();
        lock (memo.Gate)
        {
            if (!ReferenceEquals(memo.Map, map))
            {
                memo.ByMap.Clear();
                memo.Map = map;
            }
            memo.ByMap[nation.MapIndex] = (capital, raw, ordered);
        }
        return ordered;
    }

    /// <summary>
    /// The country's land in pieces joined by land, the piece with its capital first (or the
    /// largest, for a country without one on the map).
    /// </summary>
    public static List<HashSet<int>> Pieces(Campaign c, Nation nation)
    {
        var ordered = GetOrderedPieces(c, nation);
        var copy = new List<HashSet<int>>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++) copy.Add(ordered[i]);
        return copy;
    }

    internal sealed class JoinStageResult
    {
        public bool Submitted;
        public void Reset() => Submitted = false;
    }

    private sealed class CorridorBfsState
    {
        public int[] StampArray;
        public int[] Cost;
        public int[] From;
        public int[] Deque;
        public int Stamp;
        public bool Reached;
        public readonly List<int> Path = new();
        public readonly List<(int HolderIndex, int[] Regions)> JoinOrders = new();
        public readonly List<int> SellBuyers = new();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, CorridorBfsState> _stageBfsScratches = new();

    /// <summary>
    /// The foreign provinces on the shortest way over land from a piece to the rest of the
    /// country: each foreign province costs one, the country's own cost nothing (a 0-1 search),
    /// and the search stops at the longest corridor anybody would buy. Null when there is none.
    /// </summary>
    public static List<int> Corridor(Campaign c, Nation nation, HashSet<int> piece, HashSet<int> main) =>
        FillCorridor(c, nation, piece, main, null);

    [ThreadStatic] private static CorridorBfsState _corrBfsScratch;

    private static List<int> FillCorridor(Campaign c, Nation nation, HashSet<int> piece, HashSet<int> main, List<int> buffer)
    {
        var path = buffer ?? new List<int>();
        var state = _corrBfsScratch ??= new CorridorBfsState();
        state.StampArray = _corrStampArray;
        state.Cost = _corrCost;
        state.From = _corrFrom;
        state.Deque = _corrDeque;
        state.Stamp = _corrStamp;
        foreach (var _ in FillCorridorStages(c, nation, piece, main, state, path, yieldable: false)) { }
        _corrStampArray = state.StampArray;
        _corrCost = state.Cost;
        _corrFrom = state.From;
        _corrDeque = state.Deque;
        _corrStamp = state.Stamp;
        return state.Reached ? path : null;
    }

    private static IEnumerable<int> FillCorridorStages(Campaign c, Nation nation, HashSet<int> piece, HashSet<int> main,
        CorridorBfsState state, List<int> path, bool yieldable)
    {
        path.Clear();
        state.Reached = false;
        var map = c.ProvinceMap;
        var limit = Math.Max(1, c.Defines.CorridorMaxProvinces);
        var required = map.ProvinceCount + 1;
        if (state.StampArray is null || state.StampArray.Length < required)
        {
            state.StampArray = new int[required];
            state.Cost = new int[required];
            state.From = new int[required];
        }
        var stamps = state.StampArray;
        var cost = state.Cost;
        var from = state.From;
        if (++state.Stamp <= 0)
        {
            Array.Clear(stamps, 0, stamps.Length);
            state.Stamp = 1;
        }
        var stamp = state.Stamp;

        var deque = state.Deque ??= new int[4096];
        var cap = deque.Length;
        var mask = cap - 1;
        var head = 0;
        var tail = 0;
        var count = 0;

        foreach (var p in piece)
        {
            if ((uint)p >= (uint)required) continue;
            stamps[p] = stamp;
            cost[p] = 0;
            from[p] = 0;
            if (count == cap)
            {
                GrowDeque(ref deque, ref cap, ref mask, ref head, ref tail, count);
                state.Deque = deque;
            }
            deque[tail] = p;
            tail = (tail + 1) & mask;
            count++;
        }

        var reached = -1;
        var popped = 0;
        while (count > 0)
        {
            var p = deque[head];
            head = (head + 1) & mask;
            count--;
            if (main.Contains(p)) { reached = p; break; }
            var here = cost[p];
            // Drawn borders: a corridor is land bought to join a country's pieces, and none can be
            // laid over a strait (ProvinceTopology.LandNeighbors).
            var neighbors = map.LandNeighbors[p];
            for (var i = 0; i < neighbors.Length; i++)
            {
                var next = neighbors[i];
                if (next <= 0 || next > map.ProvinceCount || map.WaterByProvince[next]) continue;
                var own = map.ProvinceToNation[next] == nation.MapIndex;
                var step = own ? 0 : 1;
                var total = here + step;
                if (total > limit) continue;
                if (stamps[next] == stamp && cost[next] <= total) continue;
                stamps[next] = stamp;
                cost[next] = total;
                from[next] = p;
                if (count == cap)
                {
                    GrowDeque(ref deque, ref cap, ref mask, ref head, ref tail, count);
                    state.Deque = deque;
                }
                if (step == 0)
                {
                    head = (head - 1) & mask;
                    deque[head] = next;
                }
                else
                {
                    deque[tail] = next;
                    tail = (tail + 1) & mask;
                }
                count++;
            }
            if (yieldable && (++popped & 511) == 511 && Campaign.StageOverdue()) yield return 0;
        }
        if (reached < 0) yield break;
        state.Reached = true;
        for (var p = reached; p > 0 && from[p] > 0; p = from[p])
            if (map.ProvinceToNation[p] != nation.MapIndex) path.Add(p);
    }

    private static void GrowDeque(ref int[] deque, ref int cap, ref int mask, ref int head, ref int tail, int count)
    {
        var nextCap = cap * 2;
        var grown = new int[nextCap];
        var first = cap - head;
        if (first >= count)
            Array.Copy(deque, head, grown, 0, count);
        else
        {
            Array.Copy(deque, head, grown, 0, first);
            Array.Copy(deque, 0, grown, first, count - first);
        }
        deque = grown;
        cap = nextCap;
        mask = nextCap - 1;
        head = 0;
        tail = count;
    }

    private static HashSet<int> RentJoinSet()
    {
        var pool = _joinSetPool;
        if (pool is not null && pool.Count > 0)
        {
            var set = pool.Pop();
            set.Clear();
            return set;
        }
        return new HashSet<int>();
    }

    private static void ReturnHolderSets(Dictionary<int, HashSet<int>> byHolder)
    {
        var pool = _joinSetPool ??= new Stack<HashSet<int>>();
        foreach (var set in byHolder.Values)
        {
            set.Clear();
            pool.Push(set);
        }
        byHolder.Clear();
    }

    private static IEnumerable<int> TryJoinStages(Campaign c, Nation nation, HashSet<int> piece, HashSet<int> main, JoinStageResult result)
    {
        var map = c.ProvinceMap;
        var bfs = _stageBfsScratches.GetOrCreateValue(c);
        var path = bfs.Path;
        foreach (var _ in FillCorridorStages(c, nation, piece, main, bfs, path, yieldable: true))
            yield return 0;
        var reached = bfs.Reached;

        var joinOrders = bfs.JoinOrders;
        joinOrders.Clear();
        if (reached && path.Count > 0)
        {
            // Regions, not provinces, change hands: the regions the corridor runs through, by holder.
            var byHolder = _joinByHolder ??= new Dictionary<int, HashSet<int>>();
            ReturnHolderSets(byHolder);
            for (var i = 0; i < path.Count; i++)
            {
                var province = path[i];
                var holder = map.ProvinceToNation[province];
                if (holder == 0) continue;
                if (!byHolder.TryGetValue(holder, out var regions)) byHolder[holder] = regions = RentJoinSet();
                regions.Add(map.ProvinceToState[province]);
            }
            var order = _joinOrder ??= new List<(int Holder, HashSet<int> Regions, int Order)>();
            order.Clear();
            var seq = 0;
            foreach (var entry in byHolder)
                order.Add((entry.Key, entry.Value, seq++));
            order.Sort(static (a, b) =>
            {
                var cmp = b.Regions.Count.CompareTo(a.Regions.Count);
                return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
            });
            for (var i = 0; i < order.Count; i++)
                joinOrders.Add((order[i].Holder, order[i].Regions.ToArray()));
            order.Clear();
            ReturnHolderSets(byHolder);
        }
        if (Campaign.StageOverdue()) yield return 0;

        try
        {
            // One holder at a time - the one with the most of the way.
            for (var i = 0; i < joinOrders.Count; i++)
            {
                if (i > 0 && Campaign.StageOverdue()) yield return 0;
                var (holderIndex, regionArr) = joinOrders[i];
                var holder = c.NationByMapIndex(holderIndex);
                if (holder is null || holder.Movement is not null || !Approachable(c, nation, holder)) continue;
                if (Array.Exists(regionArr, id => KeepBorderRegion(c, holder, id))) continue;
                var deal = new Ultimatum.Deal(new Ultimatum.Side(), new Ultimatum.Side { Regions = regionArr });
                var price = Ultimatum.CashToBalance(c, nation, holder, deal);
                if (!float.IsFinite(price) || price < 0f) continue;
                if (price > nation.Treasury * M.Clamp01(c.Defines.CorridorTreasuryShare)) continue;
                deal = deal with { From = deal.From with { Cash = MathF.Max(0.01f, price * 1.05f) } };
                Remember(c, nation, holder);
                DealNegotiations.Submit(c, nation, holder, deal);
                result.Submitted = true;
                yield break;
            }
        }
        finally
        {
            joinOrders.Clear();
        }
        if (Campaign.StageOverdue()) yield return 0;
        foreach (var _ in TrySellStages(c, nation, piece, result)) yield return 0;
    }

    /// <summary>
    /// Sell this piece to the neighbour who touches it most. A region is offered only when
    /// the piece holds every province of it still owned here: a deal cannot hand over half
    /// a region without handing over the rest.
    /// </summary>
    private static IEnumerable<int> TrySellStages(Campaign c, Nation nation, HashSet<int> piece, JoinStageResult result)
    {
        var map = c.ProvinceMap;
        var bfs = _stageBfsScratches.GetOrCreateValue(c);
        var buyers = bfs.SellBuyers;
        buyers.Clear();
        var regions = WholeRegions(c, nation, piece);
        if (regions.Length == 0) yield break;
        for (var i = 0; i < regions.Length; i++)
        {
            var id = regions[i];
            if (id == nation.CapitalStateMapIndex || KeepBorderRegion(c, nation, id) ||
                (c.StateByMapIndex(id) is { } state && TerritorialClaims.TitleOf(c, nation, state) == TerritorialTitle.Homeland))
                yield break;
        }
        var around = _sellAround ??= new Dictionary<int, int>();
        around.Clear();
        foreach (var province in piece)
        {
            var neighbors = map.LandNeighbors[province];
            for (var i = 0; i < neighbors.Length; i++)
            {
                var next = neighbors[i];
                var owner = next > 0 && next <= map.ProvinceCount ? map.ProvinceToNation[next] : (ushort)0;
                if (owner != 0 && owner != nation.MapIndex) around[owner] = around.GetValueOrDefault(owner) + 1;
            }
        }
        var order = _sellOrder ??= new List<(int Buyer, int Count, int Order)>();
        order.Clear();
        var seq = 0;
        foreach (var entry in around)
            order.Add((entry.Key, entry.Value, seq++));
        around.Clear();
        order.Sort(static (a, b) =>
        {
            var cmp = b.Count.CompareTo(a.Count);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });
        for (var oi = 0; oi < order.Count; oi++) buyers.Add(order[oi].Buyer);
        order.Clear();

        try
        {
            for (var oi = 0; oi < buyers.Count; oi++)
            {
                if (oi > 0 && Campaign.StageOverdue()) yield return 0;
                var buyerIndex = buyers[oi];
                var buyer = c.NationByMapIndex(buyerIndex);
                if (buyer is null || buyer.Movement is not null || !Approachable(c, nation, buyer)) continue;
                var sale = new Ultimatum.Deal(new Ultimatum.Side { Regions = regions }, new Ultimatum.Side());
                var worth = 0f;
                for (var i = 0; i < regions.Length; i++)
                    if (c.StateByMapIndex(regions[i]) is { } st)
                        worth += Ultimatum.RegionWorth(c, buyer, st);
                var asking = MathF.Max(0.01f, worth * 0.5f / MathF.Max(0.01f, Ultimatum.CashWeight(buyer)));
                if (asking > buyer.Treasury * 0.5f) asking = buyer.Treasury * 0.5f;
                if (asking <= 0.01f) continue;
                sale = sale with { To = sale.To with { Cash = asking } };
                Remember(c, nation, buyer);
                DealNegotiations.Submit(c, nation, buyer, sale);
                result.Submitted = true;
                yield break;
            }
        }
        finally
        {
            buyers.Clear();
        }
    }

    /// <summary>Regions whose every province still owned by this country sits inside <paramref name="ground"/>.</summary>
    private static int[] WholeRegions(Campaign c, Nation nation, HashSet<int> ground)
    {
        var map = c.ProvinceMap;
        EnsurePores(c);
        var owner = (ushort)nation.MapIndex;
        var inGround = _wholeGroundCounts ??= new Dictionary<int, int>();
        inGround.Clear();
        foreach (var p in ground)
        {
            if (p <= 0 || p > map.ProvinceCount) continue;
            var region = (int)map.ProvinceToState[p];
            if (region == 0) continue;
            if (!inGround.TryGetValue(region, out var count))
                count = 0;
            if (map.ProvinceToNation[p] == owner && !map.IsWater(p))
                count++;
            inGround[region] = count;
        }
        if (inGround.Count == 0) return Array.Empty<int>();
        var list = _wholeResult ??= new List<int>();
        list.Clear();
        var ownerShift = (uint)owner << 16;
        var ownerCounts = c.Caches.CorridorPores.OwnerStateCounts;
        foreach (var entry in inGround)
        {
            var totalOwned = ownerCounts.GetValueOrDefault(ownerShift | (uint)entry.Key);
            if (entry.Value == totalOwned)
                list.Add(entry.Key);
        }
        if (list.Count == 0) return Array.Empty<int>();
        list.Sort();
        return list.ToArray();
    }

    /// <summary>
    /// Foreign ground shut inside this border, small enough to be a pore rather than a country.
    /// One offer to its owner, and only for regions that would change hands whole.
    /// </summary>
    internal static bool TryBuyPores(Campaign c, Nation nation, bool automatic = true)
    {
        if (c?.ProvinceMap is null || nation is null) return false;
        var pore = Enclosed(c, nation);
        if (pore.Count == 0) return false;
        var map = c.ProvinceMap;
        var ownerIndex = map.ProvinceToNation[FirstProvinceIn(pore)];
        var owner = c.NationByMapIndex(ownerIndex);
        if (owner is null || owner.Movement is not null || !Approachable(c, nation, owner)) return false;
        var authored = ProvinceOwnership.ProvinceSetOf(owner.Tag);
        if (Authored(pore, authored)) return false;
        var regions = WholeRegions(c, owner, pore);
        if (regions.Length == 0) return false;
        for (var i = 0; i < regions.Length; i++)
            if (regions[i] == owner.CapitalStateMapIndex || (automatic && KeepBorderRegion(c, owner, regions[i]))) return false;
        var deal = new Ultimatum.Deal(new Ultimatum.Side(), new Ultimatum.Side { Regions = regions });
        var price = Ultimatum.CashToBalance(c, nation, owner, deal);
        if (!float.IsFinite(price) || price < 0f) return false;
        if (price > nation.Treasury * M.Clamp01(c.Defines.CorridorTreasuryShare)) return false;
        deal = deal with { From = deal.From with { Cash = MathF.Max(0.01f, price * 1.05f) } };
        Remember(c, nation, owner);
        if (DealNegotiations.Submit(c, nation, owner, deal).Accepted) return true;
        for (var i = 0; i < c.DealOffers.Count; i++)
        {
            var offer = c.DealOffers[i];
            if (offer.Pending && offer.FromId == nation.Id && offer.ToId == owner.Id)
                return true;
        }
        return false;
    }

    private static int FirstProvinceIn(HashSet<int> set)
    {
        foreach (var p in set) return p;
        return 0;
    }

    /// <summary>A pore in this border the player can be told about. Sends nothing.</summary>
    public static bool TryReportPore(Campaign c, Nation nation, out string holder, out int provinces)
    {
        holder = "";
        provinces = 0;
        if (c?.ProvinceMap is null || nation is null) return false;
        var pore = Enclosed(c, nation);
        if (pore.Count == 0) return false;
        var owner = c.NationByMapIndex(c.ProvinceMap.ProvinceToNation[FirstProvinceIn(pore)]);
        if (owner is null) return false;
        var authored = ProvinceOwnership.ProvinceSetOf(owner.Tag);
        if (Authored(pore, authored)) return false;
        if (WholeRegions(c, owner, pore).Length == 0) return false;
        holder = owner.DisplayName;
        provinces = pore.Count;
        return true;
    }

    /// <summary>Ask to buy the pore. A player click. An AI neighbour may sign at once.</summary>
    public static string ProposePore(Campaign c, Nation nation)
    {
        if (c is null || nation is null) return Loc.Get("Choose a country.");
        if (!TryReportPore(c, nation, out _, out _)) return Loc.Get("Nothing foreign is shut inside this border.");
        var before = c.DealOffers.Count;
        if (!TryBuyPores(c, nation, automatic: false) && c.DealOffers.Count == before)
            return Loc.Get("They cannot be asked just now.");
        return "";
    }

    static readonly HashSet<int> NoPore = new();

    static void EnsurePores(Campaign c)
    {
        foreach (var _ in EnsurePoresStages(c)) { }
    }

    /// <summary>
    /// One walk of the map, shared by every country until a border moves.
    /// A dot shut against a single neighbour is that neighbour's pore. A sea island,
    /// and anything that touches two countries or nobody, is not a hole in a border.
    /// </summary>
    static IEnumerable<int> EnsurePoresStages(Campaign c)
    {
        var map = c?.ProvinceMap;
        if (map is null) yield break;
        var cache = c.Caches.CorridorPores;
        if (cache.Ready && cache.Revision == c.MapRevision) yield break;
        var limit = Math.Max(1, c.Defines.PeaceCompactHoleProvinces);
        // A new revision is usually a capture - who controls a province, which this index never
        // reads. It is rebuilt only when what it does read moved: who owns the land, which
        // region it lies in, the map itself, the hole size. Otherwise the rebuild would make the
        // same sets in the same order, and the world's clusters in fresh sets every hour of a war
        // were the most garbage any daily system made.
        if (cache.Ready && ReferenceEquals(cache.Map, map) && cache.Limit == limit &&
            map.ProvinceToNation.AsSpan().SequenceEqual(cache.Owners) &&
            map.ProvinceToState.AsSpan().SequenceEqual(cache.States))
        {
            cache.Revision = c.MapRevision;
            yield break;
        }
        cache.Ready = false;
        cache.Revision = -1;
        if (_piecesMemo.TryGetValue(c, out var memo))
            lock (memo.Gate)
                memo.ByMap.Clear();
        var targetRevision = c.MapRevision;
        cache.Map = map;
        cache.Limit = limit;
        if (cache.Owners.Length != map.ProvinceToNation.Length) cache.Owners = new ushort[map.ProvinceToNation.Length];
        Array.Copy(map.ProvinceToNation, cache.Owners, map.ProvinceToNation.Length);
        if (cache.States.Length != map.ProvinceToState.Length) cache.States = new ushort[map.ProvinceToState.Length];
        Array.Copy(map.ProvinceToState, cache.States, map.ProvinceToState.Length);
        cache.Pores.Clear();
        // A walk that was dropped half way left sets in both: they are all there for this one.
        for (var ci = 0; ci < cache.Clusters.Count; ci++)
        {
            var (from, set) = cache.Clusters[ci];
            set.Clear();
            cache.SpareClusters[from] = set;
        }
        cache.Clusters.Clear();
        foreach (var existingList in cache.Components.Values)
        {
            existingList.Clear();
            cache.ComponentListPool.Add(existingList);
        }
        cache.Components.Clear();
        cache.FirstProvince.Clear();
        cache.OwnerStateCounts.Clear();
        var requiredSeen = map.ProvinceCount + 1;
        if (cache.Seen.Length < requiredSeen) cache.Seen = new bool[requiredSeen];
        else Array.Clear(cache.Seen, 0, requiredSeen);
        var seen = cache.Seen;
        var queue = cache.Queue;
        var rim = cache.Rim;
        queue.Clear();
        if (Campaign.StageOverdue()) yield return 0;
        var workSinceYield = 0;
        for (var start = 1; start <= map.ProvinceCount; start++)
        {
            if ((++workSinceYield & 127) == 0 && Campaign.StageOverdue()) yield return 0;
            if (seen[start] || map.IsWater(start)) continue;
            var owner = cache.Owners[start];
            if (owner == 0) { seen[start] = true; continue; }
            if (!cache.SpareClusters.Remove(start, out var cluster)) cluster = new HashSet<int>();
            cache.Clusters.Add((start, cluster));
            rim.Clear();
            var open = false;
            queue.Clear();
            queue.Enqueue(start);
            seen[start] = true;
            var ownerShift = (uint)owner << 16;
            while (queue.Count > 0)
            {
                var province = queue.Dequeue();
                cluster.Add(province);
                var state = cache.States[province];
                if (state != 0)
                {
                    if (!cache.FirstProvince.ContainsKey(state)) cache.FirstProvince[state] = province;
                    var key = ownerShift | (uint)state;
                    cache.OwnerStateCounts[key] = cache.OwnerStateCounts.GetValueOrDefault(key) + 1;
                }
                var neighbors = map.LandNeighbors[province];
                for (var ni = 0; ni < neighbors.Length; ni++)
                {
                    var next = neighbors[ni];
                    if (next <= 0 || next > map.ProvinceCount || map.IsWater(next)) continue;
                    var who = cache.Owners[next];
                    if (who == owner)
                    {
                        if (!seen[next]) { seen[next] = true; queue.Enqueue(next); }
                        continue;
                    }
                    if (who == 0) { open = true; continue; }
                    rim.Add(who);
                }
                if ((++workSinceYield & 127) == 0 && Campaign.StageOverdue()) yield return 0;
            }
            if (!cache.Components.TryGetValue(owner, out var list))
            {
                var listPool = cache.ComponentListPool;
                if (listPool.Count > 0)
                {
                    var last = listPool.Count - 1;
                    list = listPool[last];
                    listPool.RemoveAt(last);
                }
                else
                {
                    list = new List<HashSet<int>>();
                }
                cache.Components[owner] = list;
            }
            // A country that lost most of a piece keeps the province it starts from, and its set.
            if (cluster.Capacity > cluster.Count * 4 + 64) cluster.TrimExcess();
            list.Add(cluster);
            if (open || cluster.Count == 0 || cluster.Count > limit || rim.Count != 1) continue;
            var surrounder = 0;
            foreach (var who in rim) surrounder = who;
            if (!cache.Pores.TryGetValue(surrounder, out var best) || cluster.Count < best.Count)
                cache.Pores[surrounder] = cluster;
        }
        cache.SpareClusters.Clear();
        cache.Revision = targetRevision;
        cache.Ready = true;
    }

    /// <summary>The smallest cluster of foreign land whose every land neighbour is this country.</summary>
    private static HashSet<int> Enclosed(Campaign c, Nation nation)
    {
        if (c?.ProvinceMap is null || nation is null) return NoPore;
        EnsurePores(c);
        return c.Caches.CorridorPores.Pores.TryGetValue(nation.MapIndex, out var pore) ? pore : NoPore;
    }

    /// <summary>
    /// The first detached piece worth mentioning, and whether a short way through one
    /// neighbour can be asked for. Reading this sends no offer and spends nothing.
    /// </summary>
    public readonly record struct CutOffReport(int Provinces, string Holder, int WayProvinces, float Price, bool CanAsk, string Reason);

    public static bool TryReport(Campaign c, Nation nation, out CutOffReport report)
    {
        report = default;
        if (!TryOpening(c, nation, out var piece, out var main)) return false;
        report = Describe(c, nation, piece, main);
        return true;
    }

    /// <summary>Ask the neighbour who holds the shortest way to sell it. Never sells the piece itself.</summary>
    public static string ProposeBuy(Campaign c, Nation nation)
    {
        if (c is null || nation is null) return Loc.Get("Choose a country.");
        if (!MechanicFeatures.SystemEnabled(c, nameof(Corridors)))
            return Loc.Get("Joining detached land is switched off.");
        if (!TryOpening(c, nation, out var piece, out var main))
            return Loc.Get("The country is in one piece.");
        var report = Describe(c, nation, piece, main);
        if (!report.CanAsk) return Loc.Get(report.Reason);
        var map = c.ProvinceMap;
        var path = FillCorridor(c, nation, piece, main, _corridorPathScratch ??= new List<int>());
        // The holder named in the report is the one with the most of the way. Ask only them.
        Nation asked = null;
        int[] askedRegions = null;
        if (path is not null && path.Count > 0)
        {
            var byHolder = _proposeByHolderScratch ??= new Dictionary<int, HashSet<int>>();
            ReturnHolderSets(byHolder);
            for (var i = 0; i < path.Count; i++)
            {
                var province = path[i];
                var holder = map.ProvinceToNation[province];
                if (holder == 0 || holder == nation.MapIndex) continue;
                if (!byHolder.TryGetValue(holder, out var set)) byHolder[holder] = set = RentJoinSet();
                set.Add(map.ProvinceToState[province]);
            }
            var bestHolder = 0;
            HashSet<int> bestRegions = null;
            foreach (var entry in byHolder)
            {
                if (bestRegions is null || entry.Value.Count > bestRegions.Count)
                {
                    bestHolder = entry.Key;
                    bestRegions = entry.Value;
                }
            }
            if (bestRegions is not null && bestRegions.Count > 0)
            {
                asked = c.NationByMapIndex(bestHolder);
                askedRegions = bestRegions.ToArray();
            }
            ReturnHolderSets(byHolder);
        }
        if (asked is null || askedRegions is null || askedRegions.Length == 0) return Loc.Get(report.Reason);
        var deal = new Ultimatum.Deal(new Ultimatum.Side(), new Ultimatum.Side { Regions = askedRegions });
        var price = Ultimatum.CashToBalance(c, nation, asked, deal);
        if (!float.IsFinite(price) || price < 0f) return Loc.Get("There is no price they would take.");
        deal = deal with { From = deal.From with { Cash = MathF.Max(0.01f, price * 1.05f) } };
        var outcome = DealNegotiations.Submit(c, nation, asked, deal);
        return outcome.Accepted ? "" : outcome.Note;
    }

    private static bool TryOpening(Campaign c, Nation nation, out HashSet<int> piece, out HashSet<int> main)
    {
        piece = null;
        main = null;
        if (c?.ProvinceMap is null || nation is null || nation.Population <= 0) return false;
        var parts = GetOrderedPieces(c, nation);
        if (parts.Count < 2) return false;
        main = parts[0];
        var authored = ProvinceOwnership.ProvinceSetOf(nation.Tag);
        var minProvinces = Math.Max(1, c.Defines.CorridorMinimumProvinces);
        for (var i = 1; i < parts.Count; i++)
        {
            var candidate = parts[i];
            if (candidate.Count < minProvinces) continue;
            if (Authored(candidate, authored)) continue;
            piece = candidate;
            return true;
        }
        return false;
    }

    private static CutOffReport Describe(Campaign c, Nation nation, HashSet<int> piece, HashSet<int> main)
    {
        var path = FillCorridor(c, nation, piece, main, _corridorPathScratch ??= new List<int>());
        if (path is null || path.Count == 0)
            return new CutOffReport(piece.Count, "", 0, 0f, false, "No short way through a neighbour can be bought.");
        var map = c.ProvinceMap;
        var byHolder = _describeByHolderScratch ??= new Dictionary<int, int>();
        byHolder.Clear();
        for (var i = 0; i < path.Count; i++)
        {
            var owner = map.ProvinceToNation[path[i]];
            if (owner != 0 && owner != nation.MapIndex) byHolder[owner] = byHolder.GetValueOrDefault(owner) + 1;
        }
        if (byHolder.Count == 0)
            return new CutOffReport(piece.Count, "", path.Count, 0f, false, "No short way through a neighbour can be bought.");
        var holderIndex = 0;
        var bestCount = -1;
        foreach (var entry in byHolder)
        {
            if (entry.Value > bestCount) { bestCount = entry.Value; holderIndex = entry.Key; }
        }
        var holder = c.NationByMapIndex(holderIndex);
        var name = holder?.DisplayName ?? "";
        if (holder is null || holder.Movement is not null)
            return new CutOffReport(piece.Count, name, path.Count, 0f, false, "The way through is not a country that can sell it.");
        if (!Approachable(c, nation, holder))
            return new CutOffReport(piece.Count, name, path.Count, 0f, false, "They cannot be asked just now.");
        var regionsSet = _describeRegionsSetScratch ??= new HashSet<int>();
        regionsSet.Clear();
        var regionsList = _describeRegionsListScratch ??= new List<int>();
        regionsList.Clear();
        for (var i = 0; i < path.Count; i++)
        {
            var p = path[i];
            if (map.ProvinceToNation[p] != holder.MapIndex) continue;
            var stId = (int)map.ProvinceToState[p];
            if (regionsSet.Add(stId)) regionsList.Add(stId);
        }
        for (var i = 0; i < regionsList.Count; i++)
        {
            if (c.StateByMapIndex(regionsList[i]) is not { } st || st.NationMapIndex != holder.MapIndex)
                return new CutOffReport(piece.Count, name, path.Count, 0f, false, "They cannot yield what they do not hold.");
        }
        var kept = false;
        for (var province = 1; province <= map.ProvinceCount; province++)
            if (map.ProvinceToNation[province] == holder.MapIndex && !regionsSet.Contains(map.ProvinceToState[province]))
            { kept = true; break; }
        if (!kept)
            return new CutOffReport(piece.Count, name, path.Count, 0f, false, "A demand must leave them territory and cannot include occupied land.");
        var deal = new Ultimatum.Deal(new Ultimatum.Side(), new Ultimatum.Side { Regions = regionsList.ToArray() });
        var price = Ultimatum.CashToBalance(c, nation, holder, deal);
        if (!float.IsFinite(price) || price < 0f)
            return new CutOffReport(piece.Count, name, path.Count, 0f, false, "There is no price they would take.");
        var paying = MathF.Max(0.01f, price * 1.05f);
        if (paying > nation.Treasury * M.Clamp01(c.Defines.CorridorTreasuryShare))
            return new CutOffReport(piece.Count, name, path.Count, paying, false, "The way through costs more than this country will spend.");
        return new CutOffReport(piece.Count, name, path.Count, paying, true, "");
    }

    private static readonly string[] CorridorKeys = BuildCorridorKeys(384);

    private static string[] BuildCorridorKeys(int count)
    {
        var keys = new string[count];
        for (var i = 0; i < count; i++) keys[i] = "corridor/" + i;
        return keys;
    }

    private static string Key(Nation other) =>
        (uint)other.Id < (uint)CorridorKeys.Length ? CorridorKeys[other.Id] : "corridor/" + other.Id;

    private static bool Approachable(Campaign c, Nation nation, Nation other)
    {
        if (nation.DecisionAvailableDay.GetValueOrDefault(Key(other)) > c.ElapsedDays) return false;
        if (CampaignDiplomacy.Peek(c, nation.Id, other.Id) is { Stance: DiplomaticStance.AtWar }) return false;
        return Ultimatum.CanNegotiateDeal(c, nation, other, out _);
    }

    private static void Remember(Campaign c, Nation nation, Nation other) =>
        nation.DecisionAvailableDay[Key(other)] = c.ElapsedDays + Math.Max(30, c.Defines.CorridorRetryDays);
}

/// <summary>The player asks for the way through. It does not sell the detached piece.</summary>
public sealed class AskForCorridorCommand : ICampaignCommand
{
    public int IssuerId { get; init; }

    public void Apply(Campaign c)
    {
        if (!MechanicFeatures.Allows(c, this)) return;
        var nation = c?.NationById(IssuerId);
        if (nation is null) return;
        Corridors.ProposeBuy(c, nation);
    }
}
