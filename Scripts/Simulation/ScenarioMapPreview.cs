using System;
using System.IO;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioMapDraft
{
    // This is the map renderer’s own read model. It has no agents, orders, clock
    // runner or save slot. The draft stays authoritative, including on Undo.
    internal Campaign CreateMapPreview()
    {
        var world = new Campaign(Settings.Seed)
        {
            IsPaused = true, MapId = MapId, ScenarioId = Id,
            Date = new GameDate(Settings.Year, Settings.Month, Settings.Day) { Hour = Settings.Hour }
        };
        var source = _world["Nations"].AsArray();
        for (var i = 0; i < Countries.Length; i++)
            world.AddNation(PreviewNation(Countries[i], source[i]), player: i == 0);
        // CapitalCore also checks whether the seat is on populated, usable ground.
        var states = _world["States"].AsArray();
        for (var i = 0; i < Regions.Length; i++)
        {
            var region = Regions[i];
            world.States.Add(new ScenarioState
            {
                MapIndex = region.MapIndex,
                Name = region.Name,
                NationMapIndex = region.Owner,
                Population = PreviewValue(states[i], "Population", 0L),
                Kind = PreviewValue(states[i], "Kind", "Region"),
                Unclaimed = PreviewValue(states[i], "Unclaimed", false),
                NationId = world.NationByMapIndex(region.Owner)?.Tag ?? ""
            });
        }
        if (_world["DestroyedProvinces"] is JsonArray destroyed)
            foreach (var province in destroyed) world.DestroyedProvinces.Add(province.GetValue<int>());
        world.InvalidateStateIndex();
        return world;
    }

    // Older snapshots can lack a province, city or temporary seat.
    private static T PreviewValue<T>(JsonNode source, string key, T fallback) =>
        source[key] is { } value ? value.GetValue<T>() : fallback;

    private static Nation PreviewNation(Country country, JsonNode source) => new()
    {
        MapIndex = country.MapIndex,
        Tag = country.Tag,
        Name = country.Name,
        Color = country.Color,
        Population = PreviewValue(source, "Population", 0L),
        CapitalName = PreviewValue(source, "CapitalName", ""),
        CapitalCityId = source["CapitalCityId"]?.GetValue<string>(),
        CapitalProvinceId = PreviewValue(source, "CapitalProvinceId", 0),
        CapitalStateMapIndex = PreviewValue(source, "CapitalStateMapIndex", 0),
        GovernmentSeatProvinceId = PreviewValue(source, "GovernmentSeatProvinceId", 0),
        CapitalLatitude = PreviewValue(source, "CapitalLatitude", 0f),
        CapitalLongitude = PreviewValue(source, "CapitalLongitude", 0f)
    };

    internal (bool Owners, bool Regions) PaintPreview(ProvinceTopology map, ushort[] control)
    {
        if (map.ProvinceCount != ProvinceCount || control.Length != ProvinceCount + 1)
            throw new InvalidDataException("This scenario and map use different provinces.");
        bool owners = false, regions = false;
        for (int p = 1; p <= ProvinceCount; p++)
        {
            var owner = checked((ushort)_owners[p]);
            var state = checked((ushort)_states[p]);
            owners |= map.ProvinceToNation[p] != owner;
            regions |= map.ProvinceToState[p] != state;
            map.ProvinceToNation[p] = owner;
            map.ProvinceToState[p] = state;
            control[p] = checked((ushort)_controllers[p]);
        }
        return (owners, regions);
    }
}

public sealed partial class Campaign
{
    internal void UpdateEditorMap(ScenarioMapDraft draft, ProvinceTopology map)
    {
        var replaced = !ReferenceEquals(map, ProvinceMap);
        if (replaced)
        {
            ProvinceMap = map;
            ProvinceController = new ushort[map.ProvinceCount + 1];
            ProvinceOccupation = new float[map.ProvinceCount + 1];
        }
        var changed = draft.PaintPreview(map, ProvinceController);
        // Keep read-only refreshes cheap. Painting and undo can move a port
        // between two existing regions without changing the map or state count.
        var layoutChanged = replaced || changed.Regions;
        if (layoutChanged || changed.Owners) InvalidateStateIndex();
        if (layoutChanged) UpdatePreviewCapitals(map);
        MapRevision++;
    }

    private void UpdatePreviewCapitals(ProvinceTopology map)
    {
        // Same rule as map attachment. Legacy worlds may know only a region.
        foreach (var country in Nations)
        {
            var province = country.CapitalProvinceId;
            if (province > 0 && province <= map.ProvinceCount)
                country.CapitalStateMapIndex = map.ProvinceToState[province];
        }
        BumpRegionLayoutRevision();
    }
}
