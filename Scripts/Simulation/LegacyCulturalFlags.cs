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
    private static readonly Dictionary<string, string> LegacyCulturalPaths = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsLegacyCulturalTemplate(string sprite) =>
        !string.IsNullOrEmpty(sprite) && sprite.StartsWith("flag_culture_", StringComparison.OrdinalIgnoreCase) &&
        LegacyCulturalPaths.TryGetValue(sprite, out var original) &&
        string.Equals(SpriteCatalog.TextureOf(sprite), original, StringComparison.OrdinalIgnoreCase);

    private static void MergeLegacyCulturalTemplates(JsonElement root, List<string> errors)
    {
        if (!root.TryGetProperty("legacy_cultural_templates", out var rules)) return;
        if (rules.ValueKind != JsonValueKind.Object)
        {
            errors?.Add("common/flags: legacy_cultural_templates needs a sprite-to-boolean table.");
            return;
        }
        foreach (var entry in rules.EnumerateObject())
        {
            var id = entry.Name;
            if (!id.StartsWith("flag_culture_", StringComparison.Ordinal) || Slug(id) != id ||
                entry.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                errors?.Add($"common/flags: invalid legacy cultural template '{id}'.");
                continue;
            }
            if (entry.Value.GetBoolean()) LegacyCulturalPaths[id] = "res://game/gfx/flags/" + id + ".png";
            else LegacyCulturalPaths.Remove(id);
        }
    }
}
