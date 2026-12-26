using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

/// <summary>Tri-state era feature availability declared in a scenario or mod manifest.</summary>
public enum EraFeatureState
{
    /// <summary>Feature is active from day zero.</summary>
    Available = 0,
    /// <summary>Feature starts locked/disabled but may unlock later via tech, trigger or event.</summary>
    Restricted = 1,
    /// <summary>Feature is completely unavailable in this era (UI hidden, commands &amp; AI blocked, auto-unlocks cleared).</summary>
    Unavailable = 2
}

/// <summary>
/// Maps beginner-friendly era feature group aliases ("nukes", "missiles", "modern_air_force")
/// onto Deal or Force's canonical <see cref="MechanicFeatures"/> switches.
/// </summary>
public static class EraFeatureRegistry
{
    private static readonly Dictionary<string, string[]> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nukes"] = new[] { "defcon", "nuclear_posture", "nuclear_strikes" },
        ["nuclear"] = new[] { "defcon", "nuclear_posture", "nuclear_strikes" },
        ["nuclear_weapons"] = new[] { "defcon", "nuclear_posture", "nuclear_strikes" },
        ["missiles"] = new[] { "long_range_forces" },
        ["ballistic_missiles"] = new[] { "long_range_forces" },
        ["strategic_missiles"] = new[] { "long_range_forces" },
        ["modern_air_force"] = new[] { "aviation", "drones", "air_defence" },
        ["air_warfare"] = new[] { "aviation", "drones", "air_defence" },
        ["air_force"] = new[] { "aviation", "drones", "air_defence" },
        ["uavs"] = new[] { "drones" },
        ["modern_intelligence"] = new[] { "intelligence" },
        ["cyber"] = new[] { "intelligence" },
        ["global_organizations"] = new[] { "organizations" },
        ["proxy_warfare"] = new[] { "proxy_wars" },
        ["modern_finance"] = new[] { "public_debt" },
        ["colonial_era"] = new[] { "colonisation" }
    };

    public static IReadOnlyDictionary<string, string[]> AliasTable => Aliases;

    public static bool IsKnownFeatureOrAlias(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        var trimmed = id.Trim();
        return Aliases.ContainsKey(trimmed) || MechanicFeatures.BuiltIns.Contains(trimmed);
    }

    public static bool TryExpand(string id, out IReadOnlyList<string> canonicalIds)
    {
        canonicalIds = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(id)) return false;
        var trimmed = id.Trim();
        if (Aliases.TryGetValue(trimmed, out var expanded))
        {
            canonicalIds = expanded;
            return true;
        }
        if (MechanicFeatures.ValidId(trimmed))
        {
            canonicalIds = new[] { trimmed.ToLowerInvariant() };
            return true;
        }
        return false;
    }

    public static bool TryParseState(string raw, out EraFeatureState state)
    {
        state = EraFeatureState.Available;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        switch (raw.Trim().ToLowerInvariant())
        {
            case "available":
            case "enabled":
            case "on":
            case "true":
                state = EraFeatureState.Available;
                return true;
            case "restricted":
            case "locked":
            case "unlockable":
                state = EraFeatureState.Restricted;
                return true;
            case "unavailable":
            case "disabled":
            case "off":
            case "false":
                state = EraFeatureState.Unavailable;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Resolve <c>disabled_features</c> and <c>era_features</c> into canonical feature states.
    /// Identical alias expansions coalesce cleanly; contradictory assignments on the same underlying
    /// feature are reported as errors rather than silently letting one key win.
    /// </summary>
    public static Dictionary<string, EraFeatureState> Resolve(
        IEnumerable<string> disabledFeatures,
        IDictionary<string, string> eraFeatures,
        List<string> errors,
        bool requireKnownBuiltIn = false)
    {
        var resolved = new Dictionary<string, EraFeatureState>(StringComparer.OrdinalIgnoreCase);
        var origin = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Record(string sourceKey, EraFeatureState state)
        {
            if (requireKnownBuiltIn && !IsKnownFeatureOrAlias(sourceKey))
            {
                errors?.Add($"Unknown era feature '{sourceKey}'. Use a built-in feature id (e.g. 'aviation', 'drones', 'defcon') or alias ('nukes', 'missiles', 'modern_air_force').");
                return;
            }
            if (!TryExpand(sourceKey, out var expanded))
            {
                errors?.Add($"Invalid feature identifier '{sourceKey}'.");
                return;
            }
            foreach (var canonical in expanded)
            {
                if (resolved.TryGetValue(canonical, out var existing))
                {
                    if (existing != state)
                        errors?.Add($"Conflicting era feature state for '{canonical}': '{origin[canonical]}' sets '{existing}', while '{sourceKey}' sets '{state}'.");
                    continue;
                }
                resolved[canonical] = state;
                origin[canonical] = sourceKey;
            }
        }

        if (disabledFeatures is not null)
        {
            foreach (var item in disabledFeatures)
                if (!string.IsNullOrWhiteSpace(item))
                    Record(item.Trim(), EraFeatureState.Unavailable);
        }

        if (eraFeatures is not null)
        {
            foreach (var pair in eraFeatures.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                if (!TryParseState(pair.Value, out var state))
                {
                    errors?.Add($"Invalid era_features value '{pair.Value}' for '{pair.Key}'. Expected 'available', 'restricted', or 'unavailable'.");
                    continue;
                }
                Record(pair.Key.Trim(), state);
            }
        }

        return resolved;
    }
}

public sealed class FeaturedCountrySpec
{
    [JsonPropertyName("tag")] public string Tag { get; set; } = "";
    [JsonPropertyName("hook")] public string Hook { get; set; } = "";
    [JsonPropertyName("difficulty")] public string Difficulty { get; set; } = "";
}

public sealed class StartingWarSpec
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("attacker")] public string Attacker { get; set; } = "";
    [JsonPropertyName("defender")] public string Defender { get; set; } = "";
    [JsonPropertyName("justification")] public string Justification { get; set; } = "scenario";
    [JsonPropertyName("limited")] public bool Limited { get; set; }
}

public sealed class StartingAllianceSpec
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("charter")] public string Charter { get; set; } = "collective_defence";
    [JsonPropertyName("members")] public List<string> Members { get; set; } = new();
}

public sealed class StartingTruceSpec
{
    [JsonPropertyName("between")] public List<string> Between { get; set; } = new();
    [JsonPropertyName("days")] public int Days { get; set; } = 365;
}

/// <summary>
/// Compact scenario/era metadata that travels with a non-default <see cref="Campaign"/>
/// and its saves. Remains null for the base 2024 campaign so legacy saves and fingerprints
/// stay bit-for-bit identical.
/// </summary>
public sealed class ScenarioMetadata
{
    [JsonPropertyName("scenario_name")] public string ScenarioName { get; set; } = "";
    [JsonPropertyName("era_name")] public string EraName { get; set; } = "";
    /// <summary>The era set of the world's ladder (the manifest's <c>era_set</c>); empty for a world with none, which is 2024.</summary>
    [JsonPropertyName("era_set")] public string EraSet { get; set; } = "";
    /// <summary>The era the world opened in (the manifest's <c>era</c>); the era code (step R2) keeps the era it is in now.</summary>
    [JsonPropertyName("era")] public string Era { get; set; } = "";
    [JsonPropertyName("theme")] public string Theme { get; set; } = "";
    [JsonPropertyName("music_track")] public string MusicTrack { get; set; } = "";
    [JsonPropertyName("music_playlist")] public string MusicPlaylist { get; set; } = "";
    [JsonPropertyName("total_conversion")] public bool TotalConversion { get; set; }
    [JsonPropertyName("content_signature")] public string ContentSignature { get; set; } = "";
    [JsonPropertyName("featured_countries")] public List<string> FeaturedCountries { get; set; } = new();

    [JsonIgnore]
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(ScenarioName) &&
        string.IsNullOrWhiteSpace(EraName) &&
        string.IsNullOrWhiteSpace(EraSet) &&
        string.IsNullOrWhiteSpace(Era) &&
        string.IsNullOrWhiteSpace(Theme) &&
        string.IsNullOrWhiteSpace(MusicTrack) &&
        string.IsNullOrWhiteSpace(MusicPlaylist) &&
        !TotalConversion &&
        string.IsNullOrWhiteSpace(ContentSignature) &&
        (FeaturedCountries is null || FeaturedCountries.Count == 0);

    public ScenarioMetadata Clone() => new()
    {
        ScenarioName = ScenarioName ?? "",
        EraName = EraName ?? "",
        EraSet = EraSet ?? "",
        Era = Era ?? "",
        Theme = Theme ?? "",
        MusicTrack = MusicTrack ?? "",
        MusicPlaylist = MusicPlaylist ?? "",
        TotalConversion = TotalConversion,
        ContentSignature = ContentSignature ?? "",
        FeaturedCountries = FeaturedCountries is not null ? new List<string>(FeaturedCountries) : new List<string>()
    };
}

/// <summary>
/// Declarative scenario manifest read from <c>scenarios/&lt;id&gt;/scenario.json</c> (or YAML).
/// Extends the base 2024 schema cleanly while remaining 100% backwards-compatible with minimal manifests.
/// </summary>
public sealed class ScenarioManifest
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string World { get; set; } = "";
    /// <summary>
    /// A version of the world for another map format, by map id (<c>"worlds": {"world_compact": "world.world_compact.json"}</c>).
    /// A map with none opens <see cref="World"/> carried over to it (<see cref="ScenarioMapConversion"/>).
    /// </summary>
    public Dictionary<string, string> Worlds { get; set; } = new(StringComparer.Ordinal);
    public bool BaseWorld { get; set; }
    public string PlayerCountry { get; set; } = "";
    public string Skin { get; set; } = "";
    public string Theme { get; set; } = "";
    public string MusicTrack { get; set; } = "";
    public string MusicPlaylist { get; set; } = "";

    public string StartDateRaw { get; set; } = "";
    public int? StartYear { get; set; }
    public int? StartMonth { get; set; }
    public int? StartDay { get; set; }

    public CalendarProfile Calendar { get; set; }
    public bool TotalConversion { get; set; }
    public bool ClearBaseWars { get; set; }
    public bool ClearBaseDiplomacy { get; set; }
    /// <summary>Start without inherited diplomacy or wars, then apply the author's explicit opening relations.</summary>
    public bool NeutralStart { get; set; }
    public List<string> ReplacePaths { get; set; } = new();
    public List<string> ExcludePaths { get; set; } = new();

    public List<FeaturedCountrySpec> FeaturedCountries { get; set; } = new();
    public List<StartingWarSpec> StartingWars { get; set; } = new();
    public List<StartingAllianceSpec> StartingAlliances { get; set; } = new();
    public List<StartingTruceSpec> StartingTruces { get; set; } = new();
    /// <summary>
    /// The rest of the first morning's diplomacy, in the words of <c>history/diplomacy</c>: <c>starting_subjects</c>
    /// (<c>{"overlord", "subject", "type"}</c>), <c>starting_guarantees</c> (<c>{"by", "to": [...]}</c>) and
    /// <c>starting_pacts</c> (<c>[["A", "B"]]</c>), gathered as one document for <see cref="HistoryDataLoader.ApplyDiplomacy"/>.
    /// </summary>
    public string StartingDiplomacyJson { get; set; } = "";
    public List<string> DisabledFeatures { get; set; } = new();
    public Dictionary<string, string> EraFeatures { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <c>"generated_world": true</c>: the world is built by the generator from history and the map's
    /// tables, as 2024's is, rather than read from a world file. Implied by <see cref="HistoryFolder"/>.
    /// A scenario other than 2024 that is generated brings its own world (<see cref="ScenarioWorld"/>).
    /// </summary>
    public bool GeneratedWorld { get; set; }

    /// <summary>
    /// <c>"history"</c> (or <c>"history_folder"</c>): which <c>history/&lt;category&gt;/&lt;folder&gt;</c> the world is
    /// read from. Empty means the scenario's id for a generated world, and "2024" for one that is the
    /// base world (<see cref="BaseWorld"/>).
    /// </summary>
    public string HistoryFolder { get; set; } = "";
    internal ScenarioHistorySource WorkshopHistory { get; set; }
    internal ScenarioHistorySource.Binding WorkshopFiles { get; set; }

    /// <summary>
    /// <c>"roster"</c>: the scenario's country list, a CSV path from the scenario's package
    /// (<c>history/countries/&lt;id&gt;/00_roster.csv</c>): <c>tag,source,name_key,color,capital,culture,religion</c>,
    /// source <c>2024</c> for a country of the map and <c>new</c> for one the scenario adds. A country of
    /// the map the roster does not list does not exist. Empty keeps every country of the map.
    /// </summary>
    public string Roster { get; set; } = "";

    /// <summary>
    /// <c>"ownership"</c>: province rows laid over the political map, a CSV path from the scenario's
    /// package (<c>history/provinces/&lt;id&gt;/ownership.csv</c>), in the format of history/provinces:
    /// <c>province;owner;controller</c> or <c>@longitude,latitude;owner</c>, owner <c>none</c> for nobody's.
    /// </summary>
    public string Ownership { get; set; } = "";

    /// <summary>
    /// <c>"country_merges"</c>: which countries of the map become which of the scenario's, a table from
    /// the scenario's package (<c>history/countries/&lt;id&gt;/01_country_merges.csv</c>, or a JSON object in
    /// the format of <c>common/country_merges</c>). A CSV row is <c>rule_type,match_key,owner,controller</c>:
    /// <c>tag_merge</c> hands a country's whole ground to another (<c>none</c> for nobody, itself to keep it),
    /// <c>state_override</c> one region by id, <c>province_override</c> one province by number or
    /// <c>@longitude,latitude</c>; a controller other than the owner holds the ground under occupation.
    /// Read by <see cref="ScenarioWorldBuilder.ReadMerges"/>.
    /// </summary>
    public string CountryMerges { get; set; } = "";

    /// <summary>
    /// <c>"flags"</c>: which of the base world's opening rules this world takes - <c>seeds_factions</c>,
    /// <c>uses_ownership_table</c>, <c>repairs_territories</c>, <c>migrates_resources</c>. Unnamed ones keep
    /// their default (<see cref="ScenarioWorld.DefaultFlags"/>).
    /// </summary>
    public Dictionary<string, bool> Flags { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <c>"history_inherits": {"states": "2024"}</c>: categories read from another folder before the
    /// scenario's own - the regions' geography of 2024, say, under a scenario's own countries.
    /// </summary>
    public Dictionary<string, string> HistoryInherits { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <c>"map_countries": "listed"</c>: only the countries of the map that the scenario's own
    /// <c>common/countries</c> or region owners name exist. "all" (the default) keeps every country of
    /// the map that the scenario does not remove.
    /// </summary>
    public string MapCountries { get; set; } = "all";

    /// <summary><c>"defines": {...}</c>: a patch over the game's defines for this scenario only.</summary>
    public string DefinesJson { get; set; } = "";

    /// <summary>
    /// <c>"listed": false</c> keeps a scenario out of the picker (a test or a skeleton); tools still
    /// find it by id.
    /// </summary>
    public bool Listed { get; set; } = true;

    /// <summary>The history folder this manifest's world reads, with the defaults applied.</summary>
    public string EffectiveHistoryFolder =>
        !string.IsNullOrWhiteSpace(HistoryFolder) ? HistoryFolder.Trim()
        : IsGenerated && !string.IsNullOrWhiteSpace(Id) && !BaseWorld ? Id
        : ScenarioHistory.BaseFolder;

    /// <summary>Built by the generator rather than read from a world file.</summary>
    public bool IsGenerated => GeneratedWorld || !string.IsNullOrWhiteSpace(HistoryFolder) ||
        !string.IsNullOrWhiteSpace(Roster) || !string.IsNullOrWhiteSpace(Ownership) || !string.IsNullOrWhiteSpace(CountryMerges);

    // ---- Manifest v2 (docs/ERAS_AND_CHARACTERS_DESIGN_RU.md, 6): the fields of the eras. They are read
    // and checked here; the eras' code (steps R2-R5) and the content layers (E3-E4) consume them.
    // A manifest that names none of them is a v1 manifest, and 2024's is one.

    /// <summary>
    /// <c>"manifest_version"</c>: 1 (the default) or 2. The v2 fields are accepted whatever the number
    /// says; the number only lets a later game refuse a manifest written for a newer format.
    /// </summary>
    public int ManifestVersion { get; set; } = 1;

    /// <summary><c>"era_set"</c>: the id of the set of eras this world's ladder is (<c>common/eras</c>), or empty for none.</summary>
    public string EraSet { get; set; } = "";

    /// <summary><c>"era"</c>: the era the world opens in, an id of <see cref="EraSet"/>; empty for none.</summary>
    public string Era { get; set; } = "";

    /// <summary>
    /// <c>"content"</c>: folders of content laid under the scenario, a string or a list, from the scenario's
    /// package (<c>"../_eras/modern_history/content/"</c>), in the order they apply. Empty for 2024.
    /// </summary>
    public List<string> Content { get; set; } = new();

    /// <summary><c>"horizon_days"</c>: how many days from the start dated content of the scenario may fire; null for no horizon.</summary>
    public int? HorizonDays { get; set; }

    /// <summary><c>"norms"</c>: the world norms the scenario opens with, each 0..1, by norm id.</summary>
    public Dictionary<string, float> Norms { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the manifest names anything of the eras: an era set, an era, content layers, norms or a horizon.</summary>
    public bool HasEraFields =>
        EraSet.Length > 0 || Era.Length > 0 || Content.Count > 0 || Norms.Count > 0 || HorizonDays.HasValue;

    public string SourceFile { get; set; } = "";

    public bool HasExplicitStartDate =>
        !string.IsNullOrWhiteSpace(StartDateRaw) || StartYear.HasValue || StartMonth.HasValue || StartDay.HasValue;

    public bool HasDeclarativeRules =>
        HasExplicitStartDate ||
        (Calendar is not null && !Calendar.IsDefault) ||
        TotalConversion || ClearBaseWars || ClearBaseDiplomacy || NeutralStart ||
        !string.IsNullOrWhiteSpace(Theme) ||
        !string.IsNullOrWhiteSpace(MusicTrack) ||
        !string.IsNullOrWhiteSpace(MusicPlaylist) ||
        FeaturedCountries.Count > 0 ||
        StartingWars.Count > 0 ||
        StartingAlliances.Count > 0 ||
        StartingTruces.Count > 0 ||
        StartingDiplomacyJson.Length > 0 ||
        DisabledFeatures.Count > 0 ||
        EraFeatures.Count > 0 ||
        ReplacePaths.Count > 0 ||
        ExcludePaths.Count > 0;

    /// <summary>
    /// Strictly resolves the scenario start date. Rejects invalid calendar dates (e.g. Feb 30,
    /// month 13, civil year 0) instead of silently rolling forward.
    /// </summary>
    public bool TryResolveStartDate(out HistoricalDate date, out string error)
    {
        date = default;
        error = "";
        if (!HasExplicitStartDate) return false;

        if (!string.IsNullOrWhiteSpace(StartDateRaw))
        {
            if (HistoricalDate.TryParse(StartDateRaw, out date)) return true;
            error = $"Invalid start_date '{StartDateRaw}'. Use 'YYYY-MM-DD' (e.g. '1914-07-28') or 'YYYY-MM-DD BCE'.";
            return false;
        }

        if (!StartYear.HasValue)
        {
            error = "start_month or start_day was specified without start_year.";
            return false;
        }

        var year = StartYear.Value;
        var month = StartMonth ?? 1;
        var day = StartDay ?? 1;
        if (!HistoricalDate.TryCreate(year, month, day, out date))
        {
            error = $"Invalid start date ({year:0000}-{month:00}-{day:00}): month must be 1..12, day must fit that month, and year must be in [-9999, 9999].";
            return false;
        }
        return true;
    }

    public string EffectiveSkin => !string.IsNullOrWhiteSpace(Skin) ? Skin : Theme;
}

/// <summary>Parses <c>scenario.json</c> (and YAML equivalents) into <see cref="ScenarioManifest"/>.</summary>
public static class ScenarioManifestLoader
{
    public static bool TryParseFile(string filePath, out ScenarioManifest manifest, out List<string> errors)
    {
        errors = new List<string>();
        manifest = null;
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            errors.Add($"Scenario manifest file not found: '{filePath}'.");
            return false;
        }
        try
        {
            var json = ScenarioStartingHistory.Expand(StructuredData.ReadJson(filePath), filePath);
            var valid = TryParseJson(json, filePath, out manifest, out errors);
            if (manifest?.WorkshopHistory is { } source)
            {
                if (!valid) { manifest = null; return false; }
                manifest.WorkshopFiles = source.Bind(manifest, filePath);
            }
            return valid;
        }
        catch (Exception ex)
        {
            manifest = null;
            errors.Add($"{Path.GetFileName(filePath)}: {ex.Message}");
            return false;
        }
    }

    public static bool TryParseJson(string json, string sourceFile, out ScenarioManifest manifest, out List<string> errors)
    {
        errors = new List<string>();
        manifest = null;
        try
        {
            using var doc = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                errors.Add("Scenario manifest root must be a JSON object.");
                return false;
            }

            var result = new ScenarioManifest
            {
                SourceFile = sourceFile ?? "",
                Id = ReadString(root, "id"),
                Name = ReadString(root, "name"),
                Description = ReadString(root, "description"),
                World = ReadString(root, "world"),
                BaseWorld = ReadBool(root, "base_world", false),
                PlayerCountry = ReadString(root, "player_country"),
                Skin = ReadString(root, "skin"),
                Theme = ReadString(root, "theme"),
                MusicTrack = ReadString(root, "music_track"),
                MusicPlaylist = ReadString(root, "music_playlist"),
                StartDateRaw = ReadString(root, "start_date") is { Length: > 0 } startDate ? startDate : ReadString(root, "start"),
                StartYear = ReadNullableInt(root, "start_year", errors),
                StartMonth = ReadNullableInt(root, "start_month", errors),
                StartDay = ReadNullableInt(root, "start_day", errors),
                TotalConversion = ReadBool(root, "total_conversion", false),
                ClearBaseWars = ReadBool(root, "clear_base_wars", false),
                ClearBaseDiplomacy = ReadBool(root, "clear_base_diplomacy", false),
                NeutralStart = ReadBool(root, "neutral_start", false),
                GeneratedWorld = ReadBool(root, "generated_world", false),
                HistoryFolder = ReadString(root, "history") is { Length: > 0 } historyName ? historyName : ReadString(root, "history_folder"),
                Roster = ReadString(root, "roster"),
                Ownership = ReadString(root, "ownership"),
                CountryMerges = ReadString(root, "country_merges"),
                Listed = ReadBool(root, "listed", true)
            };

            if (result.HistoryFolder.Length > 0 &&
                (result.HistoryFolder.Contains('/') || result.HistoryFolder.Contains('\\') || result.HistoryFolder.Contains("..")))
                errors.Add($"history_folder '{result.HistoryFolder}' must be a folder name, not a path.");
            ReadEraFields(root, result, errors);
            var mapCountries = ReadString(root, "map_countries");
            if (mapCountries.Length > 0)
            {
                if (mapCountries is "all" or "listed") result.MapCountries = mapCountries;
                else errors.Add($"map_countries must be \"all\" or \"listed\", not '{mapCountries}'.");
            }
            if (root.TryGetProperty("history_inherits", out var inheritsEl))
            {
                if (inheritsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in inheritsEl.EnumerateObject())
                        if (prop.Value.ValueKind == JsonValueKind.String && prop.Value.GetString() is { Length: > 0 } folder &&
                            !folder.Contains('/') && !folder.Contains('\\') && !folder.Contains(".."))
                            result.HistoryInherits[prop.Name] = folder;
                        else
                            errors.Add($"history_inherits.{prop.Name} must name a history folder.");
                }
                else errors.Add("history_inherits must map history categories to folders (e.g. {\"states\": \"2024\"}).");
            }
            if (root.TryGetProperty("flags", out var flagsEl))
            {
                if (flagsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in flagsEl.EnumerateObject())
                        if (!ScenarioWorld.DefaultFlags.ContainsKey(prop.Name))
                            errors.Add($"flags.{prop.Name} is not a scenario flag (known: {string.Join(", ", ScenarioWorld.DefaultFlags.Keys)}).");
                        else if (prop.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            result.Flags[prop.Name] = prop.Value.GetBoolean();
                        else
                            errors.Add($"flags.{prop.Name} must be true or false.");
                }
                else errors.Add("flags must be an object of scenario flags (e.g. {\"seeds_factions\": false}).");
            }
            if (root.TryGetProperty("defines", out var definesEl))
            {
                if (definesEl.ValueKind == JsonValueKind.Object) result.DefinesJson = definesEl.GetRawText();
                else errors.Add("defines must be an object of define names and values.");
            }

            result.ReplacePaths = ReadStringList(root, "replace_paths", errors);
            result.ExcludePaths = ReadStringList(root, "exclude_paths", errors);
            result.DisabledFeatures = ReadStringList(root, "disabled_features", errors);

            if (root.TryGetProperty("worlds", out var worldsEl))
            {
                if (worldsEl.ValueKind != JsonValueKind.Object)
                    errors.Add("worlds must be an object mapping map ids to world files (e.g. \"world_compact\": \"world.world_compact.json\").");
                else
                    foreach (var prop in worldsEl.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.Value.GetString()))
                            result.Worlds[prop.Name] = prop.Value.GetString()!;
                        else
                            errors.Add($"worlds.{prop.Name} must name a world file.");
                    }
            }

            if (root.TryGetProperty("era_features", out var eraFeatEl))
            {
                if (eraFeatEl.ValueKind != JsonValueKind.Object)
                    errors.Add("era_features must be an object mapping feature ids to 'available'|'restricted'|'unavailable' (or boolean).");
                else
                {
                    foreach (var prop in eraFeatEl.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                            result.EraFeatures[prop.Name] = prop.Value.GetString() ?? "";
                        else if (prop.Value.ValueKind == JsonValueKind.True)
                            result.EraFeatures[prop.Name] = "available";
                        else if (prop.Value.ValueKind == JsonValueKind.False)
                            result.EraFeatures[prop.Name] = "unavailable";
                        else
                            errors.Add($"era_features.{prop.Name} must be a string or boolean.");
                    }
                }
            }

            // Support both nested "calendar": { ... } and shorthand top-level "era_name" / "era_short".
            if (root.TryGetProperty("calendar", out var calEl))
            {
                if (calEl.ValueKind != JsonValueKind.Object)
                    errors.Add("calendar must be an object.");
                else
                    result.Calendar = ParseCalendar(calEl, errors);
            }
            var topEraName = ReadString(root, "era_name");
            var topEraShort = ReadString(root, "era_short");
            if (!string.IsNullOrWhiteSpace(topEraName) || !string.IsNullOrWhiteSpace(topEraShort))
            {
                result.Calendar ??= new CalendarProfile();
                if (string.IsNullOrWhiteSpace(result.Calendar.EraName) && !string.IsNullOrWhiteSpace(topEraName))
                    result.Calendar.EraName = topEraName;
                if (string.IsNullOrWhiteSpace(result.Calendar.EraShort) && !string.IsNullOrWhiteSpace(topEraShort))
                    result.Calendar.EraShort = topEraShort;
            }

            if (root.TryGetProperty("featured_countries", out var featuredEl))
                ParseFeaturedCountries(featuredEl, result.FeaturedCountries, errors);
            if (root.TryGetProperty("starting_wars", out var warsEl))
                ParseStartingWars(warsEl, result.StartingWars, errors);
            if (root.TryGetProperty("starting_alliances", out var alliancesEl))
                ParseStartingAlliances(alliancesEl, result.StartingAlliances, errors);
            if (root.TryGetProperty("starting_truces", out var trucesEl))
                ParseStartingTruces(trucesEl, result.StartingTruces, errors);
            // Subjects, guarantees and pacts are read by the history loader itself, in its own words.
            var diplomacy = new System.Text.Json.Nodes.JsonObject();
            foreach (var (key, history) in new[] { ("starting_subjects", "subjects"), ("starting_guarantees", "guarantees"), ("starting_pacts", "pacts") })
                if (root.TryGetProperty(key, out var listEl))
                {
                    if (listEl.ValueKind != JsonValueKind.Array) errors.Add($"{key} must be an array.");
                    else if (listEl.GetArrayLength() > 0) diplomacy[history] = System.Text.Json.Nodes.JsonNode.Parse(listEl.GetRawText());
                }
            if (diplomacy.Count > 0) result.StartingDiplomacyJson = diplomacy.ToJsonString();

            result.WorkshopHistory = ScenarioHistorySource.Parse(root, result);
            manifest = result;
            return !string.IsNullOrWhiteSpace(result.Id) && errors.Count == 0;
        }
        catch (Exception ex)
        {
            errors.Add($"Malformed JSON/YAML: {ex.Message}");
            return false;
        }
    }

    public static CalendarProfile ParseCalendar(JsonElement el, List<string> errors)
    {
        var profile = new CalendarProfile
        {
            CalendarId = ReadString(el, "id"),
            EraName = ReadString(el, "era_name"),
            EraShort = ReadString(el, "era_short"),
            YearOffset = ReadNullableInt(el, "year_offset", errors) ?? 0,
            DateFormat = ReadString(el, "format"),
            YearFormat = ReadString(el, "year_format"),
            ShowEraInDate = ReadBool(el, "show_era_in_date", true)
        };
        if (el.TryGetProperty("month_names", out var monthsEl))
        {
            if (monthsEl.ValueKind != JsonValueKind.Array)
                errors?.Add("calendar.month_names must be an array of 12 strings.");
            else
            {
                var list = new List<string>();
                foreach (var m in monthsEl.EnumerateArray())
                    list.Add(m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "");
                profile.MonthNames = list.ToArray();
            }
        }
        foreach (var issue in profile.Validate())
            errors?.Add(issue);
        return profile;
    }

    private static void ParseFeaturedCountries(JsonElement el, List<FeaturedCountrySpec> target, List<string> errors)
    {
        if (el.ValueKind != JsonValueKind.Array)
        {
            errors.Add("featured_countries must be an array of tags or {tag, hook, difficulty} objects.");
            return;
        }
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var tag = item.GetString()?.Trim() ?? "";
                if (tag.Length > 0) target.Add(new FeaturedCountrySpec { Tag = tag });
            }
            else if (item.ValueKind == JsonValueKind.Object)
            {
                var tag = ReadString(item, "tag");
                if (string.IsNullOrWhiteSpace(tag))
                    errors.Add("featured_countries entry is missing a 'tag' string.");
                else
                    target.Add(new FeaturedCountrySpec
                    {
                        Tag = tag,
                        Hook = ReadString(item, "hook"),
                        Difficulty = ReadString(item, "difficulty")
                    });
            }
            else
                errors.Add("featured_countries entries must be strings or objects.");
        }
    }

    private static void ParseStartingWars(JsonElement el, List<StartingWarSpec> target, List<string> errors)
    {
        if (el.ValueKind != JsonValueKind.Array)
        {
            errors.Add("starting_wars must be an array of {attacker, defender, name?, justification?} objects.");
            return;
        }
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) { errors.Add("starting_wars entry must be an object."); continue; }
            var attacker = ReadString(item, "attacker");
            var defender = ReadString(item, "defender");
            if (string.IsNullOrWhiteSpace(attacker) || string.IsNullOrWhiteSpace(defender))
            {
                errors.Add("starting_wars entry requires both 'attacker' and 'defender' country tags.");
                continue;
            }
            target.Add(new StartingWarSpec
            {
                Name = ReadString(item, "name"),
                Attacker = attacker,
                Defender = defender,
                Justification = string.IsNullOrWhiteSpace(ReadString(item, "justification")) ? "scenario" : ReadString(item, "justification"),
                Limited = ReadBool(item, "limited", false)
            });
        }
    }

    private static void ParseStartingAlliances(JsonElement el, List<StartingAllianceSpec> target, List<string> errors)
    {
        if (el.ValueKind != JsonValueKind.Array)
        {
            errors.Add("starting_alliances must be an array of {name?, members: [...]} objects.");
            return;
        }
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) { errors.Add("starting_alliances entry must be an object."); continue; }
            var members = ReadStringList(item, "members", errors);
            if (members.Count < 2)
            {
                errors.Add("starting_alliances entry requires at least 2 member tags.");
                continue;
            }
            var charter = ReadString(item, "charter");
            target.Add(new StartingAllianceSpec
            {
                Name = ReadString(item, "name"),
                Charter = string.IsNullOrWhiteSpace(charter) ? "collective_defence" : charter,
                Members = members
            });
        }
    }

    private static void ParseStartingTruces(JsonElement el, List<StartingTruceSpec> target, List<string> errors)
    {
        if (el.ValueKind != JsonValueKind.Array)
        {
            errors.Add("starting_truces must be an array of {between: [tagA, tagB], days} objects.");
            return;
        }
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) { errors.Add("starting_truces entry must be an object."); continue; }
            var between = ReadStringList(item, "between", errors);
            if (between.Count != 2)
            {
                errors.Add("starting_truces entry requires 'between' with exactly 2 country tags.");
                continue;
            }
            var days = ReadNullableInt(item, "days", errors) ?? 365;
            target.Add(new StartingTruceSpec { Between = between, Days = days });
        }
    }

    /// <summary>The v2 fields: era set and era, content layers, norms and the horizon.</summary>
    private static void ReadEraFields(JsonElement root, ScenarioManifest result, List<string> errors)
    {
        result.ManifestVersion = ReadNullableInt(root, "manifest_version", errors) ?? 1;
        if (result.ManifestVersion is < 1 or > 2)
            errors.Add($"manifest_version {result.ManifestVersion} is not known to this game (1 or 2).");
        result.EraSet = ReadString(root, "era_set");
        result.Era = ReadString(root, "era");
        if (result.Era.Length > 0 && result.EraSet.Length == 0)
            errors.Add($"era '{result.Era}' needs an era_set to be an era of.");
        foreach (var (key, value) in new[] { ("era_set", result.EraSet), ("era", result.Era) })
            if (value.Length > 0 && !IsId(value)) errors.Add($"{key} '{value}' must be an id (letters, digits and underscores).");

        if (root.TryGetProperty("content", out var contentEl) && contentEl.ValueKind != JsonValueKind.Null)
        {
            if (contentEl.ValueKind == JsonValueKind.String)
            {
                if (contentEl.GetString()?.Trim() is { Length: > 0 } one) result.Content.Add(one);
            }
            else if (contentEl.ValueKind == JsonValueKind.Array) result.Content = ReadStringList(root, "content", errors);
            else errors.Add("content must be a folder or a list of folders.");
            foreach (var folder in result.Content)
                if (Path.IsPathRooted(folder) || folder.Replace("\\", "/").Split('/').Count(part => part == "..") > 1)
                    errors.Add($"content '{folder}' must be a relative folder of the package (one '../' at most).");
        }

        var horizon = ReadNullableInt(root, "horizon_days", errors);
        if (horizon is <= 0) errors.Add($"horizon_days {horizon} must be positive.");
        else result.HorizonDays = horizon;

        if (root.TryGetProperty("norms", out var normsEl) && normsEl.ValueKind != JsonValueKind.Null)
        {
            if (normsEl.ValueKind != JsonValueKind.Object) errors.Add("norms must be an object of norm ids to numbers from 0 to 1.");
            else
                foreach (var prop in normsEl.EnumerateObject())
                    if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetSingle(out var number) && number is >= 0f and <= 1f)
                        result.Norms[prop.Name] = number;
                    else
                        errors.Add($"norms.{prop.Name} must be a number from 0 to 1.");
        }
    }

    private static bool IsId(string value) =>
        value.Length > 0 && value.All(c => c is '_' or (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9'));

    private static string ReadString(JsonElement el, string key) =>
        el.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String ? (prop.GetString()?.Trim() ?? "") : "";

    private static bool ReadBool(JsonElement el, string key, bool fallback) =>
        el.TryGetProperty(key, out var prop) && prop.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? prop.GetBoolean()
            : fallback;

    private static int? ReadNullableInt(JsonElement el, string key, List<string> errors)
    {
        if (!el.TryGetProperty(key, out var prop) || prop.ValueKind == JsonValueKind.Null) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val)) return val;
        errors?.Add($"Field '{key}' must be an integer.");
        return null;
    }

    private static List<string> ReadStringList(JsonElement el, string key, List<string> errors)
    {
        var list = new List<string>();
        if (!el.TryGetProperty(key, out var prop) || prop.ValueKind == JsonValueKind.Null) return list;
        if (prop.ValueKind != JsonValueKind.Array)
        {
            errors?.Add($"Field '{key}' must be an array of strings.");
            return list;
        }
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var text = item.GetString()?.Trim() ?? "";
                if (text.Length > 0) list.Add(text);
            }
            else
                errors?.Add($"Field '{key}' contains a non-string entry.");
        }
        return list;
    }
}
