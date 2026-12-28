// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioHistoryDraft
{
    // A patron is part of the founding record. A sponsorship supplies a specific war
    // and may coexist with patronage by the same country. Never edit one via the other.
    internal sealed record Patronage(Party Faction, string Country)
    {
        internal bool Active => Faction.Patrons.Contains(Country, StringComparer.OrdinalIgnoreCase);
        internal string Partner(string actor) => Same(Faction.Tag, actor) ? Country : Faction.Tag;
    }

    internal Patronage PatronBetween(string left, string right)
    {
        var country = Countries.FirstOrDefault(c => Same(c.Tag, left) || Same(c.Tag, right)).Tag;
        if (country is null) return null;
        var partner = Same(country, left) ? right : left;
        var faction = AdditionalParties().FirstOrDefault(p => p.Row is not null && Same(p.Tag, partner));
        return faction is null ? null : new(faction, country);
    }

    internal IEnumerable<Patronage> PatronsFor(string actor)
    {
        foreach (var party in AdditionalParties())
        foreach (var tag in party.Patrons.Distinct(StringComparer.OrdinalIgnoreCase))
            if (Same(actor, party.Tag) || Same(actor, tag)) yield return new(party, tag.ToUpperInvariant());
    }

    internal void SetPatron(Patronage original, bool add)
    {
        if (NeutralStart) throw new InvalidDataException(Loc.Get("scenario.sheet.neutral_action"));
        if (original is null) throw new InvalidDataException(Loc.Get("scenario.patron.choose"));
        var (party, country) = original;
        // A raw edit, a different active definition or another change in this file
        // invalidates the selection. Never redirect a pending removal to another row.
        if (PatronBetween(country, party.Tag) != original || original.Active == add) throw StaleLink();
        if (StructuredData.IsYaml(party.Path) || !_documents.TryGetValue(party.Path, out var raw))
            throw new InvalidDataException(Loc.Format("scenario.sheet.edit_raw_fmt", party.Path));

        var tags = party.Patrons.ToList();
        if (party.Row.TryGetPropertyValue("patrons", out var value) &&
            (value is not JsonArray list || list.Count != tags.Count ||
             tags.Distinct(StringComparer.OrdinalIgnoreCase).Count() != tags.Count))
            throw new InvalidDataException(Loc.Format("scenario.patron.repair", party.Tag, Path.GetFileName(party.Path)));

        var row = ScenarioJsonFields.RowText(raw, "factions", party.Index).Row;
        var edited = add
            ? ScenarioJsonFields.Append(row, "patrons", [country])
            : ScenarioJsonFields.RemoveItem(row, "patrons", tags.FindIndex(tag => Same(tag, country)));
        var next = ScenarioJsonFields.ReplaceItem(raw, "factions", party.Index, edited);
        ValidateText(party.Path, next);
        SetText(party.Path, next);
    }
}
