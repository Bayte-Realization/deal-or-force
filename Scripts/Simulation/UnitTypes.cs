using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// One formation template, in the shape Hearts of Iron states its divisions.
///
/// The positional members are the original eight and stay first, so code and mods written
/// against the old catalogue keep working. Everything after them is the combat model this
/// project grew into: a division has separate soft and hard attack, its own breakthrough
/// for when it is the one attacking, armour and piercing, and a hardness that decides which
/// of the two attack values an enemy gets to use against it. `attack` survives as a general
/// offence multiplier for a template that has not been rewritten - it scales both.
/// </summary>
public sealed record UnitTypeDefinition(
    string Id,
    string Name,
    string CounterSymbol,
    float Attack,
    float Defense,
    float Speed,
    float CombatWidth,
    float SupplyUse)
{
    /// <summary>Damage against soft targets - infantry, artillery, unarmoured everything.</summary>
    public float SoftAttack { get; init; } = 1f;

    /// <summary>Damage against armour. Nearly useless against infantry, decisive against tanks.</summary>
    public float HardAttack { get; init; } = 0.35f;

    /// <summary>Protection while attacking. Defense protects; breakthrough is its offensive twin.</summary>
    public float Breakthrough { get; init; } = 0.8f;

    /// <summary>Armour rating. Above the enemy's piercing, incoming damage is halved.</summary>
    public float Armour { get; init; }

    /// <summary>Ability to hurt armour at all. Below the enemy's armour, damage is halved.</summary>
    public float Piercing { get; init; } = 0.4f;

    /// <summary>Share of the formation that counts as armoured when it is being shot at.</summary>
    public float Hardness { get; init; }

    /// <summary>Organisation ceiling. Organisation is the will to keep fighting, not the men.</summary>
    public float Organisation { get; init; } = 1f;

    /// <summary>
    /// How much of a landing this formation is trained for. Zero is a line division being
    /// asked to do something it was never meant to do; one is troops for whom coming off a
    /// ship onto a defended beach is the ordinary way to arrive.
    ///
    /// It is a share of the landing penalty rather than a separate unit type, so a mod that
    /// wants half-trained amphibious infantry writes 0.5 instead of copying a template.
    /// </summary>
    public float Amphibious { get; init; }

    /// <summary>Organisation regained per day out of combat, as a multiplier of the base rate.</summary>
    public float Recovery { get; init; } = 1f;
    public float RecruitmentCost { get; init; } = 0.60f;
    public int TrainingDays { get; init; } = 60;
    public int RecruitmentPersonnel { get; init; } = 15000;
    // A nonempty era opts a template into the regular infantry succession.
    // The ordinary line_infantry is the endpoint and stays a normal modern unit.
    public string InfantryEra { get; init; } = "";
    public int RefitDays { get; init; } = 28;
    public float RefitShare { get; init; } = .4f;
    public bool HistoricalInfantry => InfantryEra.Length != 0 && Id != "line_infantry";
}

/// <summary>Paradox-style common/units catalogue consumed by simulation and rendering.</summary>
public static class UnitTypeCatalog
{
    private static Dictionary<string, UnitTypeDefinition> Definitions = Load();

    internal static void ResetCatalog()
    {
        Definitions = Load();
        _ordinary = Ordinary();
    }

    internal static Action CaptureCatalog()
    {
        var saved = (Definitions, _ordinary);
        return () => (Definitions, _ordinary) = saved;
    }

    public static UnitTypeDefinition Get(string id) =>
        id is not null && Definitions.TryGetValue(id, out var definition)
            ? definition
            : id == HistoricalLevy.Id ? HistoricalLevy.Template : Definitions["line_infantry"];

    // Do not leak era-only models into modern games, generic spawners or console defaults.
    private static UnitTypeDefinition[] _ordinary = Ordinary();
    private static UnitTypeDefinition[] Ordinary() =>
        Definitions.Values.Where(t => !t.HistoricalInfantry).ToArray();
    public static IEnumerable<UnitTypeDefinition> All => _ordinary;
    internal static IEnumerable<UnitTypeDefinition> ForRecruitment(Campaign c) =>
        RecruitmentSystem.UsesHistoricalPrices(c) ? Definitions.Values : All;
    internal static Dictionary<string, UnitTypeDefinition>.ValueCollection AllModels => Definitions.Values;

    /// <summary>
    /// Layer one JSON object over a template. Every field is optional, so a mod that only
    /// wants harder tanks writes a single stat and inherits everything else.
    /// </summary>
    public static bool Override(string id, JsonElement value)
    {
        if (string.IsNullOrWhiteSpace(id) || value.ValueKind != JsonValueKind.Object) return false;
        if (GameDataLoader.IsRemoved(value, $"common/units:{id}"))
        {
            Definitions.Remove(id);
            _ordinary = Ordinary();
            return true;
        }
        var current = Definitions.TryGetValue(id, out var existing) ? existing : Fallback(id);
        var next = Read(id, value, current);
        if (next is null) return false;
        Definitions[id] = next;
        _ordinary = Ordinary();
        return true;
    }

    /// <summary>The five-number form, kept so code written against the old catalogue still builds.</summary>
    public static bool Override(string id, string name, string counterSymbol, float? attack,
        float? defense, float? speed, float? combatWidth, float? supplyUse)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var current = Definitions.TryGetValue(id, out var existing) ? existing : Fallback(id);
        if (attack is <= 0f || defense is <= 0f || speed is <= 0f || combatWidth is <= 0f || supplyUse is <= 0f)
            return false;
        Definitions[id] = current with
        {
            Name = string.IsNullOrWhiteSpace(name) ? current.Name : name,
            CounterSymbol = string.IsNullOrWhiteSpace(counterSymbol) ? current.CounterSymbol : counterSymbol,
            Attack = attack ?? current.Attack,
            Defense = defense ?? current.Defense,
            Speed = speed ?? current.Speed,
            CombatWidth = combatWidth ?? current.CombatWidth,
            SupplyUse = supplyUse ?? current.SupplyUse
        };
        _ordinary = Ordinary();
        return true;
    }

    public static string InitialTemplate(Nation nation, int formationIndex, float personnel)
    {
        if (personnel >= 150_000f && nation.Gdp >= 300f && formationIndex == 0)
            return "armored_corps";
        if (nation is not null &&
            (string.Equals(nation.Tag, "TWN", StringComparison.OrdinalIgnoreCase) && formationIndex % 4 == 3 ||
             nation.Tag is "USA" or "JPN" or "KOR" or "GBR" or "AUS" or "CHN" or "PHL" && formationIndex % 7 == 5))
            return "marine_brigade";
        if (personnel >= 260_000f && nation.Gdp >= 600f && formationIndex % 7 == 3)
            return "mechanized_corps";
        if (personnel >= 80_000f && nation.Gdp >= 100f && formationIndex % 4 == 1)
            return "motorized_corps";
        if (personnel >= 120_000f && formationIndex % 5 == 2)
            return "artillery_corps";
        return "line_infantry";
    }

    private static UnitTypeDefinition Fallback(string id) =>
        new(id, id, "infantry", 1f, 1f, 1f, 2f, 1f);

    /// <summary>
    /// Read a template from JSON on top of a base. A value that is present but nonsensical -
    /// zero or negative where the model divides by it - rejects the whole template rather
    /// than quietly producing a division that cannot lose.
    /// </summary>
    private static UnitTypeDefinition Read(string id, JsonElement value, UnitTypeDefinition current)
    {
        string Text(string key, string fallback) =>
            value.TryGetProperty(key, out var element) && element.ValueKind == JsonValueKind.String
                ? element.GetString() ?? fallback : fallback;
        float Number(string key, float fallback) =>
            value.TryGetProperty(key, out var element) && element.TryGetSingle(out var number)
                ? number : fallback;

        var attack = Number("attack", current.Attack);
        var defense = Number("defense", current.Defense);
        var speed = Number("speed", current.Speed);
        var width = Number("combat_width", current.CombatWidth);
        var supply = Number("supply_use", current.SupplyUse);
        var organisation = Number("organisation", current.Organisation);
        if (attack <= 0f || defense <= 0f || speed <= 0f || width <= 0f || supply <= 0f || organisation <= 0f)
            return null;

        return current with
        {
            Id = id,
            Name = Text("name", current.Name),
            CounterSymbol = Text("counter_symbol", current.CounterSymbol),
            Attack = attack,
            Defense = defense,
            Speed = speed,
            CombatWidth = width,
            SupplyUse = supply,
            SoftAttack = MathF.Max(0f, Number("soft_attack", current.SoftAttack)),
            HardAttack = MathF.Max(0f, Number("hard_attack", current.HardAttack)),
            Breakthrough = MathF.Max(0.05f, Number("breakthrough", current.Breakthrough)),
            Armour = MathF.Max(0f, Number("armour", Number("armor", current.Armour))),
            Piercing = MathF.Max(0f, Number("piercing", current.Piercing)),
            Hardness = Math.Clamp(Number("hardness", current.Hardness), 0f, 1f),
            Organisation = organisation,
            Recovery = MathF.Max(0.05f, Number("recovery", current.Recovery)),
            RecruitmentCost = Math.Clamp(Number("recruitment_cost", current.RecruitmentCost), 0.01f, 1000f),
            InfantryEra = Text("infantry_era", current.InfantryEra),
            RefitDays = (int)Math.Clamp(Number("refit_days", current.RefitDays), 1f, 3650f),
            RefitShare = Math.Clamp(Number("refit_share", current.RefitShare), .01f, 1f),
            TrainingDays = (int)Math.Clamp(Number("training_days", current.TrainingDays), 1, 3650),
            RecruitmentPersonnel = (int)Math.Clamp(Number("recruitment_personnel", current.RecruitmentPersonnel), 100, 100000),
            Amphibious = Math.Clamp(Number("amphibious", current.Amphibious), 0f, 1f)
        };
    }

    private static Dictionary<string, UnitTypeDefinition> Load()
    {
        var result = new Dictionary<string, UnitTypeDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in GameDataLoader.DataDocuments("common", "units"))
            using (document)
            {
                foreach (var row in document.RootElement.EnumerateObject())
                {
                    // A later file may extend an earlier one's template rather than replace
                    // it, so the fallback for a name already loaded is that loaded value.
                    var previous = result.TryGetValue(row.Name, out var loaded) ? loaded : Fallback(row.Name);
                    var definition = Read(row.Name, row.Value, previous);
                    if (definition is not null) result[row.Name] = definition;
                }
            }

        // Compiled fallbacks, so the game is playable with no data files at all. These are
        // the same numbers game/common/units/unit_types.json ships.
        result.TryAdd("line_infantry", new UnitTypeDefinition(
            "line_infantry", "Leg infantry", "infantry", 1f, 1.10f, 1f, 20f, 0.95f)
        {
            SoftAttack = 1.00f, HardAttack = 0.25f, Breakthrough = 0.55f, Armour = 0.30f,
            Piercing = 0.55f, Hardness = 0.05f, Organisation = 1.00f, Recovery = 1.00f
        });
        result.TryAdd("motorized_corps", new UnitTypeDefinition(
            "motorized_corps", "Motorized corps", "motorized", 1f, 0.96f, 1.28f, 22f, 1.18f)
        {
            SoftAttack = 1.15f, HardAttack = 0.40f, Breakthrough = 0.95f, Armour = 0.45f,
            Piercing = 0.75f, Hardness = 0.20f, Organisation = 1.05f, Recovery = 1.05f
        });
        result.TryAdd("mechanized_corps", new UnitTypeDefinition(
            "mechanized_corps", "Mechanized corps", "mechanized", 1f, 1.18f, 1.22f, 26f, 1.45f)
        {
            SoftAttack = 1.35f, HardAttack = 0.95f, Breakthrough = 1.45f, Armour = 1.60f,
            Piercing = 1.35f, Hardness = 0.60f, Organisation = 1.00f, Recovery = 0.95f
        });
        result.TryAdd("armored_corps", new UnitTypeDefinition(
            "armored_corps", "Armored corps", "armor", 1f, 1.05f, 1.12f, 30f, 1.70f)
        {
            SoftAttack = 1.55f, HardAttack = 1.60f, Breakthrough = 2.40f, Armour = 2.60f,
            Piercing = 2.10f, Hardness = 0.85f, Organisation = 0.90f, Recovery = 0.90f
        });
        result.TryAdd("artillery_corps", new UnitTypeDefinition(
            "artillery_corps", "Artillery corps", "artillery", 1f, 0.72f, 0.82f, 24f, 1.30f)
        {
            SoftAttack = 1.90f, HardAttack = 0.45f, Breakthrough = 0.40f, Armour = 0.10f,
            Piercing = 0.85f, Hardness = 0.02f, Organisation = 0.72f, Recovery = 0.88f
        });
        return result;
    }
}
