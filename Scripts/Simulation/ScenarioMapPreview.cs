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

    internal void PaintPreview(ProvinceTopology map, ushort[] control)
    {
        if (map.ProvinceCount != ProvinceCount || control.Length != ProvinceCount + 1)
            throw new InvalidDataException("This scenario and map use different provinces.");
        for (int p = 1; p <= ProvinceCount; p++)
        {
            map.ProvinceToNation[p] = checked((ushort)_owners[p]);
            map.ProvinceToState[p] = checked((ushort)_states[p]);
            control[p] = checked((ushort)_controllers[p]);
        }
        map.InvalidateStateProvinces();
    }
}

public sealed partial class Campaign
{
    internal void UpdateEditorMap(ScenarioMapDraft draft, ProvinceTopology map)
    {
        if (!ReferenceEquals(map, ProvinceMap))
        {
            ProvinceMap = map;
            ProvinceController = new ushort[map.ProvinceCount + 1];
            ProvinceOccupation = new float[map.ProvinceCount + 1];
        }
        draft.PaintPreview(map, ProvinceController);
        MapRevision++;
    }
}
