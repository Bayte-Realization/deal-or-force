using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// The data of foreign sway (common/foreign_sway, docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, II.3.2,
/// II.3.3 and II.6): how many points of passive presence each source gives a power in a country
/// (<c>passive</c>), how many programmes a power runs by its GDP (<c>slots.by_gdp</c>) and the kinds
/// of programmes (<c>programmes</c>, step 10). A mod writes only the numbers it changes, or a new
/// kind whole; a missing file leaves the design's numbers.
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

    /// <summary>The most kinds of programme: each is one bit of <see cref="SwayStake.Programmes"/>.</summary>
    public const int MaxProgrammes = 31;

    private static readonly List<SwayProgramme> ProgrammeList = new();
    private static readonly List<(float Gdp, int Slots)> SlotTable = new();

    /// <summary>The kinds of programme in the order of their bits (the order the data names them in).</summary>
    public static IReadOnlyList<SwayProgramme> Programmes => ProgrammeList;

    /// <summary>GDP of the running power (in the game's billions) from which it runs so many programmes in all countries together, ascending.</summary>
    public static IReadOnlyList<(float Gdp, int Slots)> SlotsByGdp => SlotTable;

    /// <summary>The kind of programme with this id, or null.</summary>
    public static SwayProgramme Programme(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        for (var i = 0; i < ProgrammeList.Count; i++)
            if (string.Equals(ProgrammeList[i].Id, id, StringComparison.Ordinal)) return ProgrammeList[i];
        return null;
    }

    /// <summary>The kind of programme of a bit, or null.</summary>
    public static SwayProgramme ProgrammeAt(int index) =>
        (uint)index < (uint)ProgrammeList.Count ? ProgrammeList[index] : null;

    static ForeignSwayCatalog() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        TradeAgreement = 6f; Mission = 5f; OrganisationEach = 2f; OrganisationCap = 6f; Overlord = 15f;
        AidFull = 8f; ProxySponsor = 6f; IdentityMax = 5f; EsteemMax = 5f;
        ProgrammeList.Clear();
        SlotTable.Clear();
        SlotTable.AddRange(new[] { (0f, 1), (50f, 2), (200f, 3), (800f, 4), (2000f, 5), (8000f, 6) });
        DataCatalogLoader.LoadCommon("foreign_sway", root => Merge(root, errors));
    }

    /// <summary>How many programmes a power with this GDP runs in all countries together (II.3.3): the last row it reaches.</summary>
    public static int SlotsFor(float gdp)
    {
        var slots = 0;
        for (var i = 0; i < SlotTable.Count; i++)
            if (gdp >= SlotTable[i].Gdp) slots = SlotTable[i].Slots;
        return slots;
    }

    public static void Merge(string json, List<string> errors = null) =>
        DataCatalogLoader.ParseAndMerge(json, root => Merge(root, errors));

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (entry.Name == "slots")
            {
                if (entry.Value.ValueKind != JsonValueKind.Object)
                {
                    errors?.Add("common/foreign_sway: `slots` is an object holding `by_gdp`.");
                    continue;
                }
                foreach (var field in entry.Value.EnumerateObject())
                {
                    if (field.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                    if (field.Name == "by_gdp") MergeSlots(field.Value, errors);
                    else errors?.Add($"common/foreign_sway: slots `{field.Name}` is not known here; `slots` holds `by_gdp`.");
                }
                continue;
            }
            if (entry.Name == "programmes")
            {
                MergeProgrammes(entry.Value, errors);
                continue;
            }
            if (entry.Name != "passive")
            {
                errors?.Add($"common/foreign_sway: `{entry.Name}` is not known here; the files hold `passive`, `slots` and `programmes`.");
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

    /// <summary><c>slots.by_gdp</c>: a list of [GDP, programmes], replacing the table whole; GDP ascending, programmes 0 to 31.</summary>
    private static void MergeSlots(JsonElement value, List<string> errors)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            errors?.Add("common/foreign_sway: `slots.by_gdp` is a list of [GDP, programmes].");
            return;
        }
        var rows = new List<(float Gdp, int Slots)>();
        foreach (var row in value.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 2 ||
                row[0].ValueKind != JsonValueKind.Number || !row[0].TryGetSingle(out var gdp) || !float.IsFinite(gdp) || gdp < 0f ||
                row[1].ValueKind != JsonValueKind.Number || !row[1].TryGetInt32(out var slots) || slots < 0 || slots > MaxProgrammes ||
                (rows.Count > 0 && gdp <= rows[^1].Gdp))
            {
                errors?.Add("common/foreign_sway: each row of `slots.by_gdp` is [GDP from 0, programmes 0-31], GDP ascending; the table is kept as it was.");
                return;
            }
            rows.Add((gdp, slots));
        }
        SlotTable.Clear();
        SlotTable.AddRange(rows);
    }

    /// <summary>
    /// <c>programmes</c>: each kind by id. A known id changes the fields it names; a new id is a new
    /// kind with the next bit. The order of the bits is the order the files name the kinds in.
    /// </summary>
    private static void MergeProgrammes(JsonElement value, List<string> errors)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            errors?.Add("common/foreign_sway: `programmes` is an object of id -> programme.");
            return;
        }
        foreach (var entry in value.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            if (!MechanicFeatures.ValidId(entry.Name) || entry.Value.ValueKind != JsonValueKind.Object)
            {
                errors?.Add($"common/foreign_sway: programme `{entry.Name}` needs a plain id and an object.");
                continue;
            }
            var programme = Programme(entry.Name);
            if (programme is null)
            {
                if (ProgrammeList.Count >= MaxProgrammes)
                {
                    errors?.Add($"common/foreign_sway: programme `{entry.Name}` is one too many ({MaxProgrammes} at most).");
                    continue;
                }
                programme = new SwayProgramme { Id = entry.Name, Name = entry.Name, Index = ProgrammeList.Count };
                ProgrammeList.Add(programme);
            }
            foreach (var field in entry.Value.EnumerateObject())
            {
                if (field.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                var where = $"common/foreign_sway: programme `{entry.Name}`.{field.Name}";
                switch (field.Name)
                {
                    case "name":
                        if (field.Value.ValueKind == JsonValueKind.String) programme.Name = field.Value.GetString() ?? programme.Id;
                        else errors?.Add(where + " is text.");
                        break;
                    case "reach":
                        if (field.Value.ValueKind == JsonValueKind.String) programme.Reach = field.Value.GetString() ?? "";
                        else errors?.Add(where + " is text.");
                        break;
                    case "growth": programme.Growth = Number(field.Value, where, 0f, 20f, programme.Growth, errors); break;
                    case "gdp_cost_share": programme.GdpCostShare = Number(field.Value, where, 0f, .01f, programme.GdpCostShare, errors); break;
                    case "political_points": programme.PoliticalPoints = Number(field.Value, where, 0f, 50f, programme.PoliticalPoints, errors); break;
                    case "exposure": programme.Exposure = Number(field.Value, where, 0f, 1f, programme.Exposure, errors); break;
                    case "weeks": programme.Weeks = (int)Number(field.Value, where, 0f, 520f, programme.Weeks, errors); break;
                    case "one_off_gdp_share": programme.OneOffGdpShare = Number(field.Value, where, 0f, .1f, programme.OneOffGdpShare, errors); break;
                    case "one_off_to_target": programme.OneOffToTarget = Number(field.Value, where, 0f, 1f, programme.OneOffToTarget, errors); break;
                    case "trade_agreement_growth": programme.TradeAgreementGrowth = Number(field.Value, where, 0f, 10f, programme.TradeAgreementGrowth, errors); break;
                    case "public_image_weekly": programme.PublicImageWeekly = Number(field.Value, where, 0f, .5f, programme.PublicImageWeekly, errors); break;
                    case "army_experience_weekly": programme.ArmyExperienceWeekly = Number(field.Value, where, 0f, 10f, programme.ArmyExperienceWeekly, errors); break;
                    case "ai_weight": programme.AiWeight = Number(field.Value, where, 0f, 10f, programme.AiWeight, errors); break;
                    case "ai_trade_agreement": programme.AiTradeAgreement = Number(field.Value, where, 0f, 10f, programme.AiTradeAgreement, errors); break;
                    case "ai_ally": programme.AiAlly = Number(field.Value, where, 0f, 10f, programme.AiAlly, errors); break;
                    // Step 11, the seam with the parties (II.3.3, II.3.6, II.4).
                    case "backs_party": programme.BacksParty = Flag(field.Value, where, programme.BacksParty, errors); break;
                    case "covert": programme.Covert = Flag(field.Value, where, programme.Covert, errors); break;
                    case "ideology_pull": programme.IdeologyPull = Flag(field.Value, where, programme.IdeologyPull, errors); break;
                    case "exposure_watch": programme.ExposureWatch = Number(field.Value, where, 0f, 1f, programme.ExposureWatch, errors); break;
                    case "opposition_opinion": programme.OppositionOpinion = Text(field.Value, where, programme.OppositionOpinion, errors); break;
                    case "exposed_opinion": programme.ExposedOpinion = Text(field.Value, where, programme.ExposedOpinion, errors); break;
                    case "requires":
                        if (field.Value.ValueKind != JsonValueKind.Object)
                        {
                            errors?.Add(where + " is an object (not_at_war, min_opinion, or_alliance, min_stake, legal_party, covert_operation).");
                            break;
                        }
                        foreach (var need in field.Value.EnumerateObject())
                        {
                            if (need.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                            var at = where + "." + need.Name;
                            switch (need.Name)
                            {
                                case "not_at_war":
                                    if (need.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) programme.NotAtWar = need.Value.GetBoolean();
                                    else errors?.Add(at + " is true or false.");
                                    break;
                                case "min_opinion":
                                    programme.MinOpinion = Number(need.Value, at, -200f, 200f, programme.MinOpinion, errors);
                                    programme.HasMinOpinion = true;
                                    break;
                                case "or_alliance":
                                    if (need.Value.ValueKind is JsonValueKind.True or JsonValueKind.False) programme.OrAlliance = need.Value.GetBoolean();
                                    else errors?.Add(at + " is true or false.");
                                    break;
                                case "min_stake": programme.MinStake = Number(need.Value, at, 0f, 100f, programme.MinStake, errors); break;
                                case "legal_party": programme.LegalPartyOnly = Flag(need.Value, at, programme.LegalPartyOnly, errors); break;
                                case "covert_operation": programme.CovertOperation = Text(need.Value, at, programme.CovertOperation, errors); break;
                                default:
                                    errors?.Add(at + " is not a requirement this game reads (not_at_war, min_opinion, or_alliance, min_stake, legal_party, covert_operation).");
                                    break;
                            }
                        }
                        break;
                    default:
                        errors?.Add(where + " is not something this game reads.");
                        break;
                }
            }
        }
    }

    private static bool Flag(JsonElement value, string where, bool current, List<string> errors)
    {
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        errors?.Add(where + " is true or false.");
        return current;
    }

    private static string Text(JsonElement value, string where, string current, List<string> errors)
    {
        if (value.ValueKind == JsonValueKind.String) return value.GetString() ?? "";
        errors?.Add(where + " is text.");
        return current;
    }

    private static float Number(JsonElement value, string where, float min, float max, float current, List<string> errors)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out var number) && float.IsFinite(number) &&
            number >= min && number <= max) return number;
        errors?.Add($"{where} is a number from {min} to {max}.");
        return current;
    }
}
