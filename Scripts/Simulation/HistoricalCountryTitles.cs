// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>Presentation only. A shared tag does not establish a shared identity across rosters.</summary>
internal static class HistoricalCountryTitles
{
    internal static string OpeningKey(string name, string year)
    {
        if (year == ScenarioHistory.BaseFolder) return name;
        string dated = name + "." + year;
        return Loc.Has(dated) ? dated : name;
    }

    private static string RosterTitle(Nation n, string key)
    {
        if (Loc.TextIn(Loc.DefaultLanguage, key) != n.Name) return null;
        return Loc.TryCountryNameOverride(key, out _) ? null : Loc.TextIn(Loc.Language, key);
    }

    internal static string Caption(Nation n, string title)
    {
        if (!CountryNames.HasOpeningIdentity(n) || string.IsNullOrEmpty(n.Tag)) return null;
        if (CountryNames.Variants.ContainsKey(n.Tag)) return null;
        var year = ScenarioHistory.IdentityFolder;
        if (year is not ("1619" or "1854" or ScenarioHistory.BaseFolder)) return null;
        var stem = "country." + n.Tag;
        if (RosterTitle(n, OpeningKey(stem + ".name", year)) != title) return null;
        return NeutralName(n, stem, year, title);
    }

    private static string NeutralName(Nation n, string stem, string year, string title)
    {
        var neutral = stem + ".style.national.name";
        var lang = Loc.Language;
        var basis = Loc.TextIn(lang, stem + ".map." + year) ?? Loc.TextIn(lang, neutral + "." + year)
            ?? Loc.TextIn(lang, neutral);
        if (basis is not null) return basis;
        if (year == ScenarioHistory.BaseFolder)
            return Loc.TextIn(lang, stem + ".short_name") ?? Loc.TextIn(lang, stem + ".map");

        // Carry over a stem only for the same original AND translated title.
        return year == "1854" && RosterTitle(n, stem + ".name.1619") == title
            ? Loc.TextIn(lang, neutral + ".1619") : null;
    }

    private static bool IsOriginalCountry(Nation n) => n is
    {
        Tag.Length: > 0, StartGovernment.Length: > 0, FoundNameKind: null or "",
        FormedNationId: null or "", CustomName: null or "", ExplicitCampaignName: false,
        Movement: null, SecededFromId: < 0, ReleasedFromId: < 0, RevoltParentId: < 0, FactionId: null or ""
    };

    // A literal in an old report may be the English title stored by the
    // roster. Never substitute today's form of government or a recycled tag.
    internal static string Recorded(Campaign c, Nation n, string stored)
    {
        var fallback = CountryNames.Recorded(stored);
        if (!MatchesRoster(c, n, stored)) return fallback;
        if (string.IsNullOrEmpty(stored) || Loc.Has(stored)) return fallback;
        var stem = "country." + n.Tag;
        var key = OpeningKey(stem + ".name", c.IdentityFolder);
        if (key == stem + ".name" && !HasDatedStem(stem, c.IdentityFolder)) return fallback;
        return RosterTitle(n, key) is { Length: > 0 } translated ? translated : fallback;
    }

    private static bool MatchesRoster(Campaign c, Nation n, string stored)
    {
        if (c?.IdentityFolder is not ("1619" or "1854") || !IsOriginalCountry(n)) return false;
        return stored == n.Name && !CountryNames.Variants.ContainsKey(n.Tag);
    }

    private static bool HasDatedStem(string stem, string year) =>
        Loc.TextIn(Loc.DefaultLanguage, stem + ".map." + year) is { Length: > 0 } ||
        Loc.TextIn(Loc.DefaultLanguage, stem + ".style.national.name." + year) is { Length: > 0 };

    // Entries on both sides of a reform may share a date and a stored name.
    // Identify the opening once without assigning a title to a particular event.
    internal static string Chronicle(Campaign campaign, Nation n)
    {
        if (campaign?.IdentityFolder is not ("1619" or "1854") || !IsOriginalCountry(n)) return "";
        if (CountryNames.HasOpeningIdentity(n) || CountryNames.Variants.ContainsKey(n.Tag)) return "";
        var title = RosterTitle(n, "country." + n.Tag + ".name." + campaign.IdentityFolder);
        if (string.IsNullOrEmpty(title) || title == n.DisplayName) return "";
        return CampaignChronicle.YearOfDay(campaign, 0).ToString(Loc.Culture) + " · " + title;
    }

    private static bool Different(string first, string second) =>
        !string.IsNullOrEmpty(first) && !string.IsNullOrEmpty(second) && first != second;

    // An undated title can be the 1619 roster's only title for this tag.
    private static bool HasLaterTitle(string key, out string opening)
    {
        var laterKey = key + ".1854";
        opening = Loc.TextIn(Loc.DefaultLanguage, laterKey);
        if (!Different(Loc.TextIn(Loc.DefaultLanguage, key), opening)) return false;
        if (!string.IsNullOrEmpty(Loc.TextIn(Loc.DefaultLanguage, key + ".1619"))) return false;
        return !Loc.TryCountryNameOverride(key, out _) && !Loc.TryCountryNameOverride(laterKey, out _);
    }

    // Only after player-specific and political forms have been tried.
    internal static string ReformedIdentity(Nation nation, string id)
    {
        if (ScenarioHistory.IdentityFolder != "1854") return null;
        var neutral = id + ".style.national.name.";
        var currentKey = neutral + "1854";
        var current = Loc.TextIn(Loc.DefaultLanguage, currentKey);
        if (!Different(current, Loc.TextIn(Loc.DefaultLanguage, neutral + "1619"))) return null;
        if (!HasLaterTitle(id + ".name", out var opening)) return null;
        if (nation.Name != opening) return RestoredName(nation);
        return Loc.TextIn(Loc.Language, currentKey) is { Length: > 0 } own ? own : current;
    }

    // A restored country can instead have a third, literal name in an old save.
    private static string RestoredName(Nation nation)
    {
        if (string.IsNullOrWhiteSpace(nation.Name) || nation.Name == nation.Tag) return null;
        return NationNaming.LooksLikeKey(nation.Name) ? null : CountryNames.Recorded(nation.Name);
    }
}
