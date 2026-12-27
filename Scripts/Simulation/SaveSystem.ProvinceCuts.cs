using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    // Both current maps and historical cuts restore these references. Reject a
    // malformed entry before touching it in a migration or updating the map.
    private static void CheckMapHistory(CampaignSave payload)
    {
        if (payload.Wars is null) throw InvalidRow("Wars", null);
        for (var i = 0; i < payload.Wars.Count; i++)
            if (payload.Wars[i]?.OriginalController is null) throw InvalidRow($"Wars[{i}]", null);
        if (payload.ScenarioTerritories is null) throw InvalidRow("ScenarioTerritories", null);
        foreach (var (tag, held) in payload.ScenarioTerritories)
            if (held is null) throw InvalidRow($"ScenarioTerritories.{tag}", null);
    }

    /// <summary>
    /// A save written before provinces were cut out of the standard map (map_data/00_province_cuts.json)
    /// carried over to the map as it is now. Old province numbers stay; each new province takes the
    /// owner, controller, occupation and region of the province most of its ground was, and is wherever
    /// that province was listed: a war's record of who held what, a scenario's opening territories.
    /// People and output belong to regions, which do not change.
    /// </summary>
    private static void CarryOverCuts(CampaignSave payload, int activeProvinceCount = 0)
    {
        if (payload is null) return;
        CheckMapHistory(payload);
        if (payload.ProvinceCount <= 0) return;
        if (!string.IsNullOrWhiteSpace(payload.MapId) && !payload.MapId.Equals(MapCatalog.StandardId, StringComparison.OrdinalIgnoreCase)) return;
        var file = GameDataLoader.FindDataFile("map_data", "00_province_cuts.json");
        if (file is null || !File.Exists(file)) return;
        using var document = JsonDocument.Parse(File.ReadAllText(file), GameDataLoader.ForgivingJson);
        foreach (var cut in document.RootElement.GetProperty("cuts").EnumerateArray())
        {
            var from = cut.GetProperty("from").GetInt32();
            // A map that still has the old count (a mod's own raster) takes the save as it is.
            if (payload.ProvinceCount != from || activeProvinceCount == from || payload.ProvinceController?.Length != from + 1 || payload.ProvinceOccupation?.Length != from + 1) continue;
            var added = cut.GetProperty("provinces").EnumerateArray()
                .Select(p => (Id: p.GetProperty("id").GetInt32(), Of: p.GetProperty("of").GetInt32()))
                .OrderBy(p => p.Id).ToList();
            var count = from + added.Count;
            if (added.Where((p, i) => p.Id != from + 1 + i || p.Of <= 0 || p.Of > from).Any()) continue;

            payload.ProvinceController = Grown(payload.ProvinceController);
            payload.ProvinceOccupation = Grown(payload.ProvinceOccupation);
            payload.ProvinceOwner = Grown(payload.ProvinceOwner);
            payload.ProvinceState = Grown(payload.ProvinceState);
            foreach (var war in payload.Wars)
                foreach (var (id, of) in added)
                    if (war.OriginalController.TryGetValue(of, out var was)) war.OriginalController[id] = was;
            foreach (var tag in payload.ScenarioTerritories.Keys.ToList())
            {
                var held = payload.ScenarioTerritories[tag];
                var more = added.Where(p => held.Contains(p.Of)).Select(p => p.Id).ToArray();
                if (more.Length > 0) payload.ScenarioTerritories[tag] = held.Concat(more).ToArray();
            }
            payload.ProvinceCount = count;
            DiagnosticLogs.Write("system", $"SAVE_PROVINCE_CUTS from={from} to={count}");

            T[] Grown<T>(T[] old)
            {
                if (old?.Length != from + 1) return old;
                var grown = new T[count + 1];
                Array.Copy(old, grown, old.Length);
                foreach (var (id, of) in added) grown[id] = old[of];
                return grown;
            }
        }
    }
}
