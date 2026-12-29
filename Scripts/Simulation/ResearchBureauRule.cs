// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

// A case only travels from a signed programme to the two governments.
// It is not a random event, and a mod cannot attach a second payment.
internal sealed record BureauRule(int Step, string[] Categories, float PriceFactor)
{
    internal const int Offer = 0, Civil = 1, Sale = 2;

    internal static bool Read(CampaignEventDefinition card, JsonElement value, List<string> errors)
    {
        if (!value.TryGetProperty("research_bureau", out var body)) return true;
        var issue = Configure(card, value, body);
        if (issue is null) return true;
        errors?.Add($"Event '{card.Id}' research_bureau {issue}.");
        return false;
    }

    private static string Configure(CampaignEventDefinition card, JsonElement value, JsonElement body)
    {
        if (ReadRole(body) is not int step) return "needs a role";
        if (!IsBureauCard(card) || !ValidRole(card, step))
            return "requires a zero-weight era_choice, a deadline, valid role and answers";
        if (value.TryGetProperty("effects", out _) || !value.TryGetProperty("options", out var options))
            return "takes its settlement only from the contract";
        if (!options.EnumerateArray().All(TextOrReferral)) return "does not allow scripted payments or side effects";
        if (!ValidAnswers(card, step)) return "requires delayed referrals and final answers";
        return SetTerms(card, body, step);
    }

    private static JsonElement Field(JsonElement body, string name)
    {
        return body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) ? value : default;
    }

    private static int? ReadRole(JsonElement body)
    {
        var role = Field(body, "role");
        if (role.ValueKind != JsonValueKind.String) return null;
        return role.GetString() switch { "offer" => Offer, "civil" => Civil, "sale" => Sale, _ => -1 };
    }

    private static string SetTerms(CampaignEventDefinition card, JsonElement body, int step)
    {
        float factor = 1;
        string[] categories = Array.Empty<string>();
        if (step == Offer)
        {
            categories = ReadTopics(body);
            if (categories == null) return "needs the permitted technology categories";
            factor = ReadPrice(body);
            if (factor <= 0 || card.Options[0].Next == card.Options[1].Next)
                return "needs a finite positive price factor and two different replies";
        }
        card.Bureau = new(step, categories, factor);
        return null;
    }

    private static bool IsBureauCard(CampaignEventDefinition card) => card is
        { Era.Length: > 0, Historical: false, Weight: 0, Record: true, ChronicleKind: "era_choice",
          PortCourt: null, Muster: null, DecisionDays: >= 1 and <= 3650 };

    private static bool ValidRole(CampaignEventDefinition card, int step) =>
        step >= 0 && card.Options.Length == (step == Offer ? 3 : 2) &&
        (uint)card.AiOption < (uint)card.Options.Length;

    private static bool TextOrReferral(JsonElement answer) => answer.EnumerateObject().All(field =>
        field.Name is "title" or "consequence" or "next" or "next_days");

    private static bool ValidAnswers(CampaignEventDefinition card, int step)
    {
        for (int i = 0; i < card.Options.Length; i++)
        {
            var choice = card.Options[i];
            if (string.IsNullOrWhiteSpace(choice.Title)) return false;
            bool referral = step == Offer && i < 2;
            bool valid = referral ? choice is { Next.Length: > 0, NextDays: > 0 }
                                  : choice is { Next.Length: 0, NextDays: 0 };
            if (!valid) return false;
        }
        return true;
    }

    private static string[] ReadTopics(JsonElement body)
    {
        var topics = Field(body, "categories");
        if (topics.ValueKind != JsonValueKind.Array || topics.GetArrayLength() == 0) return null;
        var result = new string[topics.GetArrayLength()];
        int index = 0;
        foreach (var topic in topics.EnumerateArray())
        {
            if (topic.ValueKind != JsonValueKind.String) return null;
            string id = topic.GetString();
            if (!MechanicFeatures.ValidId(id)) return null;
            result[index++] = id;
        }
        return result;
    }

    private static float ReadPrice(JsonElement body)
    {
        var price = Field(body, "price_factor");
        return price.ValueKind == JsonValueKind.Number && price.TryGetSingle(out float value) &&
            float.IsFinite(value) ? value : 0;
    }

    internal static CampaignEventDefinition Reply(CampaignEventDefinition root, int index)
    {
        if (root?.Bureau is not { Step: Offer } || index is < 0 or > 1) return null;
        var reply = EventCatalog.Find(root.Options[index].Next);
        return reply?.Bureau?.Step == index + 1 && reply.Era == root.Era ? reply : null;
    }
}

public sealed partial class Nation
{
    // At most one archive per signatory: overlapping pacts cannot sell the same work.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BureauSeat ResearchBureau;
}

public sealed record BureauSeat
{
    public int Customer { get; init; }
    public int Partner { get; init; }
    public string Topic { get; init; }
    public string EventId { get; init; }
    public int Signed { get; init; }
    public int Until { get; init; }
    public int AllianceSince { get; init; }
    public float Baseline { get; init; }
    public float Work { get; init; }
    public int Separation { get; init; } = -1;
    public int Step { get; init; } = -1;

    internal (int Customer, int Partner, int Signed, int Until, string Topic, string EventId) Agreement =>
        (Customer, Partner, Signed, Until, Topic, EventId);
}

// Income moves between two desks, the agreed rate card does not. A changed
// tariff from a mod must not silently alter a quote waiting for signatures.
public readonly record struct BureauTariff
{
    public float Listed { get; init; }
    public float Reference { get; init; }
    public float Minimum { get; init; }
    public float Maximum { get; init; }
    public int Days { get; init; }

    internal static BureauTariff Of(Defines d) => new()
    {
        Listed = d.DiplomaticActCost, Reference = d.DiplomacyReferenceIncome,
        Minimum = d.DiplomacyPriceMinimumScale, Maximum = d.DiplomacyPriceMaximumScale, Days = d.DiplomaticActDays
    };
}

public sealed record BureauCase
{
    public int Customer { get; init; }
    public int Partner { get; init; }
    public string Topic { get; init; }
    public string EventId { get; init; }
    public int Signed { get; init; }
    public int Until { get; init; }
    public int Separation { get; init; }
    public GameDate Date { get; init; }
    public float CustomerWork { get; init; }
    public float PartnerWork { get; init; }
    public float PriceFactor { get; init; }
    public float CivilCost { get; init; }
    public BureauTariff Tariff { get; init; }
    public float Units { get; init; }
    public float Payment { get; init; }
    public int Step { get; init; }
    public int Deadline { get; init; }

    internal (int Customer, int Partner, int Signed, int Until, string Topic, string EventId) Agreement =>
        (Customer, Partner, Signed, Until, Topic, EventId);
    internal int ActionFor(int index) => Step == BureauRule.Offer ? index + 1 : Step;
    internal int Recipient => Step == BureauRule.Offer ? Customer : Partner;
    internal int Decline => Step == BureauRule.Offer ? 2 : 1;
    internal int OrderId(int dailyId) =>
        unchecked(0x20000000 | ((dailyId * 397 + Customer * 37 + Partner * 11 + Signed * 7 + Step) & 0x1fffffff));
}
