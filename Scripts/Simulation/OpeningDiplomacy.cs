// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Apply a single diplomacy file in a stable order, regardless of key order in the mod.</summary>
internal sealed class OpeningDiplomacy(Campaign world, List<string> errors)
{
    internal void Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        OpeningTreaties.Apply(world, root, errors);
        foreach (var bloc in Rows(root, "alliances")) Alliance(bloc);
        if (world.FeatureEnabled("organizations"))
            foreach (var body in Rows(root, "organizations")) Organization(body);
        foreach (var entry in Rows(root, "guarantees")) Guarantee(entry);
        foreach (var pair in Rows(root, "pacts", JsonValueKind.Array)) NonAggression(pair);
        foreach (var entry in Rows(root, "subjects")) Subject(entry);
        foreach (var entry in Rows(root, "arrangements")) LandArrangementSystem.FromHistory(world, entry, errors);
        foreach (var row in Rows(root, "rivalries")) Memory(row, "historic_rivalry", "rivalries");
        foreach (var row in Rows(root, "friendships")) Memory(row, "historic_friendship", "friendships");
    }

    private IEnumerable<JsonElement> Rows(JsonElement root, string key, JsonValueKind kind = JsonValueKind.Object)
    {
        if (!root.TryGetProperty(key, out var array) || array.ValueKind != JsonValueKind.Array) yield break;
        foreach (var entry in array.EnumerateArray())
            if (entry.ValueKind == kind && world.OpeningActors?.Defer(key, entry) != true) yield return entry;
    }

    private static string Text(JsonElement entry, string key, string fallback = "") =>
        entry.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : fallback;

    // Unavailable members of a historical organisation are deliberately omitted.
    private List<int> Members(JsonElement array, string context = null)
    {
        var ids = new List<int>();
        if (array.ValueKind != JsonValueKind.Array) return ids;
        foreach (var member in array.EnumerateArray())
        {
            var tag = member.ValueKind == JsonValueKind.String ? member.GetString() : "";
            var nation = world.NationByTag(tag);
            if (nation is not null) ids.Add(nation.Id);
            else if (context is not null) errors?.Add($"Unknown country '{tag}' {context}.");
        }
        return ids;
    }

    private void Alliance(JsonElement bloc)
    {
        if (!bloc.TryGetProperty("members", out var members)) return;
        var ids = Members(members, "in an alliance");
        if (ids.Count > 2 && world.FeatureEnabled("organizations") && Text(bloc, "name", null) is { } name &&
            InternationalOrganizations.Seed(world, name, "collective_defence", ids) is not null) return;
        for (var one = 0; one < ids.Count; one++)
        for (var two = one + 1; two < ids.Count; two++)
        {
            if (ids[one] == ids[two]) continue;
            var pair = CampaignDiplomacy.Get(world, ids[one], ids[two]);
            pair.Stance = DiplomaticStance.Allied;
            pair.AllianceSinceDay = world.ElapsedDays;
            OpinionSystem.Remember(world, pair, "alliance");
        }
    }

    private void Organization(JsonElement body)
    {
        if (Text(body, "name", null) is not { } title || !body.TryGetProperty("members", out var roster)
            || roster.ValueKind != JsonValueKind.Array) return;
        var charter = Text(body, "charter", "cooperation");
        var ids = Members(roster);
        var founded = InternationalOrganizations.Seed(world, title, charter, ids);
        if (founded is null)
            errors?.Add($"Organization '{title}' could not be founded ({charter}, {ids.Count} members).");
        else if (Text(body, "doctrine", null) is { } doctrine)
            founded.DoctrineId = doctrine;
    }

    private void Guarantee(JsonElement entry)
    {
        if (Text(entry, "by", null) is not { } tag) return;
        if (world.NationByTag(tag) is not { } guarantor)
        {
            errors?.Add($"Unknown country '{tag}' guaranteeing somebody.");
            return;
        }
        if (!entry.TryGetProperty("to", out var targets)) return;
        foreach (var sheltered in Members(targets, "being guaranteed"))
        {
            if (sheltered == guarantor.Id)
            {
                errors?.Add($"Unknown country '{tag}' being guaranteed.");
                continue;
            }
            var pair = CampaignDiplomacy.Get(world, guarantor.Id, sheltered);
            if (guarantor.Id == pair.A) pair.GuaranteeByA = true;
            else pair.GuaranteeByB = true;
            world.NoteAllianceChange();
            OpinionSystem.Remember(world, pair, "guaranteed_us");
        }
    }

    private void NonAggression(JsonElement pair)
    {
        var ids = Members(pair, "in a pact");
        if (ids.Count != 2 || ids[0] == ids[1]) return;
        var relation = CampaignDiplomacy.Get(world, ids[0], ids[1]);
        relation.NonAggressionPact = true;
        OpinionSystem.Remember(world, relation, "non_aggression_pact");
    }

    private void Subject(JsonElement entry)
    {
        var overlordTag = Text(entry, "overlord");
        var subjectTag = Text(entry, "subject");
        var kind = Text(entry, "type");
        var overlord = world.NationByTag(overlordTag);
        var subject = world.NationByTag(subjectTag);
        if (overlord is null || subject is null || overlord.Id == subject.Id)
        {
            errors?.Add($"Unknown or identical countries '{overlordTag}' and '{subjectTag}' in subjects.");
            return;
        }
        if (!SubjectCatalog.Knows(kind))
        {
            errors?.Add($"No such kind of dependency as '{kind}' for {subjectTag}.");
            return;
        }
        if (overlord.AnswersTo(subject.Id)) return;
        var tenure = world.Defines.OpeningSubjectTenureDays;
        if (entry.TryGetProperty("tenure_days", out var written) && written.ValueKind == JsonValueKind.Number &&
            written.TryGetInt32(out var days)) tenure = days;
        subject.OverlordId = overlord.Id;
        subject.SubjectType = kind;
        subject.SubjectSinceDay = world.ElapsedDays - Math.Clamp(tenure, 0, 365000);
        subject.LibertyDesire = 0;
        if (SubjectCatalog.Of(kind) is { SharesOverlordPolitics: true })
            HistoryDataLoader.SetStartingPolitics(subject, overlord.Government, overlord.Ideology);
        OpinionSystem.Remember(world, CampaignDiplomacy.Get(world, overlord.Id, subject.Id), "historic_friendship");
    }

    private void Memory(JsonElement row, string reason, string context)
    {
        if (!row.TryGetProperty("between", out var between)) return;
        var ids = Members(between, "in " + context);
        if (ids.Count != 2 || ids[0] == ids[1] || OpinionCatalog.Find(reason) is not { } rule) return;
        var scale = 1f;
        if (row.TryGetProperty("opinion", out var wanted) && wanted.ValueKind == JsonValueKind.Number &&
            MathF.Abs(rule.Opinion) > .001f) scale = (float)wanted.GetDouble() / rule.Opinion;
        if (!float.IsFinite(scale) || scale < 0)
        {
            errors?.Add($"Invalid historical opinion in {context}.");
            return;
        }
        var pair = scale > 0 ? CampaignDiplomacy.Get(world, ids[0], ids[1]) : CampaignDiplomacy.Peek(world, ids[0], ids[1]);
        if (pair is null) return;
        if (scale > 0) OpinionSystem.Remember(world, pair, reason, scale);
        // OpinionReason.Scale == 0 means the default weight in old saves. An explicit
        // zero in a history file removes this reason without touching unrelated terms.
        else if (!OpinionSystem.Forget(world, pair, reason, settle: true)) return;
        if (pair.Stance is DiplomaticStance.Allied or DiplomaticStance.AtWar) return;
        if (scale == 0 && pair.Stance == (rule.Opinion > 0 ? DiplomaticStance.Friendly : DiplomaticStance.Rival))
            pair.Stance = DiplomaticStance.Neutral;
        if (pair.Opinion <= world.Defines.AiRivalryThreshold) pair.Stance = DiplomaticStance.Rival;
        else if (pair.Opinion >= world.Defines.AiFriendshipThreshold && pair.Stance == DiplomaticStance.Neutral)
            pair.Stance = DiplomaticStance.Friendly;
    }
}
