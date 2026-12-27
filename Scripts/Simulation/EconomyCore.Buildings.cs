using System;
using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
#if NET9_0_OR_GREATER
using System.Numerics.Tensors;
#endif
using System.Runtime.InteropServices;
using System.Text.Json;
using ZeroAlloc.Collections;

namespace DealOrForce.Simulation;
/// <summary>
/// What a building is, as data.
///
/// <paramref name="NeedsWater"/> describes a site constraint. A port or a yard is
/// useless away from water, and which buildings those are used to be a line of C# naming
/// two of them. A mod that adds a fishing harbour can now say so, and a mod that decides
/// its rail terminal is a river terminal can say that.
///
/// <paramref name="Jobs"/> is the labour one of them asks for, in millions of workers - the
/// number MarketSystem.JobsDemanded sums to decide how much of a country's plant it can
/// staff. It was a line of C# per building in the market pass, which meant the build list
/// could not say how many people a refinery employs without keeping a second copy of the
/// table, and a mod's new works employed nobody at all.
///
/// <paramref name="CapacityGain"/> is what one finished building adds to the country's
/// construction capacity, which is the speed its sites work at (ConstructionCost.Pace), with
/// diminishing returns above one. There is no GDP field: there was a `gdp_gain`, a step GDP took
/// when the building was finished, and the weekly pull of GDP towards the market value of what
/// the country sells took it back out within two months. A building's GDP is its output.
/// </summary>
public readonly record struct BuildingDefinition(
    string Name, float Cost, int Days, float CapacityGain, string Description,
    bool NeedsWater = false, float Jobs = 0f)
{
    /// <summary>The cabinet checks whether local sales cover the input bill when supplies are short.</summary>
    public bool AiCheckInputCosts { get; init; }
}

public static class BuildingCatalog
{
    private static readonly ImmutableArray<(BuildingKind Key, BuildingDefinition Value)> Defaults = ImmutableArray.Create(
        (BuildingKind.Agriculture, new BuildingDefinition("Agricultural complex", 0.45f, 120, 0.05f,
            "Farms. Grow food and some fertiliser (and rubber where it grows) and employ country people. Without fertiliser part of the harvest is lost.",
            Jobs: 0.06f)),
        (BuildingKind.CivilianIndustry, new BuildingDefinition("Civilian industry", 2.40f, 240, 0.25f,
            "General factories. Make a little of almost every manufactured good out of coal, ore, energy and rare earths. The largest employer.",
            Jobs: 0.072f)),
        (BuildingKind.Infrastructure, new BuildingDefinition("Infrastructure", 1.35f, 180, 0.45f,
            "Roads, power lines and depots. More army supply and faster marching here, better mining, some energy and materials, wider trade reach.",
            Jobs: 0.022f)),
        (BuildingKind.University, new BuildingDefinition("University", 1.80f, 300, 0.05f,
            "Raises literacy here and productivity nationwide, speeds research and keeps the educated from emigrating. Makes no goods.",
            Jobs: 0.012f)),
        (BuildingKind.Hospital, new BuildingDefinition("Hospital", 1.55f, 260, 0.05f,
            "Lowers the death rate here while there is medicine to give, and lifts local living standards for a while. Uses pharmaceuticals.",
            Jobs: 0.014f)),
        (BuildingKind.Barracks, new BuildingDefinition("Barracks", 1.10f, 150, 0.05f,
            "Army supply and reinforcements, larger recruitment orders, room for support formations, and a few arms from local workshops.")),
        (BuildingKind.ExtractionIndustry, new BuildingDefinition("Extraction industry", 1.65f, 210, 0.12f,
            "Mines and wells. Dig up whatever lies under this region: the richer the deposits, the more each one yields. Uses machinery and iron ore.",
            Jobs: 0.024f)),
        (BuildingKind.PowerPlant, new BuildingDefinition("Power plant", 2.05f, 230, 0.16f,
            "Makes energy, which households and every factory need. Burns coal, natural gas and a little uranium.",
            Jobs: 0.0065f)),
        (BuildingKind.ArmsIndustry, new BuildingDefinition("Arms industry", 2.85f, 280, 0.10f,
            "Makes arms, ammunition, tanks, drones, aircraft, missiles and artillery. Needs steel, chemicals, electronics and components.",
            Jobs: 0.036f)),
        (BuildingKind.Refinery, new BuildingDefinition("Refinery", 2.20f, 250, 0.08f,
            "Turns crude oil, with some natural gas, into energy, chemicals and sulphur. Slows when crude runs short.",
            Jobs: 0.011f)),
        (BuildingKind.ChemicalPlant, new BuildingDefinition("Chemical plant", 2.55f, 265, 0.09f,
            "Makes chemicals, fertiliser and some medicine out of natural gas, sulphur, phosphates and energy. Slows when energy runs short.",
            Jobs: 0.018f)),
        (BuildingKind.Smelter, new BuildingDefinition("Smelter", 2.10f, 235, 0.11f,
            "Makes steel, aluminium and industrial materials out of bauxite, iron ore, coal, nickel and a great deal of energy. Slows when energy runs short.",
            Jobs: 0.026f)),
        (BuildingKind.ElectronicsPlant, new BuildingDefinition("Electronics plant", 3.15f, 300, 0.08f,
            "Makes electronics, chips, batteries and precision components out of silica, metals, chemicals, aluminium, rare earths and energy. Slows when rare earths or energy run short.",
            Jobs: 0.03f)),
        (BuildingKind.Shipyard, new BuildingDefinition("Shipyard", 2.75f, 290, 0.10f, NeedsWater: true,
            Description:
            "Slipways for warships and merchant hulls, and some machinery. Uses steel, aluminium and components.",
            Jobs: 0.032f)),
        (BuildingKind.Port, new BuildingDefinition("Port", 1.70f, 200, 0.18f, NeedsWater: true,
            Description:
            "Widens how far across the sea this country trades, and adds a few slipways and depot space. Makes no goods.",
            Jobs: 0.0125f)),
        (BuildingKind.RailNetwork, new BuildingDefinition("Rail network", 1.95f, 215, 0.30f,
            "Widens how far overland this country trades and carries army supply to the hubs here, a little over half what infrastructure does.",
            Jobs: 0.018f)),
        (BuildingKind.ResearchLab, new BuildingDefinition("Research laboratory", 2.30f, 320, 0.06f,
            "Speeds research, makes medicine and keeps scientists from emigrating. Uses electronics, chips and components.",
            Jobs: 0.006f)));
    private static readonly Dictionary<BuildingKind, BuildingDefinition> Definitions = new();

    /// <summary>
    /// What each building is called in a file, and which building that is - see the same
    /// note on `CommodityCatalog`: the enum names the ones the game ships and does not stop
    /// a mod declaring an eighteenth.
    /// </summary>
    private static readonly Dictionary<string, BuildingKind> Named =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<BuildingKind, string> Ids = new();
    private static int _nextId;

    /// <summary>
    /// What a finished university adds at once: literacy in its own region, a little across
    /// the country, and the country's productivity. One-offs - taken back when it is pulled
    /// down - and read by the build list, so the tooltip and the completion cannot disagree.
    /// </summary>
    public const float UniversityRegionalLiteracy = 0.025f;
    public const float UniversityNationalLiteracy = 0.003f;
    public const float UniversityProductivity = 0.006f;

    /// <summary>
    /// What a finished hospital adds at once to its region's standard of living. A one-off,
    /// and a short one: a region's living standard drifts back towards the country's by
    /// EconomySystem's weekly pull, so the lasting part of a hospital is the lives it saves
    /// (HouseholdEconomy.HospitalCover), not this.
    /// </summary>
    public const float HospitalLiving = 0.018f;

    private static readonly BuildingDefinition Unknown =
        new("Unknown building", 1f, 180, 0f, "Declared by content that is no longer loaded.");

    private static volatile (BuildingDefinition Def, bool Present)[] _slots = Array.Empty<(BuildingDefinition, bool)>();
    internal static volatile int Version;
    internal static bool HasExtraJobBuildings { get; private set; }

    private static void RebuildIndex()
    {
        var maxIdx = -1;
        var hasExtra = false;
        foreach (var kv in Definitions)
        {
            var idx = (int)kv.Key;
            if (idx > maxIdx) maxIdx = idx;
            if (idx > (int)BuildingKind.ResearchLab && kv.Value.Jobs > 0f) hasExtra = true;
        }
        var slots = maxIdx >= 0 ? new (BuildingDefinition Def, bool Present)[maxIdx + 1] : Array.Empty<(BuildingDefinition, bool)>();
        foreach (var kv in Definitions)
            if ((uint)kv.Key < (uint)slots.Length) slots[(int)kv.Key] = (kv.Value, true);
        _slots = slots;
        HasExtraJobBuildings = hasExtra;
        unchecked { Version++; }
    }

    public static BuildingDefinition Get(BuildingKind kind)
    {
        var slots = _slots;
        var idx = (int)kind;
        if ((uint)idx < (uint)slots.Length && slots[idx].Present) return slots[idx].Def;
        return Definitions.TryGetValue(kind, out var definition) ? definition : Unknown;
    }

    // A mod's explicit vocabulary takes precedence over period names. The
    // extra industrial park comes from data and has no built-in enum member.
    internal static bool HasStockText(BuildingKind kind, BuildingDefinition current)
    {
        foreach (var entry in Defaults)
            if (entry.Key == kind)
                return current.Name == entry.Value.Name && current.Description == entry.Value.Description;
        return IdOf(kind) == "IndustrialPark" && current.Name == "Industrial & construction park" &&
            current.Description == "Integrated contractor yards and machine shops. Greatly expands national construction capacity while producing industrial materials and machinery.";
    }

    public static bool Contains(BuildingKind kind)
    {
        var slots = _slots;
        var idx = (int)kind;
        if ((uint)idx < (uint)slots.Length) return slots[idx].Present;
        return Definitions.ContainsKey(kind);
    }

    public static IEnumerable<BuildingKind> All => Definitions.Keys;

    /// <summary>The name this building has in a file, which is what a save should be keyed by.</summary>
    public static string IdOf(BuildingKind kind) =>
        Ids.TryGetValue(kind, out var id) ? id : ((int)kind).ToString();

    private static string Squash(string id) => id is null
        ? ""
        : id.Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);

    private static void Register(BuildingKind kind, string id)
    {
        Named[Squash(id)] = kind;
        Ids[kind] = id;
        if ((int)kind >= _nextId) _nextId = (int)kind + 1;
    }

    /// <summary>Which building a file means, if the catalog has one by that name.</summary>
    public static bool TryParse(string id, out BuildingKind kind) =>
        Named.TryGetValue(Squash(id), out kind);

    static BuildingCatalog() => ResetCatalog();

    public static void ResetCatalog()
    {
        Definitions.Clear();
        Named.Clear();
        Ids.Clear();
        _nextId = 0;
        foreach (var entry in Defaults)
        {
            Definitions[entry.Key] = entry.Value;
            Register(entry.Key, entry.Key.ToString());
        }
        foreach (var document in GameDataLoader.DataDocuments("common", "buildings"))
            using (document)
            foreach (var entry in document.RootElement.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                var value = entry.Value;
                Text(value, "name", out var name);
                Text(value, "description", out var description);
                Number(value, "cost", out var cost);
                Integer(value, "days", out var days);
                // `gdp_gain` is no longer read: a building's GDP is the market value of what it
                // sells, week by week (ConstructionSystem.Complete). A file that still names it loads.
                Number(value, "capacity_gain", out var capacity);
                Flag(value, "needs_water", out var needsWater);
                Number(value, "jobs", out var jobs);
                Flag(value, "ai_check_input_costs", out var checkInputCosts);
                Declare(entry.Name, name, cost, days, capacity, description, needsWater, jobs, checkInputCosts);
            }
        RebuildIndex();
        BuildingRules.ResetCatalog();
    }

    /// <summary>
    /// Change a building, or declare one that did not exist.
    ///
    /// A new building needs a name, a cost and a build time; without them it is a typo. What
    /// it does not get for free is a place in any production chain - a building nothing is
    /// made out of raises GDP and employs people and nothing else, which is a legitimate
    /// thing to want and also the first thing to check when a mod's new works does nothing.
    /// Give it output in `common/production`.
    /// </summary>
    public static bool Declare(string id, string name, float? cost, int? days,
        float? capacityGain, string description, bool? needsWater = null, float? jobs = null) =>
        Declare(id, name, cost, days, capacityGain, description, needsWater, jobs, null);

    // Keep the original CLR signature for compiled mods. An omitted option
    // preserves an earlier layer and defaults to false on a new building.
    public static bool Declare(string id, string name, float? cost, int? days,
        float? capacityGain, string description, bool? needsWater, float? jobs, bool? aiCheckInputCosts)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (TryParse(id, out var existing))
            return Override(existing, name, cost, days, capacityGain, description, needsWater, jobs, aiCheckInputCosts);
        if (string.IsNullOrWhiteSpace(name) || cost is not > 0f || days is not > 0) return false;
        var kind = (BuildingKind)_nextId;
        Register(kind, id);
        Definitions[kind] = new BuildingDefinition(name, cost.Value, days.Value,
            capacityGain ?? 0f, description ?? "", needsWater ?? false,
            jobs is >= 0f and < float.PositiveInfinity ? jobs.Value : 0f)
            { AiCheckInputCosts = aiCheckInputCosts ?? false };
        RebuildIndex();
        return true;
    }

    /// <summary>Remove a registered building kind by id so mods can disable entries cleanly via "remove": true.</summary>
    public static bool Remove(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        if (TryParse(id, out var kind))
        {
            Definitions.Remove(kind);
            Ids.Remove(kind);
            var keysToRemove = new List<string>();
            foreach (var kv in Named)
                if (kv.Value == kind) keysToRemove.Add(kv.Key);
            for (var i = 0; i < keysToRemove.Count; i++)
                Named.Remove(keysToRemove[i]);
            RebuildIndex();
        }
        return true;
    }

    public static bool Override(BuildingKind kind, string name, float? cost, int? days,
        float? capacityGain, string description, bool? needsWater = null, float? jobs = null) =>
        Override(kind, name, cost, days, capacityGain, description, needsWater, jobs, null);

    public static bool Override(BuildingKind kind, string name, float? cost, int? days,
        float? capacityGain, string description, bool? needsWater, float? jobs, bool? aiCheckInputCosts)
    {
        if (!Definitions.TryGetValue(kind, out var current) || cost is <= 0f || days is <= 0 ||
            capacityGain is < 0f || jobs is < 0f || (jobs is { } j && !float.IsFinite(j))) return false;
        Definitions[kind] = current with
        {
            Name = string.IsNullOrWhiteSpace(name) ? current.Name : name,
            Cost = cost ?? current.Cost,
            Days = days ?? current.Days,
            CapacityGain = capacityGain ?? current.CapacityGain,
            Description = string.IsNullOrWhiteSpace(description) ? current.Description : description,
            NeedsWater = needsWater ?? current.NeedsWater,
            Jobs = jobs ?? current.Jobs,
            AiCheckInputCosts = aiCheckInputCosts ?? current.AiCheckInputCosts
        };
        RebuildIndex();
        return true;
    }

    /// <summary>A yes-or-no property, absent meaning "leave it as it was".</summary>
    private static bool Flag(JsonElement value, string key, out bool? result)
    {
        result = value.TryGetProperty(key, out var element) &&
                 element.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? element.GetBoolean() : null;
        return result is not null;
    }

    private static bool Text(JsonElement value, string key, out string result)
    {
        result = value.TryGetProperty(key, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString() : null;
        return result is not null;
    }

    private static bool Number(JsonElement value, string key, out float? result)
    {
        result = value.TryGetProperty(key, out var element) && element.TryGetSingle(out var number) ? number : null;
        return result is not null;
    }

    private static bool Integer(JsonElement value, string key, out int? result)
    {
        result = value.TryGetProperty(key, out var element) && element.TryGetInt32(out var number) ? number : null;
        return result is not null;
    }
}
