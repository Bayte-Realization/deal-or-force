// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

/// <summary>A possible atlas caption. Diplomatic titles and recorded names keep their own wording.</summary>
internal static partial class CountryAtlasNames
{
    // Do not infer identity from a recycled tag or the previous owner of a secession.
    internal static bool Eligible(Nation n)
    {
        if (n is not { RetiredDay: < 0, FactionId: null or "" }) return false;
        if (n.Movement is not null && !SettledTakeover(n)) return false;
        return n.FoundNameKind switch
        {
            "region" => n.NameConvention == "auto" && (n.SecededFromId >= 0 || n.ReleasedFromId >= 0),
            null or "" => n is { SecededFromId: < 0, ReleasedFromId: < 0, RevoltParentId: < 0 },
            _ => n.NameConvention is "" or "auto" or "historic"
        };
    }

    private static bool SettledTakeover(Nation n) =>
        n.Movement is { Landless: false, Dissolved: false } && CountryNames.HasTakeoverRecipe(n);

    internal static string Candidate(Nation n, string title)
    {
        if (string.IsNullOrEmpty(title) || !Eligible(n)) return null;
        if (n is { ExplicitCampaignName: true } or { FormedNationId.Length: > 0 }) return null;
        // A saved tag recipe can still abbreviate to the previous dynasty.
        if (n.FoundNameKind == "tag" && FormerCrownTitles.Display(n, StateEvolution.Current(n)) is not null) return null;
        return LegacyCaption(n, title) ?? Abbreviate(n, title);
    }

    private static string Abbreviate(Nation n, string title)
    {
        if (title.Length < 14 || n.Movement is not null) return null;
        if (!string.IsNullOrWhiteSpace(n.CustomName)) return null;
        var shortName = ShortName(n, title);
        return Valid(n, shortName) && shortName.Length <= title.Length - 3 ? shortName : null;
    }

    private static string ShortName(Nation n, string title)
    {
        var name = n.FoundNameKind switch
        {
            // A people's homeland can belong to a different state. Keep the actual
            // political name for polities named after a people, even on a small map.
            "region" or "land" or "direction" or "tag" => NationNaming.Render(null, n, true),
            null or "" => HistoricalCountryTitles.Caption(n, title),
            _ => null
        };
        if (n.FoundNameKind == "region") return LocalRegion(n, name);
        if (n.FoundNameKind == "tag" && string.Equals(name, n.FoundNameId, StringComparison.OrdinalIgnoreCase))
            return null;
        return name;
    }

    private static bool Valid(Nation n, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || string.Equals(text, n.Tag, StringComparison.OrdinalIgnoreCase)) return false;
        if (NationNaming.LooksLikeKey(text) || Code(text)) return false;
        if (NationNaming.CompassDirection(text).Length > 0) return false;
        return n.FoundNameKind != "region" || Loc.Language != "russian" || !BareAdjective(text);
    }

    private static bool BareAdjective(string text) => text.EndsWith("ский", StringComparison.OrdinalIgnoreCase) ||
        text.EndsWith("цкий", StringComparison.OrdinalIgnoreCase);

    private static bool Code(ReadOnlySpan<char> value) => value is { Length: 3 } &&
        char.IsAsciiLetterUpper(value[0]) && (char.IsAsciiLetterUpper(value[1]) || char.IsAsciiDigit(value[1])) &&
        char.IsAsciiDigit(value[2]);


    /// <summary>Reserve complete titles as well as all proposals before drawing any anchor.</summary>
    internal sealed class Choices
    {
        private struct Claim
        {
            public bool FullTitle;
            public int Offers;
            public string Repair;
        }

        private readonly Dictionary<string, Claim> _uses = new(StringComparer.Create(
            CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace));

        public void Clear() => _uses.Clear();

        public void Reserve(string title, string candidate)
        {
            if (!string.IsNullOrWhiteSpace(title))
            {
                ref var own = ref CollectionsMarshal.GetValueRefOrAddDefault(_uses, title.Trim(), out _);
                own.FullTitle = true;
            }
            if (string.IsNullOrWhiteSpace(candidate)) return;
            ref var proposal = ref CollectionsMarshal.GetValueRefOrAddDefault(_uses, candidate.Trim(), out _);
            proposal.Offers++;
            // A unique recovered place can rescue "Republic of PR9" while a
            // namesake keeps "Republic of Salyan". A real full title always wins.
            if (title is [.., ' ', _, _, _] && Code(title.AsSpan(^3)))
                proposal.Repair = proposal.Repair is null ? title : "";
        }

        public string Choose(string title, string candidate)
        {
            if (candidate is null || !_uses.TryGetValue(candidate.Trim(), out var claim)) return title;
            if (claim.FullTitle) return title;
            return claim.Offers == 1 || claim.Repair == title ? candidate : title;
        }
    }
}
