using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

/// <summary>A front is anchored to a country pair and geographic endpoints, not old province IDs.</summary>
public static class BorderFronts
{
    public static HashSet<int> Candidates(Campaign campaign, int nationId, int foreignId)
    {
        var result = new HashSet<int>();
        var map = campaign.ProvinceMap;
        var own = campaign.NationById(nationId);
        var other = campaign.NationById(foreignId);
        if (map is null || own is null || other is null || own == other) return result;
        var control = campaign.ProvinceController ?? map.ProvinceToNation;
        var friendly = MilitaryAccess.Controllers(campaign, nationId);
        friendly.Remove((ushort)other.MapIndex);

        if (NativeKernelsLoader.EnableWideMigrationDefault &&
            NativeKernelsLoader.HasCapability(NativeKernelsLoader.CapWideMigration) &&
            NativeProvinceGraph.ForMap(map) is { } nativeGraph)
        {
            var maxCode = 0;
            foreach (var code in friendly)
                if (code > maxCode) maxCode = code;
            var words = (maxCode >> 6) + 1;
            var bits = _friendlyBits;
            if (bits is null || bits.Length < words)
                bits = _friendlyBits = new ulong[Math.Max(words, 64)];
            var cands = _candidateScratch;
            if (cands is null || cands.Length < map.ProvinceCount + 1)
                cands = _candidateScratch = new int[map.ProvinceCount + 1];

            foreach (var code in friendly)
                bits[code >> 6] |= 1UL << (code & 63);
            try
            {
                if (nativeGraph.TryFrontCandidates(control, bits.AsSpan(0, words), (ushort)other.MapIndex, cands, out var count))
                {
                    for (var i = 0; i < count; i++) result.Add(cands[i]);
                    return result;
                }
            }
            finally
            {
                Array.Clear(bits, 0, words);
            }
        }

        // The friendly controllers as a flat mask: the walk over the whole map asks it once per
        // province, and a hash lookup there cost more than the rest of the walk together.
        var mask = _friendlyMask ??= new bool[ushort.MaxValue + 1];
        foreach (var code in friendly) mask[code] = true;
        try
        {
            var foreign = other.MapIndex;
            var neighbors = map.Neighbors;
            for (var p = 1; p <= map.ProvinceCount; p++)
            {
                if (!mask[control[p]] || map.IsWater(p)) continue;
                var around = neighbors[p];
                for (var i = 0; i < around.Length; i++)
                {
                    var n = around[i];
                    if (control[n] == foreign && !map.IsWater(n)) { result.Add(p); break; }
                }
            }
        }
        finally
        {
            foreach (var code in friendly) mask[code] = false;
        }
        return result;
    }

    [ThreadStatic] private static bool[] _friendlyMask;
    [ThreadStatic] private static ulong[] _friendlyBits;
    [ThreadStatic] private static int[] _candidateScratch;

    public static int ForeignAt(Campaign campaign, int nationId, int province)
    {
        var map = campaign.ProvinceMap;
        var nation = campaign.NationById(nationId);
        if (map is null || nation is null || province <= 0 || province > map.ProvinceCount) return -1;
        var control = campaign.ProvinceController ?? map.ProvinceToNation;
        var friendly = MilitaryAccess.Controllers(campaign, nationId);
        var owner = control[province];
        var isFriendly = friendly.Contains(owner);
        var touchesFriendly = map.Neighbors[province].Any(n => !map.IsWater(n) && friendly.Contains(control[n]));
        if (!isFriendly && !touchesFriendly) return -1;
        var foreign = !isFriendly && touchesFriendly
            ? owner
            : map.Neighbors[province]
                .Where(n => !map.IsWater(n) && control[n] != 0 && !friendly.Contains(control[n]))
                .Select(n => control[n])
                .OrderByDescending(c => WarCoalition.IsHostileControllerAnyWar(campaign, nationId, c))
                .ThenBy(c => c)
                .FirstOrDefault();
        return campaign.Nations.FirstOrDefault(n => n.MapIndex == foreign)?.Id ?? -1;
    }

    /// <summary>
    /// Everybody this country is fighting, in any war: the other side's leader and every
    /// co-belligerent on it, war by war. Filled into a set the caller owns.
    /// </summary>
    public static void FillEnemies(Campaign campaign, int nationId, HashSet<int> into)
    {
        into.Clear();
        var live = Warfare.LiveWars(campaign);
        for (var index = 0; index < live.Count; index++)
        {
            var war = live[index];
            if (war.Ended || !war.Involves(nationId)) continue;
            foreach (var enemy in war.EnemiesOf(nationId))
                if (enemy != nationId) into.Add(enemy);
        }
    }

    /// <summary>
    /// A fingerprint of who this country is fighting, so a whole front knows when to be worked
    /// out again. The map revision alone is not enough: a war can begin or end, and an ally can
    /// join the other side, without a single province changing hands.
    /// </summary>
    public static long EnemyStamp(Campaign campaign, int nationId)
    {
        long stamp = 17;
        var count = 0;
        var live = Warfare.LiveWars(campaign);
        for (var index = 0; index < live.Count; index++)
        {
            var war = live[index];
            if (war.Ended || !war.Involves(nationId)) continue;
            foreach (var enemy in war.EnemiesOf(nationId))
            {
                if (enemy == nationId) continue;
                stamp += unchecked((enemy + 1L) * 0x1E3779B97F4A7C15L) >> 7;
                count++;
            }
            // Summed through a mix, like the enemies: a plain XOR of ids let three allies
            // joining at once (3, 5 and 6) leave the stamp where it was.
            foreach (var ally in war.Side(war.IsAttacking(nationId)))
                if (ally != nationId) stamp += unchecked((ally + 1L) * 0x2545F4914F6CDD1DL) >> 9;
        }
        return (stamp ^ DiplomaticRelation.RouteAccessMutationVersion) ^ ((long)count << 48);
    }

    private static readonly HashSet<int> WholeFrontEnemies = new();
    private static bool[] WholeFrontHostile = Array.Empty<bool>();

    /// <summary>Every land province held by this country or a friendly staging partner touching an enemy.</summary>
    public static HashSet<int> WholeFront(Campaign campaign, int nationId)
    {
        var result = new HashSet<int>();
        var map = campaign.ProvinceMap;
        var own = campaign.NationById(nationId);
        if (map is null || own is null) return result;
        var control = campaign.ProvinceController ?? map.ProvinceToNation;
        FillEnemies(campaign, nationId, WholeFrontEnemies);
        if (WholeFrontEnemies.Count == 0) return result;
        var hostile = FillHostileFlags(campaign, own.MapIndex);
        var friendly = FillSideFlags(campaign, nationId, own.MapIndex, hostile);
        for (var p = 1; p <= map.ProvinceCount; p++)
        {
            var holder = control[p];
            if (!map.IsWater(p) && holder > 0 && holder < friendly.Length && friendly[holder] && TouchesHostile(map, control, hostile, p))
                result.Add(p);
        }
        return result;
    }

    private static bool[] WholeFrontSide = Array.Empty<bool>();

    /// <summary>
    /// The map codes whose land a whole front may post troops on: the country's own and that of the
    /// nations fighting on its side of a live war. A country that only granted passage, or an
    /// overlord that is not in the war, is not on the list: their land is a place to stand in, not a front.
    /// </summary>
    private static bool[] FillSideFlags(Campaign campaign, int nationId, int ownMapIndex, bool[] hostile)
    {
        if (WholeFrontSide.Length < WholeFrontHostile.Length) WholeFrontSide = new bool[WholeFrontHostile.Length];
        Array.Clear(WholeFrontSide);
        if (ownMapIndex > 0 && ownMapIndex < WholeFrontSide.Length) WholeFrontSide[ownMapIndex] = true;
        var live = Warfare.LiveWars(campaign);
        for (var index = 0; index < live.Count; index++)
        {
            var war = live[index];
            if (war.Ended || !war.Involves(nationId)) continue;
            foreach (var id in war.Side(war.IsAttacking(nationId)))
                if (campaign.NationById(id) is { MapIndex: > 0 } mate && mate.MapIndex < WholeFrontSide.Length && !hostile[mate.MapIndex])
                    WholeFrontSide[mate.MapIndex] = true;
        }
        return WholeFrontSide;
    }

    private static bool[] FillHostileFlags(Campaign campaign, int ownMapIndex)
    {
        var largest = 0;
        foreach (var nation in campaign.Nations) largest = Math.Max(largest, nation.MapIndex);
        if (WholeFrontHostile.Length <= largest) WholeFrontHostile = new bool[largest + 1];
        Array.Clear(WholeFrontHostile);
        foreach (var id in WholeFrontEnemies)
            if (campaign.NationById(id) is { MapIndex: > 0 } enemy && enemy.MapIndex != ownMapIndex)
                WholeFrontHostile[enemy.MapIndex] = true;
        return WholeFrontHostile;
    }

    private static bool TouchesHostile(ProvinceTopology map, ushort[] control, bool[] hostile, int province)
    {
        foreach (var n in map.Neighbors[province])
        {
            var other = control[n];
            if (other > 0 && other < hostile.Length && hostile[other] && !map.IsWater(n)) return true;
        }
        return false;
    }

    /// <summary>
    /// Where this country touches ground held by anybody it is fighting and none of its own lines
    /// stands: how many of its provinces, and the enemies they face (filled into a set the caller
    /// owns, when given).
    ///
    /// A front drawn on one border is a front against one country. A player at war with a
    /// coalition who drew it along the enemy leader's border - the obvious thing to draw - left
    /// the border with the leader's allies, and with anybody who joined later, to nobody, and was
    /// never told: the planning bar now says how much is left and offers the whole front. Lines
    /// that hold ground count (a front, an area, the departure line of an attack); a fallback
    /// line behind the front does not. Allocates; for the interface and the tests, not the tick.
    /// </summary>
    public static int Unplanned(Campaign campaign, int nationId, HashSet<int> facing = null)
    {
        facing?.Clear();
        var map = campaign?.ProvinceMap;
        var own = campaign?.NationById(nationId);
        var control = campaign?.ProvinceController ?? map?.ProvinceToNation;
        if (map is null || own is null || control is null || own.MapIndex <= 0) return 0;
        var enemies = new HashSet<int>();
        FillEnemies(campaign, nationId, enemies);
        if (enemies.Count == 0) return 0;
        var hostile = new Dictionary<ushort, int>();
        foreach (var id in enemies)
            if (campaign.NationById(id) is { MapIndex: > 0 } enemy && enemy.MapIndex != own.MapIndex && enemy.MapIndex <= ushort.MaxValue)
                hostile[(ushort)enemy.MapIndex] = id;
        var planned = new HashSet<int>();
        foreach (var line in campaign.FrontLines)
        {
            if (line.NationId != nationId) continue;
            if (line.Kind is FrontLineKind.Defence or FrontLineKind.AreaDefence)
            {
                Refresh(campaign, line);
                planned.UnionWith(line.Provinces);
            }
            else if (line.Kind == FrontLineKind.Offensive)
            {
                Refresh(campaign, line);
                planned.UnionWith(line.SourceProvinces.Count > 0 ? line.SourceProvinces : line.Provinces);
            }
        }
        var left = 0;
        var code = (ushort)own.MapIndex;
        for (var p = 1; p <= map.ProvinceCount && p < control.Length; p++)
        {
            if (control[p] != code || map.IsWater(p) || planned.Contains(p)) continue;
            var touches = false;
            foreach (var n in map.Neighbors[p])
            {
                if (n <= 0 || n >= control.Length || map.IsWater(n) || !hostile.TryGetValue(control[n], out var enemy)) continue;
                touches = true;
                if (facing is null) break;
                facing.Add(enemy);
            }
            if (touches) left++;
        }
        return left;
    }

    /// <summary>The enemies of this country next to any of these provinces, filled into a set the caller owns.</summary>
    public static void EnemiesFacing(Campaign campaign, int nationId, IEnumerable<int> provinces, HashSet<int> into)
    {
        into.Clear();
        var map = campaign?.ProvinceMap;
        var control = campaign?.ProvinceController ?? map?.ProvinceToNation;
        if (map is null || control is null || provinces is null) return;
        var enemies = new HashSet<int>();
        FillEnemies(campaign, nationId, enemies);
        var hostile = new Dictionary<ushort, int>();
        foreach (var id in enemies)
            if (campaign.NationById(id) is { MapIndex: > 0 } enemy && enemy.MapIndex <= ushort.MaxValue)
                hostile[(ushort)enemy.MapIndex] = id;
        foreach (var p in provinces)
        {
            if (p <= 0 || p > map.ProvinceCount) continue;
            foreach (var n in map.Neighbors[p])
                if (n > 0 && n < control.Length && !map.IsWater(n) && hostile.TryGetValue(control[n], out var enemy))
                    into.Add(enemy);
        }
    }

    /// <summary>An enemy at war with this country holding land next to this province, or -1.</summary>
    public static int EnemyAt(Campaign campaign, int nationId, int province)
    {
        EnemiesAt(campaign, nationId, province, out var first, out _);
        return first;
    }

    /// <summary>
    /// The two enemies of this country with land next to this province, lowest id first (-1 where there is
    /// none). A post on a corner between two enemies faces both, and the planned edge is drawn to either of
    /// them (planned_border in the map shader); a third is not drawn separately, the front itself still holds.
    /// </summary>
    public static void EnemiesAt(Campaign campaign, int nationId, int province, out int first, out int second)
    {
        first = -1;
        second = -1;
        var map = campaign.ProvinceMap;
        if (map is null || province <= 0 || province > map.ProvinceCount) return;
        var control = campaign.ProvinceController ?? map.ProvinceToNation;
        var live = Warfare.LiveWars(campaign);
        for (var index = 0; index < live.Count; index++)
        {
            var war = live[index];
            if (war.Ended || !war.Involves(nationId)) continue;
            foreach (var enemyId in war.EnemiesOf(nationId))
            {
                if (enemyId == nationId || enemyId == first || enemyId == second) continue;
                var enemy = campaign.NationById(enemyId);
                if (enemy is null || enemy.MapIndex <= 0) continue;
                var touches = false;
                foreach (var n in map.Neighbors[province])
                    if (control[n] == enemy.MapIndex && !map.IsWater(n)) { touches = true; break; }
                if (!touches) continue;
                if (first < 0 || enemyId < first) { second = first; first = enemyId; }
                else if (second < 0 || enemyId < second) second = enemyId;
            }
        }
    }

    /// <summary>The war a post on a whole front belongs to, or null when no war claims it.</summary>
    public static StrategicWar WarAt(Campaign campaign, int nationId, int province)
    {
        if (province <= 0) return null;
        var live = Warfare.LiveWars(campaign);
        for (var index = 0; index < live.Count; index++)
            if (!live[index].Ended && live[index].Involves(nationId) && live[index].FriendlyFront(nationId).Contains(province))
                return live[index];
        var map = campaign.ProvinceMap;
        var control = campaign.ProvinceController ?? map?.ProvinceToNation;
        if (map is null || control is null || province >= map.Neighbors.Length) return null;
        foreach (var nb in map.Neighbors[province])
            if (!map.IsWater(nb) && nb > 0 && nb < control.Length &&
                WarCoalition.FindWarAgainstController(campaign, nationId, control[nb]) is { } found)
                return found;
        return null;
    }

    /// <summary>Divisions stood down by peace returned to their whole front if any war still has one.</summary>
    public static void ReturnToWholeFronts(Campaign campaign, IReadOnlyList<Army> released)
    {
        foreach (var army in released)
        {
            if (army.FrontLineId < 0 || army.OrderKind != ArmyOrder.Manual || army.DirectOrder) continue;
            var line = BattlePlanning.LineFor(campaign, army);
            if (line is not { AllEnemies: true, Kind: FrontLineKind.Defence }) continue;
            line.PostsDay = int.MinValue;
            new SetArmyOrderCommand { IssuerId = army.NationId, ArmyId = army.Id, Order = ArmyOrder.DefendFront }.Apply(campaign);
        }
    }

    public static HashSet<int> Resolve(Campaign campaign, DrawnFrontLine line)
    {
        if (line.AllEnemies) return WholeFront(campaign, line.NationId);
        var available = Candidates(campaign, line.NationId, line.BorderNationId);
        if (available.Count == 0) return available;
        var map = campaign.ProvinceMap;
        var start = Nearest(map, available, line.StartLatitude, line.StartLongitude);
        // Never bridge separate borders across sea or neutral land.
        if (line.WholeBorder) return WholeBorder(campaign, available, start, line.NationId);
        var end = Nearest(map, available, line.EndLatitude, line.EndLongitude);
        var queue = new Queue<int>();
        var previous = new Dictionary<int, int> { [start] = -1 };
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            foreach (var next in map.Neighbors[p].OrderBy(n => n))
                if (available.Contains(next) && previous.TryAdd(next, p)) queue.Enqueue(next);
        }
        if (!previous.ContainsKey(end)) end = Nearest(map, previous.Keys, line.EndLatitude, line.EndLongitude);
        var result = new HashSet<int>();
        for (var p = end; p > 0; p = previous[p]) result.Add(p);
        return result;
    }

    /// <summary>
    /// Every stretch of the border with one country that can be walked to over our own ground.
    ///
    /// It used to be the one stretch the click landed on: the provinces touching that country,
    /// joined only through each other. A border runs in pieces wherever a province of ours
    /// between two that touch it does not touch it itself, so Ukraine's border with Russia came
    /// out as three, and a "standing front on the whole border with Russia" left five provinces
    /// north of Chernihiv and one by Kherson to nobody. The pieces are joined through our own
    /// land now - still never across the sea or anybody else's ground, so an island or an
    /// overseas territory with a border of its own stays out of a front on the mainland.
    /// </summary>
    private static HashSet<int> WholeBorder(Campaign campaign, HashSet<int> available, int start, int nationId)
    {
        var map = campaign.ProvinceMap;
        var control = campaign.ProvinceController ?? map.ProvinceToNation;
        var own = campaign.NationById(nationId);
        var code = own is null ? -1 : own.MapIndex;
        var result = new HashSet<int>();
        var seen = new HashSet<int> { start };
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            if (available.Contains(p)) result.Add(p);
            foreach (var next in map.Neighbors[p])
            {
                if (next <= 0 || next >= control.Length || map.IsWater(next)) continue;
                if (!available.Contains(next) && control[next] != code) continue;
                if (seen.Add(next)) queue.Enqueue(next);
            }
        }
        return result;
    }

    private static int Nearest(ProvinceTopology map, IEnumerable<int> candidates, float lat, float lon) =>
        candidates.OrderBy(p => Distance(map.CenterOf(p), lat, lon)).ThenBy(p => p).First();
    private static double Distance((float Latitude, float Longitude) point, float lat, float lon)
    {
        var dx = Math.Abs(point.Longitude - lon);
        dx = MathF.Min(dx, 360 - dx) * MathF.Cos(lat * MathF.PI / 180);
        var dy = point.Latitude - lat;
        return dx * dx + dy * dy;
    }

    public static void Refresh(Campaign campaign, DrawnFrontLine line)
    {
        if (line.Kind == FrontLineKind.Offensive && line.ObjectiveSequence.Count > 0 && line.BorderNationId >= 0)
        {
            if (line.BorderRevision == campaign.MapRevision || line.ActiveOffensivePhase > 0 ||
                OffensivePlanning.HasNextPhase(line)) return;
            line.SourceProvinces.Clear();
            line.SourceProvinces.UnionWith(Resolve(campaign, line));
            line.PostsDay = int.MinValue;
            line.BorderRevision = campaign.MapRevision;
            return;
        }
        if (line.Kind == FrontLineKind.Defence && line.AllEnemies)
        {
            // Again whenever the map moves or the list of enemies does, and only then: this
            // is asked for every division on the line every day.
            var stamp = EnemyStamp(campaign, line.NationId);
            if (line.BorderRevision == campaign.MapRevision && line.EnemyStamp == stamp) return;
            line.Provinces.Clear();
            line.Provinces.UnionWith(WholeFront(campaign, line.NationId));
            line.PostsDay = int.MinValue;
            line.BorderRevision = campaign.MapRevision;
            line.EnemyStamp = stamp;
            return;
        }
        if (line.Kind != FrontLineKind.Defence || line.BorderNationId < 0 ||
            line.BorderRevision == campaign.MapRevision) return;
        line.Provinces.Clear();
        line.Provinces.UnionWith(Resolve(campaign, line));
        line.PostsDay = int.MinValue;
        line.BorderRevision = campaign.MapRevision;
    }
}
