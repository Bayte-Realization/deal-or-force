using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// The passive base of foreign sway (common/foreign_sway, docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md,
/// II.3.2 and II.6): how many points of passive presence each source gives a power in a country.
/// A mod writes only the numbers it changes; a missing file leaves the design's numbers.
/// </summary>
public static class ForeignSwayCatalog
{
    public static float TradeAgreement { get; private set; }
    public static float Mission { get; private set; }
    public static float OrganisationEach { get; private set; }
    public static float OrganisationCap { get; private set; }
    public static float Overlord { get; private set; }
    public static float AidFull { get; private set; }
    public static float ProxySponsor { get; private set; }
    public static float IdentityMax { get; private set; }
    public static float EsteemMax { get; private set; }

    /// <summary>The keys of <c>"passive"</c>, in the order of <see cref="SwaySource"/> where they name one.</summary>
    public static readonly string[] PassiveKeys =
    {
        "trade_agreement", "mission", "organisation_each", "organisation_cap", "overlord", "aid_full",
        "proxy_sponsor", "identity_max", "esteem_max"
    };

    static ForeignSwayCatalog() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        TradeAgreement = 6f; Mission = 5f; OrganisationEach = 2f; OrganisationCap = 6f; Overlord = 15f;
        AidFull = 8f; ProxySponsor = 6f; IdentityMax = 5f; EsteemMax = 5f;
        DataCatalogLoader.LoadCommon("foreign_sway", root => Merge(root, errors));
    }

    public static void Merge(string json, List<string> errors = null) =>
        DataCatalogLoader.ParseAndMerge(json, root => Merge(root, errors));

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (entry.Name != "passive")
            {
                errors?.Add($"common/foreign_sway: `{entry.Name}` is not known here; the file holds `passive`.");
                continue;
            }
            if (entry.Value.ValueKind != JsonValueKind.Object)
            {
                errors?.Add("common/foreign_sway: `passive` is an object of source -> points.");
                continue;
            }
            foreach (var field in entry.Value.EnumerateObject())
            {
                if (field.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                if (field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetSingle(out var value) ||
                    !float.IsFinite(value) || value < 0f || value > 100f)
                {
                    errors?.Add($"common/foreign_sway: passive `{field.Name}` is a number of points from 0 to 100.");
                    continue;
                }
                switch (field.Name)
                {
                    case "trade_agreement": TradeAgreement = value; break;
                    case "mission": Mission = value; break;
                    case "organisation_each": OrganisationEach = value; break;
                    case "organisation_cap": OrganisationCap = value; break;
                    case "overlord": Overlord = value; break;
                    case "aid_full": AidFull = value; break;
                    case "proxy_sponsor": ProxySponsor = value; break;
                    case "identity_max": IdentityMax = value; break;
                    case "esteem_max": EsteemMax = value; break;
                    default:
                        errors?.Add($"common/foreign_sway: passive `{field.Name}` is not a source " +
                                    $"({string.Join(", ", PassiveKeys)}).");
                        break;
                }
            }
        }
    }
}
