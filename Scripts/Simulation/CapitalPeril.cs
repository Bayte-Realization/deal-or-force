using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// How close an enemy stands to a capital: fallen, or so many provinces away on the country's own
/// ground. An enemy waiting behind the border is not a capital about to fall however near the
/// border the city lies, so only occupied ground counts. Reads the map; changes nothing.
/// </summary>
public static class CapitalPeril
{
    public const int DefaultRings = 3;

    /// <param name="Danger">0 nobody near, 1 the enemy is in the city or at its gates.</param>
    /// <param name="Provinces">Provinces between the capital and the nearest occupied ground; 0 when it has fallen.</param>
    public readonly record struct Reading(float Danger, int Provinces, int EnemyId, bool Fallen);

    internal readonly record struct Notice(int Country, int Province, int Enemy, int Distance, int ReviewDay = -1)
    {
        internal bool Active => Province > 0;
    }

    public static Reading Of(Campaign c, Nation n, int rings = DefaultRings) =>
        At(c, n, n?.CapitalProvinceId ?? 0, rings, includeForeign: false);

    internal static Reading At(Campaign c, Nation n, int capital, int rings, bool includeForeign)
    {
        if (c?.ProvinceMap is not { } map || c.ProvinceController is not { } control || n is null) return default;
        if (capital <= 0 || capital > map.ProvinceCount || capital >= control.Length) return default;
        // The legal capital may have been ceded since: then its loss is not a fall.
        if (map.ProvinceToNation[capital] != n.MapIndex) return default;

        HashSet<int> enemies = null;
        var open = Warfare.OpenWars(c);
        for (var i = 0; i < open.Count; i++)
        {
            var war = open[i];
            if (war.Ended || !war.Involves(n.Id)) continue;
            foreach (var enemyId in war.EnemiesOf(n.Id))
                if (c.NationById(enemyId) is { MapIndex: > 0 } enemy) (enemies ??= new()).Add(enemy.MapIndex);
        }
        if (enemies is null) return default;
        if (enemies.Contains(control[capital])) return new(1f, 0, IdOf(c, control[capital]), true);
        if (control[capital] != n.MapIndex) return default;

        rings = Math.Clamp(rings, 1, 8);
        var seen = new HashSet<int> { capital };
        var edge = new List<int> { capital };
        var next = new List<int>();
        for (var ring = 1; ring <= rings; ring++)
        {
            next.Clear();
            for (var i = 0; i < edge.Count; i++)
            {
                var row = map.Neighbors[edge[i]];
                if (row is null) continue;
                for (var j = 0; j < row.Length; j++)
                {
                    var province = row[j];
                    if (province <= 0 || province >= control.Length || !seen.Add(province)) continue;
                    bool domestic = map.ProvinceToNation[province] == n.MapIndex;
                    if ((domestic || includeForeign) && enemies.Contains(control[province]))
                        return new(1f - (ring - 1f) / rings, ring, IdOf(c, control[province]), false);
                    if (domestic) next.Add(province);
                }
            }
            if (next.Count == 0) break;
            (edge, next) = (next, edge);
        }
        return default;
    }

    private static int IdOf(Campaign c, int mapIndex) => c.NationByMapIndex(mapIndex)?.Id ?? -1;
}
