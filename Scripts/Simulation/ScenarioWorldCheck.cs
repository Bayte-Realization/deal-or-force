using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Whether a scenario's world holds together: what <c>SimBench --scenario &lt;id&gt;</c> and
/// <c>FormableTests --scenario-only &lt;id&gt;</c> check before a scenario is called playable.
///
///   - every land province has an owner the world has, or is nobody's ("none");
///   - every country with ground has a form of government, an ideology and a capital;
///   - nothing the scenario writes names a country the world does not have;
///   - on the first morning each country's economy is the figure its history wrote, within 1 %;
///   - nobody governs who was born less than 16 years before the start, and no person of 2024's
///     history governs a world that does not read 2024's countries (a leak of 2024's people);
///   - and then the world runs: days without a fault and without a figure turning to NaN.
///
/// A check reads only the scenario's own files. A category it inherits from another world (the
/// regions of 2024, say) is that world's data, and its mentions of countries this world does not
/// have are passed over by the readers, as a mod's are.
/// </summary>
public static class ScenarioWorldCheck
{
    /// <summary>What a check found: failures make the scenario unplayable; notes are counted.</summary>
    public sealed class Report
    {
        public readonly List<string> Failures = new();
        public readonly List<string> Notes = new();
        public bool Passed => Failures.Count == 0;
    }

    /// <summary>The fields of history files that name a country, by category.</summary>
    private static readonly HashSet<string> TagFields = new(StringComparer.Ordinal)
    {
        "members", "between", "by", "to", "sponsor", "client", "war", "overlord", "subject", "attacker", "defender",
        "parent", "patrons", "lessor", "lessee", "holder", "tag"
    };

    /// <summary>Attach the world map the way the game and the bench do; false (with the reason) when it cannot be built.</summary>
    public static bool AttachMap(Campaign campaign, out string message)
    {
        MapRasterCatalog.ResetCatalog();
        HydrologyCatalog.ResetCatalog();
        if (!MapRasterCatalog.TryBuildProvinceTopology(WorldMapSource.States, WorldMapSource.Control,
                WorldMapSource.Width, WorldMapSource.Height, out var topology, out message))
            return false;
        if (MapRasterCatalog.TryLoadHydrology(WorldMapSource.Width, WorldMapSource.Height, out var hydrology, out _))
            topology.AttachHydrology(hydrology);
        campaign.AttachProvinceTopology(topology);
        return true;
    }

    /// <summary>The first-morning checks, on a world whose map is attached.</summary>
    public static Report DayZero(Campaign campaign, ScenarioWorld world)
    {
        var report = new Report();
        if (campaign is null) { report.Failures.Add("no campaign"); return report; }
        Ground(campaign, report);
        Countries(campaign, report);
        if (world is not null)
        {
            Tags(campaign, world, report);
            Economy(campaign, report);
            People(campaign, world, report);
        }
        return report;
    }

    /// <summary>The youngest a ruler may be on the first morning, in years.</summary>
    public const int YoungestRulerYears = 16;

    /// <summary>
    /// Who governs on the first morning: nobody born less than <see cref="YoungestRulerYears"/> before the
    /// start, and, in a world that does not read 2024's countries, nobody 2024's history names - unless the
    /// world's own history names them too (Elizabeth II reigned in 1986 as well).
    /// </summary>
    private static void People(Campaign campaign, ScenarioWorld world, Report report)
    {
        var startYear = campaign.Defines.StartYear;
        var reads2024 = string.Equals(world.HistoryFolder, ScenarioHistory.BaseFolder, StringComparison.OrdinalIgnoreCase) ||
                        (world.Inherits.TryGetValue("countries", out var inherited) &&
                         string.Equals(inherited, ScenarioHistory.BaseFolder, StringComparison.OrdinalIgnoreCase));
        var leaks = reads2024 ? new HashSet<string>(StringComparer.Ordinal) : RulerNames(GameDataLoader.DataFiles("history", "countries", ScenarioHistory.BaseFolder));
        if (leaks.Count > 0) leaks.ExceptWith(RulerNames(ScenarioHistory.OwnFiles("countries")));
        var checkedCount = 0;
        foreach (var nation in campaign.Nations)
        {
            if (nation.Movement is not null || !campaign.HasOwnedLand(nation)) continue;
            var state = Rulers.HeadOfState(campaign, nation);
            Person(nation, state, "head of state");
            if (Rulers.HasDualExecutive(nation)) Person(nation, Rulers.HeadOfGovernment(campaign, nation), "head of government");
        }
        report.Notes.Add($"{checkedCount} ruler(s) checked: none younger than {YoungestRulerYears}{(reads2024 ? "" : ", none of 2024's")}");

        void Person(Nation nation, LeaderProfile person, string office)
        {
            if (string.IsNullOrEmpty(person.Name)) return;
            checkedCount++;
            if (person.BirthYear > startYear - YoungestRulerYears)
                report.Failures.Add($"{nation.Tag}'s {office} {person.Name} was born in {person.BirthYear}, less than {YoungestRulerYears} years before {startYear}");
            if (leaks.Contains(person.Name))
                report.Failures.Add($"{nation.Tag}'s {office} {person.Name} is a person of 2024's history");
        }
    }

    /// <summary>Everyone the rulers files among these name as a head of state or of government.</summary>
    private static HashSet<string> RulerNames(IEnumerable<string> files)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (!Path.GetFileName(file).Contains("rulers", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var document = StructuredData.ReadDocument(file);
                if (document.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var country in document.RootElement.EnumerateObject())
                    foreach (var key in new[] { "head_of_state", "head_of_government" })
                        if (country.Value.ValueKind == JsonValueKind.Object && country.Value.TryGetProperty(key, out var name) &&
                            name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } person)
                            names.Add(person);
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException) { }
        }
        return names;
    }

    private static void Ground(Campaign campaign, Report report)
    {
        var present = new HashSet<int>(campaign.Nations.Select(nation => nation.MapIndex));
        var map = campaign.ProvinceMap;
        if (map is null)
        {
            report.Notes.Add("the map is not attached: provinces are not checked");
        }
        else
        {
            int land = 0, nobody = 0, stray = 0;
            for (var province = 1; province <= map.ProvinceCount; province++)
            {
                if (map.IsWater(province)) continue;
                land++;
                var owner = map.ProvinceToNation[province];
                if (owner == 0) nobody++;
                else if (!present.Contains(owner))
                {
                    if (stray++ < 5) report.Failures.Add($"province {province} is owned by map index {owner}, which is no country of this world");
                }
            }
            if (stray > 5) report.Failures.Add($"... {stray} provinces in all are owned by no country of this world");
            report.Notes.Add($"{land.ToString("N0", CultureInfo.InvariantCulture)} land provinces, {nobody.ToString("N0", CultureInfo.InvariantCulture)} of them nobody's");
        }
        foreach (var state in campaign.States)
            if (state.NationMapIndex != 0 && !present.Contains(state.NationMapIndex))
                report.Failures.Add($"region {state.Id} is owned by map index {state.NationMapIndex}, which is no country of this world");
    }

    private static void Countries(Campaign campaign, Report report)
    {
        foreach (var nation in campaign.Nations)
        {
            if (nation.Movement is not null || !campaign.HasOwnedLand(nation)) continue;
            if (!GovernmentCatalog.Knows(nation.Government)) report.Failures.Add($"{nation.Tag} has no form of government ('{nation.Government}')");
            if (!IdeologyCatalog.Knows(nation.Ideology)) report.Failures.Add($"{nation.Tag} has no ideology ('{nation.Ideology}')");
            if (string.IsNullOrWhiteSpace(nation.CapitalName) || (nation.CapitalLatitude == 0f && nation.CapitalLongitude == 0f))
                report.Failures.Add($"{nation.Tag} has no capital");
        }
    }

    /// <summary>Every country the scenario's own files name, and where.</summary>
    public static List<(string Tag, string Where)> NamedTags(Campaign campaign, ScenarioWorld world) =>
        ReadTags(world, null);

    // Rulers may be written for both offices even when a faction is not founded.
    // A row that also sets country data still needs an actual country.
    private static bool RulerOnly(JsonElement row) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty("head_of_state", out _) &&
        row.EnumerateObject().All(RulerField);

    private static bool RulerField(JsonProperty field) => field.Name switch
    {
        "head_of_state" or "head_of_government" => field.Value.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(field.Value.GetString()),
        "state_age" or "gov_age" => field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out _),
        "state_trait" or "gov_trait" => field.Value.ValueKind == JsonValueKind.String,
        _ => false
    };

    private static List<(string Tag, string Where)> ReadTags(ScenarioWorld world, HashSet<string> dormant)
    {
        var named = new List<(string, string)>();
        void Add(string tag, string where)
        {
            if (!string.IsNullOrWhiteSpace(tag)) named.Add((tag.Trim(), where));
        }
        var manifest = world.Manifest;
        if (manifest is not null)
        {
            Add(manifest.PlayerCountry, "scenario.json player_country");
            foreach (var war in manifest.StartingWars) { Add(war.Attacker, "starting_wars"); Add(war.Defender, "starting_wars"); }
            foreach (var bloc in manifest.StartingAlliances) foreach (var member in bloc.Members) Add(member, "starting_alliances");
            foreach (var truce in manifest.StartingTruces) foreach (var member in truce.Between) Add(member, "starting_truces");
            foreach (var featured in manifest.FeaturedCountries) Add(featured.Tag, "featured_countries");
        }
        foreach (var category in new[] { "countries", "units", "diplomacy", "conflicts", "factions", "deterrence" })
            foreach (var file in ScenarioHistory.OwnFiles(category))
            {
                var where = $"history/{category}/{Path.GetFileName(file)}";
                try
                {
                    using var document = StructuredData.ReadDocument(file);
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    if (category is "countries" or "units")
                        foreach (var entry in root.EnumerateObject())
                        {
                            if (entry.Name == "fleets") continue;
                            if (category == "countries" && dormant?.Contains(entry.Name) == true && RulerOnly(entry.Value)) continue;
                            Add(entry.Name, where);
                        }
                    if (root.TryGetProperty("fleets", out var fleets) && fleets.ValueKind == JsonValueKind.Object)
                        foreach (var entry in fleets.EnumerateObject()) Add(entry.Name, where);
                    if (category == "deterrence")
                    {
                        var rows = root.TryGetProperty("holders", out var holders) && holders.ValueKind == JsonValueKind.Object ? holders : root;
                        foreach (var entry in rows.EnumerateObject()) Add(entry.Name, where);
                    }
                    Walk(root, null, where, Add, category == "factions" ? dormant : null);
                }
                catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException)
                {
                    named.Add(("", $"{where}: unreadable ({exception.Message})"));
                }
            }
        return named;
    }

    // Factions.Found reads these relationships only after founding the factions.
    // Keep the exception on direct fields of top-level rows in history/factions.
    // Sponsors, parents, nested objects and unrelated history still need live countries.
    private static bool AllowsDormant(string section, JsonProperty field) => (section, field.Name) switch
    {
        (null, "factions" or "tensions" or "sponsorships") => field.Value.ValueKind == JsonValueKind.Array,
        ("factions", "tag") or ("sponsorships", "client") => field.Value.ValueKind == JsonValueKind.String,
        ("tensions", "between") or ("sponsorships", "war") => CountryPair(field.Value),
        _ => false
    };

    private static bool CountryPair(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 2 &&
        value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString())) &&
        !string.Equals(value[0].GetString(), value[1].GetString(), StringComparison.OrdinalIgnoreCase);

    private static void Walk(JsonElement element, string key, string where, Action<string, string> add,
        HashSet<string> dormant = null)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var scope = dormant is not null && AllowsDormant(key, property) ? dormant : null;
                    Walk(property.Value, property.Name, where, add, scope);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    Walk(item, key, where, add, item.ValueKind == JsonValueKind.Array ? null : dormant);
                break;
            case JsonValueKind.String when key is not null && (TagFields.Contains(key) || key == "pacts"):
                if (dormant?.Contains(element.GetString()) != true)
                    add(element.GetString(), where + $" ({key})");
                break;
        }
    }

    private static (HashSet<string> Dormant, HashSet<string> Later) FactionTags(Campaign campaign)
    {
        // A future founding date only counts when this campaign can found factions.
        var enabled = ScenarioWorld.Flag(campaign, ScenarioWorld.SeedsFactions) && campaign.FeatureEnabled("de_facto_factions");
        var tags = Factions.All.Where(f => !enabled || f.Date.Length > 0)
            .Select(f => f.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return enabled ? (null, tags) : (tags, null);
    }

    private static void Tags(Campaign campaign, ScenarioWorld world, Report report)
    {
        var missing = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var (dormant, later) = FactionTags(campaign);
        foreach (var (tag, where) in ReadTags(world, dormant))
        {
            if (tag.Length == 0) { report.Failures.Add(where); continue; }
            if (string.Equals(tag, CountryMerges.Nobody, StringComparison.OrdinalIgnoreCase)) continue;
            if (campaign.NationByTag(tag) is null && later?.Contains(tag) != true) missing.TryAdd(tag, where);
        }
        foreach (var (tag, where) in missing) report.Failures.Add($"{where} names {tag}, which this world does not have");
        // The roster's merges and the scenario's province rows were checked as the world was built.
        foreach (var error in ScenarioCatalog.LastWorldErrors) report.Failures.Add("built with an error: " + error);
    }

    /// <summary>Each country's GDP on the first morning against the figure the scenario's own history wrote.</summary>
    private static void Economy(Campaign campaign, Report report)
    {
        var authored = AuthoredGdp();
        var checkedCount = 0;
        foreach (var (tag, gdp) in authored)
        {
            if (campaign.NationByTag(tag) is not { } nation) continue;
            checkedCount++;
            if (MathF.Abs(nation.Gdp - gdp) > gdp * 0.01f)
                report.Failures.Add($"{tag} opens with a GDP of {nation.Gdp:G7} against the {gdp:G7} its history writes");
        }
        report.Notes.Add($"{checkedCount} authored GDP figure(s) match within 1%");
    }

    /// <summary>The GDP figures the active world's own history/countries writes, the later file winning.</summary>
    public static Dictionary<string, float> AuthoredGdp()
    {
        var authored = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in ScenarioHistory.OwnFiles("countries"))
            try
            {
                using var document = StructuredData.ReadDocument(file);
                if (document.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var entry in document.RootElement.EnumerateObject())
                    if (entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("gdp", out var gdp) &&
                        gdp.ValueKind == JsonValueKind.Number && gdp.TryGetSingle(out var figure))
                        authored[entry.Name] = figure;
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException) { }
        return authored;
    }

    /// <summary>Run a world for some days; null when it ran, else what stopped it.</summary>
    public static string Run(Campaign campaign, int days)
    {
        campaign.IsPaused = false;
        var first = campaign.ElapsedDays;
        for (var day = 1; day <= days; day++)
        {
            campaign.TickDay();
            if (!string.IsNullOrEmpty(campaign.SimulationFault)) return $"day {day}: {campaign.SimulationFault}";
            if (campaign.ElapsedDays != first + day) return $"day {day}: the clock stands at {campaign.ElapsedDays - first}";
            if (day % 30 == 0 && NumericIntegrity.FirstLiveIssue(campaign) is { } issue) return $"day {day}: {issue}";
        }
        return NumericIntegrity.FirstLiveIssue(campaign) is { } last ? $"day {days}: {last}" : null;
    }
}
