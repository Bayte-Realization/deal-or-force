using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public static partial class SaveSystem
{
    // Match the portable scenario format, including its non-interned population rows.
    internal static JsonNode BlankScenarioNode<T>(T value)
    {
        var previous = SaveStringTable.InternIds;
        SaveStringTable.InternIds = false;
        try { return JsonSerializer.SerializeToNode(value, ScenarioOptions); }
        finally { SaveStringTable.InternIds = previous; }
    }
}

public sealed partial class ScenarioMapDraft
{
    private const string BlankFlag = "editor_blank_world";
    public bool IsBlankWorld => _world["ScenarioFlags"] is JsonArray flags &&
        flags.Any(f => f?.GetValue<string>() == BlankFlag);

    // Keep only the geometry, date and seed. Never erase fields from a populated world
    // in the hope of finding every cross-reference to an old country or conflict.
    public ScenarioMapDraft NewBlank(string tag, string countryName, string colour, string regionName,
        long population = 1_000_000)
    {
        var id = "map_" + Guid.NewGuid().ToString("N")[..12];
        var country = NewCountry(0, 1, tag, countryName, colour, population);
        var region = NewRegion(1, country.Tag, country.MapIndex, regionName, population);
        var payload = SaveSystem.CampaignSave.Capture(new Campaign(Settings.Seed), "");
        payload.ScenarioId = id;
        payload.ScenarioFlags = new List<string> { BlankFlag };
        payload.MapId = MapId;
        payload.PlayerId = country.Id;
        payload.NoHumanAuthority = false;
        payload.InitialDeploymentCompleted = true;
        payload.IsPaused = true;
        payload.Date = new GameDate(Settings.Year, Settings.Month, Settings.Day) { Hour = Settings.Hour };
        payload.Nations.Add(country);
        payload.States.Add(region);
        payload.ProvinceCount = ProvinceCount;
        payload.ProvinceOwner = new ushort[ProvinceCount + 1];
        payload.ProvinceState = new ushort[ProvinceCount + 1];
        payload.ProvinceController = new ushort[ProvinceCount + 1];
        payload.ProvinceOccupation = new float[ProvinceCount + 1];
        payload.ScenarioTerritories[country.Tag] = Array.Empty<int>();
        return new ScenarioMapDraft(SaveSystem.BlankScenarioNode(payload).ToJsonString(), ProvinceCount, id);
    }

    private static Nation NewCountry(int id, int mapIndex, string tag, string name, string colour, long population)
    {
        tag = (tag ?? "").Trim().ToUpperInvariant();
        if (tag.Length is < 3 or > 8 || !char.IsAsciiLetter(tag[0]) || !tag.All(char.IsAsciiLetterOrDigit) ||
            string.IsNullOrWhiteSpace(name) || mapIndex > ushort.MaxValue || FlagDesign.Normalise(colour) is not { } hex)
            throw new InvalidDataException(Loc.Get("editor.blank.invalid"));
        return new Nation
        {
            Id = id, MapIndex = mapIndex, Tag = tag, Iso = tag, Name = name.Trim(), Color = hex,
            Population = population, Government = "parliamentary_republic", Ideology = "liberalism",
            Gdp = population / 100_000f, OutputScale = 1f
        };
    }

    private static ScenarioState NewRegion(int mapIndex, string tag, int owner, string name, long population)
    {
        if (string.IsNullOrWhiteSpace(name) || mapIndex > ushort.MaxValue || population is <= 0 or > 10_000_000_000L)
            throw new InvalidDataException(Loc.Get("editor.blank.invalid"));
        var state = new ScenarioState
        {
            MapIndex = mapIndex, Id = "draft_" + mapIndex, Name = name.Trim(), NationId = tag,
            NationMapIndex = owner, Population = population, StandardOfLiving = .5f, Literacy = .75f
        };
        state.PopulationGroups.Add(new PopulationGroup { Size = population });
        return state;
    }

    public int AddBlankCountry(string tag, string name, string colour, string regionName, long population = 1_000_000)
    {
        if (!IsBlankWorld) throw new InvalidOperationException(Loc.Get("editor.blank.start"));
        var country = NewCountry(_world["Nations"].AsArray().Max(n => n["Id"].GetValue<int>()) + 1,
            Countries.Max(n => n.MapIndex) + 1, tag, name, colour, population);
        if (Countries.Any(c => c.Tag.Equals(country.Tag, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(Loc.Get("editor.blank.invalid"));
        var state = NewRegion(Regions.Max(s => s.MapIndex) + 1, country.Tag, country.MapIndex, regionName, population);
        AppendEntities(country, state);
        return country.MapIndex;
    }

    public int AddBlankRegion(int owner, string name, long population = 1_000_000)
    {
        if (!IsBlankWorld) throw new InvalidOperationException(Loc.Get("editor.blank.start"));
        var country = Countries.FirstOrDefault(c => c.MapIndex == owner) ??
            throw new InvalidDataException(Loc.Get("Choose a target country and region first."));
        var state = NewRegion(Regions.Max(s => s.MapIndex) + 1, country.Tag, owner, name, population);
        AppendEntities(null, state);
        return state.MapIndex;
    }

    private void AppendEntities(Nation country, ScenarioState state)
    {
        EndStroke();
        var addition = new JsonObject { ["State"] = SaveSystem.BlankScenarioNode(state) };
        if (country is not null) addition["Country"] = SaveSystem.BlankScenarioNode(country);
        ApplyAddition(addition, true);
        var next = ++_nextRevision;
        _undo.Add(new(new(), new(), _revision, next, "$blank", MetadataAfter: addition));
        if (_undo.Count > 128) _undo.RemoveAt(0);
        _revision = next;
        _redo.Clear();
    }

    private void ApplyAddition(JsonObject addition, bool forward)
    {
        var nations = _world["Nations"].AsArray();
        var states = _world["States"].AsArray();
        var state = addition["State"];
        if (addition["Country"] is { } country)
        {
            if (forward) nations.Add(country.DeepClone());
            else nations.RemoveAt(nations.Count - 1);
        }
        else
        {
            var owner = state["NationMapIndex"].GetValue<int>();
            var nation = nations.First(n => n["MapIndex"].GetValue<int>() == owner);
            var change = state["Population"].GetValue<long>();
            nation["Population"] = checked(nation["Population"].GetValue<long>() + (forward ? change : -change));
        }
        if (forward) states.Add(state.DeepClone());
        else states.RemoveAt(states.Count - 1);
        RefreshCatalogs();
    }

    private bool HasUnpaintedRegions()
    {
        var painted = _states.ToHashSet();
        return Regions.Any(r => !painted.Contains(r.MapIndex));
    }
}
