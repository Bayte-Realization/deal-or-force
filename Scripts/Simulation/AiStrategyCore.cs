using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public sealed record AiStrategyDefinition(
    string Id,
    float SpearheadShare,
    float AdvanceShareAttacker,
    float AdvanceShareDefender,
    float DefendShare,
    ArmyStance OffensiveStance,
    ArmyStance DefensiveStance,
    float ExecutePlanningThreshold)
{
    /// <summary>
    /// How readily this country starts a war it has already decided it wants, as a multiple.
    /// One is the ordinary case; a cautious state at 0.6 needs a better hand before it moves
    /// and a reckless one at 1.5 needs less. It multiplies the same die roll the war decision
    /// has always used, so it changes how often a country acts, never whether it is allowed to:
    /// the cause, the readiness, the reach and the ultimatum all still have to be there.
    /// </summary>
    public float Aggression { get; init; } = 1f;

    /// <summary>
    /// How readily this country looks for friends, as a multiple on the opinion it wants
    /// before it offers trade, a pact or an alliance. Above one it waits longer; below one it
    /// reaches out sooner. A trading state and a hermit with the same neighbours and the same
    /// opinions should not behave alike, and with this they do not.
    /// </summary>
    public float Sociability { get; init; } = 1f;

    /// <summary>
    /// How much this country wants presence abroad (foreign sway's programmes, II.5 of
    /// docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md), as a multiple on what every candidate country is
    /// worth to it. 0 never starts a programme; 1 is the ordinary case.
    /// </summary>
    public float SwayAppetite { get; init; } = 1f;

    /// <summary>How closely it watches other powers' presence at home (read by the countermeasures of step 13); 1 is the ordinary case.</summary>
    public float SwayVigilance { get; init; } = 1f;

    /// <summary>Its taste for each kind of programme by id (<c>sway_programmes</c>), a multiple on the kind's score; a kind it does not name is 1.</summary>
    public IReadOnlyDictionary<string, float> SwayProgrammes { get; init; }

    /// <summary>Its taste for one kind of programme, 1 when the profile does not name it.</summary>
    public float SwayPreference(string programmeId) =>
        SwayProgrammes is not null && programmeId is not null && SwayProgrammes.TryGetValue(programmeId, out var liking) ? liking : 1f;
}

/// <summary>Moddable operational doctrine profiles used by the same order commands as players.</summary>
public static class AiStrategyCatalog
{
    private static readonly Dictionary<string, AiStrategyDefinition> Defaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["default"] = new("default", 0.12f, 0.58f, 0.34f, 0.26f,
            ArmyStance.Balanced, ArmyStance.Cautious, 0.16f),
        ["major_offensive"] = new("major_offensive", 0.20f, 0.72f, 0.46f, 0.18f,
            ArmyStance.Aggressive, ArmyStance.Balanced, 0.22f),
        ["defensive"] = new("defensive", 0.06f, 0.38f, 0.22f, 0.44f,
            ArmyStance.Balanced, ArmyStance.Cautious, 0.20f),
        ["minor_power"] = new("minor_power", 0.10f, 0.52f, 0.28f, 0.30f,
            ArmyStance.Balanced, ArmyStance.Cautious, 0.18f)
    };

    private static readonly Dictionary<string, AiStrategyDefinition> Definitions = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> CountryProfiles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every doctrine the catalogue holds, by id - for a bench, a test or a console.</summary>
    public static IReadOnlyDictionary<string, AiStrategyDefinition> Profiles => Definitions;

    /// <summary>The doctrine assigned to a country tag in data, or null when nothing assigned one.</summary>
    public static string ProfileOf(string tag) =>
        tag is not null && CountryProfiles.TryGetValue(tag, out var id) ? id : null;

    static AiStrategyCatalog() => ResetCatalog();

    public static void ResetCatalog()
    {
        Definitions.Clear();
        foreach (var entry in Defaults) Definitions[entry.Key] = entry.Value;
        CountryProfiles.Clear();
        foreach (var file in GameDataLoader.DataFiles("common", "ai_strategy"))
        {
            try { Load(StructuredData.ReadJson(file), null); }
            catch { /* One unreadable file costs that file, not the whole category. */ }
        }
    }

    public static void Load(string json, List<string> errors)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        if (document.RootElement.TryGetProperty("profiles", out var profiles) && profiles.ValueKind == JsonValueKind.Object)
        foreach (var entry in profiles.EnumerateObject())
        {
            var value = entry.Value;
            var baseline = Definitions.GetValueOrDefault(entry.Name) ?? Definitions["default"] with { Id = entry.Name };
            // ValueKind first: TryGetSingle throws on a string rather than answering false, so
            // a mod that writes a number as text used to take the whole catalogue down with it.
            float Number(string key, float fallback) => value.TryGetProperty(key, out var element) &&
                element.ValueKind == JsonValueKind.Number && element.TryGetSingle(out var number)
                ? number : fallback;
            ArmyStance Stance(string key, ArmyStance fallback) => value.TryGetProperty(key, out var element) &&
                element.ValueKind == JsonValueKind.String && Enum.TryParse<ArmyStance>(element.GetString(), true, out var stance)
                ? stance : fallback;
            var profile = baseline with
            {
                SpearheadShare = M.Clamp01(Number("spearhead_share", baseline.SpearheadShare)),
                AdvanceShareAttacker = M.Clamp01(Number("advance_share_attacker", baseline.AdvanceShareAttacker)),
                AdvanceShareDefender = M.Clamp01(Number("advance_share_defender", baseline.AdvanceShareDefender)),
                DefendShare = M.Clamp01(Number("defend_share", baseline.DefendShare)),
                OffensiveStance = Stance("offensive_stance", baseline.OffensiveStance),
                DefensiveStance = Stance("defensive_stance", baseline.DefensiveStance),
                ExecutePlanningThreshold = M.Clamp01(Number("execute_planning_threshold", baseline.ExecutePlanningThreshold)),
                // A country's character, read from the same file as its doctrine. Clamped to a
                // range rather than to 0..1: the point of an aggressive profile is to be above
                // one, and of a cautious one to be below it.
                Aggression = M.Clamp(Number("aggression", baseline.Aggression), 0.25f, 2.5f),
                Sociability = M.Clamp(Number("sociability", baseline.Sociability), 0.25f, 2.5f),
                // Its character abroad (foreign sway's programmes): 0 to 3, 1 the ordinary case.
                SwayAppetite = M.Clamp(Number("sway_appetite", baseline.SwayAppetite), 0f, 3f),
                SwayVigilance = M.Clamp(Number("sway_vigilance", baseline.SwayVigilance), 0f, 3f),
                SwayProgrammes = Likings(value, baseline.SwayProgrammes, entry.Name, errors)
            };
            if (profile.SpearheadShare > profile.AdvanceShareAttacker || profile.AdvanceShareAttacker + profile.DefendShare > 1.05f)
            {
                errors?.Add($"AI profile '{entry.Name}' has overlapping force shares.");
                continue;
            }
            Definitions[entry.Name] = profile;
        }
        if (document.RootElement.TryGetProperty("country_profiles", out var countries) && countries.ValueKind == JsonValueKind.Object)
            foreach (var entry in countries.EnumerateObject())
                if (entry.Value.ValueKind == JsonValueKind.String && Definitions.ContainsKey(entry.Value.GetString() ?? ""))
                    CountryProfiles[entry.Name] = entry.Value.GetString()!;
                else errors?.Add($"Country '{entry.Name}' references an unknown AI profile '{entry.Value.GetString()}'.");
    }

    /// <summary><c>sway_programmes</c>: kind id -> a multiple from 0 to 3; what the profile does not name stays as the baseline had it.</summary>
    private static IReadOnlyDictionary<string, float> Likings(JsonElement value, IReadOnlyDictionary<string, float> baseline,
        string profile, List<string> errors)
    {
        if (!value.TryGetProperty("sway_programmes", out var element)) return baseline;
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors?.Add($"AI profile '{profile}': sway_programmes is an object of programme -> multiple.");
            return baseline;
        }
        var likings = baseline is null
            ? new Dictionary<string, float>(StringComparer.Ordinal)
            : new Dictionary<string, float>(baseline, StringComparer.Ordinal);
        foreach (var kind in element.EnumerateObject())
        {
            if (kind.Value.ValueKind == JsonValueKind.Number && kind.Value.TryGetSingle(out var liking) && float.IsFinite(liking))
                likings[kind.Name] = M.Clamp(liking, 0f, 3f);
            else errors?.Add($"AI profile '{profile}': sway_programmes.{kind.Name} is a number.");
        }
        return likings;
    }

    /// <summary>
    /// What one country's army amounts to: how many formations, and their organisation and
    /// supply - totalled while the table is built, averaged when it is read.
    /// </summary>
    internal readonly record struct Posture(int Formations, float Organisation, float Supply);

    /// <summary>
    /// Every country's army, counted once per simulation step.
    ///
    /// Kept per campaign inside <see cref="CampaignCaches"/> so multiple worlds ticking side by
    /// side never overwrite each other's hourly posture snapshot.
    /// </summary>
    private static Posture PostureOf(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null) return default;
        var cache = campaign.Caches.AiStrategyPosture;
        Posture summed;
        var hour = campaign.ElapsedHours;
        // The hour's table is published by the write of Hour, last; a reader that sees the hour
        // reads a finished table without the gate, and one that does not waits for the builder.
        if (System.Threading.Volatile.Read(ref cache.Hour) == hour)
        {
            var table = cache.Postures;
            summed = (uint)nation.Id < (uint)table.Length ? table[nation.Id] : default;
            return summed.Formations == 0
                ? summed
                : new Posture(summed.Formations, summed.Organisation / summed.Formations, summed.Supply / summed.Formations);
        }
        lock (cache.Gate)
        {
            if (cache.Hour != hour)
            {
                Array.Clear(cache.Postures);
                foreach (var army in campaign.Armies)
                {
                    var id = army.NationId;
                    // A formation of no country is counted for nobody; nobody asks after it.
                    if (id < 0) continue;
                    if (id >= cache.Postures.Length)
                        Array.Resize(ref cache.Postures, Math.Max(id + 1, Math.Max(campaign.Nations.Count, cache.Postures.Length * 2)));
                    ref var running = ref cache.Postures[id];
                    running = new Posture(running.Formations + 1,
                        running.Organisation + army.Organisation, running.Supply + army.SupplyLevel);
                }
                System.Threading.Volatile.Write(ref cache.Hour, hour);
            }
            // Totals go in, averages come out - dividing here rather than in a second pass over
            // the table, so the day's work is one walk of the order of battle and nothing else.
            summed = (uint)nation.Id < (uint)cache.Postures.Length ? cache.Postures[nation.Id] : default;
        }

        return summed.Formations == 0
            ? summed
            : new Posture(summed.Formations,
                summed.Organisation / summed.Formations, summed.Supply / summed.Formations);
    }

    /// <summary>
    /// Which way this country intends to fight.
    ///
    /// Asked for every formation of every country in every live war, every day - which is
    /// tens of thousands of times a day in a busy world. It used to answer by filtering the
    /// whole world's order of battle into a fresh array and averaging it twice, with a
    /// closure and two delegates for each: three quarters of everything the war pass
    /// allocated, and by a distance the largest single source of garbage in the game.
    ///
    /// The answer changes with the army's hourly supply/recovery, so it is worked out once per step for
    /// everybody at once and read back here.
    /// </summary>
    public static AiStrategyDefinition Resolve(Campaign campaign, StrategicWar war, Nation nation)
    {
        var posture = PostureOf(campaign, nation);
        if (war is not null && (nation.WarSupport < 0.45f || posture.Organisation < 0.46f || posture.Supply < 0.48f))
            return Definitions["defensive"];
        if (CountryProfiles.TryGetValue(nation.Tag, out var explicitProfile)) return Definitions[explicitProfile];
        if (nation.Gdp >= 500f || posture.Formations >= 8) return Definitions["major_offensive"];
        return posture.Formations <= 2 ? Definitions["minor_power"] : Definitions["default"];
    }

    /// <summary>
    /// Which doctrine this country follows, without needing a war to ask about.
    ///
    /// Everything that reads a country's character - how readily it attacks, how readily it
    /// makes friends - goes through here rather than through a second table, so a profile
    /// assigned in data governs the whole of that country's behaviour at once, and a mod that
    /// moves one country's profile moves all of it.
    /// </summary>
    public static AiStrategyDefinition Of(Campaign campaign, Nation nation) =>
        nation is null ? Definitions["default"] : Resolve(campaign, null, nation);
}
