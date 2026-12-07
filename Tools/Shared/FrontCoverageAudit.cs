using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// Whether the fronts of every country at war run along the whole of its contact with the enemy.
///
/// The contact of a country is every land province it controls with a land neighbour controlled
/// by anybody it is fighting in a live war: the enemy leader, the leader's allies, its subjects
/// and every co-belligerent who joined later, and the ground either side has occupied. Each
/// (province, enemy) pair of the contact is one thing a front must cover:
///
/// - war: some war that sets the two against each other has the province on the country's side
///   front (StrategicWar.FriendlyFrontSet), which is what the general staff posts divisions on;
/// - line: for a seat with drawn defensive lines, a line of its own holds the province
///   (BattlePlanning.Posts reads a line before the war's front).
///
/// A gap is grouped into stretches of touching provinces, each with the enemies it faces, so a
/// report reads "Ukraine, 6 provinces facing BLR, uncovered" rather than a list of numbers.
/// Reads the campaign and writes nothing into it.
/// </summary>
public static class FrontCoverageAudit
{
    public sealed class Stretch
    {
        public int NationId;
        public readonly List<int> Provinces = new();
        public readonly SortedSet<int> Enemies = new();
        public string Reason = "";
    }

    public sealed class Country
    {
        public int NationId;
        public string Tag = "";
        public bool Human;
        /// <summary>(province, enemy) pairs of contact.</summary>
        public int Pairs;
        /// <summary>Contact provinces (any enemy).</summary>
        public int Provinces;
        /// <summary>Pairs on the side front of a war that sets the two against each other.</summary>
        public int WarPairs;
        /// <summary>Pairs on the side front of the war that files them, with a division of this country serving that war.</summary>
        public int MannedPairs;
        /// <summary>Contact provinces on a drawn defensive line of this country (only seats with lines).</summary>
        public int LineProvinces;
        public bool HasLines;
        public int FieldDivisions;
        public readonly List<Stretch> WarGaps = new();
        public readonly List<Stretch> LineGaps = new();
    }

    public sealed class Result
    {
        public readonly List<Country> Countries = new();
        public int Pairs, WarPairs, MannedPairs, MannablePairs, LinePairsProvinces, LineProvinces;
        /// <summary>Uncovered pairs the next step redraws before the staff looks: a war is marked moved, or the map moved under the fronts.</summary>
        public int PendingPairs;
        /// <summary>Uncovered pairs nothing redraws before the staff's next look: they wait for the five-day redraw.</summary>
        public int StalePairs;
        /// <summary>Uncovered pairs whose province is on another war's front of the same country.</summary>
        public int UnfiledPairs;
        public bool RedrawPending;

        public float WarShare => Pairs == 0 ? 1f : WarPairs / (float)Pairs;
        public float LineShare => LinePairsProvinces == 0 ? 1f : LineProvinces / (float)LinePairsProvinces;
        public float MannedShare => MannablePairs == 0 ? 1f : MannedPairs / (float)MannablePairs;
    }

    /// <summary>Measure every country fighting a live war; or only <paramref name="only"/> when given.</summary>
    public static Result Measure(Campaign c, int only = -1)
    {
        var result = new Result();
        var map = c.ProvinceMap;
        var control = c.ProvinceController ?? map?.ProvinceToNation;
        if (map is null || control is null) return result;
        var byMap = c.NationsByMapIndex();
        var live = Warfare.LiveWars(c).Where(w => w is { Ended: false }).ToList();
        // Sampled between steps: the next step redraws every front before the staff looks if a
        // war is marked moved, and - at the start of a day - if the map moved under them.
        result.RedrawPending = live.Any(w => w.FrontDirty || w.LastFrontDay < 0) ||
                               (c.Defines.FrontsFollowTheMap && Warfare.FrontsBehind(c));
        var fighting = new SortedSet<int>();
        foreach (var war in live)
        {
            foreach (var id in war.Side(true)) fighting.Add(id);
            foreach (var id in war.Side(false)) fighting.Add(id);
        }
        foreach (var nationId in fighting)
        {
            if (only >= 0 && nationId != only) continue;
            var nation = c.NationById(nationId);
            if (nation is null || nation.MapIndex <= 0) continue;
            var row = MeasureCountry(c, nation, live, map, control, byMap, result);
            if (row is null) continue;
            result.Countries.Add(row);
        }
        return result;
    }

    private static Country MeasureCountry(Campaign c, Nation nation, List<StrategicWar> live, ProvinceTopology map,
        ushort[] control, Dictionary<int, Nation> byMap, Result result)
    {
        var wars = live.Where(w => w.Involves(nation.Id)).ToList();
        if (wars.Count == 0) return null;
        var enemies = new HashSet<int>();
        foreach (var war in wars)
        foreach (var enemy in war.EnemiesOf(nation.Id))
            if (enemy != nation.Id) enemies.Add(enemy);
        var enemyMaps = new Dictionary<ushort, int>();
        foreach (var id in enemies)
            if (c.NationById(id) is { MapIndex: > 0 } e && e.MapIndex <= ushort.MaxValue) enemyMaps[(ushort)e.MapIndex] = id;
        if (enemyMaps.Count == 0) return null;

        var row = new Country
        {
            NationId = nation.Id, Tag = nation.Tag, Human = c.IsHumanControlled(nation) && !Delegation.Holds(nation, Delegation.Command)
        };
        var lineProvinces = new HashSet<int>();
        foreach (var line in c.FrontLines)
        {
            if (line.NationId != nation.Id) continue;
            if (line.Kind is not (FrontLineKind.Defence or FrontLineKind.AreaDefence or FrontLineKind.Offensive)) continue;
            BorderFronts.Refresh(c, line);
            row.HasLines = true;
            if (line.Kind == FrontLineKind.Offensive) lineProvinces.UnionWith(line.SourceProvinces);
            else lineProvinces.UnionWith(line.Provinces);
        }
        var servingWar = new HashSet<int>();
        var field = 0;
        foreach (var army in c.Armies)
        {
            if (army.NationId != nation.Id || army.TemplateId == MilitiaCore.TemplateId) continue;
            field++;
            if (army.AssignedWarId >= 0) servingWar.Add(army.AssignedWarId);
        }
        row.FieldDivisions = field;

        var warGap = new Dictionary<int, SortedSet<int>>();
        var warGapReason = new Dictionary<int, string>();
        var lineGap = new Dictionary<int, SortedSet<int>>();
        var own = (ushort)nation.MapIndex;
        for (var p = 1; p <= map.ProvinceCount && p < control.Length; p++)
        {
            if (control[p] != own || map.IsWater(p)) continue;
            var contact = false;
            foreach (var n in map.Neighbors[p])
            {
                if (n <= 0 || n >= control.Length || map.IsWater(n)) continue;
                if (!enemyMaps.TryGetValue(control[n], out var enemyId)) continue;
                // One pair per (province, enemy), however many of the enemy's provinces it touches.
                if (!PairSeen(p, enemyId)) continue;
                contact = true;
                row.Pairs++;
                var covered = false;
                var manned = false;
                foreach (var war in wars)
                {
                    if (!war.Opposes(nation.Id, enemyId) || !war.FriendlyFrontSet(nation.Id).Contains(p)) continue;
                    covered = true;
                    if (servingWar.Contains(war.Id)) manned = true;
                }
                if (covered) row.WarPairs++;
                if (manned) row.MannedPairs++;
                if (!covered)
                {
                    if (!warGap.TryGetValue(p, out var faced)) warGap[p] = faced = new SortedSet<int>();
                    faced.Add(enemyId);
                    var onAnyWar = wars.Any(w => w.FriendlyFrontSet(nation.Id).Contains(p));
                    var reason = (onAnyWar ? "on another war's front only" : "on no front") +
                                 (result.RedrawPending ? ", redraw pending" : ", no redraw pending");
                    warGapReason[p] = reason;
                    if (onAnyWar) result.UnfiledPairs++;
                    if (result.RedrawPending) result.PendingPairs++; else result.StalePairs++;
                }
            }
            ClearPairs();
            if (!contact) continue;
            row.Provinces++;
            if (row.HasLines)
            {
                if (lineProvinces.Contains(p)) row.LineProvinces++;
                else
                {
                    var faced = new SortedSet<int>();
                    foreach (var n in map.Neighbors[p])
                        if (n > 0 && n < control.Length && !map.IsWater(n) && enemyMaps.TryGetValue(control[n], out var e)) faced.Add(e);
                    lineGap[p] = faced;
                }
            }
        }
        result.Pairs += row.Pairs;
        result.WarPairs += row.WarPairs;
        if (row.FieldDivisions > 0)
        {
            result.MannedPairs += row.MannedPairs;
            result.MannablePairs += row.Pairs;
        }
        if (row.HasLines)
        {
            result.LinePairsProvinces += row.Provinces;
            result.LineProvinces += row.LineProvinces;
        }
        Group(map, nation.Id, warGap, warGapReason, row.WarGaps);
        Group(map, nation.Id, lineGap, null, row.LineGaps);
        return row;
    }

    [ThreadStatic] private static HashSet<long> _pairs;

    private static bool PairSeen(int province, int enemy) => (_pairs ??= new HashSet<long>()).Add(((long)province << 32) | (uint)enemy);
    private static void ClearPairs() => _pairs?.Clear();

    /// <summary>Uncovered provinces into stretches of touching provinces.</summary>
    private static void Group(ProvinceTopology map, int nationId, Dictionary<int, SortedSet<int>> gaps,
        Dictionary<int, string> reasons, List<Stretch> into)
    {
        var seen = new HashSet<int>();
        foreach (var start in gaps.Keys.OrderBy(p => p))
        {
            if (!seen.Add(start)) continue;
            var stretch = new Stretch { NationId = nationId, Reason = reasons?.GetValueOrDefault(start) ?? "" };
            var queue = new Queue<int>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var p = queue.Dequeue();
                stretch.Provinces.Add(p);
                stretch.Enemies.UnionWith(gaps[p]);
                foreach (var n in map.Neighbors[p])
                    if (gaps.ContainsKey(n) && seen.Add(n)) queue.Enqueue(n);
            }
            stretch.Provinces.Sort();
            into.Add(stretch);
        }
    }

    public static string Describe(Campaign c, Stretch stretch) =>
        $"{c.NationById(stretch.NationId)?.Tag} {stretch.Provinces.Count} province(s) facing " +
        string.Join("+", stretch.Enemies.Select(id => c.NationById(id)?.Tag ?? id.ToString())) +
        $" from #{stretch.Provinces[0]}" + (stretch.Reason.Length > 0 ? " - " + stretch.Reason : "");
}
