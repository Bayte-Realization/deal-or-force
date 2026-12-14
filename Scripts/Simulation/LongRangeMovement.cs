using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

/// <summary>How one step of a long-range formation's route is made.</summary>
public enum SupportMoveMode
{
    /// <summary>By road, at a division's pace.</summary>
    Land = 0,
    /// <summary>By train: inland steps away from the front, at the railways' speed.</summary>
    Rail = 1,
    /// <summary>By ship, port to port, with the loading and unloading at each end.</summary>
    Sea = 2,
    /// <summary>A ferry flight in a straight line.</summary>
    Air = 3
}

public sealed partial class Defines
{
    /// <summary>Kilometres a transport carrying a brigade's equipment covers in a day: about ten knots.</summary>
    public float LongRangeSeaKmPerDay { get; set; } = 450f;
    /// <summary>Days of loading at the port of departure, and again of unloading at the port of arrival.</summary>
    public int LongRangePortDays { get; set; } = 2;
    /// <summary>Kilometres a wing relocates in a day. The aircraft are there in hours; the ground
    /// echelon, the fuel, the munitions and the technicians are what take the day.</summary>
    public float LongRangeAirKmPerDay { get; set; } = 1500f;
    /// <summary>A ferry flight's reach as a multiple of the combat reach: unarmed, with drop tanks.</summary>
    public float LongRangeFerryRangeFactor { get; set; } = 3f;
    /// <summary>The shortest ferry leg any aircraft gets: a helicopter is ferried 500-700 km.</summary>
    public float LongRangeFerryMinKm { get; set; } = 600f;
    /// <summary>The longest: past this it is air-to-air refuelling, which the game does not have.</summary>
    public float LongRangeFerryMaxKm { get; set; } = 4000f;
    /// <summary>Strength a formation loses, once, when the province it stands in falls to the enemy:
    /// the heavy and the broken that could not be got out in time.</summary>
    public float LongRangeOverrunLoss { get; set; } = 0.25f;
    /// <summary>Kilometres added to every reach: half a province, because the range is measured from
    /// centre to centre and the guns fire to the edge.</summary>
    public float LongRangeReachSlackKm { get; set; } = 35f;
    /// <summary>What any region bases without crowding, before barracks and cities.</summary>
    public int LongRangeBasingBase { get; set; } = 3;
    /// <summary>More basing for every barracks in the region.</summary>
    public int LongRangeBasingPerBarracks { get; set; } = 2;
    /// <summary>More basing for every leading city of the region its owner holds.</summary>
    public int LongRangeBasingPerCity { get; set; } = 2;
    /// <summary>Long-range formations one country may have in training at once.</summary>
    public int SupportTrainingSlots { get; set; } = 8;
    /// <summary>Days between the computer's reviews of where its long-range formations stand.</summary>
    public int AiLongRangeRepositionDays { get; set; } = 15;
    /// <summary>The share of its reach a formation the computer moves stands back from the front.</summary>
    public float AiLongRangeStandoffShare { get; set; } = 0.6f;
    /// <summary>Formations of shorter range than this may stand on the front itself; longer-ranged ones stand back.</summary>
    public float AiLongRangeFrontlineMaxRangeKm { get; set; } = 100f;
}

/// <summary>
/// Long-range formations on the map: where they stand, how they get somewhere else, what
/// happens when the ground under them is lost, and where the computer puts its own.
///
/// The owner, 17 November 2026: "they move instantly, through the air, without a trace". They
/// did - an order rewrote the base and the formation was there, across a country or a sea, the
/// same day; a lost base threw it into the nearest region with a free post, or off the map.
/// Now every move is a journey:
///
///   - guns, rocket and missile brigades, SAM brigades and drone crews drive - by road at a
///     division's pace, by train inland away from the front, by ship between ports when there
///     is no road - over their own ground and the ground of countries that let them in;
///   - aircraft fly straight ferry legs, each no longer than the type's ferry range;
///   - an order takes the formation off duty at once, and it works again only after its
///     deploy days at the destination;
///   - the province it stands in falling to the enemy costs it a share of its strength, once,
///     and it marches out - or, with nowhere to go, it is cut off where it stands, visible and
///     useless, looking for a way out every day.
///
/// Every day of movement is resolved in formation id order, and every search breaks its ties
/// on province id, so two peers given the same orders see the same columns on the same roads.
/// </summary>
public static partial class LongRangeMovement
{
    /// <summary>Telemetry for the bench (SimBench --long-range): read, never steered by.</summary>
    public static int AiOrders, AiOrdersTowardFront, AiCityCover, Withdrawals, CutOffs, Overruns;

    private const float Arrived = 0.9999f;
    // A land step left over from a fast day carries into the next one, but never a whole step:
    // one province a day is the most any column covers, by road or by rail.
    private const float MaxCarry = 0.999f;

    // ------------------------------------------------------------------ the ground a nation may use

    internal sealed class BattleSet
    {
        public static readonly BattleSet Empty = new(Array.Empty<ulong>(), 0, false);
        private readonly ulong[] _words;
        private readonly int _limit;
        private readonly bool _any;

        public BattleSet(ulong[] words, int limit, bool any)
        {
            _words = words;
            _limit = limit;
            _any = any;
        }

        public int WordCount => _any ? (_limit + 63) >> 6 : 0;
        public ReadOnlySpan<ulong> Words => _any ? _words.AsSpan(0, WordCount) : ReadOnlySpan<ulong>.Empty;

        public bool Contains(int province) =>
            _any && (uint)province < (uint)_limit && (_words[province >> 6] & (1UL << (province & 63))) != 0;
    }

    /// <summary>What one country may drive over and stand on, worked out once per pass.</summary>
    internal sealed class Ground
    {
        public Campaign Campaign;
        public Nation Nation;
        public ProvinceTopology Map;
        public ushort[] Controls;
        public readonly HashSet<ushort> Passable = new();
        public readonly HashSet<ushort> Hostile = new();
        public ulong[] PassableBits = Array.Empty<ulong>();
        public int PassableLimit;
        public ulong[] HostileBits = Array.Empty<ulong>();
        public int HostileLimit;
        public ulong[] BordersCheckedBits;
        public ulong[] BordersTrueBits;
        private bool _bordersDirty;
        public BattleSet Battles = BattleSet.Empty;
        public ulong PassableHash;
        public ulong HostileHash;

        public void ResetForReuse()
        {
            Campaign = null;
            Nation = null;
            Map = null;
            Controls = null;
            Passable.Clear();
            Hostile.Clear();
            PassableLimit = 0;
            HostileLimit = 0;
            PassableHash = 0;
            HostileHash = 0;
            _bordersDirty = true;
            Battles = BattleSet.Empty;
            _shut = null;
        }

        public bool IsPassable(ushort code) =>
            (uint)code < (uint)PassableLimit && (PassableBits[code >> 6] & (1UL << (code & 63))) != 0;

        public bool IsHostile(ushort code) =>
            (uint)code < (uint)HostileLimit && (HostileBits[code >> 6] & (1UL << (code & 63))) != 0;

        public bool Valid(int province) => province > 0 && province <= Map.ProvinceCount;
        public bool Destroyed(int province) => Map.DestroyedByProvince is { } destroyed && province < destroyed.Length && destroyed[province];
        public bool HostileHeld(int province) => Valid(province) && IsHostile(Controls[province]);

        /// <summary>Dry, standing, and held by us or by somebody who lets us in.</summary>
        public bool Enterable(int province) =>
            Valid(province) && !Map.IsWater(province) && !Destroyed(province) && IsPassable(Controls[province]);

        public bool BordersEnemy(int province)
        {
            if (!Valid(province) || HostileLimit <= 0) return false;
            var wordsNeeded = (Map.ProvinceCount + 65) >> 6;
            if (BordersCheckedBits is null || BordersCheckedBits.Length < wordsNeeded)
            {
                BordersCheckedBits = new ulong[wordsNeeded];
                BordersTrueBits = new ulong[wordsNeeded];
                _bordersDirty = false;
            }
            else if (_bordersDirty)
            {
                Array.Clear(BordersCheckedBits, 0, wordsNeeded);
                Array.Clear(BordersTrueBits, 0, wordsNeeded);
                _bordersDirty = false;
            }
            var w = province >> 6;
            var mask = 1UL << (province & 63);
            if ((BordersCheckedBits[w] & mask) != 0)
                return (BordersTrueBits[w] & mask) != 0;
            BordersCheckedBits[w] |= mask;
            foreach (var next in Map.Neighbors[province])
                if (!Map.IsWater(next) && IsHostile(Controls[next]))
                {
                    BordersTrueBits[w] |= mask;
                    return true;
                }
            return false;
        }

        public bool Own(int province) => Valid(province) && Controls[province] == Nation.MapIndex;

        /// <summary>
        /// Dry, standing ground nobody we are fighting holds: what a formation leaving lost
        /// ground may drive across on its way home. A region handed over at a peace is foreign
        /// ground the next morning, and the brigades standing deep inside it are not cut off by
        /// it - its new owner sees them out, as it sees a trespassing division out
        /// (MilitaryAccess.Tick). Only the enemy's ground makes a pocket.
        /// </summary>
        public bool Crossable(int province) =>
            Valid(province) && !Map.IsWater(province) && !Destroyed(province) && Controls[province] != 0 &&
            !IsHostile(Controls[province]);

        /// <summary>The next step of a route this formation may take: its side's ground, or, withdrawing, any ground but the enemy's.</summary>
        public bool Passing(SupportFormation f, int province) => Enterable(province) || f.Overrun && Crossable(province);

        private long? _shut;
        /// <summary>The straits shut to this country today (SeaLanes.ShutMask), asked once per pass.</summary>
        public long Shut => _shut ??= SeaLanes.ShutMask(Campaign, Nation.Id);
    }

    [ThreadStatic] private static bool[] _neededLandScratch;
    [ThreadStatic] private static int[] _firstLandScratch;
    [ThreadStatic] private static List<(SupportFormation Formation, SupportTypeDefinition Type, Nation Nation, ushort MapIndex)> _settlePendingScratch;
    [ThreadStatic] private static List<ushort> _settleKeysScratch;
    [ThreadStatic] private static Dictionary<int, int> _settleSeatScratch;

    internal static Ground GroundOf(Campaign c, int nationId, Dictionary<int, Ground> cache = null, BattleSet battles = null, bool[] activeControllers = null)
        => GroundOf(c, nationId, cache, battles, pool: null);

    internal static Ground GroundOf(Campaign c, int nationId, Dictionary<int, Ground> cache, BattleSet battles, SupportStepCache pool,
        MilitaryAccess.RouteRelations routeRelations = null)
    {
        if (cache is not null && cache.TryGetValue(nationId, out var known)) return known;
        var nation = c.NationById(nationId);
        var map = c.ProvinceMap;
        if (nation is null || map is null) return null;
        var ground = pool is not null ? pool.RentGround() : new Ground();
        ground.Campaign = c;
        ground.Nation = nation;
        ground.Map = map;
        ground.Controls = c.ProvinceController ?? map.ProvinceToNation;
        ground.Battles = battles ?? BattleProvinces(c);
        MilitaryAccess.FillControllers(c, nationId, ground.Passable, ground.Hostile, routeRelations);
        // Hostile ground is never passable, whatever an access grant once said.
        ground.Passable.ExceptWith(ground.Hostile);
        if (ground.Passable.Count > 0)
        {
            var maxP = 0;
            foreach (var code in ground.Passable) if (code > maxP) maxP = code;
            ground.PassableLimit = maxP + 1;
            var wordsNeeded = (maxP + 64) >> 6;
            if (ground.PassableBits.Length < wordsNeeded) ground.PassableBits = new ulong[wordsNeeded];
            else Array.Clear(ground.PassableBits, 0, wordsNeeded);
            foreach (var code in ground.Passable) ground.PassableBits[code >> 6] |= 1UL << (code & 63);
        }
        if (ground.Hostile.Count > 0)
        {
            var maxH = 0;
            foreach (var code in ground.Hostile) if (code > maxH) maxH = code;
            ground.HostileLimit = maxH + 1;
            var wordsNeeded = (maxH + 64) >> 6;
            if (ground.HostileBits.Length < wordsNeeded) ground.HostileBits = new ulong[wordsNeeded];
            else Array.Clear(ground.HostileBits, 0, wordsNeeded);
            foreach (var code in ground.Hostile) ground.HostileBits[code >> 6] |= 1UL << (code & 63);
        }
        ground.PassableHash = HashSortedCodes(ground.Passable);
        ground.HostileHash = HashSortedCodes(ground.Hostile);
        if (cache is not null) cache[nationId] = ground;
        return ground;
    }

    private const ulong FnvOffsetBasis64 = 14695981039346656037UL;
    private const ulong FnvPrime64 = 1099511628211UL;
    [ThreadStatic] private static List<ushort> _hashCodesScratch;

    private static ulong HashSortedCodes(HashSet<ushort> codes)
    {
        var hash = FnvOffsetBasis64;
        if (codes.Count == 0) return hash;
        var list = _hashCodesScratch ??= new List<ushort>(64);
        list.Clear();
        foreach (var code in codes) list.Add(code);
        list.Sort();
        hash ^= (uint)list.Count;
        hash *= FnvPrime64;
        for (var i = 0; i < list.Count; i++)
        {
            var c = list[i];
            hash ^= (byte)c;
            hash *= FnvPrime64;
            hash ^= (byte)(c >> 8);
            hash *= FnvPrime64;
        }
        return hash;
    }

    internal static BattleSet BattleProvinces(Campaign c)
    {
        var battles = c.Battles;
        var count = battles.Count;
        var maxP = 0;
        for (var i = 0; i < count; i++)
        {
            var b = battles[i];
            if (!b.Ended && b.ProvinceId > maxP) maxP = b.ProvinceId;
        }
        if (maxP <= 0) return BattleSet.Empty;
        var limit = maxP + 1;
        var words = new ulong[(limit + 63) >> 6];
        for (var i = 0; i < count; i++)
        {
            var b = battles[i];
            if (!b.Ended && b.ProvinceId > 0)
                words[b.ProvinceId >> 6] |= 1UL << (b.ProvinceId & 63);
        }
        return new BattleSet(words, limit, true);
    }

    private static BattleSet BattleProvincesPooled(Campaign c, SupportStepCache pool)
    {
        var battles = c.Battles;
        var count = battles.Count;
        var maxP = 0;
        for (var i = 0; i < count; i++)
        {
            var b = battles[i];
            if (!b.Ended && b.ProvinceId > maxP) maxP = b.ProvinceId;
        }
        if (maxP <= 0) return BattleSet.Empty;
        var limit = maxP + 1;
        var wordsNeeded = (limit + 63) >> 6;
        if (pool.BattleWords.Length < wordsNeeded) pool.BattleWords = new ulong[wordsNeeded + 16];
        else Array.Clear(pool.BattleWords, 0, wordsNeeded);
        var words = pool.BattleWords;
        for (var i = 0; i < count; i++)
        {
            var b = battles[i];
            if (!b.Ended && b.ProvinceId > 0)
                words[b.ProvinceId >> 6] |= 1UL << (b.ProvinceId & 63);
        }
        return new BattleSet(words, limit, true);
    }

    // ------------------------------------------------------------------ where a formation is

    /// <summary>
    /// Fill in the position of formations written before positions existed: an old base is where
    /// the formation stands, deployed; a formation that had been parked off the map with no base
    /// at all is put down at the government's seat and starts deploying - deterministically, with
    /// no choice by dictionary order and no dice. And the region follows the province, always.
    /// </summary>
    public static void Settle(Campaign c)
    {
        var map = c?.ProvinceMap;
        if (map is null) return;
        var list = c.SupportFormations;
        if (list.Count == 0) return;
        var pending = _settlePendingScratch ??= new List<(SupportFormation, SupportTypeDefinition, Nation, ushort)>();
        var neededKeys = _settleKeysScratch ??= new List<ushort>();
        pending.Clear();
        neededKeys.Clear();
        var needed = _neededLandScratch ??= new bool[ushort.MaxValue + 1];

        for (var i = 0; i < list.Count; i++)
        {
            var f = list[i];
            if (f.ProvinceId > 0 && f.ProvinceId <= map.ProvinceCount)
            {
                var region = map.ProvinceToState[f.ProvinceId];
                if (f.StateMapIndex != region) f.StateMapIndex = region;
                if (f.RouteModes.Count != f.Route.Count) RepairModes(f);
                continue;
            }
            SupportTypeCatalog.TryGet(f.TypeId, out var type);
            if (f.BaseProvinceId > 0 && f.BaseProvinceId <= map.ProvinceCount)
            {
                f.ProvinceId = f.BaseProvinceId;
                f.StateMapIndex = map.ProvinceToState[f.ProvinceId];
                continue;
            }
            var nation = c.NationById(f.NationId);
            if (nation is null || (uint)nation.MapIndex > ushort.MaxValue) continue;
            var effective = CapitalCore.EffectiveProvinceId(c, nation);
            if (effective > 0)
            {
                f.ProvinceId = effective;
                f.BaseProvinceId = -1;
                f.DeployDaysLeft = Math.Max(1, type?.DeployDays ?? 1);
                f.Route.Clear(); f.RouteModes.Clear(); f.MoveProgress = 0f;
                f.StateMapIndex = map.ProvinceToState[f.ProvinceId];
                continue;
            }
            var code = (ushort)nation.MapIndex;
            pending.Add((f, type, nation, code));
            if (!needed[code])
            {
                needed[code] = true;
                neededKeys.Add(code);
            }
        }

        if (pending.Count == 0) return;

        var first = _firstLandScratch ??= new int[ushort.MaxValue + 1];
        var controls = c.ProvinceController ?? map.ProvinceToNation;
        var remaining = neededKeys.Count;
        var limit = Math.Min(map.ProvinceCount, controls.Length - 1);
        for (var p = 1; p <= limit && remaining > 0; p++)
        {
            var code = controls[p];
            if (!needed[code] || map.IsWater(p)) continue;
            first[code] = p;
            needed[code] = false;
            remaining--;
        }

        var seatCache = _settleSeatScratch ??= new Dictionary<int, int>();
        seatCache.Clear();
        for (var i = 0; i < pending.Count; i++)
        {
            var (f, type, nation, code) = pending[i];
            var firstOwned = first[code];
            if (firstOwned <= 0) continue;
            if (!seatCache.TryGetValue(nation.Id, out var seat))
            {
                seat = CapitalCore.SupplyOriginProvinceId(c, nation);
                if (seat <= 0) seat = firstOwned;
                seatCache[nation.Id] = seat;
            }
            if (seat <= 0) continue;
            f.ProvinceId = seat;
            f.BaseProvinceId = -1;
            f.DeployDaysLeft = Math.Max(1, type?.DeployDays ?? 1);
            f.Route.Clear(); f.RouteModes.Clear(); f.MoveProgress = 0f;
            f.StateMapIndex = map.ProvinceToState[f.ProvinceId];
        }
        seatCache.Clear();

        for (var i = 0; i < neededKeys.Count; i++)
        {
            var code = neededKeys[i];
            needed[code] = false;
            first[code] = 0;
        }
        pending.Clear();
        neededKeys.Clear();
    }

    private static void RepairModes(SupportFormation f)
    {
        // A hand-edited or truncated save: every unnamed step goes by road, which is the slow
        // and safe reading, never by air.
        while (f.RouteModes.Count > f.Route.Count) f.RouteModes.RemoveAt(f.RouteModes.Count - 1);
        while (f.RouteModes.Count < f.Route.Count) f.RouteModes.Add((int)SupportMoveMode.Land);
    }

    /// <summary>The province the formation stands in, reading an old save's base when it has no position.</summary>
    public static int At(SupportFormation f) => f.ProvinceId > 0 ? f.ProvinceId : f.BaseProvinceId;

    /// <summary>On the road, at sea or in the air.</summary>
    public static bool Moving(SupportFormation f) => f.Route.Count > 0;

    /// <summary>Somewhere between two ports or two airfields, where the ground below is nobody's concern.</summary>
    public static bool OverWater(SupportFormation f) =>
        f.Route.Count > 0 && f.MoveProgress > 0f && f.RouteModes.Count > 0 &&
        (SupportMoveMode)f.RouteModes[0] is SupportMoveMode.Sea or SupportMoveMode.Air;

    /// <summary>Where the formation is going: the last province of its route, or where it stands.</summary>
    public static int Destination(SupportFormation f) => f.Route.Count > 0 ? f.Route[^1] : At(f);

    /// <summary>
    /// Where the card is drawn: between the province it left and the next one by the share of
    /// the step made - along the water the ship sails for a sea passage, along the great circle
    /// for a flight or a road step. Read-only.
    /// </summary>
    public static (float Latitude, float Longitude) Position(Campaign c, SupportFormation f)
    {
        var map = c?.ProvinceMap;
        var at = At(f);
        if (map is null || at <= 0 || at > map.ProvinceCount) return (0f, 0f);
        var from = map.CenterOf(at);
        if (f.Route.Count == 0 || f.MoveProgress <= 0f) return from;
        var next = f.Route[0];
        if (next <= 0 || next > map.ProvinceCount) return from;
        var share = Math.Clamp(f.MoveProgress, 0f, 1f);
        if (f.RouteModes.Count > 0 && (SupportMoveMode)f.RouteModes[0] == SupportMoveMode.Sea &&
            CourseOf(c, at, next, f.SeaCourseMask) is { } course)
            return course.At(share);
        return Between(from, map.CenterOf(next), share);
    }

    /// <summary>
    /// The way still ahead as points on the map, from where the card is now: a province centre
    /// for each road step and flight (joined along the great circle), and every bend of the water
    /// for a sea passage. The map draws the route through these, so the line it shows is the way
    /// the formation will really go. Read-only.
    /// </summary>
    public static void Trail(Campaign c, SupportFormation f, List<(float Latitude, float Longitude)> into)
    {
        into.Clear();
        var map = c?.ProvinceMap;
        var at = At(f);
        if (map is null || at <= 0 || at > map.ProvinceCount) return;
        into.Add(Position(c, f));
        long? shut = null;
        var from = at;
        for (var step = 0; step < f.Route.Count; step++)
        {
            var next = f.Route[step];
            if (next <= 0 || next > map.ProvinceCount) break;
            var sea = step < f.RouteModes.Count && (SupportMoveMode)f.RouteModes[step] == SupportMoveMode.Sea;
            // The passage under way keeps the straits it sailed under; one still to come is drawn
            // the way it would be sailed today.
            var mask = step == 0 && f.MoveProgress > 0f ? f.SeaCourseMask : shut ??= SeaLanes.ShutMask(c, f.NationId);
            if (sea && CourseOf(c, from, next, mask) is { } course)
            {
                var made = step == 0 ? Math.Clamp(f.MoveProgress, 0f, 1f) * course.Total : 0f;
                for (var point = 1; point < course.Points.Count; point++)
                    if (course.Km[point] > made) into.Add(course.Points[point]);
            }
            else into.Add(map.CenterOf(next));
            from = next;
        }
    }

}

/// <summary>
/// "Go there": each of the named formations travels to the province by its own way - road, rail,
/// ship or ferry flight - and works again once it has arrived and deployed. Every formation is
/// judged alone, so one that cannot go does not hold back the rest; the refusal says which stayed
/// and why. With <see cref="Append"/> the province is a waypoint after the route already given.
/// With <see cref="Halt"/> there is no province: each stops where it is (LongRangeMovement.PreviewHalt).
/// </summary>
public sealed class RelocateSupportCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int[] FormationIds { get; init; } = Array.Empty<int>();
    public int ProvinceId { get; init; }
    public bool Append { get; init; }
    /// <summary>
    /// Stop: a formation part-way along a step finishes it and deploys at its end, one standing
    /// deploys where it stands. Worked out when the order is carried out, not when it was given,
    /// so an order that reaches the world a tick late halts the column where it then is.
    /// </summary>
    public bool Halt { get; init; }
    public string Refusal { get; private set; } = "";
    public int Moved { get; private set; }
    public int Refused { get; private set; }

    public void Apply(Campaign campaign) => ApplyFast(campaign, null, null, null, null);

    internal void ApplyFast(Campaign campaign, Dictionary<int, LongRangeMovement.Ground> grounds,
        LongRangeMovement.BattleSet battles, Dictionary<int, SupportFormation> byId,
        Dictionary<(int, int), LongRangeMovement.CachedGroundPlan> planMemo)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        Moved = 0; Refused = 0; Refusal = "";
        var rawIds = FormationIds;
        if (rawIds is null || rawIds.Length == 0 || campaign.ProvinceMap is null)
        {
            Refusal = LongRangeMovement.RefuseForeign;
            return;
        }
        int[] ids = rawIds.Length == 1 ? rawIds : rawIds.Distinct().OrderBy(id => id).Take(4096).ToArray();
        grounds ??= new Dictionary<int, LongRangeMovement.Ground>();
        battles ??= LongRangeMovement.BattleProvinces(campaign);
        List<string> lines = null;
        for (var i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            var plan = Halt
                ? LongRangeMovement.PreviewHalt(campaign, IssuerId, id, grounds, battles)
                : LongRangeMovement.PreviewOne(campaign, IssuerId, id, ProvinceId, Append, grounds, battles, byId, includeBasing: false, planMemo: planMemo);
            SupportFormation formation;
            if (byId is not null)
            {
                if (!byId.TryGetValue(id, out formation) || formation.NationId != IssuerId) formation = null;
            }
            else
            {
                formation = campaign.SupportFormations.Find(f => f.Id == id && f.NationId == IssuerId);
            }
            if (!plan.Accepted || formation is null)
            {
                Refused++;
                var name = formation is not null && SupportTypeCatalog.TryGet(formation.TypeId, out var named) ? named.Name : "Formation";
                lines ??= new List<string>();
                lines.Add($"{name} #{id}: {plan.RefusalText}");
                continue;
            }
            if (LongRangeMovement.Commit(campaign, formation, SupportTypeCatalog.Get(formation.TypeId), plan)) Moved++;
        }
        Refusal = lines is null ? "" : string.Join("\n", lines);
        if (Moved > 0) campaign.MarkStrategicChange();
    }
}
