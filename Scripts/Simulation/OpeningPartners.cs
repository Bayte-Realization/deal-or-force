// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Countries are read before topology. A faction or movement gets its ID
/// later, when the map is attached. Keep a complete record together until all
/// parties exist, using the same history readers on both sides of that boundary.</summary>
internal sealed class OpeningPartners(Campaign world)
{
    private readonly List<(string Section, string Json)> _links = new();
    private readonly List<WarBootstrap.OpeningWar> _wars = new();
    private HashSet<string> _actors;

    private bool Waiting(string tag, bool bilateral = false)
    {
        if (string.IsNullOrEmpty(tag) || world.NationByTag(tag) is not null) return false;
        // A mod can introduce or activate a movement after the scenario is
        // read. A bilateral record cannot take effect with only one party.
        if (bilateral && tag.Length == 3 && tag.All(char.IsAsciiLetterOrDigit)) return true;
        _actors ??= new HashSet<string>(Factions.All.Select(f => f.Tag).Concat(
            MovementCatalog.All.Where(m => m.StartActive && !m.Template && m.BelongsTo(world)).Select(m => m.Tag)),
            StringComparer.OrdinalIgnoreCase);
        return _actors.Contains(tag);
    }

    private bool Missing(JsonElement value, bool bilateral)
    {
        if (value.ValueKind == JsonValueKind.String) return Waiting(value.GetString(), bilateral);
        if (value.ValueKind != JsonValueKind.Array) return false;
        foreach (var tag in value.EnumerateArray())
            if (tag.ValueKind == JsonValueKind.String && Waiting(tag.GetString(), bilateral)) return true;
        return false;
    }

    private bool MissingPartner(string section, JsonElement row)
    {
        if (row.ValueKind != JsonValueKind.Object) return Missing(row, section == "pacts");
        // Historical groups can deliberately omit countries absent from the roster.
        var bilateral = section switch
        {
            "alliances" => Count("members") == 2,
            "guarantees" => Count("to") == 1,
            "organizations" or "sponsorships" => false,
            _ => true
        };
        foreach (var member in row.EnumerateObject())
        {
            if (member.Name is not ("members" or "by" or "to" or "between" or "parties" or "subject" or "overlord"
                or "owner" or "holder" or "sponsor" or "client" or "war" or "host" or "guest" or "against")) continue;
            if (Missing(member.Value, bilateral)) return true;
        }
        return false;

        int Count(string key) => row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.GetArrayLength() : 0;
    }

    internal bool Defer(string section, JsonElement row)
    {
        if (!MissingPartner(section, row)) return false;
        _links.Add((section, "{\"" + section + "\":[" + row.GetRawText() + "]}"));
        return true;
    }

    internal bool Defer(WarBootstrap.OpeningWar war)
    {
        if (!Waiting(war.Attacker) && !Waiting(war.Defender)) return false;
        _wars.Add(war);
        return true;
    }

    internal void ClearWars()
    {
        _wars.Clear();
        _links.RemoveAll(link => link.Section == "sponsorships");
    }

    internal void ClearDiplomacy() => _links.RemoveAll(link => link.Section is
        "alliances" or "organizations" or "guarantees" or "pacts" or "truces" or "trade_agreements");

    internal void Resolve()
    {
        world.OpeningActors = null;
        if (_links.Count == 0 && _wars.Count == 0) return;
        var errors = new List<string>();
        foreach (var (section, json) in _links)
            if (section is not ("tensions" or "sponsorships"))
                HistoryDataLoader.ApplyDiplomacy(world, json, errors);
        WarBootstrap.Seed(world, _wars);
        foreach (var (section, json) in _links)
            if (section is "tensions" or "sponsorships") ConflictHistory.Apply(world, json, errors);
        foreach (var error in errors) DiagnosticLogs.Write("simulation", "OPENING_PARTNERS " + error);
    }
}
