// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public static partial class HistoryDataLoader
{
    // One writer for the starting regime. An opening dependency can inherit
    // both fields without simulating an election or a coup on the first day.
    internal static void SetStartingPolitics(Nation nation, string government, string ideology)
    {
        if (government is not null) nation.Government = government;
        if (ideology is not null) nation.Ideology = ideology;
    }

    private static void ReadPolitics(Nation nation, JsonElement value, List<string> errors)
    {
        var government = StringField(value, "government");
        if (government is not null && !GovernmentCatalog.Knows(government))
        {
            errors?.Add($"{nation.Tag}: no form of government called '{government}'.");
            government = null;
        }
        var ideology = StringField(value, "ideology");
        if (ideology is not null && !IdeologyCatalog.Knows(ideology))
        {
            errors?.Add($"{nation.Tag}: no ideology called '{ideology}'.");
            ideology = null;
        }
        SetStartingPolitics(nation, government, ideology);
        if (value.TryGetProperty("primary_cultures", out var primary) && primary.ValueKind == JsonValueKind.Array)
            DemographyCatalog.Declare(nation.Tag, primary.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()));
    }

    private static void ReadLaws(Nation nation, JsonElement value, List<string> errors)
    {
        if (!value.TryGetProperty("laws", out var laws) || laws.ValueKind != JsonValueKind.Array) return;
        foreach (var item in laws.EnumerateArray())
        {
            var id = item.ValueKind == JsonValueKind.String ? item.GetString() : "";
            if (PoliticalPolicyCatalog.Find(id) is not { Scope: "nation" } law)
            {
                errors?.Add($"{nation.Tag}: no country-wide law called '{id}'.");
                continue;
            }
            nation.Laws[PoliticalPolicies.Slot(law)] = new AdoptedLaw { Id = law.Id, AdoptedDay = 0 };
            NationalModifiers.Invalidate(nation);
        }
    }

    private static string StringField(JsonElement value, string key) =>
        value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;

    private static void ReadCabinet(Nation nation, JsonElement value)
    {
        nation.HeadOfStateName = StringField(value, "head_of_state") ?? nation.HeadOfStateName;
        nation.HeadOfStateTrait = StringField(value, "head_of_state_trait") ?? nation.HeadOfStateTrait;
        nation.HeadOfGovernmentName = StringField(value, "head_of_government") ?? nation.HeadOfGovernmentName;
        nation.HeadOfGovernmentTrait = StringField(value, "head_of_government_trait") ?? nation.HeadOfGovernmentTrait;
        if (value.TryGetProperty("head_of_state_birth_year", out var state) &&
            state.ValueKind == JsonValueKind.Number && state.TryGetInt32(out var birth)) nation.HeadOfStateBirthYear = birth;
        if (value.TryGetProperty("head_of_government_birth_year", out var head) &&
            head.ValueKind == JsonValueKind.Number && head.TryGetInt32(out var year)) nation.HeadOfGovernmentBirthYear = year;
        if (!value.TryGetProperty("cabinet", out var cabinet) || cabinet.ValueKind != JsonValueKind.Object) return;
        foreach (var item in cabinet.EnumerateObject())
            if (item.Value.ValueKind == JsonValueKind.String && item.Value.GetString() is { Length: > 0 } id)
                nation.Cabinet[item.Name] = id;
    }

    private static void ReadPolicyRates(Nation nation, JsonElement value)
    {
        if (value.TryGetProperty("policy_rates", out var rates) && rates.ValueKind == JsonValueKind.Object)
            foreach (var rate in rates.EnumerateObject()) ApplyRate(nation, rate);
        // Old mods write individual policy names at the top level, overriding
        // their policy_rates entry. Leave reserved country fields to their own rules.
        foreach (var field in value.EnumerateObject())
        {
            if (field.Value.ValueKind != JsonValueKind.Number || field.Name is
                "tax_rate" or "military_spending" or "treasury" or "public_debt" or "credit_confidence" or
                "gdp" or "population" or "literacy" or "urbanisation" or "agriculture" or "standard_of_living" or
                "stability" or "war_support" or "prestige" or "manpower" or "head_of_state_birth_year" or
                "head_of_government_birth_year") continue;
            ApplyRate(nation, field);
        }
    }

    private static void ApplyRate(Nation nation, JsonProperty property)
    {
        if (property.Value.ValueKind != JsonValueKind.Number ||
            !property.Value.TryGetSingle(out var rate) || !float.IsFinite(rate)) return;
        if (BudgetCore.Find(property.Name) is { PlayerSet: true } line && !BudgetCore.IsKeyRate(line))
            BudgetCore.SetRate(nation, line, rate);
    }
}
