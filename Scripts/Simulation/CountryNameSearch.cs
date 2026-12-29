// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;

namespace DealOrForce.Simulation;

/// <summary>One query over visible countries. Never load a language or retain its rows for the next search.</summary>
internal sealed class CountryNameSearch
{
    private readonly string _query;
    private readonly bool _ascii;
    private readonly CountrySearchRows _rows;
    private int _position;
    private readonly IReadOnlyDictionary<string, string>[] _tables;

    internal CountryNameSearch(string query, Campaign campaign = null)
    {
        _query = query.Trim();
        _ascii = System.Text.Ascii.IsValid(_query);
        _rows = campaign?.Caches.CountrySearchRows ?? new CountrySearchRows();
        _rows.Begin();
        _tables = Loc.LoadedNameTables();
    }

    private bool Contains(string text) => !string.IsNullOrEmpty(text) &&
        (text.Contains(_query, StringComparison.OrdinalIgnoreCase) ||
         (!_ascii || !System.Text.Ascii.IsValid(text)) &&
         CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, _query,
             CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);

    private bool Translated(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        foreach (var table in _tables)
            if (table.TryGetValue(key, out var value) && Contains(value)) return true;
        return false;
    }

    private bool RegionMatches(Nation n)
    {
        if (Translated("region." + n.FoundNameId + ".name")) return true;
        if (!CountryAtlasNames.PartitionSource(n, out var key, out var format)) return false;
        foreach (var table in _tables)
            if (MatchesPlace(table)) return true;
        return false;

        bool MatchesPlace(IReadOnlyDictionary<string, string> table)
        {
            if (!table.TryGetValue(key, out var place)) return false;
            if (Contains(place)) return true;
            return table.TryGetValue(format, out var pattern) && Contains(pattern.Replace("{0}", place));
        }
    }

    internal bool InList(Campaign campaign, Nation n) => Matches(n) ||
        Contains(StateIdentity.Caption(campaign, n, true)) || Contains(StateIdentity.Caption(campaign, n, false));

    private bool MatchesTag(string tag, bool exact) => exact
        ? string.Equals(tag, _query, StringComparison.OrdinalIgnoreCase)
        : tag?.Contains(_query, StringComparison.OrdinalIgnoreCase) == true;

    internal bool Matches(Nation n, bool exactTag = false)
    {
        var position = _position++;
        if (MatchesTag(n.Tag, exactTag)) return true;
        var title = _rows.Read(n, position, out var caption);
        if (Contains(title) || Contains(n.Name)) return true;
        if (Contains(caption) || Translated(n.Name)) return true;
        if (n is not { Movement: null, FactionId: null or "", FormedNationId: null or "" }) return false;
        return string.IsNullOrEmpty(n.FoundNameKind) ? RosterMatches(n, title) : FoundedMatches(n);
    }

    // A new state can have a tag from another bookmark. Look up only its own recipe.
    private bool FoundedMatches(Nation n)
    {
        if (Contains(n.FoundNameBase)) return true;
        return n.FoundNameKind switch
        {
            "region" => RegionMatches(n),
            "land" => Translated("name.land." + n.FoundNameId) || Translated(LandAtlas.Find(n.FoundNameId)?.Name),
            "culture" or "culture_adj" => Translated(DemographyCatalog.Culture(n.FoundNameId)?.Country),
            _ => false
        };
    }

    private bool RosterMatches(Nation n, string title)
    {
        if (!CountryAtlasNames.Eligible(n) || string.IsNullOrEmpty(n.Tag)) return false;
        var id = "country." + n.Tag;
        var name = id + ".name";
        var year = ScenarioHistory.IdentityFolder;
        var opening = HistoricalCountryTitles.OpeningKey(name, year);
        // Where the roster offers a concise name over a longer stored title,
        // confirm that it is the row currently on display.
        if (Loc.TextIn(Loc.DefaultLanguage, opening) != n.Name)
            return Loc.TextIn(Loc.Language, opening) == title && Translated(opening);
        if (Translated(opening)) return true;
        return MatchesNeutralName() || OtherSpelling();

        bool MatchesNeutralName()
        {
            var neutral = id + ".style.national.name";
            if (Translated(neutral + "." + year) || Translated(neutral)) return true;
            if (Translated(id + ".map." + year)) return true;
            return year == ScenarioHistory.BaseFolder && (Translated(id + ".map") || Translated(id + ".short_name"));
        }

        bool OtherSpelling()
        {
            bool sameOpening = year == "1854" && Loc.TextIn(Loc.DefaultLanguage, name + ".1619") == n.Name;
            if (sameOpening && Translated(id + ".style.national.name.1619")) return true;
            if (!CountryNames.Variants.ContainsKey(n.Tag)) return false;
            if (SettingsCatalog.Of(CountryNames.VariantPrefix + n.Tag) is not { } variants) return false;
            foreach (var value in variants.Values)
                if (Translated(name + "." + value)) return true;
            return false;
        }
    }
}

// UI queries reuse resolved names in the order they visit visible countries.
// The simulation worker owns a different cache. No live campaign is held globally.
internal sealed partial class CampaignCaches
{
    private CountrySearchRows _countrySearchRows;
    public CountrySearchRows CountrySearchRows =>
        System.Threading.LazyInitializer.EnsureInitialized(ref _countrySearchRows);
}

internal sealed class CountrySearchRows
{
    private readonly CountryNames.DisplayNameCache _names = new();

    internal void Begin() => _names.Prepare(_names.Capacity);

    internal string Read(Nation n, int row, out string caption)
    {
        if (row >= _names.Capacity) _names.Prepare(row + 1);
        return _names.Get(n, row, out caption);
    }
}
