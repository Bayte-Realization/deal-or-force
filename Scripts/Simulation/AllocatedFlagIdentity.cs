using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

public static partial class FlagCatalog
{
    // Secession assigns an unused code *in this campaign*. The shared sprite catalogue
    // also includes other bookmarks and movements. A free code is not proof of identity.
    public static bool UsesAllocatedFlagTag(Nation nation) =>
        nation is { MapIndex: >= SecessionEvents.FirstDynamicMapIndex } &&
        (nation.SecededFromId >= 0 || nation.ReleasedFromId >= 0) &&
        KeepsNationalIdentity(nation) && string.IsNullOrEmpty(nation.FormedNationId) &&
        nation.FoundNameKind is "culture" or "land" or "region" or "direction" or "literal" or "tag" or "free_tag";

    // Match canonical (untranslated) country names after layering the same definitions
    // as CountryDefinitions.Apply. Ambiguous names cannot justify borrowing national art.
    private static readonly Dictionary<string, string> FlagTagsByCountry = new(StringComparer.OrdinalIgnoreCase);
    private static void ReloadFlagIdentities()
    {
        var countries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in GameDataLoader.DataDocuments("common", "countries"))
            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var item in document.RootElement.EnumerateObject())
                    if (item.Value.ValueKind == JsonValueKind.Object &&
                        item.Value.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(name.GetString()))
                        countries[item.Name] = name.GetString().Trim();
            }
        FlagTagsByCountry.Clear();
        foreach (var (tag, name) in countries)
            if (!FlagTagsByCountry.TryAdd(name, tag)) FlagTagsByCountry[name] = "";
    }

    internal static string FoundingFlagTag(Nation nation)
    {
        if (nation.FoundNameKind is "tag" or "free_tag") return nation.FoundNameId ?? "";
        if (nation.FoundNameKind != "culture") return "";
        var homeland = DemographyCatalog.Culture(nation.FoundNameId)?.Country;
        return !string.IsNullOrWhiteSpace(homeland) && FlagTagsByCountry.TryGetValue(homeland, out var tag)
            ? tag : "";
    }

    // Keep an explicitly assigned sprite, a mod-supplied sprite or a drawn design.
    // Generic national flags baked into the game are only valid for their own identity.
    public static bool IsFlagOverride(string sprite)
    {
        if (!SpriteCatalog.Has(sprite)) return false;
        var path = SpriteCatalog.TextureOf(sprite);
        return path.StartsWith(FlagDesignCatalog.TexturePrefix, StringComparison.Ordinal)
            ? !FlagDesignCatalog.IsShipped(sprite)
            : !path.StartsWith("res://game/", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> AllocatedFlagCandidates(Campaign campaign, Nation nation, bool resolving)
    {
        var historical = FoundingFlagTag(nation);
        var original = Slug(nation.Tag);
        if (original == Slug(historical))
            return AutomaticCountryVariants(campaign, nation, CollectCandidates(campaign, nation, resolving));

        var own = CollectCandidates(campaign, nation, resolving, allocated: true);
        var stem = "flag_" + original;
        var prefix = stem + "_";
        bool Local(string name) => name == stem || name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        var explicitFlag = Slug(nation.CustomFlag ?? "");
        if (!explicitFlag.StartsWith("flag_", StringComparison.Ordinal)) explicitFlag = "flag_" + explicitFlag;
        own.RemoveAll(name => Local(name) && name != explicitFlag && !IsFlagOverride(name));
        if (historical.Length == 0) return own;

        // Work on a shallow projection only. Neither campaign tags nor saved states change.
        var projection = nation.FlagPoliticsPreview("", "");
        projection.Tag = historical;
        var resolved = AutomaticCountryVariants(campaign, projection, CollectCandidates(campaign, projection, resolving));
        own.RemoveAll(name => !Local(name) && name != explicitFlag);
        own.AddRange(resolved);
        return own;
    }
}
