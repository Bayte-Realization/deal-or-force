namespace DealOrForce.Simulation;

/// <summary>Province counts on the proposed border and in the settlement that was signed.</summary>
internal static class PeaceProvinceText
{
    // Language packs from before counted treaty clauses still supply the entire line.
    // A partial pack may supply just one form and keep its existing wording for the rest.
    private static string Clause(string key, string legacy, int count)
    {
        var selected = Plural.Key(key, count);
        if (Loc.IsTranslated(selected) && Loc.Has(selected)) return selected;
        return Loc.IsTranslated(legacy) ? legacy : selected;
    }

    internal static string Received(string country, int count, string regions) =>
        Loc.Format(Clause("peace.transfer.received", "{0} received {1} provinces in {2}", count),
            country, count, regions);

    internal static string Took(string country, int count, string regions) =>
        Loc.Format(Clause("peace.transfer.took", "{0} took {1} provinces in {2}", count),
            country, count, regions);

    internal static string Takes(string country, int count, string regions) =>
        Loc.Format(Clause("peace.transfer.takes", "{0} takes {1} provinces: {2}.", count),
            country, count, regions);

    internal static string Receives(string country, int count) =>
        Loc.Format(Clause("peace.transfer.receives", "{0} receives {1} provinces.", count), country, count);

    internal static string Border(int count, int added, int removed) => added + removed > 0
        ? Loc.Format(Clause("peace.border.rounded",
            "Treaty border: {0} provinces · {1} added, {2} released by region rounding.", count),
            count, added, removed)
        : Loc.Format(Clause("peace.border.drawn", "Treaty border: {0} provinces, as drawn.", count), count);
}
