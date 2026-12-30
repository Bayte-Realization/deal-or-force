// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Nation
{
    // Borrowed only while the generated map deals a country's first regional population.
    [NonSerialized, JsonIgnore] internal FaithSetting OpeningFaith;
}

public static partial class DemographyCatalog
{
    // The scenario plan exists only on a fresh generated campaign. A file-backed
    // world or a restored save can share the same id, date and history folder.
    internal static bool HasOpeningProfiles(Campaign campaign)
    {
        var world = ScenarioWorldBuilder.PopulationOpening(campaign);
        if (world is null || !HasProfileDirectory(world)) return false;
        return OriginalMap(campaign) && OriginalHistory(world);
    }

    private static bool HasProfileDirectory(ScenarioWorld world) =>
        Directory.Exists(Path.Combine(world.Root, "history", "faiths", world.HistoryFolder));

    internal static Dictionary<string, FaithSetting> OpeningProfiles(Campaign campaign) =>
        HasOpeningProfiles(campaign) ? ReadOpeningProfiles() : null;

    private static Dictionary<string, FaithSetting> ReadOpeningProfiles()
    {
        Dictionary<string, FaithSetting> profiles = null;
        foreach (var document in ScenarioHistory.Documents("faiths"))
        {
            using (document)
            {
                if (!Countries(document.RootElement, out var countries)) continue;
                profiles ??= new(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in countries.EnumerateObject())
                    AcceptProfile(profiles, entry);
            }
        }
        return profiles;
    }

    private static bool OriginalMap(Campaign campaign) =>
        MapCatalog.IsShippedWorld(campaign.MapId) &&
        !ModOverlayPolicy.IsBaseFileExcluded("history/faiths/" + campaign.HistoryFolder);

    private static bool OriginalHistory(ScenarioWorld world)
    {
        if (world?.Manifest is not { IsGenerated: true, TotalConversion: false, WorkshopFiles: null })
            return false;
        if (!OwnHistory(world)) return false;
        var original = GameDataLoader.FindDataFile("scenarios", world.Id, "scenario.json");
        return original is not null && Path.GetFullPath(original) == Path.GetFullPath(world.ManifestFile);
    }

    private static bool OwnHistory(ScenarioWorld world) =>
        world.Id == world.HistoryFolder && world.HistoryFolder == ScenarioHistory.Folder;

    private static bool Countries(JsonElement root, out JsonElement countries)
    {
        countries = default;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("countries", out countries) &&
            countries.ValueKind == JsonValueKind.Object;
    }

    private static void AcceptProfile(Dictionary<string, FaithSetting> profiles, JsonProperty entry)
    {
        profiles.Remove(entry.Name);
        var errors = new List<string>();
        var setting = ReadFaithSetting(entry.Value, entry.Name, errors);
        if (errors.Count != 0 || !OnlyResidentFamilies(setting)) return;
        profiles[entry.Name] = setting;
    }

    private static bool OnlyResidentFamilies(FaithSetting setting)
    {
        if (setting.Faiths is not null || setting.Denominations.Count != 0) return false;
        foreach (var (culture, people) in setting.Peoples)
            if (Culture(culture) is null || !ValidMix(people)) return false;
        return setting.Peoples.Count != 0;
    }

    private static bool ValidMix(FaithSetting people) =>
        people.Denominations.Count == 0 && people.Peoples.Count == 0 &&
        people.Faiths is { Length: > 0 and <= 3 } &&
        people.Faiths.All(item => Religion(item.Religion) is not null && item.Share > 0f);

    // Read the same cached culture weights used by FaithOf. Its fallback
    // normalisation captures a local even when a warm read returns early.
    internal static IReadOnlyList<(string Religion, float Share)> OpeningBasis(string culture)
    {
        var people = Culture(culture);
        if (people?.FaithCacheVersion == _faithVersion && people.FaithCache is { } cached)
            return cached;
        return FaithOf(culture);
    }

    // An empty regional or country setting is an override too.
    internal static bool HasFaithTable(string regionId, string countryTag) =>
        FaithByCountry.ContainsKey(countryTag) || regionId is not null && FaithByRegion.ContainsKey(regionId);
}
