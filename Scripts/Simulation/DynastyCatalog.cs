using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Which house sits on which crown, and therefore which crowns are cousins.
///
/// The game has governments but never had rulers: a monarchy is a string in
/// <see cref="Nation.Government"/>, and nothing died, inherited or married. Dynasties are
/// the one piece of the old story that still does work in a world without rulers - as a
/// claim. When a monarchy of the same house falls into civil war or below the stability
/// floor, a cousin crown acquires the oldest reason for a war there is (Statecraft's
/// "dynastic_claim"), and the peace that ends it restores a personal union rather than
/// annexing (AiPeaceOutcomes). In 2024 no shared house is in crisis, so the whole axis
/// sleeps; a mod for an older age wakes it with rows.
///
/// Data only: tags to houses. Which house wears which crown is history - 2024's houses are
/// `history/dynasties/2024`, a scenario with a history of its own writes its own in
/// `history/dynasties/&lt;folder&gt;` (or inherits 2024's), and mods lay `common/dynasties` over
/// either. Nothing here is state, nothing is saved, nothing moves a fingerprint.
/// </summary>
public static class DynastyCatalog
{
    private static Dictionary<string, string> _dynastyOfTag;
    /// <summary>The history the houses were read for (<see cref="ScenarioHistory.Key"/>).</summary>
    private static string _key;

    /// <summary>Tag to house, from the world's history and mods' `common/dynasties`. Empty means an age without houses.</summary>
    public static IReadOnlyDictionary<string, string> DynastyOfTag { get { Ensure(); return _dynastyOfTag; } }

    public static void ResetCatalog() => _dynastyOfTag = null;

    private static void Ensure()
    {
        if (_dynastyOfTag is not null && (ReferenceEquals(_key, ScenarioHistory.Key) || _key == ScenarioHistory.Key)) return;
        _key = ScenarioHistory.Key;
        _dynastyOfTag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in ScenarioHistory.Documents("dynasties"))
        using (document)
            Merge(document.RootElement);
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        Ensure();
        if (root.ValueKind != JsonValueKind.Object) return;
        var houses = root.TryGetProperty("dynasties", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object
            ? wrapped
            : root;
        foreach (var house in houses.EnumerateObject())
        {
            if (house.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (house.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var tag in house.Value.EnumerateArray())
                    if (tag.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(tag.GetString()))
                        _dynastyOfTag[tag.GetString()] = house.Name;
            }
            else if (GameDataLoader.IsRemoved(house.Value, $"common/dynasties:{house.Name}"))
            {
                foreach (var key in new List<string>(_dynastyOfTag.Keys))
                    if (string.Equals(_dynastyOfTag[key], house.Name, StringComparison.OrdinalIgnoreCase))
                        _dynastyOfTag.Remove(key);
            }
            else
            {
                errors?.Add($"common/dynasties: '{house.Name}' must be an array of country tags.");
            }
        }
    }

    /// <summary>The house a tag wears, or an empty string for a republic or an unknown crown.</summary>
    public static string DynastyOf(string tag) =>
        !string.IsNullOrEmpty(tag) && DynastyOfTag.TryGetValue(tag, out var house) ? house : "";

    /// <summary>Whether two crowns sit on the same house.</summary>
    public static bool Shares(string tagA, string tagB)
    {
        var house = DynastyOf(tagA);
        return house.Length > 0 && string.Equals(house, DynastyOf(tagB), StringComparison.OrdinalIgnoreCase);
    }
}

public sealed partial class Defines
{
    /// <summary>
    /// Whether a cousin crown may claim a monarchy in crisis. The axis sleeps without data
    /// rows either way; this is the switch a mod of a later age turns off.
    /// </summary>
    public bool DynasticClaimsEnabled { get; set; } = true;

    /// <summary>How low a fellow monarchy's stability has to fall before a cousin's claim becomes a reason for war.</summary>
    public float DynasticClaimStabilityMax { get; set; } = 0.35f;
}
