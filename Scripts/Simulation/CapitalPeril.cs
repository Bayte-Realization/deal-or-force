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
        new Search(c, n, new Site(n?.CapitalProvinceId ?? 0, rings, false)).Inspect();

    // A foreign border also matters when choosing a new capital. In either
    // case only domestic ground can extend the search to another ring.
    internal static Reading AtCandidate(Campaign c, Nation n, int province, int rings) =>
        new Search(c, n, new Site(province, rings, true)).Inspect();

    private readonly record struct Site(int Province, int Rings, bool IncludeForeign);

    private struct Search
    {
        private readonly Campaign _world;
        private readonly Nation _owner;
        private readonly Site _site;
        private readonly ProvinceTopology _map;
        private readonly ushort[] _control;
        private HashSet<int> _enemies, _seen;
        private List<int> _edge, _next;

        internal Search(Campaign world, Nation owner, Site site)
        {
            _world = world;
            _owner = owner;
            _site = site;
            _map = world?.ProvinceMap;
            _control = world?.ProvinceController;
        }

        internal Reading Inspect()
        {
            if (_map is null || _control is null) return default;
            if (_owner is null || !OwnedCapital()) return default;
            FindEnemies();
            if (_enemies is null) return default;
            int holder = _control[_site.Province];
            if (_enemies.Contains(holder)) return new(1f, 0, IdOf(holder), true);
            return holder == _owner.MapIndex ? Nearest() : default;
        }

        // A ceded legal capital no longer counts as fallen.
        private bool OwnedCapital()
        {
            int p = _site.Province;
            return p > 0 && p <= _map.ProvinceCount && p < _control.Length &&
                _map.ProvinceToNation[p] == _owner.MapIndex;
        }

        private void FindEnemies()
        {
            var open = Warfare.OpenWars(_world);
            for (int i = 0; i < open.Count; i++)
            {
                var war = open[i];
                if (!war.Ended && war.Involves(_owner.Id)) AddOpponents(war);
            }
        }

        private void AddOpponents(StrategicWar war)
        {
            foreach (var id in war.EnemiesOf(_owner.Id))
                if (_world.NationById(id) is { MapIndex: > 0 } enemy) (_enemies ??= new()).Add(enemy.MapIndex);
        }

        private Reading Nearest()
        {
            int rings = Math.Clamp(_site.Rings, 1, 8);
            _seen = new HashSet<int> { _site.Province };
            _edge = new List<int> { _site.Province };
            _next = new List<int>();
            for (int ring = 1; ring <= rings; ring++)
            {
                int enemy = ScanRing();
                if (enemy > 0) return new(1f - (ring - 1f) / rings, ring, IdOf(enemy), false);
                if (_next.Count == 0) break;
                (_edge, _next) = (_next, _edge);
            }
            return default;
        }

        private int ScanRing()
        {
            _next.Clear();
            for (int i = 0; i < _edge.Count; i++)
            {
                int enemy = ScanNeighbours(_map.Neighbors[_edge[i]]);
                if (enemy > 0) return enemy;
            }
            return 0;
        }

        // An absent neighbour list is an empty span.
        private int ScanNeighbours(ReadOnlySpan<int> row)
        {
            foreach (int province in row)
            {
                int enemy = Visit(province);
                if (enemy > 0) return enemy;
            }
            return 0;
        }

        private int Visit(int province)
        {
            if (province <= 0 || province >= _control.Length) return 0;
            if (!_seen.Add(province)) return 0;
            bool domestic = _map.ProvinceToNation[province] == _owner.MapIndex;
            if (!domestic && !_site.IncludeForeign) return 0;
            if (_enemies.Contains(_control[province])) return _control[province];
            if (domestic) _next.Add(province);
            return 0;
        }

        private int IdOf(int mapIndex) => _world.NationByMapIndex(mapIndex)?.Id ?? -1;
    }
}
