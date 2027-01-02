// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

internal static partial class CountryAtlasNames
{
    private static string BrokenRegion(Nation n, string display)
    {
        var place = n.FoundNameBase;
        if (!display.Contains(place, StringComparison.Ordinal)) return null;
        if (Code(place) || HasTagSuffix(n, place)) return Region(n, RegionKey(n.FoundNameId));
        if (SplitName(place) is not { } stem) return null;
        // A split appends the new area number to the source id. Only a
        // confirmed parent with the same compass name can qualify "North".
        if (Valid(n, stem))
            return PartitionSource(n, out _, out _) ? LocalRegion(n, stem) ?? Loc.Get(stem) : null;
        return ParentRegion(n, stem);
    }

    private static bool HasTagSuffix(Nation n, string place) =>
        place.EndsWith(')') && place.EndsWith(" (" + n.Tag + ")", StringComparison.Ordinal);

    private static string ParentRegion(Nation n, string stem)
    {
        var id = n.FoundNameId;
        while (Parent(ref id))
        {
            var key = RegionKey(id);
            var parent = Loc.TextIn(Loc.DefaultLanguage, key);
            if (!string.IsNullOrEmpty(parent) && NationNaming.StripAdministrativeSuffix(parent) == stem)
                return Region(n, key);
        }
        return null;
    }

    private static bool Parent(ref string id)
    {
        var split = id.LastIndexOf('_');
        if (split < 1 || !int.TryParse(id.AsSpan(split + 1), out _)) return false;
        id = id[..split];
        return true;
    }

    // The old region composer used English seat names, even on a translated map.
    // Ask only about the recorded place. Current borders and capitals can have moved.
    private static string LocalRegion(Nation n, string text)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(n.FoundNameId)) return text;
        var key = RegionKey(n.FoundNameId);
        if (RecordedSeat(n, text, key)) return Region(n, key, requireTranslation: true);

        var translated = TranslatedStem(n, text) ?? TranslatedPartition(n);
        if (translated is not null) return translated;
        // Keep a full title where the reader's language has no confirmed short wording.
        return Loc.Language == Loc.DefaultLanguage || text != n.FoundNameBase ? text : null;
    }

    // The title in a dispatch has room for the original split number.
    // The short atlas caption may omit it when its own slot is unique.
    internal static string PartitionTitle(Nation nation, string form)
    {
        // A chronicle can refer to a retired country. Only its archived
        // recipe matters here. Map visibility still requires Eligible.
        if (!HasRecordedSeat(nation)) return null;
        if (!ReadPartition(nation, out var origin, out var format)) return null;
        if (Localize(origin, format) is not { } place) return null;
        var source = nation.FoundNameBase;
        if (SplitName(source) is { } stem) place += source[stem.Length..];
        var key = "name.found." + form;
        return Loc.TextIn(Loc.Language, key) is { Length: > 0 } ? Loc.Format(key, place) : null;
    }

    private static bool HasRecordedSeat(Nation n) =>
        n is { NameConvention: "auto", FoundNameId.Length: > 0 } && (n.SecededFromId >= 0 || n.ReleasedFromId >= 0);

    private static string TranslatedPartition(Nation n) =>
        PartitionSource(n, out var origin, out var format) ? Localize(origin, format) : null;

    private static string TranslatedStem(Nation n, string text)
    {
        if (text == n.FoundNameBase || !char.IsAsciiLetter(text[0])) return null;
        var local = StoredDirection(text);
        return local is not null && NationNaming.WithoutFormOfState(n.FoundNameBase) == text ? local : null;
    }

    private static bool RecordedSeat(Nation n, string text, string key)
    {
        // The composer may already have removed the automatic "Free" prefix.
        if (text != n.FoundNameBase && !Freed(n, text)) return false;
        if (Loc.TextIn(Loc.DefaultLanguage, key) is not { Length: > 0 } source) return false;
        var seat = SecessionEvents.StripAdministrativeSuffix(source);
        if (text == seat) return true;
        if (text != n.Name) return false;
        // The original prefixes distinguished a breakaway from a living namesake.
        // Reserve the shorter place against all other captions before using it.
        return text == "Free " + seat || text == SecessionEvents.IdeologyPrefix(n.StartIdeology) + " " + seat ||
            text == SecessionEvents.IdeologyPrefix(n.Ideology) + " " + seat;
    }

    private static bool Freed(Nation n, string text) => n.Name == n.FoundNameBase &&
        n.Name?.StartsWith("Free ", StringComparison.Ordinal) == true && n.Name.AsSpan(5).SequenceEqual(text);

    // Some old recipes contain a translated literal with a directional word.
    // Require the exact stored name in both catalogues.
    private static string StoredDirection(string text)
    {
        if (Loc.Language == Loc.DefaultLanguage) return null;
        if (ReadDirection(text) is not { } direction) return null;
        return Loc.TextIn(Loc.DefaultLanguage, direction.Root) == direction.Root
            ? Localize(direction.Root, "atlas.direction." + direction.Side) : null;
    }

    private static (string Side, string Root)? ReadDirection(string text)
    {
        var gap = text.IndexOf(' ');
        if (gap < 1 || NationNaming.CompassDirection(text[..gap]) is not { Length: > 0 } side) return null;
        return (side, text[(gap + 1)..]);
    }

    private static string Localize(string key, string format) =>
        Loc.TextIn(Loc.Language, format) is { Length: > 0 } &&
        Loc.TextIn(Loc.Language, key) is { Length: > 0 } place ? Loc.Format(format, place) : null;

    // StatePartition appends an area number to the id, including on later
    // splits. Require the exact name of the source before carrying its side.
    internal static bool PartitionSource(Nation n, out string key, out string format)
    {
        key = format = "";
        if (n is not { FoundNameKind: "region", FoundNameBase.Length: > 0, FoundNameId.Length: > 0 } || !Eligible(n))
            return false;
        return ReadPartition(n, out key, out format);
    }

    private static bool ReadPartition(Nation n, out string key, out string format)
    {
        key = format = "";
        var id = n.FoundNameId;
        if (!Parent(ref id)) return false;
        var place = SplitName(n.FoundNameBase) ?? n.FoundNameBase;
        if (ReadDirection(place) is not { } direction) return false;
        if (!TryParentKey(id, direction.Root, out key)) return false;
        format = "atlas.direction." + direction.Side;
        return true;
    }

    private static bool TryParentKey(string id, string stem, out string key)
    {
        do
        {
            key = RegionKey(id);
            if (MatchesSeat(stem, Loc.TextIn(Loc.DefaultLanguage, key))) return true;
        } while (Parent(ref id));
        return false;
    }

    private static bool MatchesSeat(string stem, string original) => !string.IsNullOrEmpty(original) &&
        (stem == original || stem == SecessionEvents.StripAdministrativeSuffix(original));

    private static string RegionKey(string id) => "region." + id + ".name";

    private static string Region(Nation n, string key, bool requireTranslation = false)
    {
        if (requireTranslation && Loc.TextIn(Loc.Language, key) is not { Length: > 0 }) return null;
        if (!Loc.TryGet(key, out var current)) return null;
        var place = NationNaming.StripAdministrativeSuffix(current);
        // "Northern District" still identifies its own region. "Northern" alone does not.
        return Valid(n, place) ? place : Valid(n, current) ? current : null;
    }
}
