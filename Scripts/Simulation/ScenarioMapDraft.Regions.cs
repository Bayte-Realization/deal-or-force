using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioMapDraft
{
    private readonly record struct LandSelection(int Province, JsonObject Country, JsonObject State)
    {
        public int Region => State["MapIndex"].GetValue<int>();
        public long Residents => State["Population"]?.GetValue<long>() ?? 0;
    }

    // One authored province becomes its own region. Only residents move with it.
    // Buildings, projects and the country total remain with their current records.
    public int SplitRegion(ScenarioMapSurface surface, int province, string name, long residents)
    {
        EndStroke();
        var land = SelectedLand(surface, province);
        if (!HasRemainingLand(surface, land))
            throw new InvalidDataException(Loc.Get("editor.region.last"));
        if (residents is <= 0 or > 10_000_000_000L || residents >= land.Residents)
            throw new InvalidDataException(Loc.Get("editor.region.leave_residents"));

        var next = Regions.Max(r => r.MapIndex) + 1;
        var tag = land.Country["Tag"].GetValue<string>();
        var fresh = NewRegion(next, tag, OwnerAt(province), LandName(name), residents);
        var split = PrepareSplit(land, fresh);
        ApplySplit(split, true);
        RecordChange("$split", null, split);
        return next;
    }

    private bool HasRemainingLand(ScenarioMapSurface surface, LandSelection land)
    {
        var region = land.Region;
        var owner = _owners[land.Province];
        for (int p = 1; p <= ProvinceCount; p++)
        {
            if (p == land.Province || surface.WaterByProvince[p]) continue;
            if (_states[p] == region && _owners[p] == owner) return true;
        }
        return false;
    }

    private static string LandName(string name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 100)
            throw new InvalidDataException(Loc.Get("editor.region.name_error"));
        return trimmed;
    }

    // All arithmetic and validation happen on detached rows, before any changes to the draft.
    private JsonObject PrepareSplit(LandSelection land, ScenarioState fresh)
    {
        var states = _world["States"].AsArray();
        var added = NewStateRecord(states, fresh, land.State);
        var left = land.State.DeepClone().AsObject();
        left["Population"] = land.Residents - fresh.Population;
        added["PopulationGroups"] = DivideResidents(left, land, fresh);
        var split = new JsonObject
        {
            ["Province"] = land.Province,
            ["Row"] = states.IndexOf(land.State),
            ["Before"] = land.State.DeepClone(),
            ["After"] = left,
            ["New"] = added
        };
        RememberFormations(land, split);
        RememberCapital(land, split);
        return split;
    }

    private static JsonObject NewStateRecord(JsonArray states, ScenarioState fresh, JsonObject source)
    {
        for (var suffix = 1; states.Any(s => s["Id"]?.GetValue<string>() == fresh.Id); suffix++)
            fresh.Id = "draft_" + fresh.MapIndex + "_" + suffix;

        var added = SaveSystem.BlankScenarioNode(fresh).AsObject();
        foreach (var key in new[] { "Literacy", "StandardOfLiving", "Urbanization", "Radicalism", "Stability" })
            if (source[key] is { } value) added[key] = value.DeepClone();
        return added;
    }

    private static readonly string[] FormationLists = { "Armies", "SupportFormations" };

    private void RememberFormations(LandSelection land, JsonObject split)
    {
        // Only a formation standing on this province follows its ground. Orders stay intact.
        foreach (var key in FormationLists)
        {
            if (_world[key] is not JsonArray units) continue;
            split[key] = new JsonArray(Enumerable.Range(0, units.Count)
                .Where(i => units[i]?["ProvinceId"]?.GetValue<int>() == land.Province &&
                    units[i]["StateMapIndex"]?.GetValue<int>() == land.Region)
                .Select(i => (JsonNode)JsonValue.Create(i)).ToArray());
        }
    }

    private void RememberCapital(LandSelection land, JsonObject split)
    {
        var owner = land.Country;
        if (owner["CapitalProvinceId"]?.GetValue<int>() != land.Province) return;
        split["Seat"] = _world["Nations"].AsArray().IndexOf(owner);
        if (owner.ContainsKey("CapitalStateMapIndex"))
            split["PreviousSeat"] = owner["CapitalStateMapIndex"]?.DeepClone();
    }

    private static InvalidDataException InvalidGroups() => new(Loc.Get("editor.region.groups"));

    // PopulationGroupConverter reads the compact ten-column row and the older object.
    // Retain every column, the original spelling, and author extensions on object rows.
    private readonly record struct ResidentRow(JsonNode Data, string Field, long People)
    {
        public static ResidentRow Read(JsonNode row)
        {
            var key = SizeField(row);
            var size = key is null ? row[5] : row[key];
            if (size is not JsonValue value || !value.TryGetValue<long>(out var people)) throw InvalidGroups();
            if (people < 0) throw InvalidGroups();
            return new(row, key, people);
        }

        private static string SizeField(JsonNode row)
        {
            if (row is JsonArray { Count: 10 }) return null;
            if (row is not JsonObject obj) throw InvalidGroups();
            string key = null;
            foreach (var field in obj)
            {
                if (!field.Key.Equals("Size", StringComparison.OrdinalIgnoreCase)) continue;
                if (key is not null) throw InvalidGroups();
                key = field.Key;
            }
            return key ?? throw InvalidGroups();
        }

        public void TransferTo(JsonArray destination, long share)
        {
            var part = Data.DeepClone();
            if (Field is null)
            {
                part[5] = share;
                Data[5] = People - share;
            }
            else
            {
                part[Field] = share;
                Data[Field] = People - share;
            }
            destination.Add(part);
        }
    }

    private static JsonArray DivideResidents(JsonObject left, LandSelection source, ScenarioState fresh)
    {
        var total = source.Residents;
        var residents = fresh.Population;
        if (left["PopulationGroups"] is not JsonArray rows) throw InvalidGroups();
        var moved = new JsonArray();
        long counted = 0, assigned = 0;
        foreach (var node in rows)
        {
            var row = ResidentRow.Read(node);
            if (row.People > total - counted) throw InvalidGroups();
            counted += row.People;
            // Round cumulative shares so even the last person is allocated exactly once.
            var share = (long)((Int128)counted * residents / total) - assigned;
            if (share == 0) continue;
            row.TransferTo(moved, share);
            assigned += share;
        }
        if (counted != total || assigned != residents) throw InvalidGroups();
        return moved;
    }

    private void ApplySplit(JsonObject split, bool forward)
    {
        var province = split["Province"].GetValue<int>();
        var states = _world["States"].AsArray();
        var row = split["Row"].GetValue<int>();
        var target = split[forward ? "New" : "Before"];
        states[row] = split[forward ? "After" : "Before"].DeepClone();
        if (forward) states.Add(split["New"].DeepClone());
        else states.RemoveAt(states.Count - 1);
        RebindFormations(split, target);
        RebindCapital(split, target, forward);
        Put(province, Read(province) with { State = target["MapIndex"].GetValue<int>() });
        RefreshCatalogs();
    }

    private void RebindFormations(JsonObject split, JsonNode target)
    {
        var region = target["MapIndex"].GetValue<int>();
        foreach (var key in FormationLists)
        {
            if (split[key] is not JsonArray indices) continue;
            foreach (var index in indices)
                _world[key][index.GetValue<int>()]["StateMapIndex"] = region;
        }
    }

    private void RebindCapital(JsonObject split, JsonNode target, bool forward)
    {
        if (split["Seat"] is not { } seat) return;
        var country = _world["Nations"][seat.GetValue<int>()].AsObject();
        if (forward) country["CapitalStateMapIndex"] = target["MapIndex"].GetValue<int>();
        else if (split.ContainsKey("PreviousSeat")) country["CapitalStateMapIndex"] = split["PreviousSeat"]?.DeepClone();
        else country.Remove("CapitalStateMapIndex");
    }

    public void PlaceCapital(ScenarioMapSurface surface, int province, string name)
    {
        EndStroke();
        var land = SelectedLand(surface, province);
        if (_controllers[province] != OwnerAt(province)) throw new InvalidDataException(Loc.Get("editor.region.occupied"));
        var title = LandName(name);
        var changed = CapitalAt(surface, land);
        changed["CapitalName"] = title;
        if (JsonNode.DeepEquals(land.Country, changed)) return;
        var nations = _world["Nations"].AsArray();
        var index = nations.IndexOf(land.Country);
        nations[index] = changed;
        RecordChange("Nations", land.Country, changed, index);
        RefreshCatalogs();
    }

    private static JsonObject CapitalAt(ScenarioMapSurface surface, LandSelection land)
    {
        var province = land.Province;
        var changed = land.Country.DeepClone().AsObject();
        if (changed["CapitalProvinceId"]?.GetValue<int>() != province)
        {
            var center = surface.ProvinceCenterCell[province];
            changed["CapitalProvinceId"] = province;
            // An empty city key is an explicit point, not an old save awaiting city lookup.
            changed["CapitalCityId"] = "";
            changed["CapitalLatitude"] = 90f - (center / surface.Width + .5f) * 180f / surface.Height;
            changed["CapitalLongitude"] = (center % surface.Width + .5f) * 360f / surface.Width - 180f;
        }
        if ((changed["GovernmentSeatProvinceId"]?.GetValue<int>() ?? 0) != 0)
            changed["GovernmentSeatProvinceId"] = 0;
        changed["CapitalStateMapIndex"] = land.Region;
        return changed;
    }

    private static InvalidDataException InvalidLand() => new(Loc.Get("editor.region.land"));

    private static JsonObject LandEntity(JsonNode entries, int mapIndex)
    {
        var row = entries.AsArray().FirstOrDefault(n => n["MapIndex"].GetValue<int>() == mapIndex);
        return row?.AsObject() ?? throw InvalidLand();
    }

    private LandSelection SelectedLand(ScenarioMapSurface surface, int province)
    {
        if (surface is null || surface.MapId != MapId) throw InvalidLand();
        if (surface.ProvinceCount != ProvinceCount || OwnerAt(province) == 0) throw InvalidLand();
        var country = LandEntity(_world["Nations"], OwnerAt(province));
        var state = LandEntity(_world["States"], StateAt(province));
        var land = new LandSelection(province, country, state);
        ValidateInhabitedRegion(land);
        ValidateGround(surface, land);
        return land;
    }

    private void ValidateInhabitedRegion(LandSelection land)
    {
        if (land.State["NationMapIndex"].GetValue<int>() != OwnerAt(land.Province)) throw InvalidLand();
        if (land.State["Unclaimed"]?.GetValue<bool>() == true || land.Residents <= 0) throw InvalidLand();
        if (LakeRegions.IsLakeRegion(land.Region)) throw InvalidLand();
        if (string.Equals(land.State["Kind"]?.GetValue<string>(), "Lake", StringComparison.OrdinalIgnoreCase)) throw InvalidLand();
    }

    private void ValidateGround(ScenarioMapSurface surface, LandSelection land)
    {
        if (surface.WaterByProvince[land.Province]) throw InvalidLand();
        if (surface.CellToProvince[surface.ProvinceCenterCell[land.Province]] != land.Province) throw InvalidLand();
        if (_world["DestroyedProvinces"] is JsonArray destroyed && destroyed.Any(p => p?.GetValue<int>() == land.Province))
            throw InvalidLand();
    }
}
