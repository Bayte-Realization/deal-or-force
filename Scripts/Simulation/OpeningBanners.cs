using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Year-specific art without changing a campaign or its saved custom flags.
/// Keys like flag_mig_1619 are normal workshop designs. The optional alias table
/// reuses a full-colour painting or recognises an old roster's borrowed sprite.</summary>
internal static class OpeningBanners
{
    private static readonly Dictionary<string, (string Art, string Legacy)> Bindings = new(StringComparer.OrdinalIgnoreCase);
    public static void Clear() => Bindings.Clear();

    public static void Merge(JsonElement root, List<string> errors)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("opening_banners", out var body)) return;
        if (body.ValueKind != JsonValueKind.Object) { errors?.Add("opening_banners: expected an object."); return; }
        foreach (var binding in body.EnumerateObject())
        {
            var value = binding.Value;
            string Read(string key) => value.ValueKind == JsonValueKind.Object &&
                value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : "";
            string art = Read("art"), legacy = Read("legacy");
            if (value.ValueKind != JsonValueKind.Object || !FlagDesignCatalog.IsValidId(binding.Name) ||
                art.Length > 0 && !FlagDesignCatalog.IsValidId(art) ||
                legacy.Length > 0 && !FlagDesignCatalog.IsValidId(legacy))
                errors?.Add($"Invalid historical flag binding: {binding.Name}");
            else Bindings[binding.Name] = (art, legacy);
        }
    }

    public static string Find(Campaign campaign, Nation nation)
    {
        if (campaign?.HistoryFolder is not ("1619" or "1854") || nation is null ||
            string.IsNullOrEmpty(nation.Tag) || !string.IsNullOrEmpty(nation.FormedNationId) ||
            !string.IsNullOrEmpty(nation.FoundNameKind) || FlagCatalog.UsesAllocatedFlagTag(nation)) return "";
        var stem = "flag_" + nation.Tag.ToLowerInvariant();
        var dated = stem + "_" + campaign.HistoryFolder;
        if (!string.IsNullOrWhiteSpace(nation.CustomFlag))
        {
            var legacy = Bindings.GetValueOrDefault(dated).Legacy;
            var custom = nation.CustomFlag.Trim();
            if (!custom.StartsWith("flag_", StringComparison.OrdinalIgnoreCase)) custom = "flag_" + custom;
            if (!custom.Equals(legacy, StringComparison.OrdinalIgnoreCase) || FlagCatalog.IsFlagOverride(custom))
                return "";
        }
        // A workshop override belongs to the player. Stock historical artwork
        // is chosen only within the right identity and date, never by tag alone.
        if (FlagCatalog.IsFlagOverride(stem)) return stem;
        if (nation.Movement is null)
        {
            if (!string.IsNullOrEmpty(nation.Government) &&
                Pick(dated + "_" + nation.Government) is { Length: > 0 } government) return government;
            if (!string.IsNullOrEmpty(nation.Ideology) &&
                Pick(dated + "_" + nation.Ideology) is { Length: > 0 } ideology) return ideology;
        }
        return Pick(dated);
    }

    private static string Pick(string key)
    {
        if (Bindings.TryGetValue(key, out var binding) && !string.IsNullOrEmpty(binding.Art))
        {
            // Reviewed bindings point at a specific period or a recognised
            // traditional motif. Keep the drawn version as a recoverable fallback.
            if (FlagCatalog.IsFlagOverride(key)) return key;
            if (SpriteCatalog.Has(binding.Art)) return binding.Art;
        }
        return SpriteCatalog.Has(key) ? key : "";
    }
}
