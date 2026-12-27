using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

public static partial class FlagCatalog
{
    // Match both the ID and the *effective* sprite path. A mod PNG or painted
    // design can take the same ID; it must not inherit the base art's status.
    // The catalogue is prepared during data loading, with no image/header reads
    // when an army, country list or editor preview asks for a flag.
    private readonly record struct TemplateFile(string Path, bool Retired);
    private static readonly Dictionary<string, TemplateFile> LegacyTemplates = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsLegacyCulturalTemplate(string sprite) =>
        !string.IsNullOrEmpty(sprite) && sprite.StartsWith("flag_culture_", StringComparison.OrdinalIgnoreCase) &&
        LegacyTemplatePolicy(sprite) is true;

    // A false decision explicitly enables verified copies and mod opt-ins. No
    // decision leaves the existing rules for other artwork unchanged.
    private static bool? LegacyTemplatePolicy(string sprite, string path = null) =>
        LegacyTemplates.TryGetValue(sprite, out var file) &&
        string.Equals(path ?? SpriteCatalog.TextureOf(sprite), file.Path, StringComparison.OrdinalIgnoreCase)
            ? file.Retired : null;

    private static void MergeLegacyTemplates(JsonElement root, List<string> errors, bool cultural)
    {
        var family = cultural ? "cultural" : "regime";
        var key = $"legacy_{family}_templates";
        if (!root.TryGetProperty(key, out var rules)) return;
        if (rules.ValueKind != JsonValueKind.Object)
        {
            errors?.Add($"common/flags: {key} needs a sprite-to-boolean table.");
            return;
        }
        foreach (var entry in rules.EnumerateObject())
        {
            var id = entry.Name;
            var matches = cultural ? id.StartsWith("flag_culture_", StringComparison.Ordinal) : IsRegimeVariantId(id);
            if (!matches || Slug(id) != id ||
                entry.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                errors?.Add($"common/flags: invalid legacy {family} template '{id}'.");
                continue;
            }
            LegacyTemplates[id] = new("res://game/gfx/flags/" + id + ".png", entry.Value.GetBoolean());
        }
    }
}
