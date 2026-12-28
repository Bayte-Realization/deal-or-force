using System;
using System.IO;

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
        {
            var country = Countries[i];
            var record = source[i];
            world.AddNation(new Nation
            {
                MapIndex = country.MapIndex, Tag = country.Tag, Name = country.Name, Color = country.Color,
                Population = record["Population"]?.GetValue<long>() ?? 0L,
                CapitalName = record["CapitalName"]?.GetValue<string>() ?? "",
                CapitalLatitude = record["CapitalLatitude"]?.GetValue<float>() ?? 0f,
                CapitalLongitude = record["CapitalLongitude"]?.GetValue<float>() ?? 0f
            }, player: i == 0);
        }
        foreach (var region in Regions)
            world.States.Add(new ScenarioState
            {
                MapIndex = region.MapIndex, Name = region.Name, NationMapIndex = region.Owner,
                NationId = world.NationByMapIndex(region.Owner)?.Tag ?? ""
            });
        world.InvalidateStateIndex();
        return world;
    }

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
        if (replaced || changed.Owners || changed.Regions) InvalidateStateIndex();
        if (replaced || changed.Regions) BumpRegionLayoutRevision();
        MapRevision++;
    }
}
