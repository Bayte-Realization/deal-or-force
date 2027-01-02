// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

public static partial class NationNaming
{
    // A snapshot can be displayed without the campaign's map. Only translate a
    // stored regional name when the current catalogue still has the same base.
    private static string RegionalCaption(Nation nation)
    {
        var stored = CountryNames.SanitizeRisingText(nation.FoundNameBase);
        if (Loc.StoringName || Loc.Language == Loc.DefaultLanguage || string.IsNullOrEmpty(nation.FoundNameId))
            return stored;
        var key = $"region.{nation.FoundNameId}.name";
        var original = Loc.TextIn(Loc.DefaultLanguage, key);
        if (string.IsNullOrEmpty(original) || StripAdministrativeSuffix(original) != stored) return stored;
        var local = Loc.TextIn(Loc.Language, key);
        return string.IsNullOrEmpty(local) ? stored : StripAdministrativeSuffix(local);
    }

    // A rival may share a seat with the first breakaway. A bare regional
    // translation would silently give the two countries the same title.
    private static string QualifiedSeat(Nation nation, string form)
    {
        if (nation is not { FoundNameKind: "region", ExplicitCampaignName: false }) return null;
        if (Loc.StoringName || Loc.Language == Loc.DefaultLanguage) return null;
        if (nation.FoundNameBase?.Contains(' ') != true) return null;
        if (CountryAtlasNames.PartitionTitle(nation, form) is { } partition) return partition;
        if (nation.Name != nation.FoundNameBase) return null;
        var prefix = SecessionEvents.IdeologyPrefix(nation.StartIdeology);
        if (!nation.Name.StartsWith(prefix + " ", StringComparison.Ordinal)) return null;
        return LocalSeatTitle(nation, prefix, form);
    }

    private static string LocalSeatTitle(Nation nation, string prefix, string form)
    {
        var key = "region." + nation.FoundNameId + ".name";
        var original = Loc.TextIn(Loc.DefaultLanguage, key);
        if (string.IsNullOrEmpty(original)) return null;
        if (nation.Name != prefix + " " + StripAdministrativeSuffix(original)) return null;
        var local = Loc.TextIn(Loc.Language, key);
        if (string.IsNullOrEmpty(local)) return null;
        var title = "name.found." + form;
        var modifier = $"name.seat.{GenderOf(form)}.{prefix}";
        if (Loc.TextIn(Loc.Language, modifier) is not { Length: > 0 }) return null;
        if (Loc.TextIn(Loc.Language, title) is not { Length: > 0 }) return null;
        return Loc.Format(modifier, Loc.Format(title, StripAdministrativeSuffix(local)));
    }

    // Only the exact automatic title of a known predecessor is a template.
    // The form is the one chosen at takeover, even if the government has changed.
    internal static string TakeoverCaption(Nation nation)
    {
        if (Loc.StoringName || Loc.Language == Loc.DefaultLanguage || nation.ExplicitCampaignName) return "";
        string form;
        using (new Loc.StoredNameScope())
        {
            var basis = WithoutFormOfState(CountryNames.Of(nation.FoundNameId));
            form = StoredForm(nation.CustomName, basis);
        }
        if (form is null) return "";
        var local = WithoutFormOfState(CountryNames.Of(nation.FoundNameId));
        return IsCompleteTitle(local) ? local : Loc.Format(form, local);
    }

    internal static string StoredForm(string title, string basis)
    {
        if (string.IsNullOrEmpty(basis)) return null;
        foreach (var key in StateFormKeys)
        {
            var template = Loc.RawText(key);
            if (template is null || template.Length + basis.Length - 3 != title.Length) continue;
            if (Loc.Format(key, basis) == title) return key;
        }
        return null;
    }
}
