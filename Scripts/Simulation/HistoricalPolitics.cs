using System;

namespace DealOrForce.Simulation;

// Keep catalogue indices and saved party IDs stable. The scenario's existing
// availability tables decide which entries can take part in the current era.
internal static class HistoricalPolitics
{
    internal static bool Active(Campaign c) => c?.HistoricalEra is { Continuous: true } ||
        c?.ScenarioMeta?.EraSet == EraSets.DefaultSetId &&
        c.ScenarioFlags?.Contains(ScenarioWorld.AuthoritativeProvinces) == true;

    // A mod may restrict political choices without installing an era clock.
    // Rules for buildings, units, etc. must not opt a world into party repair.
    internal static bool HasLimits(Campaign c) => Active(c) ||
        c is not null && Availability.HasRules &&
        (Availability.CountOf(Availability.Ideologies) != 0 || Availability.CountOf(Availability.Governments) != 0);

    internal static bool Allows(Campaign c, Nation n, string id) =>
        c is null || Availability.Allowed(c, n, Availability.Ideologies, id);

    // Opening history and a save use the same fallback, without triggering a
    // change of government, an election or the side effects of a political order.
    internal static void NormalizeRegime(Campaign c, Nation n)
    {
        n.Government = Government(c, n, n.Government);
        n.Ideology = Ideology(c, n, n.Ideology);
    }

    internal static void NormalizeOpening(Campaign c)
    {
        if (!HasLimits(c)) return;
        foreach (var n in c.Nations) NormalizeRegime(c, n);
    }

    internal static string Refusal(Campaign c, Nation n, string government, string ideology)
    {
        if (!string.IsNullOrEmpty(government) && government != n.Government)
        {
            var reason = Availability.Refusal(c, n, Availability.Governments, government);
            if (reason.Length > 0) return reason;
        }
        return !string.IsNullOrEmpty(ideology) && ideology != n.Ideology
            ? Availability.Refusal(c, n, Availability.Ideologies, ideology) : "";
    }

    internal static string Government(Campaign c, Nation n, string desired)
    {
        if (string.IsNullOrEmpty(desired) || Availability.Allowed(c, n, Availability.Governments, desired))
            return desired;
        if (GovernmentCatalog.Knows(n.Government) && Availability.Allowed(c, n, Availability.Governments, n.Government))
            return n.Government;
        // Recover the country's own opening institution first. A party from an
        // older save cannot choose a court's form before parties exist.
        if (GovernmentCatalog.Knows(n.StartGovernment) &&
            Availability.Allowed(c, n, Availability.Governments, n.StartGovernment)) return n.StartGovernment;
        if (c.FeatureEraOpen("parties") && n.Parties?.Parties is { } parties)
            foreach (var party in parties)
                if (party.Role == PartyRole.Ruling && GovernmentCatalog.Knows(party.Platform) &&
                    Availability.Allowed(c, n, Availability.Governments, party.Platform)) return party.Platform;
        if (GovernmentCatalog.Knows("absolute_monarchy") &&
            Availability.Allowed(c, n, Availability.Governments, "absolute_monarchy")) return "absolute_monarchy";
        foreach (var form in GovernmentCatalog.All)
            if (Availability.Allowed(c, n, Availability.Governments, form.Id)) return form.Id;
        return n.Government;
    }

    internal static string Ideology(Campaign c, Nation n, string desired)
    {
        if (string.IsNullOrEmpty(desired) || Availability.Allowed(c, n, Availability.Ideologies, desired))
            return desired;
        var old = IdeologyCatalog.Of(desired);
        string closest = null;
        float distance = float.PositiveInfinity;
        foreach (var entry in IdeologyCatalog.All)
        {
            if (!Availability.Allowed(c, n, Availability.Ideologies, entry.Id)) continue;
            float delta = PoliticsCore.IdeologicalDistance(old, entry);
            if (delta < distance || delta == distance && string.CompareOrdinal(entry.Id, closest) < 0)
            {
                closest = entry.Id;
                distance = delta;
            }
        }
        return closest ?? n.Ideology;
    }
}
