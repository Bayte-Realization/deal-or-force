// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;

namespace DealOrForce.Simulation;

internal static partial class CountryAtlasNames
{
    // Only the old composer wrote codes instead of a region or numbered directional
    // subdivisions. A literal name containing digits alone is never evidence.
    private static string LegacyCaption(Nation n, string display)
    {
        if (n is { FoundNameKind: "region", CustomName: null or "", FoundNameId.Length: > 0, FoundNameBase.Length: > 0 })
            return BrokenRegion(n, display);
        if (!CountryNames.HasTakeoverRecipe(n) || n.CustomName is not { Length: > 0 } title) return null;
        if (display != title) return null;
        return char.IsAsciiDigit(title[^1]) || title.EndsWith(')') ? Takeover(n, title) : null;
    }

    private static string TakeoverForm(string title, out string stem)
    {
        using var stored = new Loc.StoredNameScope();
        var basis = NationNaming.WithoutFormOfState(title);
        stem = SplitName(basis);
        return stem is null ? null : NationNaming.StoredForm(title, basis);
    }

    private static string Takeover(Nation n, string title)
    {
        var key = TakeoverForm(title, out var stem);
        if (key is null) return null;
        if (DoubleDirection(stem)) return QualifiedIdentity(n);
        if (!KnownPlace(stem)) return null;
        // Keep the form of government where two takeovers inherited the same place.
        if (n.Movement is not null) return null;
        if ((Loc.Language, key) is ("russian", "name.found.republic") &&
            NationNaming.CompassDirection(stem) is { Length: > 0 } side)
            return Loc.Format("name.direction." + side, Loc.Get("Republic"));
        return Loc.Format(key, StoredDirection(stem) ?? Loc.Get(stem));
    }

    // A pre-marker save can also contain a player's title. Do not remove
    // an ordinal from an unrecognized phrase just because it starts with "North".
    private static bool KnownPlace(string stem)
    {
        if (NationNaming.CompassDirection(stem).Length > 0) return true;
        var gap = stem.IndexOf(' ');
        if (gap < 1) return false;
        var root = stem[(gap + 1)..];
        return Loc.TextIn(Loc.DefaultLanguage, root) == root;
    }

    private static bool DoubleDirection(string stem)
    {
        var gap = stem.IndexOf(' ');
        return gap > 0 && NationNaming.CompassDirection(stem[(gap + 1)..]).Length > 0;
    }

    // "Northern Eastern" has no geographic root. Preserve the recorded identity
    // and qualify it with the same government the dossier shows.
    private static string QualifiedIdentity(Nation n)
    {
        if (!Valid(n, n.Name) || Loc.TextIn(Loc.DefaultLanguage, n.Name) != n.Name) return null;
        if (Loc.TextIn(Loc.Language, n.Name) is not { Length: > 0 } own || !GovernmentCatalog.Knows(n.Government)) return null;
        var form = Loc.TextIn(Loc.Language, GovernmentCatalog.Of(n.Government).Name);
        return string.IsNullOrEmpty(form) ? null : own + " · " + form;
    }

    private static string SplitName(string place)
    {
        var cut = place.LastIndexOf(' ');
        if (cut < 1 || !NumberedSuffix(place.AsSpan(cut + 1))) return null;
        return NationNaming.CompassDirection(place[..place.IndexOf(' ')]).Length > 0 ? place[..cut] : null;
    }

    private static bool NumberedSuffix(ReadOnlySpan<char> suffix)
    {
        var parenthesized = suffix.Length is 3 or 4 && suffix[0] == '(' && suffix[^1] == ')';
        if (parenthesized) suffix = suffix[1..^1];
        if (suffix.Length is < 1 or > 2 || suffix[0] == '0') return false;
        return int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) &&
            ordinal >= (parenthesized ? 1 : 2);
    }
}
