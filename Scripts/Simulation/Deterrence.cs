using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Strategic nuclear doctrine adopted by a deterrent holder (WAR-02).
/// Default <see cref="RetaliatoryTriad"/> preserves baseline 1.0x behavior for legacy saves.
/// </summary>
public enum NuclearDoctrine
{
    /// <summary>Balanced second-strike triad: baseline upkeep, deterrence and retaliation.</summary>
    RetaliatoryTriad = 0,
    /// <summary>Restrained posture: lower triad upkeep and diplomatic threat, blocks first use.</summary>
    NoFirstUse = 1,
    /// <summary>Forward tactical posture: heavier upkeep and threat, stronger coercion and faster alert shifts.</summary>
    EscalationToDeescalate = 2
}

/// <summary>
/// The reason the great powers stopped fighting each other directly in 1945, and the shape
/// everything since has taken instead: proxy wars, sanctions, coups, patience.
///
/// A country that holds a deterrent nobody can survive using is not attacked directly by
/// another holder - not because either government is restrained, but because the arithmetic
/// of such a war has no positive answer. This is that arithmetic, as a price: two holders
/// considering a direct war between themselves pay <see cref="Defines.AiMutualDeterrencePrice"/>
/// on top of everything else, which is what turns the Cold War from a script into a sum.
/// Competition between holders does not disappear - it moves to proxies, sanctions and
/// coups, which are priced elsewhere and stay cheap.
///
/// ═══════════════════════════════════════════════════════════════════════════════
/// FOR MODDERS — the three things you might want to change, and where:
/// ═══════════════════════════════════════════════════════════════════════════════
///
/// 1. WHO holds one at the start → `game/common/deterrence/*.json`.
///    The file is a single object: `"holders": { "RUS": 1, "USA": 1, ... }`.
///    Delete the file (or empty the object) for a world without the bomb.
///    Higher tiers (2, 3) are for mods that want a second rung — a defence
///    that survives a first strike, say.
///
/// 2. HOW EXPENSIVE the wall is → `AiMutualDeterrencePrice` in
///    `game/common/defines/`. Default 6 — the same order as an entire war's
///    price list. Lower it and the Cold War thaws; raise it and not even a
///    border incident cracks the ice. Set `MutualDeterrenceEnabled` to false
///    and every holder is an ordinary neighbour again.
///
/// 3. WHO CAN GET ONE during play → add a technology with
///    `"effects": { "deterrence": 1 }` in `game/common/technologies/*.json`.
///    That's it. The country researches it, becomes tier 1, and the wall
///    goes up between it and every other holder. The AI reaches for it when
///    a rival already has one (TechnologyCore.Choose) — this is the
///    proliferation race, not a scripted event.
///
/// 4. СВЯЗЬ С ЛЕСТНИЦЕЙ БОЕГОТОВНОСТИ DEFCON:
///    DefconSystem опрашивает Deterrence.TierOf(campaign, nation) >= 1 для определения
///    участников ядерного клуба. Любая война или острый дипломатический кризис между
///    двумя державами с TierOf >= 1 переводит планету в DEFCON 2 или DEFCON 1,
///    включая мобилизационные издержки и сжатие мировой торговли.
///
/// Everything else is derived from these inputs. There is nothing to save,
/// nothing to fingerprint, and nothing a save written before this existed can get wrong.
/// ═══════════════════════════════════════════════════════════════════════════════
/// </summary>
public static class Deterrence
{
    private static Dictionary<string, int> _holders;
    private static HashSet<string> _undeclared;
    /// <summary>The history the club was read for (<see cref="ScenarioHistory.Key"/>).</summary>
    private static string _holdersKey;

    /// <summary>
    /// Tag to authored tier, from `common/deterrence`. Empty means an era without one. A scenario with
    /// a history of its own brings its own club in `history/deterrence/&lt;folder&gt;` (the same rows), and
    /// without one opens with the game's.
    /// </summary>
    public static IReadOnlyDictionary<string, int> Holders { get { Ensure(); return _holders; } }

    /// <summary>Holders the scenario writes as undeclared (`"undeclared": true`): Israel in 1986. Read, not yet used.</summary>
    public static IReadOnlyCollection<string> Undeclared { get { Ensure(); return _undeclared; } }

    public static void ResetCatalog() => _holders = null;

    private static void Ensure()
    {
        if (_holders is not null && (ReferenceEquals(_holdersKey, ScenarioHistory.Key) || _holdersKey == ScenarioHistory.Key)) return;
        _holdersKey = ScenarioHistory.Key;
        _holders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _undeclared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string> own = ScenarioHistory.IsBase ? Array.Empty<string>() : ScenarioHistory.Files("deterrence");
        if (own.Count > 0)
        {
            foreach (var file in own)
                try
                {
                    using var document = StructuredData.ReadDocument(file);
                    Merge(document.RootElement);
                }
                catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException)
                {
                    DiagnosticLogs.Write("errors", $"DATA_FILE_REJECTED file={file} error={exception.Message}");
                }
            return;
        }
        foreach (var document in GameDataLoader.DataDocuments("common", "deterrence"))
        using (document)
            Merge(document.RootElement);
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        Ensure();
        if (root.ValueKind != JsonValueKind.Object) return;
        var rows = root.TryGetProperty("holders", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object
            ? wrapped
            : root;
        foreach (var row in rows.EnumerateObject())
        {
            if (row.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (GameDataLoader.IsRemoved(row.Value, $"common/deterrence:{row.Name}"))
            {
                _holders.Remove(row.Name);
                continue;
            }
            if (row.Value.ValueKind == JsonValueKind.Number && row.Value.TryGetInt32(out var tier))
            {
                if (tier > 0) _holders[row.Name] = tier;
                else _holders.Remove(row.Name);
            }
            // A row may also be written out: {"tier": 1, "undeclared": true}.
            else if (row.Value.ValueKind == JsonValueKind.Object && row.Value.TryGetProperty("tier", out var written) &&
                     written.ValueKind == JsonValueKind.Number && written.TryGetInt32(out var writtenTier))
            {
                if (writtenTier > 0) _holders[row.Name] = writtenTier;
                else _holders.Remove(row.Name);
                if (row.Value.TryGetProperty("undeclared", out var hidden) && hidden.ValueKind == JsonValueKind.True) _undeclared.Add(row.Name);
                else _undeclared.Remove(row.Name);
            }
        }
    }

    /// <summary>
    /// True when the nuclear era is active in this campaign (respects MutualDeterrenceEnabled
    /// as well as scenario era switches such as <c>disabled_features: ["nukes"]</c>).
    /// </summary>
    public static bool IsNuclearEraEnabled(Campaign campaign) =>
        campaign is not null &&
        campaign.Defines.MutualDeterrenceEnabled &&
        campaign.FeatureEnabled("defcon") &&
        campaign.FeatureEnabled("nuclear_posture");

    /// <summary>Weekly triad upkeep multiplier for a strategic doctrine.</summary>
    public static float UpkeepMultiplier(NuclearDoctrine doctrine) => doctrine switch
    {
        NuclearDoctrine.NoFirstUse => 0.75f,
        NuclearDoctrine.EscalationToDeescalate => 1.25f,
        _ => 1.0f
    };

    /// <summary>Diplomatic tension and threat multiplier for a strategic doctrine.</summary>
    public static float ThreatMultiplier(NuclearDoctrine doctrine) => doctrine switch
    {
        NuclearDoctrine.NoFirstUse => 0.70f,
        NuclearDoctrine.EscalationToDeescalate => 1.30f,
        _ => 1.0f
    };

    /// <summary>Nuclear coercion pressure multiplier against enemies in wartime.</summary>
    public static float CoercionMultiplier(NuclearDoctrine doctrine) => doctrine switch
    {
        NuclearDoctrine.NoFirstUse => 0.65f,
        NuclearDoctrine.EscalationToDeescalate => 1.35f,
        _ => 1.0f
    };

    /// <summary>Nuclear umbrella deterrence credibility multiplier for allied guarantees.</summary>
    public static float UmbrellaMultiplier(NuclearDoctrine doctrine) => doctrine switch
    {
        NuclearDoctrine.NoFirstUse => 0.75f,
        NuclearDoctrine.EscalationToDeescalate => 1.25f,
        _ => 1.0f
    };

    /// <summary>Whether the doctrine permits nuclear first use (retaliation is always permitted).</summary>
    public static bool AllowsFirstUse(NuclearDoctrine doctrine) => doctrine != NuclearDoctrine.NoFirstUse;

    public static string DoctrineNameKey(NuclearDoctrine doctrine) => doctrine switch
    {
        NuclearDoctrine.NoFirstUse => "nuc.doctrine.no_first_use",
        NuclearDoctrine.EscalationToDeescalate => "nuc.doctrine.escalation_to_deescalate",
        _ => "nuc.doctrine.retaliatory_triad"
    };

    /// <summary>
    /// What this country holds that makes attacking it directly unthinkable for another
    /// holder: the authored tier of the 2024 club, or what its research has earned it,
    /// whichever is higher. Zero is a country like any other.
    ///
    /// A mod adds a holder by adding a row to `common/deterrence` (authored at start)
    /// or a technology with `effects: deterrence` (acquired in play). Both paths
    /// arrive here and the higher wins.
    /// </summary>
    public static int TierOf(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null || !campaign.Defines.MutualDeterrenceEnabled) return 0;
        if (!campaign.FeatureEnabled("defcon") && !campaign.FeatureEnabled("nuclear_posture") && !campaign.FeatureEnabled("nuclear_strikes"))
            return 0;
        var tier = 0;
        if (!string.IsNullOrEmpty(nation.Tag) && Holders.TryGetValue(nation.Tag, out var authored)) tier = authored;
        return Math.Max(tier, (int)ResearchSystem.Bonus(nation, "deterrence"));
    }

    /// <summary>
    /// The price a direct war between two deterrent holders carries, and zero for every other pair.
    /// Read by the war judgement's price list, so what the bench reports, what the console
    /// explains and what the government decided are one arithmetic, as ever.
    ///
    /// The default (6) is roughly the entire rest of a war's price list added up. A mod
    /// that wants the Cold War to crack at the seams lowers it; a mod that wants
    /// never-touch peace raises it. Zero and the wall is gone.
    /// </summary>
    public static float MutualPrice(Campaign campaign, Nation a, Nation b)
    {
        DiplomacyRulesHook.EvaluateDeterrence(
            TierOf(campaign, a), TierOf(campaign, b),
            campaign.Defines.AiMutualDeterrencePrice, campaign.Defines.MutualDeterrenceEnabled,
            out var mutualPrice, out _);
        return mutualPrice;
    }

    /// <summary>
    /// The shadow over a war both sides could end the world from, as a pressure 0..4: the
    /// product of the two tiers, zero for every ordinary war. Nobody plans a conquest
    /// through a war like that - not because either government is timid, but because the
    /// world (and each government's own cities) prices the map's redrafting out of it.
    ///
    /// Who reads this and what they do with it:
    ///   • AiPeaceOutcomes.WriteDecisiveSettlement — the Cuba rule: holders' wars end
    ///     in limited terms, and the decisive bar comes DOWN by this pressure (the
    ///     higher the shadow, the sooner the armistice).
    ///   • WarWeariness.Tick — the home front: both sides' populations bleed war
    ///     support and stability weekly under the `nuclear_shadow` spirit.
    ///   • The dossier card shows the tier to the player ("Mutual assured destruction").
    ///
    /// The value is the product of the two tiers (1×1=1, 2×1=2, 2×2=4), capped at 4.
    /// </summary>
    public static float Brinkmanship(Campaign campaign, StrategicWar war)
    {
        if (campaign is null || war is null || war.Ended || !campaign.Defines.MutualDeterrenceEnabled) return 0f;
        var attacker = campaign.NationById(war.AttackerId);
        var defender = campaign.NationById(war.DefenderId);
        if (attacker is null || defender is null) return 0f;
        var attackerTier = TierOf(campaign, attacker);
        var defenderTier = TierOf(campaign, defender);
        DiplomacyRulesHook.EvaluateDeterrence(
            attackerTier, defenderTier,
            campaign.Defines.AiMutualDeterrencePrice, campaign.Defines.MutualDeterrenceEnabled,
            out _, out var brinkmanship);
        return brinkmanship;
    }
}

public sealed partial class Defines
{
    /// <summary>Whether deterrent holders price each other's direct wars out of the arithmetic.</summary>
    public bool MutualDeterrenceEnabled { get; set; } = true;

    /// <summary>
    /// What a direct war between two deterrent holders costs on top of every other price.
    /// Deliberately of the same order as the whole rest of a war's price list added up:
    /// mutual assured destruction is not a caution, it is a wall with a door a mod can
    /// unlock by lowering it.
    /// </summary>
    public float AiMutualDeterrencePrice { get; set; } = 6f;
}
