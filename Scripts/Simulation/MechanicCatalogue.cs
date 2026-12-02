using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>A heading the world mechanics screen puts switches under.</summary>
public sealed class MechanicGroup
{
    public string Id = "";
    public int Order;
    /// <summary>English source, translated through the table like every other screen word.</summary>
    public string Name = "";
}

/// <summary>One campaign switch as a player reads it: where it stands and what it needs.</summary>
public sealed class MechanicEntry
{
    public string Id = "";
    public string Group = MechanicCatalogue.OtherGroup;
    public int Order = 1000;
    /// <summary>Switches this one does nothing without: on while one of these is off, it is listed as a problem.</summary>
    public readonly List<string> Requires = new();
    /// <summary>Kept out of the screen: a switch for tests or for code mods, not a mechanic a player chooses.</summary>
    public bool Hidden;
    /// <summary>
    /// Decides how the world is built (the starting blocs, factions, leases), so a choice of it is put into a world
    /// that is built again rather than switched in one already laid out.
    /// </summary>
    public bool AtStart;

    public string Name => ScriptVocabulary.FeatureName(Id);

    public string Description
    {
        get
        {
            var key = "feature." + Id + ".desc";
            return Loc.Has(key) ? Loc.Get(key) : "";
        }
    }
}

/// <summary>
/// Every campaign switch (<see cref="MechanicFeatures"/>) with its group, its order and what it needs, read from
/// <c>common/mechanics</c> and merged by id across mods; names are <c>feature.&lt;id&gt;.name</c> and descriptions
/// <c>feature.&lt;id&gt;.desc</c> in the translation tables. A switch the code or a mod knows and no file describes is
/// still listed, under "Other", by its id: the screen shows what the campaign has, not only what was written up.
///
/// <see cref="IsOn"/> answers what the game itself will do, which is not always <see cref="Campaign.FeatureEnabled"/>:
/// a switch bound to a define (elections, parliament…) follows the define until someone declares it, and three
/// systems (disasters, world situations, grand projects) run unless they are switched off.
/// </summary>
public static class MechanicCatalogue
{
    public const string OtherGroup = "other";

    private static readonly List<MechanicGroup> LoadedGroups = new();
    private static readonly Dictionary<string, MechanicEntry> Loaded = new(StringComparer.OrdinalIgnoreCase);
    private static bool _loaded;

    /// <summary>Switches whose system decides by its own rule, not by <see cref="Campaign.FeatureEnabled"/>.</summary>
    private static readonly Dictionary<string, Func<Campaign, bool>> OwnRule = new(StringComparer.OrdinalIgnoreCase)
    {
        [DiseasesAndDisasters.FeatureId] = DiseasesAndDisasters.IsEnabled,
        [WorldSituations.FeatureId] = WorldSituations.IsEnabled,
        [GrandProjects.FeatureId] = GrandProjects.IsEnabled,
        ["warfare"] = OccupationTransfer.IsEnabled,
        ["defcon"] = DefconSystem.Enabled,
        // Asking a third country into a war and foreign assistance treat an undeclared "diplomacy" as open.
        ["diplomacy"] = c => OnUnlessDeclaredOff(c, "diplomacy")
    };

    private static bool OnUnlessDeclaredOff(Campaign c, string id) =>
        c.FeatureOverrides.TryGetValue(id, out var changed) ? changed
        : c.Defines.Features is null || !c.Defines.Features.TryGetValue(id, out var initial) || initial;

    public static IReadOnlyList<MechanicGroup> Groups
    {
        get { EnsureLoaded(); return LoadedGroups; }
    }

    public static void ResetCatalog(List<string> errors = null)
    {
        LoadedGroups.Clear();
        Loaded.Clear();
        _loaded = true;
        foreach (var document in GameDataLoader.DataDocuments("common", "mechanics"))
            using (document)
                Merge(document.RootElement, errors);
    }

    public static void EnsureLoaded()
    {
        if (!_loaded) ResetCatalog();
    }

    public static MechanicEntry Find(string id)
    {
        EnsureLoaded();
        return id is not null && Loaded.TryGetValue(id, out var entry) ? entry : null;
    }

    public static MechanicGroup GroupOf(string id) =>
        Groups.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Add or replace groups and switches from one file; later wins, field by field.</summary>
    public static void Merge(JsonElement root, List<string> errors = null)
    {
        EnsureLoaded();
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var part in root.EnumerateObject())
        {
            if (part.Value.ValueKind != JsonValueKind.Object) continue;
            switch (part.Name.ToLowerInvariant())
            {
                case "groups":
                    foreach (var entry in part.Value.EnumerateObject()) MergeGroup(entry, errors);
                    break;
                case "mechanics":
                    foreach (var entry in part.Value.EnumerateObject()) MergeMechanic(entry, errors);
                    break;
                default:
                    errors?.Add($"common/mechanics: '{part.Name}' is not something this game reads (groups, mechanics).");
                    break;
            }
        }
        LoadedGroups.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Id, b.Id));
    }

    private static void MergeGroup(JsonProperty entry, List<string> errors)
    {
        if (entry.Value.ValueKind != JsonValueKind.Object) return;
        if (GameDataLoader.IsRemoved(entry.Value, $"common/mechanics:groups.{entry.Name}"))
        {
            LoadedGroups.RemoveAll(g => string.Equals(g.Id, entry.Name, StringComparison.OrdinalIgnoreCase));
            return;
        }
        var group = LoadedGroups.FirstOrDefault(g => string.Equals(g.Id, entry.Name, StringComparison.OrdinalIgnoreCase));
        if (group is null) LoadedGroups.Add(group = new MechanicGroup { Id = entry.Name.ToLowerInvariant(), Name = ScriptVocabulary.Humanize(entry.Name) });
        foreach (var field in entry.Value.EnumerateObject())
            switch (field.Name.ToLowerInvariant())
            {
                case "order": if (field.Value.TryGetInt32(out var order)) group.Order = order; break;
                case "name": group.Name = field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString() ?? "" : group.Name; break;
                default: errors?.Add($"common/mechanics: 'groups.{entry.Name}.{field.Name}' is not something this game reads."); break;
            }
    }

    private static void MergeMechanic(JsonProperty entry, List<string> errors)
    {
        if (entry.Value.ValueKind != JsonValueKind.Object) return;
        if (!MechanicFeatures.ValidId(entry.Name))
        {
            errors?.Add($"common/mechanics: '{entry.Name}' is not a switch id (letters, digits and underscores, at most 80).");
            return;
        }
        if (GameDataLoader.IsRemoved(entry.Value, $"common/mechanics:mechanics.{entry.Name}"))
        {
            Loaded.Remove(entry.Name);
            return;
        }
        if (!Loaded.TryGetValue(entry.Name, out var mechanic))
            Loaded[entry.Name] = mechanic = new MechanicEntry { Id = entry.Name.ToLowerInvariant() };
        foreach (var field in entry.Value.EnumerateObject())
            switch (field.Name.ToLowerInvariant())
            {
                case "group": mechanic.Group = (field.Value.GetString() ?? OtherGroup).ToLowerInvariant(); break;
                case "order": if (field.Value.TryGetInt32(out var order)) mechanic.Order = order; break;
                case "hidden": mechanic.Hidden = field.Value.ValueKind == JsonValueKind.True; break;
                case "at_start": mechanic.AtStart = field.Value.ValueKind == JsonValueKind.True; break;
                case "requires" when field.Value.ValueKind == JsonValueKind.Array:
                    mechanic.Requires.Clear();
                    foreach (var need in field.Value.EnumerateArray())
                        if (need.ValueKind == JsonValueKind.String && MechanicFeatures.ValidId(need.GetString()))
                            mechanic.Requires.Add(need.GetString()!.ToLowerInvariant());
                    break;
                default: errors?.Add($"common/mechanics: 'mechanics.{entry.Name}.{field.Name}' is not something this game reads."); break;
            }
    }

    /// <summary>
    /// Every switch this campaign has, described or not, in screen order: the catalogue, the built-in switches, the
    /// campaign's own Features table and overrides, and the switches bound to a define. Hidden ones are left out.
    /// </summary>
    public static IReadOnlyList<MechanicEntry> Known(Campaign c)
    {
        EnsureLoaded();
        var ids = new HashSet<string>(Loaded.Keys, StringComparer.OrdinalIgnoreCase);
        ids.UnionWith(MechanicFeatures.BuiltIns);
        if (c is not null)
        {
            if (c.Defines.Features is { } features) ids.UnionWith(features.Keys);
            ids.UnionWith(c.FeatureOverrides.Keys);
            if (c.Defines.FeatureDefines is { } bound)
                ids.UnionWith(bound.Where(p => !string.IsNullOrWhiteSpace(p.Value)).Select(p => p.Key));
        }
        var groupOrder = Groups.Select((g, i) => (g.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.OrdinalIgnoreCase);
        return ids.Where(MechanicFeatures.ValidId)
            .Select(id => Find(id) ?? new MechanicEntry { Id = id.ToLowerInvariant() })
            .Where(entry => !entry.Hidden)
            .OrderBy(entry => groupOrder.TryGetValue(entry.Group, out var at) ? at : int.MaxValue)
            .ThenBy(entry => entry.Order)
            .ThenBy(entry => entry.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Whether the game runs this mechanic in this campaign now: the answer its own system gives.</summary>
    public static bool IsOn(Campaign c, string id)
    {
        if (c is null || !MechanicFeatures.ValidId(id)) return false;
        if (OwnRule.TryGetValue(id, out var rule)) return rule(c);
        var declared = c.FeatureOverrides.ContainsKey(id) || (c.Defines.Features?.ContainsKey(id) ?? false);
        if (!declared && MechanicFeatures.TryBoundDefine(c, id, out var define)) return define;
        return c.FeatureEnabled(id);
    }
}
