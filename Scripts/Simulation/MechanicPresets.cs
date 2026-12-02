using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// A ready set of switches (<c>common/mechanic_presets</c>): a setting such as "no nuclear weapons" or "the
/// age of sail", said once as the switches it turns on and off. A set changes only the switches it names; the
/// rest stay as the scenario made them. A set with no switches is the scenario's own mechanics.
/// </summary>
public sealed class MechanicPreset
{
    public string Id = "";
    public int Order;
    /// <summary>English source, translated through the table.</summary>
    public string Name = "";
    public string Description = "";
    public readonly Dictionary<string, bool> Features = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>The ready sets, from the game and its mods; later wins by id, switch by switch.</summary>
public static class MechanicPresets
{
    /// <summary>The set that leaves every switch as the scenario made it.</summary>
    public const string ScenarioOwn = "scenario";

    private static readonly List<MechanicPreset> Loaded = new();
    private static bool _loaded;

    public static IReadOnlyList<MechanicPreset> All
    {
        get { EnsureLoaded(); return Loaded; }
    }

    public static void ResetCatalog(List<string> errors = null)
    {
        Loaded.Clear();
        _loaded = true;
        foreach (var document in GameDataLoader.DataDocuments("common", "mechanic_presets"))
            using (document)
                Merge(document.RootElement, errors);
    }

    public static void EnsureLoaded()
    {
        if (!_loaded) ResetCatalog();
    }

    public static MechanicPreset Find(string id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        EnsureLoaded();
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object) continue;
            if (GameDataLoader.IsRemoved(entry.Value, $"common/mechanic_presets:{entry.Name}"))
            {
                Loaded.RemoveAll(known => string.Equals(known.Id, entry.Name, StringComparison.OrdinalIgnoreCase));
                continue;
            }
            var preset = Find(entry.Name);
            if (preset is null) Loaded.Add(preset = new MechanicPreset { Id = entry.Name });
            foreach (var field in entry.Value.EnumerateObject())
                switch (field.Name.ToLowerInvariant())
                {
                    case "name": preset.Name = Text(field.Value); break;
                    case "description": preset.Description = Text(field.Value); break;
                    case "order": if (field.Value.TryGetInt32(out var order)) preset.Order = order; break;
                    case "features" when field.Value.ValueKind == JsonValueKind.Object:
                        foreach (var feature in field.Value.EnumerateObject())
                        {
                            if (!MechanicFeatures.ValidId(feature.Name) || feature.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                            {
                                errors?.Add($"common/mechanic_presets: '{entry.Name}.features.{feature.Name}' must be a switch id set to true or false.");
                                continue;
                            }
                            preset.Features[feature.Name.ToLowerInvariant()] = feature.Value.ValueKind == JsonValueKind.True;
                        }
                        break;
                    default: errors?.Add($"common/mechanic_presets: '{entry.Name}.{field.Name}' is not something this game reads."); break;
                }
        }
        Loaded.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Id, b.Id));
    }

    private static string Text(JsonElement element) => element.ValueKind == JsonValueKind.String ? element.GetString() ?? "" : "";
}

/// <summary>A switch left on while one it needs is off.</summary>
public sealed record MechanicProblem(string Id, string Needs);

/// <summary>
/// The switches a player has chosen for a campaign about to start, kept as differences from the scenario, and put
/// into the world when the campaign begins. The picker rebuilds its world when the map, the seed or the scenario
/// changes, so the choice lives here and not in the world: a choice that a new world already makes is simply not
/// applied. Nothing here writes the campaign until <see cref="Apply"/>.
///
/// A switch that decides how the world is built (<see cref="MechanicEntry.AtStart"/>) cannot be switched in a world
/// already laid out: <see cref="StartSwitches"/> goes to the world's creation, <see cref="NeedsRebuild"/> says when
/// the picker's world was built otherwise, and the world remembers which of its switches were the player's
/// (<see cref="Campaign.StartChoices"/>), so the scenario's own value is still known.
/// </summary>
public sealed class MechanicPlan
{
    private readonly Dictionary<string, bool> _choices = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The switches chosen differently from the scenario, by id.</summary>
    public IReadOnlyDictionary<string, bool> Choices => _choices;

    public bool IsEmpty => _choices.Count == 0;

    /// <summary>What the scenario itself does with this switch, before any choice of the player's.</summary>
    public static bool Baseline(Campaign c, string id)
    {
        var now = MechanicCatalogue.IsOn(c, id);
        return c?.StartChoices is { } chosen && chosen.Contains(id) ? !now : now;
    }

    public bool IsOn(Campaign c, string id) =>
        _choices.TryGetValue(id, out var chosen) ? chosen : Baseline(c, id);

    /// <summary>Choose a switch; choosing what the scenario already does forgets the choice.</summary>
    public void Set(Campaign c, string id, bool on)
    {
        if (!MechanicFeatures.ValidId(id)) return;
        if (on == Baseline(c, id)) _choices.Remove(id);
        else _choices[id.ToLowerInvariant()] = on;
    }

    public void Clear() => _choices.Clear();

    /// <summary>Start again from the scenario and put a ready set on it.</summary>
    public void Choose(Campaign c, MechanicPreset preset)
    {
        _choices.Clear();
        if (preset is null) return;
        foreach (var (id, on) in preset.Features) Set(c, id, on);
    }

    /// <summary>
    /// The ready set these choices make up, or null when they are a set of the player's own. The scenario's own set
    /// (no switches) is matched by no choices at all.
    /// </summary>
    public MechanicPreset Matching(Campaign c)
    {
        foreach (var preset in MechanicPresets.All)
        {
            if (preset.Features.Count == 0) { if (_choices.Count == 0) return preset; continue; }
            if (!preset.Features.All(p => IsOn(c, p.Key) == p.Value)) continue;
            if (_choices.Keys.All(id => preset.Features.ContainsKey(id))) return preset;
        }
        return null;
    }

    /// <summary>Every switch on while a switch it needs is off, in screen order.</summary>
    public IReadOnlyList<MechanicProblem> Problems(Campaign c)
    {
        var problems = new List<MechanicProblem>();
        foreach (var entry in MechanicCatalogue.Known(c))
        {
            if (entry.Requires.Count == 0 || !IsOn(c, entry.Id)) continue;
            foreach (var need in entry.Requires)
                if (!IsOn(c, need)) problems.Add(new MechanicProblem(entry.Id, need));
        }
        return problems;
    }

    /// <summary>The chosen switches that decide how the world is built, for its creation.</summary>
    public IReadOnlyDictionary<string, bool> StartSwitches() => _choices
        .Where(p => MechanicCatalogue.Find(p.Key)?.AtStart == true)
        .ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the world was built with other start switches than these choices ask for, and must be built again
    /// before the campaign begins.
    /// </summary>
    public bool NeedsRebuild(Campaign c)
    {
        if (c is null) return false;
        foreach (var entry in MechanicCatalogue.Known(c))
            if (entry.AtStart && IsOn(c, entry.Id) != MechanicCatalogue.IsOn(c, entry.Id)) return true;
        return false;
    }

    /// <summary>
    /// Put start switches into a world that has just been made, before any history is laid on it: straight into its
    /// overrides, with the define each one drives, and remembered as the player's (<see cref="Campaign.StartChoices"/>).
    /// A switch the scenario already sets that way is left alone.
    /// </summary>
    /// <param name="players">False for a scenario's own start switches (its manifest's era features): they are the
    /// scenario's, so they are not remembered as the player's choice.</param>
    public static void ApplyAtCreation(Campaign c, IReadOnlyDictionary<string, bool> switches, bool players = true)
    {
        if (c is null || switches is null) return;
        foreach (var (id, on) in switches.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!MechanicFeatures.ValidId(id) || MechanicCatalogue.IsOn(c, id) == on) continue;
            c.FeatureOverrides[id.ToLowerInvariant()] = on;
            MechanicFeatures.SyncDefine(c, id);
            if (players) (c.StartChoices ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase)).Add(id);
        }
    }

    /// <summary>
    /// Put the choices into the campaign through <see cref="Campaign.SetFeature"/>, in id order so every machine does
    /// the same. A switch the world already has as chosen is skipped, which keeps an untouched world's fingerprint.
    /// After this the world's start switches are ordinary overrides. Returns how many switches changed.
    /// </summary>
    public int Apply(Campaign c)
    {
        if (c is null) return 0;
        var changed = 0;
        var ids = new HashSet<string>(_choices.Keys, StringComparer.OrdinalIgnoreCase);
        if (c.StartChoices is { } started) ids.UnionWith(started);
        foreach (var id in ids.OrderBy(id => id, StringComparer.Ordinal))
        {
            var want = IsOn(c, id);
            if (MechanicCatalogue.IsOn(c, id) == want) continue;
            if (c.SetFeature(id, want)) changed++;
        }
        c.StartChoices = null;
        return changed;
    }
}
