using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>One ready set of picture settings: what a machine can carry, or what a player likes to look at.</summary>
public sealed class GraphicsPreset
{
    public string Id = "";
    /// <summary>The option this set belongs to: <see cref="GraphicsPresets.DeviceSetting"/> or <see cref="GraphicsPresets.LookSetting"/>.</summary>
    public string Setting = GraphicsPresets.DeviceSetting;
    public int Order;
    public string Name = "";
    public string Description = "";
    /// <summary>Phones only, desktops only, or both.</summary>
    public bool? Touch;
    public readonly Dictionary<string, string> Values = new(StringComparer.OrdinalIgnoreCase);

    public bool ForThisDevice => Touch is null || Touch == SettingsCatalog.TouchDevice;
}

/// <summary>
/// The ready sets of graphics settings (game/common/graphics_presets).
///
/// Two choices, not one. "What can this machine carry" and "what do I like to look at" are
/// different questions, and one list of low, medium and high answers neither: a strong phone in
/// a warm room wants a quiet set, and a weak computer may still want the paper map. A set of one
/// kind never names a setting of the other, so either can be changed without the other noticing.
///
/// A preset is not a mode. It writes the settings it names and is done; each can be changed
/// afterwards, and then the choice reads "your own set". Which set is on is therefore never
/// remembered, only worked out from what the settings are.
/// </summary>
public static class GraphicsPresets
{
    public const string DeviceSetting = "graphics_preset";
    public const string LookSetting = "look_preset";
    public const string FirstBootKey = "graphics_preset_first_boot_v1";

    private static readonly List<GraphicsPreset> Loaded = new();
    private static bool _loaded;

    public static bool IsPresetSetting(string id) => id is DeviceSetting or LookSetting;

    public static IReadOnlyList<GraphicsPreset> All
    {
        get { EnsureLoaded(); return Loaded; }
    }

    public static void ResetCatalog(List<string> errors = null)
    {
        Loaded.Clear();
        _loaded = true;
        foreach (var document in GameDataLoader.DataDocuments("common", "graphics_presets"))
            using (document)
                Merge(document.RootElement, errors);
        Sort();
    }

    public static void EnsureLoaded()
    {
        if (!_loaded) ResetCatalog();
    }

    /// <summary>Add or replace sets from one file; later wins by id, value by value.</summary>
    public static void Merge(JsonElement root, List<string> errors = null)
    {
        EnsureLoaded();
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object) continue;
            if (GameDataLoader.IsRemoved(entry.Value, $"common/graphics_presets:{entry.Name}"))
            {
                Loaded.RemoveAll(known => string.Equals(known.Id, entry.Name, StringComparison.OrdinalIgnoreCase));
                continue;
            }
            var preset = Find(entry.Name);
            if (preset is null) Loaded.Add(preset = new GraphicsPreset { Id = entry.Name });
            foreach (var field in entry.Value.EnumerateObject())
                switch (field.Name.ToLowerInvariant())
                {
                    case "setting": preset.Setting = Text(field.Value); break;
                    case "name": preset.Name = Text(field.Value); break;
                    case "description": preset.Description = Text(field.Value); break;
                    case "order": preset.Order = field.Value.TryGetInt32(out var order) ? order : preset.Order; break;
                    case "touch": preset.Touch = field.Value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null }; break;
                    case "values" when field.Value.ValueKind == JsonValueKind.Object:
                        foreach (var value in field.Value.EnumerateObject()) preset.Values[value.Name] = Text(value.Value);
                        break;
                    default: errors?.Add($"common/graphics_presets: '{entry.Name}.{field.Name}' is not something this game reads."); break;
                }
        }
        Sort();
    }

    private static string Text(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString() ?? "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => element.GetRawText(),
        _ => ""
    };

    private static void Sort() => Loaded.Sort((left, right) =>
        left.Order != right.Order ? left.Order.CompareTo(right.Order) : string.CompareOrdinal(left.Id, right.Id));

    public static GraphicsPreset Find(string id)
    {
        EnsureLoaded();
        return Loaded.Find(preset => string.Equals(preset.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The sets offered under one option on this device, in order.</summary>
    public static IEnumerable<GraphicsPreset> Under(string setting)
    {
        EnsureLoaded();
        return Loaded.Where(preset => preset.Setting == setting && preset.ForThisDevice);
    }

    /// <summary>The set whose every setting is as it is now; null when the player's settings are their own.</summary>
    public static GraphicsPreset Matching(string setting) => Under(setting).FirstOrDefault(Is);

    private static bool Is(GraphicsPreset preset)
    {
        foreach (var (id, value) in preset.Values)
            if (SettingsCatalog.Of(id) is { } definition && !Same(definition, value)) return false;
        return preset.Values.Count > 0;
    }

    private static bool Same(SettingDefinition definition, string value) => definition.Kind switch
    {
        SettingKind.Toggle => SettingsCatalog.Flag(definition.Id) == IsTrue(value),
        SettingKind.Slider => MathF.Abs(SettingsCatalog.Number(definition.Id) - Parse(value)) < 0.0005f,
        _ => string.Equals(SettingsCatalog.Chosen(definition.Id), value, StringComparison.OrdinalIgnoreCase)
    };

    private static bool IsTrue(string value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static float Parse(string value) =>
        float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 0f;

    /// <summary>Writes a set's settings where each lives, and answers with the ones that changed, for the caller to put into effect.</summary>
    public static IReadOnlyList<string> Choose(string id)
    {
        var changed = new List<string>();
        if (Find(id) is not { } preset) return changed;
        foreach (var (name, value) in preset.Values)
        {
            if (SettingsCatalog.Of(name) is not { } definition || Same(definition, value)) continue;
            switch (definition.Kind)
            {
                case SettingKind.Toggle: SettingsCatalog.Store(name, IsTrue(value)); break;
                case SettingKind.Slider: SettingsCatalog.Store(name, Parse(value)); break;
                default: SettingsCatalog.Store(name, value); break;
            }
            changed.Add(name);
        }
        return changed;
    }

    /// <summary>
    /// The set this machine would be given: a phone by its memory, a computer by its graphics
    /// card. A suggestion, shown beside the sets; only a phone's very first start takes it.
    /// </summary>
    /// <param name="memoryBytes">Physical memory; zero when the system does not say.</param>
    public static string Recommended(bool touch, long memoryBytes, bool softwareAdapter, bool integratedAdapter)
    {
        if (!touch) return softwareAdapter ? "pc_processor" : integratedAdapter ? "pc_integrated" : "pc_auto";
        // What a phone's box calls six gigabytes answers as 5.5 and eight as 7.3.
        var gigabytes = memoryBytes / (1024.0 * 1024.0 * 1024.0);
        return memoryBytes <= 0 ? "phone_balanced" : gigabytes < 6.2 ? "phone_light" : gigabytes < 9.5 ? "phone_balanced" : "phone_beauty";
    }

    /// <summary>
    /// A phone's first start takes the set made for it, once, and only when the player has not touched
    /// a single one of the settings it names. Answers whether it did.
    /// </summary>
    public static bool ApplyOnFirstBoot(bool touch, long memoryBytes)
    {
        // Asked before the options are read, there is nothing to write: the next start asks again.
        if (!touch || SettingsCatalog.Of(DeviceSetting) is null || PlayerSettings.Bool(FirstBootKey, false)) return false;
        PlayerSettings.Set(FirstBootKey, true);
        if (Find(Recommended(true, memoryBytes, false, false)) is not { } preset) return false;
        if (preset.Values.Keys.Any(PlayerSettings.Has)) return false;
        return Choose(preset.Id).Count > 0;
    }
}
