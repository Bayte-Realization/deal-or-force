using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// How a country is governed: who decides, and by what right.
///
/// A form of government is not an ideology and the two are deliberately separate axes. A
/// parliamentary republic can be liberal or socialist; a one-party state can be socialist or
/// fascist; an absolute monarchy has an ideology whether or not it admits to one. Games that
/// fold the two together end up with a list of twenty things that are half each, and a mod
/// that wants a conservative constitutional monarchy has nowhere to put it.
/// </summary>
public sealed class GovernmentDefinition
{
    public string Id = "";
    public string Name = "";
    public string Description = "";

    /// <summary>Where a slider or a button for it appears among the others.</summary>
    public int Order;

    /// <summary>
    /// How much of the decision rests with the centre, from a federation of provinces at 0
    /// to one office at 1.
    ///
    /// A centralised state acts faster and is resented more; that is the whole trade and it
    /// is one number, so a mod can invent a government by choosing where on it to sit.
    /// </summary>
    public float Centralisation = 0.5f;

    // Weekly, like the cabinet's, except growth which is annual because growth is quoted so.
    public float Growth;
    public float Stability;
    public float WarSupport;
    public float Radicalism;
    public float Living;
    public float Literacy;

    /// <summary>
    /// How hard it is to stop being this, as a multiple of the base cost of a change.
    ///
    /// Walking out of a parliamentary republic is an election; walking out of an absolute
    /// monarchy is a different kind of afternoon.
    /// </summary>
    public float ChangeCost = 1f;

    /// <summary>What the arrangement adds for as long as it lasts (<see cref="NationalModifiers"/>).</summary>
    public Dictionary<string, float> Modifiers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// How readily this country's people take up arms without being told to, as a
    /// multiple. One is the ordinary case. See <see cref="MilitiaCore"/>.
    /// </summary>
    public float Militia = 1f;

    /// <summary>
    /// How hard it is for this kind of government to start a war of choice - parliaments,
    /// courts, elections and a press, or a junta that answers to nobody. The AI prices it into
    /// every war it considers, in full when there is no reason it could give the world and in
    /// part when there is (AiRestraintWeight, AiRestraintWithCause); and two governments both
    /// at or above AiDemocraticPeaceRestraint hardly ever fight each other at all.
    /// </summary>
    public float WarRestraint = 0.5f;

    // The party fields (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.5). Step 3 of the design only
    // reads PartySystem (ElectoralPolitics.Alternate, OrganizationDiscipline.IsDemocratic) and
    // Parliament (ParliamentaryPolitics.Eligible); the rest wait for the steps that use them.

    /// <summary>
    /// Whether parties compete here: <see cref="PartySystemKind.Multi"/> is the old set of
    /// democracies. Left out, a form the code knew keeps what it was and any other form is
    /// <see cref="PartySystemKind.None"/>.
    /// </summary>
    public PartySystemKind PartySystem;

    /// <summary>Whether a chamber sits that can hold the government to account and vote for peace (ParliamentaryPolitics).</summary>
    public bool Parliament;

    /// <summary>How votes become seats, and the share under which a party wins none (proportional only).</summary>
    public SeatRule Seats = SeatRule.Proportional;
    public float SeatThreshold = 0.05f;

    /// <summary>How many parties, legal or not, the country can hold, under PartyMaximum.</summary>
    public int MaxParties = 6;

    /// <summary>The share of seats a governing coalition needs to change the form of government; 0 needs none.</summary>
    public float AmendShare;

    public bool MayBanParties;

    /// <summary>
    /// How much the arrangement rests on consent, 0-1: what banning a party costs and how little
    /// a legal opposition presses on the regime.
    /// </summary>
    public float Consent = 0.5f;

    /// <summary>The ideologies a party may legally hold here; empty means all.</summary>
    public List<string> AllowedIdeologies = new();

    /// <summary>When people want this form more than usual (a factor on its appeal).</summary>
    public List<GovernmentAppeal> AppealWhen = new();

    /// <summary>Days to the constituent election of a provisional arrangement; 0 for none.</summary>
    public int ConstituentElectionDays;

    /// <summary>How open the arrangement is to foreign sway, 0-1 (ForeignSway, II.3.1).</summary>
    public float SwayOpenness = 0.7f;

    /// <summary>Whether a party of this ideology may be legal here (no allocation).</summary>
    public bool AllowsIdeology(string ideology)
    {
        if (AllowedIdeologies.Count == 0) return true;
        foreach (var allowed in AllowedIdeologies)
            if (string.Equals(allowed, ideology, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}

/// <summary>How a form of government admits parties.</summary>
public enum PartySystemKind : byte
{
    /// <summary>No legal parties: whatever opposition there is works underground.</summary>
    None,
    /// <summary>One legal party and its wings.</summary>
    Single,
    /// <summary>Parties compete for seats and the government comes out of the count.</summary>
    Multi
}

/// <summary>How a multi-party form turns votes into seats.</summary>
public enum SeatRule : byte
{
    /// <summary>Seats in proportion to votes, above a threshold.</summary>
    Proportional,
    /// <summary>Winner-takes-more: seats grow faster than votes.</summary>
    Majoritarian
}

/// <summary>
/// One reading of a country's value against a line: <c>{ "value": "stability", "below": 0.25,
/// "factor": 1.3 }</c>. The value is a key a trigger can read (<see cref="ScriptedValues.IsReadable"/>),
/// checked when the data loads, so a misspelt name is an error and not a silent zero.
/// </summary>
public sealed class GovernmentAppeal
{
    public string Value = "";
    /// <summary>The line is a ceiling (<c>below</c>) rather than a floor (<c>above</c>).</summary>
    public bool Below;
    public float Line;
    /// <summary>What the form's appeal is multiplied by while the condition holds.</summary>
    public float Factor = 1f;
}

/// <summary>
/// What pushes an ideology's popularity: <c>push · clamp((value − above) / span, 0, 1)</c>, or
/// <c>below − value</c> for a ceiling. The value name is checked when the data loads.
/// </summary>
public sealed class IdeologyDriver
{
    public string Value = "";
    public bool Below;
    public float Line;
    public float Span = 1f;
    public float Push;
}

/// <summary>
/// How an ideology answers a public line of the chronicle: <c>"war_started@target": 0.03</c>
/// raises it in the country the line names as target; without <c>@target</c>, in the country the
/// line is about.
/// </summary>
public sealed class IdeologyShock
{
    public string Kind = "";
    public bool AtTarget;
    public float Amount;
}

/// <summary>
/// What a country's government believes, placed on two axes rather than listed as a set of
/// mutually hostile boxes.
///
/// `Economic` runs from a planned economy at -1 to an unregulated one at +1; `Authority`
/// from liberty at -1 to the state's word at +1. Everything that needs to know how two
/// countries feel about each other's politics asks the distance between their positions,
/// which means a mod can add an ideology by placing it, and every other ideology's opinion
/// of it exists the moment it is placed. A table of hand-written opinions between fifteen
/// ideologies is two hundred and ten numbers nobody will keep in step.
/// </summary>
public sealed class IdeologyDefinition
{
    public string Id = "";
    public string Name = "";
    public string Description = "";
    public int Order;

    public float Economic;
    public float Authority;

    /// <summary>The colour this ideology is drawn in, for a map mode and a panel.</summary>
    public string Colour = "#8A8F98";

    // The same weekly channels a government has. An ideology is what the state is trying to
    // do; a government is how it is arranged to do it.
    public float Growth;
    public float Stability;
    public float WarSupport;
    public float Radicalism;
    public float Living;
    public float Literacy;

    /// <summary>
    /// How readily this country's people take up arms without being told to, as a
    /// multiple. One is the ordinary case. See <see cref="MilitiaCore"/>.
    /// </summary>
    public float Militia = 1f;

    /// <summary>
    /// The forms of government this ideology is comfortable in.
    ///
    /// Empty means it does not mind. Being outside the list is not forbidden - a liberal
    /// absolute monarchy is a real thing that happened - it simply costs stability every
    /// week, which is the honest way to say "this is an unstable arrangement".
    /// </summary>
    public List<string> PrefersGovernments = new();

    /// <summary>
    /// How much this ideology's voters want each form in <see cref="PrefersGovernments"/>, in the
    /// same order: 1 for a plain list, the number given for <c>{ "form": weight }</c>.
    /// </summary>
    public List<float> PreferenceWeights = new();

    public float MismatchStability = -0.0004f;

    /// <summary>What the ideology adds for as long as the country holds it (<see cref="NationalModifiers"/>).</summary>
    public Dictionary<string, float> Modifiers = new(StringComparer.OrdinalIgnoreCase);

    // The party fields (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, I.5). Nothing reads them in
    // step 3 of the design; popularity (step 4) and parties (steps 5-7) do.

    /// <summary>How wide a range of opinion the ideology gathers, as a multiple (1 is ordinary).</summary>
    public float Breadth = 1f;

    /// <summary>What the country's condition does to the ideology's popularity.</summary>
    public List<IdeologyDriver> Drivers = new();

    /// <summary>How the ideology answers public lines of the chronicle.</summary>
    public List<IdeologyShock> Shocks = new();

    /// <summary>Where a split of its party goes; empty means the voters' second ideology.</summary>
    public string SplitToward = "";

    /// <summary>The share of its party's seats that sits with the peace caucus.</summary>
    public float Dovish = 0.2f;

    /// <summary>How readily a government of this ideology bans a party, 0-1.</summary>
    public float BanTendency = 0.3f;

    /// <summary>Whether exposed foreign meddling turns the country towards this ideology.</summary>
    public bool BacklashTarget;

    /// <summary>The promises (common/promises) a coalition partner of this ideology asks for.</summary>
    public List<string> Promises = new();

    /// <summary>
    /// How much this ideology's voters want a form of government: its weight when the form is
    /// preferred, <paramref name="outside"/> when it is not. No allocation.
    /// </summary>
    public float PreferenceFor(string government, float outside)
    {
        for (var i = 0; i < PrefersGovernments.Count; i++)
            if (string.Equals(PrefersGovernments[i], government, StringComparison.OrdinalIgnoreCase))
                return i < PreferenceWeights.Count ? PreferenceWeights[i] : 1f;
        return outside;
    }
}

public static class GovernmentCatalog
{
    private static readonly List<GovernmentDefinition> Definitions = new();

    private static readonly GovernmentDefinition Unknown = new()
    {
        Id = "unknown",
        Name = "Unrecognised government",
        Description = "A form of government nothing in the data describes."
    };

    public static IReadOnlyList<GovernmentDefinition> All => Definitions;

    private static readonly Dictionary<string, GovernmentDefinition> ById = new(StringComparer.OrdinalIgnoreCase);

    public static GovernmentDefinition Of(string id) =>
        id is not null && ById.TryGetValue(id, out var definition) ? definition : Unknown;

    public static bool Knows(string id)
    {
        foreach (var definition in Definitions)
            if (string.Equals(definition.Id, id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>What a country is when the data has not said otherwise.</summary>
    public static string Default => Definitions.Count > 0 ? Definitions[0].Id : "unknown";

    static GovernmentCatalog() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        Definitions.Clear();
        ById.Clear();
        DataCatalogLoader.LoadCommon("governments", root => Merge(root, errors));
        Sort();
        if (Definitions.Count == 0)
            errors?.Add("common/governments describes no form of government, so no country has one.");
    }

    public static void Merge(string json, List<string> errors = null)
    {
        DataCatalogLoader.ParseAndMerge(json, root => Merge(root, errors));
        Sort();
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        DataCatalogLoader.MergeNamedDefinitions(root, Definitions, (id, element) => Read(id, element, errors), d => d.Id, "common/governments");
        Sort();
    }

    public static void Validate(JsonElement root, List<string> problems) =>
        DataCatalogLoader.ValidateNamedDefinitions(root, (id, element) => Read(id, element, problems));

    /// <summary>
    /// Bumped every time the catalogue is read again or a mod merges into it, like
    /// <see cref="IdeologyCatalog.Revision"/>: what the parties worked out from the forms (the
    /// ideologies' wishes for each form, the forms' <c>appeal_when</c>) is worked out again.
    /// </summary>
    public static int Revision { get; private set; }

    private static void Sort()
    {
        DataCatalogLoader.RebuildSortedById(Definitions, ById, d => d.Order, d => d.Id);
        Revision++;
    }

    private static GovernmentDefinition Read(string id, JsonElement element, List<string> errors)
    {
        var definition = new GovernmentDefinition { Id = id.Trim(), Name = id.Trim() };
        var scope = $"government `{id}`";
        // Left out, a form the code knew keeps what it was (KnownPartySystem); the three that
        // follow from the party system are settled once the whole entry is read.
        definition.PartySystem = KnownPartySystem(definition.Id);
        float? amendShare = null;
        bool? parliament = null, mayBan = null;
        foreach (var field in element.EnumerateObject())
        {
            if (field.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            switch (field.Name.ToLowerInvariant())
            {
                case "name": definition.Name = Text(field.Value, definition.Name); break;
                case "description": definition.Description = Text(field.Value, ""); break;
                case "order": definition.Order = (int)Number(field.Value, definition.Order); break;
                case "centralisation" or "centralization":
                    definition.Centralisation = Math.Clamp(Number(field.Value, 0.5f), 0f, 1f);
                    break;
                case "change_cost": definition.ChangeCost = MathF.Max(0f, Number(field.Value, 1f)); break;
                case "militia": definition.Militia = MathF.Max(0f, Number(field.Value, 1f)); break;
                case "war_restraint": definition.WarRestraint = MathF.Max(0f, Number(field.Value, 0.5f)); break;
                case "modifiers":
                    definition.Modifiers = NationalModifiers.Read(field.Value, scope, errors);
                    break;
                case "effects" when field.Value.ValueKind == JsonValueKind.Object:
                    ReadEffects(field.Value, scope, errors,
                        v => definition.Growth = v, v => definition.Stability = v,
                        v => definition.WarSupport = v, v => definition.Radicalism = v,
                        v => definition.Living = v, v => definition.Literacy = v);
                    break;
                case "party_system":
                    switch (Text(field.Value, "").Trim().ToLowerInvariant())
                    {
                        case "none": definition.PartySystem = PartySystemKind.None; break;
                        case "single": definition.PartySystem = PartySystemKind.Single; break;
                        case "multi": definition.PartySystem = PartySystemKind.Multi; break;
                        default:
                            errors?.Add($"{scope}: `party_system` is none, single or multi.");
                            break;
                    }
                    break;
                case "parliament":
                    var chamber = false;
                    if (Flag(field.Value, scope, "parliament", errors, ref chamber)) parliament = chamber;
                    break;
                case "seats": ReadSeats(field.Value, scope, errors, definition); break;
                case "max_parties":
                    if (field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var most) && most >= 1)
                        definition.MaxParties = most;
                    else errors?.Add($"{scope}: `max_parties` is a whole number from 1.");
                    break;
                case "amend_share":
                    if (field.Value.ValueKind == JsonValueKind.Number)
                        amendShare = Share(field.Value, scope, "amend_share", errors, 0.66f);
                    else errors?.Add($"{scope}: `amend_share` is a number from 0 to 1.");
                    break;
                case "may_ban_parties":
                    var ban = false;
                    if (Flag(field.Value, scope, "may_ban_parties", errors, ref ban)) mayBan = ban;
                    break;
                case "consent": definition.Consent = Share(field.Value, scope, "consent", errors, definition.Consent); break;
                case "sway_openness":
                    definition.SwayOpenness = Share(field.Value, scope, "sway_openness", errors, definition.SwayOpenness);
                    break;
                case "allowed_ideologies":
                    Ids(field.Value, scope, "allowed_ideologies", errors, definition.AllowedIdeologies);
                    break;
                case "appeal_when":
                    ReadValueRules(field.Value, $"{scope} `appeal_when`", errors, driver: false, (value, below, line, _, amount) =>
                        definition.AppealWhen.Add(new GovernmentAppeal { Value = value, Below = below, Line = line, Factor = amount }));
                    break;
                case "constituent_election_days":
                    if (field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var days) && days >= 0)
                        definition.ConstituentElectionDays = days;
                    else errors?.Add($"{scope}: `constituent_election_days` is a whole number of days from 0.");
                    break;
                default:
                    errors?.Add($"{scope}: `{field.Name}` is not a field a government has.");
                    break;
            }
        }
        var multi = definition.PartySystem == PartySystemKind.Multi;
        definition.Parliament = parliament ?? multi;
        definition.AmendShare = amendShare ?? (multi ? 0.66f : 0f);
        definition.MayBanParties = mayBan ?? !multi;
        return definition;
    }

    /// <summary>
    /// What a form the code knew was before the data said it: the five democracies that
    /// <c>ElectoralPolitics.Democracies</c> and <c>ParliamentaryPolitics.Eligible</c> listed until
    /// step 3 of the parties design, and the one-party state. A mod that redefines one of these
    /// in the old fields only keeps its elections and its parliament; any other form left
    /// without <c>party_system</c> has none.
    /// </summary>
    internal static PartySystemKind KnownPartySystem(string id) => id?.ToLowerInvariant() switch
    {
        "parliamentary_republic" or "presidential_republic" or "federation"
            or "constitutional_monarchy" or "direct_democracy" => PartySystemKind.Multi,
        "one_party_state" => PartySystemKind.Single,
        _ => PartySystemKind.None
    };

    private static void ReadSeats(JsonElement seats, string scope, List<string> errors, GovernmentDefinition definition)
    {
        if (seats.ValueKind != JsonValueKind.Object)
        {
            errors?.Add($"{scope}: `seats` is {{ \"rule\": \"proportional\" or \"majoritarian\", \"threshold\": 0.05 }}.");
            return;
        }
        foreach (var part in seats.EnumerateObject())
        {
            if (part.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            switch (part.Name.ToLowerInvariant())
            {
                case "rule":
                    switch (Text(part.Value, "").Trim().ToLowerInvariant())
                    {
                        case "proportional": definition.Seats = SeatRule.Proportional; break;
                        case "majoritarian": definition.Seats = SeatRule.Majoritarian; break;
                        default: errors?.Add($"{scope}: the `seats` rule is proportional or majoritarian."); break;
                    }
                    break;
                case "threshold":
                    definition.SeatThreshold = Share(part.Value, scope, "seats threshold", errors, definition.SeatThreshold);
                    break;
                default:
                    errors?.Add($"{scope}: `seats` has a rule and a threshold, not `{part.Name}`.");
                    break;
            }
        }
    }

    /// <summary>A true or false; anything else is an error and leaves <paramref name="target"/> as it was.</summary>
    internal static bool Flag(JsonElement element, string scope, string name, List<string> errors, ref bool target)
    {
        if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            target = element.ValueKind == JsonValueKind.True;
            return true;
        }
        errors?.Add($"{scope}: `{name}` is true or false.");
        return false;
    }

    /// <summary>A number from 0 to 1; out of range is an error and is clamped, not a number keeps the fallback.</summary>
    internal static float Share(JsonElement element, string scope, string name, List<string> errors, float fallback)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetSingle(out var value) || !float.IsFinite(value))
        {
            errors?.Add($"{scope}: `{name}` is a number from 0 to 1.");
            return fallback;
        }
        if (value is < 0f or > 1f) errors?.Add($"{scope}: `{name}` is a number from 0 to 1, not {value}.");
        return Math.Clamp(value, 0f, 1f);
    }

    /// <summary>A list of ids; what is not a string is an error.</summary>
    internal static void Ids(JsonElement element, string scope, string name, List<string> errors, List<string> into)
    {
        into.Clear();
        if (element.ValueKind != JsonValueKind.Array)
        {
            errors?.Add($"{scope}: `{name}` is a list of ids.");
            return;
        }
        foreach (var item in element.EnumerateArray())
        {
            var text = item.ValueKind == JsonValueKind.String ? item.GetString()?.Trim() ?? "" : "";
            if (text.Length > 0) into.Add(text);
            else errors?.Add($"{scope}: `{name}` holds ids, and one of its entries is not.");
        }
    }

    /// <summary>
    /// The list of <c>{ value, above or below, ... }</c> rules a government's <c>appeal_when</c>
    /// (<c>factor</c>) and an ideology's <c>drivers</c> (<c>span</c>, <c>push</c>) are written in.
    /// The value is checked by the rule a trigger's is (<see cref="ScriptedValues.IsReadable"/>):
    /// a rule naming a value no country has is an error, with the nearest name, and is dropped,
    /// so it cannot quietly read zero.
    /// </summary>
    internal static void ReadValueRules(JsonElement list, string scope, List<string> errors, bool driver,
        Action<string, bool, float, float, float> add)
    {
        var shape = driver
            ? "{ \"value\": ..., \"above\" or \"below\": ..., \"span\": ..., \"push\": ... }"
            : "{ \"value\": ..., \"above\" or \"below\": ..., \"factor\": ... }";
        if (list.ValueKind != JsonValueKind.Array)
        {
            errors?.Add($"{scope}: a list of {shape}.");
            return;
        }
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                errors?.Add($"{scope}: each entry is {shape}.");
                continue;
            }
            string value = null;
            float? above = null, below = null, amount = null;
            var span = 1f;
            var sound = true;
            foreach (var part in item.EnumerateObject())
            {
                if (part.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                var name = part.Name.ToLowerInvariant();
                if (name == "value")
                {
                    value = Text(part.Value, "").Trim();
                    continue;
                }
                var known = name is "above" or "below" || (driver ? name is "span" or "push" : name == "factor");
                if (!known)
                {
                    errors?.Add($"{scope}: `{part.Name}` is not part of {shape}.");
                    sound = false;
                    continue;
                }
                if (part.Value.ValueKind != JsonValueKind.Number || !part.Value.TryGetSingle(out var number) || !float.IsFinite(number))
                {
                    errors?.Add($"{scope}: `{part.Name}` is a number.");
                    sound = false;
                    continue;
                }
                switch (name)
                {
                    case "above": above = number; break;
                    case "below": below = number; break;
                    case "span": span = number; break;
                    default: amount = number; break;
                }
            }
            if (string.IsNullOrEmpty(value))
            {
                errors?.Add($"{scope}: every entry names its `value`.");
                continue;
            }
            if (!ScriptedValues.IsReadable(value))
            {
                var nearest = ScriptedEffects.SuggestClosestKey(value, ScriptedValues.AllReadableKeys());
                errors?.Add($"{scope}: `{value}` is not a value a country has." +
                            (string.IsNullOrEmpty(nearest) ? "" : $" Did you mean `{nearest}`?"));
                continue;
            }
            if (above.HasValue == below.HasValue)
            {
                errors?.Add($"{scope}: `{value}` takes one line, `above` or `below`.");
                continue;
            }
            if (driver && span <= 0f)
            {
                errors?.Add($"{scope}: the `span` of `{value}` is above 0.");
                continue;
            }
            if (amount is null)
            {
                errors?.Add($"{scope}: `{value}` says what it does (`{(driver ? "push" : "factor")}`).");
                continue;
            }
            if (!driver && amount <= 0f)
            {
                errors?.Add($"{scope}: the `factor` of `{value}` is above 0.");
                continue;
            }
            if (!sound) continue;
            add(value, below.HasValue, above ?? below.Value, span, amount.Value);
        }
    }

    internal static void ReadEffects(
        JsonElement effects,
        string scope,
        List<string> errors,
        Action<float> growth,
        Action<float> stability,
        Action<float> warSupport,
        Action<float> radicalism,
        Action<float> living,
        Action<float> literacy)
    {
        foreach (var effect in effects.EnumerateObject())
        {
            if (effect.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            var value = Number(effect.Value, 0f);
            switch (effect.Name.ToLowerInvariant())
            {
                case "growth": growth(value); break;
                case "stability": stability(value); break;
                case "war_support": warSupport(value); break;
                case "radicalism": radicalism(value); break;
                case "living": living(value); break;
                case "literacy": literacy(value); break;
                default:
                    errors?.Add($"{scope}: `{effect.Name}` is not an effect. Use " +
                                "growth, stability, war_support, radicalism, living or literacy.");
                    break;
            }
        }
    }

    internal static string Text(JsonElement element, string fallback) =>
        element.ValueKind == JsonValueKind.String ? element.GetString() ?? fallback : fallback;

    internal static float Number(JsonElement element, float fallback) =>
        element.ValueKind == JsonValueKind.Number && element.TryGetSingle(out var value) ? value : fallback;
}

public static class IdeologyCatalog
{
    private static readonly List<IdeologyDefinition> Definitions = new();

    private static readonly IdeologyDefinition Unknown = new()
    {
        Id = "unknown",
        Name = "No stated ideology",
        Description = "A politics nothing in the data describes."
    };

    public static IReadOnlyList<IdeologyDefinition> All => Definitions;

    private static readonly Dictionary<string, IdeologyDefinition> ById = new(StringComparer.OrdinalIgnoreCase);

    public static IdeologyDefinition Of(string id) =>
        id is not null && ById.TryGetValue(id, out var definition) ? definition : Unknown;

    public static bool Knows(string id)
    {
        foreach (var definition in Definitions)
            if (string.Equals(definition.Id, id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static string Default => Definitions.Count > 0 ? Definitions[0].Id : "unknown";

    static IdeologyCatalog() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        Definitions.Clear();
        ById.Clear();
        DataCatalogLoader.LoadCommon("ideologies", root => Merge(root, errors));
        Sort();
        if (Definitions.Count == 0)
            errors?.Add("common/ideologies describes no ideology, so no government believes anything.");
    }

    public static void Merge(string json, List<string> errors = null)
    {
        DataCatalogLoader.ParseAndMerge(json, root => Merge(root, errors));
        Sort();
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        DataCatalogLoader.MergeNamedDefinitions(root, Definitions, (id, element) => Read(id, element, errors), d => d.Id, "common/ideologies");
        Sort();
    }

    public static void Validate(JsonElement root, List<string> problems) =>
        DataCatalogLoader.ValidateNamedDefinitions(root, (id, element) => Read(id, element, problems));

    /// <summary>
    /// Bumped every time the catalogue is read again or a mod merges into it: what was worked out
    /// from the list (the order and the reactions of the parties' popularity, PartyPolitics) is
    /// worked out again when this moves.
    /// </summary>
    public static int Revision { get; private set; }

    private static void Sort()
    {
        DataCatalogLoader.RebuildSortedById(Definitions, ById, d => d.Order, d => d.Id);
        Revision++;
    }

    private static IdeologyDefinition Read(string id, JsonElement element, List<string> errors)
    {
        var definition = new IdeologyDefinition { Id = id.Trim(), Name = id.Trim() };
        foreach (var field in element.EnumerateObject())
        {
            if (field.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            switch (field.Name.ToLowerInvariant())
            {
                case "name": definition.Name = GovernmentCatalog.Text(field.Value, definition.Name); break;
                case "description": definition.Description = GovernmentCatalog.Text(field.Value, ""); break;
                case "colour" or "color": definition.Colour = GovernmentCatalog.Text(field.Value, definition.Colour); break;
                case "order": definition.Order = (int)GovernmentCatalog.Number(field.Value, definition.Order); break;
                case "economic":
                    definition.Economic = Math.Clamp(GovernmentCatalog.Number(field.Value, 0f), -1f, 1f);
                    break;
                case "authority":
                    definition.Authority = Math.Clamp(GovernmentCatalog.Number(field.Value, 0f), -1f, 1f);
                    break;
                case "mismatch_stability":
                    definition.MismatchStability = GovernmentCatalog.Number(field.Value, definition.MismatchStability);
                    break;
                case "militia":
                    definition.Militia = MathF.Max(0f, GovernmentCatalog.Number(field.Value, 1f));
                    break;
                case "modifiers":
                    definition.Modifiers = NationalModifiers.Read(field.Value, $"ideology `{id}`", errors);
                    break;
                case "prefers_governments" when field.Value.ValueKind == JsonValueKind.Array:
                    definition.PrefersGovernments.Clear();
                    definition.PreferenceWeights.Clear();
                    foreach (var item in field.Value.EnumerateArray())
                        if (item.ValueKind == JsonValueKind.String)
                        {
                            definition.PrefersGovernments.Add(item.GetString() ?? "");
                            definition.PreferenceWeights.Add(1f);
                        }
                    break;
                case "prefers_governments" when field.Value.ValueKind == JsonValueKind.Object:
                    // { "form": weight }: the forms are the list the plain form gives, and the
                    // weights say how much more one is wanted than another.
                    definition.PrefersGovernments.Clear();
                    definition.PreferenceWeights.Clear();
                    foreach (var item in field.Value.EnumerateObject())
                    {
                        if (item.Name.StartsWith("//", StringComparison.Ordinal)) continue;
                        if (item.Value.ValueKind != JsonValueKind.Number || !item.Value.TryGetSingle(out var weight) ||
                            !float.IsFinite(weight) || weight <= 0f)
                        {
                            errors?.Add($"ideology `{id}`: the weight of `{item.Name}` in `prefers_governments` is a number above 0; leave a form out instead.");
                            continue;
                        }
                        definition.PrefersGovernments.Add(item.Name.Trim());
                        definition.PreferenceWeights.Add(weight);
                    }
                    break;
                case "breadth":
                    if (field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetSingle(out var breadth) &&
                        float.IsFinite(breadth) && breadth > 0f)
                        definition.Breadth = breadth;
                    else errors?.Add($"ideology `{id}`: `breadth` is a number above 0.");
                    break;
                case "drivers":
                    GovernmentCatalog.ReadValueRules(field.Value, $"ideology `{id}` `drivers`", errors, driver: true,
                        (value, below, line, span, push) => definition.Drivers.Add(new IdeologyDriver
                            { Value = value, Below = below, Line = line, Span = span, Push = push }));
                    break;
                case "shocks": ReadShocks(field.Value, id, errors, definition.Shocks); break;
                case "split_toward": definition.SplitToward = GovernmentCatalog.Text(field.Value, "").Trim(); break;
                case "dovish":
                    definition.Dovish = GovernmentCatalog.Share(field.Value, $"ideology `{id}`", "dovish", errors, definition.Dovish);
                    break;
                case "ban_tendency":
                    definition.BanTendency = GovernmentCatalog.Share(field.Value, $"ideology `{id}`", "ban_tendency", errors, definition.BanTendency);
                    break;
                case "backlash_target":
                    GovernmentCatalog.Flag(field.Value, $"ideology `{id}`", "backlash_target", errors, ref definition.BacklashTarget);
                    break;
                case "promises":
                    GovernmentCatalog.Ids(field.Value, $"ideology `{id}`", "promises", errors, definition.Promises);
                    break;
                case "effects" when field.Value.ValueKind == JsonValueKind.Object:
                    GovernmentCatalog.ReadEffects(field.Value, $"ideology `{id}`", errors,
                        v => definition.Growth = v, v => definition.Stability = v,
                        v => definition.WarSupport = v, v => definition.Radicalism = v,
                        v => definition.Living = v, v => definition.Literacy = v);
                    break;
                default:
                    errors?.Add($"ideology `{id}`: `{field.Name}` is not a field an ideology has.");
                    break;
            }
        }
        return definition;
    }

    /// <summary><c>{ "kind": amount, "kind@target": amount }</c>: a line of the chronicle and what it does to the ideology.</summary>
    private static void ReadShocks(JsonElement shocks, string id, List<string> errors, List<IdeologyShock> into)
    {
        into.Clear();
        if (shocks.ValueKind != JsonValueKind.Object)
        {
            errors?.Add($"ideology `{id}`: `shocks` is {{ \"kind of chronicle line\": amount }}, with `@target` for the country it names.");
            return;
        }
        foreach (var shock in shocks.EnumerateObject())
        {
            if (shock.Name.StartsWith("//", StringComparison.Ordinal)) continue;
            var key = shock.Name.Trim();
            var at = key.IndexOf('@');
            var kind = at < 0 ? key : key[..at].Trim();
            var target = at >= 0 && string.Equals(key[(at + 1)..].Trim(), "target", StringComparison.OrdinalIgnoreCase);
            if (kind.Length == 0 || at >= 0 && !target)
            {
                errors?.Add($"ideology `{id}`: the shock `{shock.Name}` is a kind of chronicle line, with `@target` or nothing after it.");
                continue;
            }
            if (shock.Value.ValueKind != JsonValueKind.Number || !shock.Value.TryGetSingle(out var amount) || !float.IsFinite(amount))
            {
                errors?.Add($"ideology `{id}`: the shock `{shock.Name}` is a number.");
                continue;
            }
            into.Add(new IdeologyShock { Kind = kind, AtTarget = target, Amount = amount });
        }
    }
}

/// <summary>
/// Why a country's form of government or ideology changed: the second argument of every
/// <see cref="PoliticsCore.SetRegime"/> call. Later steps of the parties design read it for the
/// chronicle line, the governing party and foreign backers; in step 1 it is only carried.
/// </summary>
public enum RegimeCause : byte
{
    /// <summary>An election swung the governing creed (ElectoralPolitics).</summary>
    Election,
    /// <summary>A coalition formed after a vote (parties, later steps).</summary>
    Coalition,
    /// <summary>The government changed its own creed (ChangePolitics with an ideology only).</summary>
    CourseChange,
    /// <summary>The state rearranged itself (ChangePolitics with a form of government).</summary>
    Reform,
    /// <summary>A provisional government's constituent vote (parties, later steps).</summary>
    ConstituentElection,
    /// <summary>The army took power (Coups.Seize).</summary>
    Coup,
    /// <summary>Officers paid from abroad took power and the payer's creed with them (CovertOperations).</summary>
    CovertCoup,
    /// <summary>A government imposed by an accepted ultimatum (UltimatumDemands).</summary>
    Ultimatum,
    /// <summary>An overlord's politics laid over its subject (SubjectCore, SubjectInteractions).</summary>
    Overlord,
    /// <summary>A side of a civil war, at its rising or its victory (CivilWarOutbreak, StateFailure, Factions).</summary>
    CivilWar,
    /// <summary>A government fallen to its capital (StateFailure.Revolution).</summary>
    StateFailure,
    /// <summary>A new head of state brought a new creed (Rulers).</summary>
    Succession,
    /// <summary>A transition of GovernanceEvents.</summary>
    Transition,
    /// <summary>A country or movement founded from another's ground or people: secession, release, a movement and its statehood, kin (SecessionEvents and others).</summary>
    Secession,
    /// <summary>The developer console.</summary>
    Console,
    /// <summary>A government toppled by a political movement in the street (MovementPower.Topple).</summary>
    Uprising
}

/// <summary>
/// What a country's politics do to it, and what other countries make of them.
/// </summary>
public static class PoliticsCore
{
    /// <summary>
    /// The one way a country's form of government or ideology changes once it exists.
    ///
    /// A null or empty <paramref name="government"/> or <paramref name="ideology"/> keeps that
    /// field. The value is written as given, only when it differs from the field (ordinally, as the
    /// writers before it compared); an id the catalogues do not know is refused, nothing is written
    /// and the reason comes back, in the words of <see cref="Refusal"/>. An empty string is success,
    /// including "nothing to change". Step 1 of the parties design moved every writer here without
    /// changing what any of them does, so the cooling-off day, the stability price, the chronicle
    /// and the modifiers stay with the callers for now; <paramref name="cause"/>,
    /// <paramref name="actorId"/> (the country that brought it about) and
    /// <paramref name="partyId"/> are carried for the steps that read them.
    /// No allocation: the refusals are constants.
    /// </summary>
    public static string SetRegime(Campaign c, Nation n, string government, string ideology,
        RegimeCause cause, int actorId = -1, string partyId = null)
    {
        if (n is null) return "No such country.";
        if (HistoricalPolitics.HasLimits(c))
        {
            if (cause is RegimeCause.CourseChange or RegimeCause.Reform or RegimeCause.Console)
            {
                var refusal = HistoricalPolitics.Refusal(c, n, government, ideology);
                if (refusal.Length > 0) return refusal;
            }
            else
            {
                // A crisis changes who governs, even when its generic transition
                // form does not exist in this world yet.
                government = HistoricalPolitics.Government(c, n, government);
                ideology = HistoricalPolitics.Ideology(c, n, ideology);
            }
        }
        var setsGovernment = !string.IsNullOrEmpty(government) && !string.Equals(government, n.Government, StringComparison.Ordinal);
        var setsIdeology = !string.IsNullOrEmpty(ideology) && !string.Equals(ideology, n.Ideology, StringComparison.Ordinal);
        if (!setsGovernment && !setsIdeology) return "";
        if (setsGovernment && !GovernmentCatalog.Knows(government)) return "No such form of government.";
        if (setsIdeology && !IdeologyCatalog.Knows(ideology)) return "No such ideology.";
        SetRegime(c, n, cause, setsGovernment ? government : null, setsIdeology ? ideology : null);
        System.Threading.Interlocked.Increment(ref RegimesWritten[(int)cause]);
        // The ruling party follows the regime: found or found anew (step 5 of the parties design).
        // A country with no parties yet (founded today, never reviewed) is left to its first review.
        var rulingBefore = ForeignSway.ThresholdsOn(c) ? PartyPolitics.RulingOf(n)?.Id : null;
        PartyPolitics.OnRegimeChanged(c, n, cause, partyId);
        if (cause != RegimeCause.Election) PoliticalCareers.Sync(c, n);
        // Foreign sway (II.3.6): the backers of the new ruling party gain, those of the old one lose.
        if (ForeignSway.ThresholdsOn(c)) ForeignSway.OnRegimeChanged(c, n, rulingBefore, cause);
        return "";
    }

    // History, saves and periodic party reviews can repair only the country's own
    // values. No caller-supplied replacement, election, reform or sway transfer.
    internal static void NormalizeRegime(Campaign c, Nation n) => SetRegime(c, n, cause: null);

    // A validated order supplies only changed fields. A repair has no political
    // cause and must evaluate ideology against the already repaired government.
    private static void SetRegime(Campaign c, Nation n, RegimeCause? cause,
        string government = null, string ideology = null)
    {
        var repair = !cause.HasValue;
        if (repair || government is not null)
        {
            if (!repair) StateEvolution.RecordReform(c, n, government);
            n.Government = repair ? HistoricalPolitics.Government(c, n, n.Government) : government;
        }
        if (repair || ideology is not null)
        {
            // A course an election or a coalition changed is remembered for SettledDistance (step 6).
            if (cause is RegimeCause.Election or RegimeCause.Coalition && c is not null)
            {
                n.PreviousIdeology = n.Ideology ?? "";
                n.PreviousIdeologyDay = c.ElapsedDays;
            }
            n.Ideology = repair ? HistoricalPolitics.Ideology(c, n, n.Ideology) : ideology;
        }
    }

    /// <summary>
    /// Regimes written since the process started, by <see cref="RegimeCause"/>: a diagnostic for
    /// SimBench (<c>--fingerprint</c> prints it), like <c>StateFailure.Tally</c>. The simulation
    /// never reads it, so it is neither saved nor fingerprinted.
    /// </summary>
    public static readonly int[] RegimesWritten = new int[Enum.GetValues<RegimeCause>().Length];

    /// <summary>
    /// A country being founded in play, given its first regime through <see cref="SetRegime"/>
    /// before <c>Campaign.AddNation</c> sees it, and returned so the founding stays one expression:
    /// <c>campaign.AddNation(PoliticsCore.Founded(campaign, new Nation { ... }, government, ideology, cause))</c>.
    /// </summary>
    public static Nation Founded(Campaign c, Nation n, string government, string ideology,
        RegimeCause cause, int actorId = -1)
    {
        SetRegime(c, n, government, ideology, cause, actorId);
        return n;
    }

    /// <summary>Days a government must live with a change before it may make another.</summary>
    public const int ChangeCooldownDays = 180;

    /// <summary>Stability a country pays for rearranging itself, before the form's multiplier.</summary>
    public const float BaseChangeCost = 0.18f;

    /// <summary>
    /// Why a change would be refused, or an empty string if it would not.
    ///
    /// A pure question, so a screen can grey a button out and say why before anybody presses
    /// it, and the command can refuse with the same words afterwards. Two copies of this
    /// would be a panel that offers what the campaign then declines, which is the worst kind
    /// of interface: one that appears to be broken while working exactly as written.
    /// </summary>
    public static string Refusal(Campaign campaign, Nation nation, string government, string ideology)
    {
        if (campaign is null || nation is null) return "No such country.";

        var wantsGovernment = !string.IsNullOrEmpty(government) &&
                              !string.Equals(government, nation.Government, StringComparison.OrdinalIgnoreCase);
        var wantsIdeology = !string.IsNullOrEmpty(ideology) &&
                            !string.Equals(ideology, nation.Ideology, StringComparison.OrdinalIgnoreCase);
        if (!wantsGovernment && !wantsIdeology) return "That is what it already is.";
        if (wantsGovernment && !GovernmentCatalog.Knows(government)) return "No such form of government.";
        if (wantsIdeology && !IdeologyCatalog.Knows(ideology)) return "No such ideology.";
        if (HistoricalPolitics.HasLimits(campaign))
        {
            var historical = HistoricalPolitics.Refusal(campaign, nation, government, ideology);
            if (historical.Length > 0) return historical;
        }

        var since = campaign.ElapsedDays - nation.PoliticsChangedDay;
        if (since < ChangeCooldownDays)
            return Loc.Format("The country is still settling after the last change. {0} day(s) to go.",
                ChangeCooldownDays - since);
        return "";
    }

    /// <summary>What rearranging the state would cost in stability, before it is paid.</summary>
    public static float ChangeCost(Nation nation, string government, string ideology)
    {
        if (nation is null) return 0f;
        var wantsGovernment = !string.IsNullOrEmpty(government) &&
                              !string.Equals(government, nation.Government, StringComparison.OrdinalIgnoreCase);
        var wantsIdeology = !string.IsNullOrEmpty(ideology) &&
                            !string.Equals(ideology, nation.Ideology, StringComparison.OrdinalIgnoreCase);
        if (!wantsGovernment && !wantsIdeology) return 0f;

        // Charged against the form being left, not the one being arrived at: what it costs
        // to stop being an absolute monarchy is a fact about absolute monarchy.
        var cost = BaseChangeCost * (wantsGovernment ? GovernmentOf(nation).ChangeCost : 0.45f);
        if (wantsGovernment && wantsIdeology) cost *= 1.35f;
        return cost;
    }

    /// <summary>Whatever the country is, corrected for anything the data no longer has.</summary>
    public static GovernmentDefinition GovernmentOf(Nation nation) =>
        GovernmentCatalog.Of(nation?.Government ?? "");

    public static IdeologyDefinition IdeologyOf(Nation nation) =>
        IdeologyCatalog.Of(nation?.Ideology ?? "");

    /// <summary>
    /// Whether the ideology is comfortable in the form of government it finds itself in.
    ///
    /// Not forbidden - a liberal absolute monarchy is a thing that has happened - but it
    /// costs stability every week it goes on, which is how a rule of thumb becomes a
    /// pressure rather than a prohibition.
    /// </summary>
    public static bool IsMismatched(Nation nation)
    {
        var ideology = IdeologyOf(nation);
        if (ideology.PrefersGovernments.Count == 0) return false;
        foreach (var preferred in ideology.PrefersGovernments)
            if (string.Equals(preferred, nation?.Government, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    /// <summary>
    /// How far apart two countries' politics read to those who would part over them (step 6 of the
    /// parties design, I.3.5): for IdeologyGraceDays after a course an election or a coalition changed,
    /// the nearer of the new course and the old one, so a change of government does not tear up
    /// alliances and memberships at once; otherwise, and with elections from parties off,
    /// <see cref="IdeologicalDistance(Nation, Nation)"/>. Alliance upkeep and membership read it;
    /// opinion and Affinity keep the plain distance, so an explanation and the batch agree.
    /// </summary>
    public static float SettledDistance(Campaign c, Nation left, Nation right)
    {
        var now = IdeologicalDistance(left, right);
        if (c is null || left is null || right is null || !c.Defines.PartyElections) return now;
        var grace = Math.Max(0, c.Defines.IdeologyGraceDays);
        var leftOld = Settling(c, left, grace);
        var rightOld = Settling(c, right, grace);
        if (leftOld is null && rightOld is null) return now;
        var a = IdeologyOf(left);
        var b = IdeologyOf(right);
        var best = now;
        if (leftOld is not null) best = MathF.Min(best, Distance(leftOld, b));
        if (rightOld is not null) best = MathF.Min(best, Distance(a, rightOld));
        if (leftOld is not null && rightOld is not null) best = MathF.Min(best, Distance(leftOld, rightOld));
        return best;
    }

    private static IdeologyDefinition Settling(Campaign c, Nation n, int grace) =>
        n.PreviousIdeologyDay >= 0 && c.ElapsedDays - n.PreviousIdeologyDay < grace && !string.IsNullOrEmpty(n.PreviousIdeology) &&
        IdeologyCatalog.Knows(n.PreviousIdeology) ? IdeologyCatalog.Of(n.PreviousIdeology) : null;

    private static float Distance(IdeologyDefinition first, IdeologyDefinition second)
    {
        var economic = first.Economic - second.Economic;
        var authority = first.Authority - second.Authority;
        return Math.Clamp(MathF.Sqrt(economic * economic + authority * authority) / 2.8284f, 0f, 1f);
    }

    /// <summary>
    /// How far apart two countries' politics are, from 0 for identical to 1 for opposite.
    ///
    /// Both axes, as a fraction of the furthest two ideologies could be. This is what every
    /// diplomatic consequence of ideology is built from, which is why it is one function
    /// rather than a table: a mod that adds an ideology gets every other ideology's opinion
    /// of it for nothing, and it cannot go stale.
    /// </summary>
    public static float IdeologicalDistance(Nation left, Nation right)
    {
        if (left is null || right is null) return 0f;
        return IdeologicalDistance(IdeologyOf(left), IdeologyOf(right));
    }

    /// <summary>
    /// How far apart two ideologies stand, 0 for the same position to 1 for opposite: the measure
    /// countries are compared by (above), for two definitions - the pull of foreign sway on a country's
    /// ideologies and a power's closeness to a party read it (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, II.4).
    /// </summary>
    public static float IdeologicalDistance(IdeologyDefinition first, IdeologyDefinition second)
    {
        if (first is null || second is null) return 0f;
        var economic = first.Economic - second.Economic;
        var authority = first.Authority - second.Authority;
        // The furthest apart two positions can be is the diagonal of a 2x2 square.
        return Math.Clamp(MathF.Sqrt(economic * economic + authority * authority) / 2.8284f, 0f, 1f);
    }

    /// <summary>
    /// What two countries' politics are worth to what they make of each other.
    ///
    /// Positive for politics close enough to recognise, negative for politics far enough
    /// apart to distrust. The neutral point sits deliberately short of halfway: most pairs
    /// of countries in the world are somewhat unlike each other, and a world where almost
    /// every pair is drifting towards hostility is a world at permanent war.
    /// </summary>
    public static float Affinity(Campaign campaign, int leftId, int rightId) =>
        campaign is null ? 0f : Affinity(campaign, campaign.NationById(leftId), campaign.NationById(rightId));

    internal static float Affinity(Campaign campaign, Nation left, Nation right)
    {
        if (campaign is null || left is null || right is null) return 0f;
        var weight = campaign.Defines.IdeologyOpinionWeight;
        if (weight <= 0f) return 0f;
        return IdeologyAffinity(weight, IdeologyOf(left), IdeologyOf(right));
    }

    internal static float IdeologyAffinity(float weight, IdeologyDefinition left, IdeologyDefinition right) =>
        (0.38f - IdeologicalDistance(left, right)) * weight;
}
