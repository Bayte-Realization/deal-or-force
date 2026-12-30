// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>A read-only presentation of the exact sequence returned by FleetQuote.Harbours.</summary>
internal sealed class ShipyardPorts
{
    private readonly record struct Stamp(ProvinceTopology Map, int Owner, int Revision, int Language, int Year);
    private static Stamp Current(Campaign c, Nation n) => new(c.ProvinceMap, n.Id, c.MapRevision, Loc.Revision, c.Date.Year);
    private Stamp _stamp;

    internal readonly record struct Entry(int Id, string Label, bool Named = false);

    // Keep the active item pinned. Page controls never stand in for province IDs.
    internal readonly record struct Page(IReadOnlyList<Entry> Items, int Selected, int Number = 0)
    {
        private const int Alternatives = 6;
        public int Last => Math.Max(0, (Items.Count - 2) / Alternatives);
        public Page Turn(int delta) => this with { Number = Math.Clamp(Number + delta, 0, Last) };

        public IEnumerable<Entry> Rows()
        {
            if (Items.Count == 0) yield break;
            yield return Items[Selected];
            int begin = Number * Alternatives;
            int end = Math.Min(begin + Alternatives, Items.Count - 1);
            for (int i = begin; i < end; i++)
                yield return Items[i < Selected ? i : i + 1];
        }
    }

    private sealed class Area
    {
        public readonly List<Entry> Ports = new();
        public readonly int First;
        public int TopCity = int.MaxValue;
        public Area(int first) => First = first;
    }

    private readonly Dictionary<int, Area> _areas = new();
    private readonly Dictionary<int, int> _regionsByPort = new();
    private readonly List<Entry> _regions = new();
    private readonly StringComparer _alphabet = StringComparer.Create(Loc.Culture, true);
    internal int DefaultPort { get; } = -1;

    internal ShipyardPorts(Campaign c, Nation n)
    {
        _stamp = Current(c, n);
        foreach (var port in FleetQuote.Harbours(c, n))
        {
            if (DefaultPort < 0) DefaultPort = port;
            AddPort(c, port);
        }
        foreach (var (region, area) in _areas)
        {
            area.Ports.Sort(ComparePorts);
            _regions.Add(new Entry(region, RegionLabel(c, region, area)));
        }
        _regions.Sort(CompareLabels);
    }

    // A front can move daily on the other side of the world. Check the existing
    // coast without allocating an enumerator, and rebuild only when our options change.
    internal bool Reusable(Campaign c, Nation n)
    {
        var next = Current(c, n);
        if (next == _stamp) return true;
        if (next != (_stamp with { Revision = next.Revision }) || !SameCoast(c, n)) return false;
        _stamp = next;
        return true;
    }

    private bool SameCoast(Campaign c, Nation n)
    {
        var coast = SeaLanes.CoastalProvinces(c.ProvinceMap);
        int owned = 0;
        for (int i = 0; i < coast.Count; i++)
        {
            int port = coast[i];
            if (!FleetQuote.OwnPort(c, n, port)) continue;
            if (!_regionsByPort.TryGetValue(port, out int region) || c.ProvinceMap.ProvinceToState[port] != region)
                return false;
            owned++;
        }
        return owned == _regionsByPort.Count;
    }

    private static string CityName(Campaign c, CityDefinition city) => CityCatalog.DisplayName(c, city);

    private void AddPort(Campaign c, int port)
    {
        int region = c.ProvinceMap.ProvinceToState[port];
        _regionsByPort.Add(port, region);
        if (!_areas.TryGetValue(region, out var area))
            _areas.Add(region, area = new Area(port));
        int index = CityCatalog.IndexIn(c.ProvinceMap, port);
        if (index >= 0) area.TopCity = Math.Min(area.TopCity, index);
        var city = index >= 0 ? CityCatalog.All[index] : null;
        area.Ports.Add(new Entry(port, PortLabel(c, port, city), city != null));
    }

    private static string PortLabel(Campaign c, int port, CityDefinition city)
    {
        var name = CityName(c, city);
        if (!string.IsNullOrWhiteSpace(name)) return $"{name} · {port}";
        var p = c.ProvinceMap.CenterOf(port);
        return string.Create(Loc.Culture, $"{Loc.Get("Province")} {port} · {p.Latitude:0.0}° {p.Longitude:0.0}°");
    }

    private static string RegionLabel(Campaign c, int region, Area area)
    {
        var title = RegionNames.DisplayName(c, c.StateByMapIndex(region)) ?? $"{Loc.Get("Region")} {region}";
        var city = area.TopCity == int.MaxValue ? null : CityName(c, CityCatalog.All[area.TopCity]);
        if (!string.IsNullOrWhiteSpace(city) && city != title) title += " · " + city;
        return $"{title} ({area.Ports.Count})";
    }

    private int CompareLabels(Entry a, Entry b)
    {
        var order = _alphabet.Compare(a.Label, b.Label);
        return order == 0 ? a.Id.CompareTo(b.Id) : order;
    }

    private int ComparePorts(Entry a, Entry b)
    {
        if (a.Named != b.Named) return a.Named ? -1 : 1;
        return a.Named ? CompareLabels(a, b) : a.Id.CompareTo(b.Id);
    }

    internal int Resolve(int port) => _regionsByPort.ContainsKey(port) ? port : DefaultPort;
    internal int FirstIn(int region) => _areas[region].First;
    internal Page Regions(int port) => Select(_regions, _regionsByPort[port]);
    internal Page Ports(int port) => Select(_areas[_regionsByPort[port]].Ports, port);

    private static Page Select(List<Entry> items, int id)
    {
        for (var i = 0; i < items.Count; i++)
            if (items[i].Id == id) return new Page(items, i);
        throw new ArgumentOutOfRangeException(nameof(id));
    }
}
