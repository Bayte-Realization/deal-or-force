// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using DealOrForce.Simulation;

namespace DealOrForce;

/// <summary>One query over live land regions. No province walk, disk lookup or retained campaign.</summary>
internal sealed class NavigatorRegions
{
    internal readonly record struct Hit(int MapIndex, string Name, string Alias, string Owner, string Tag, int Rank);
    private readonly List<Hit> _results = new();
    internal int Count => _results.Count;
    internal bool ExactFirst => Count > 0 && _results[0].Rank == 0;
    internal Hit this[int index] => _results[index];
    internal void Clear() => _results.Clear();

    internal void Find(Campaign world, HistoricalMapLettering lettering, string needle)
    {
        Clear();
        var query = new Query(needle);
        foreach (var state in world.States)
        {
            if (state.MapIndex <= 0 || LakeRegions.IsWaterState(state)) continue;
            var caption = Caption(world, state, lettering);
            if (string.IsNullOrWhiteSpace(caption)) continue;
            var (rank, alias) = query.Match(state, caption);
            if (rank == Query.Missing) continue;
            var owner = OwnerOf(world, state);
            _results.Add(new Hit(state.MapIndex, caption, alias, owner?.DisplayName, owner?.Tag, rank));
        }
        _results.Sort(Compare);
    }

    private static Nation OwnerOf(Campaign world, ScenarioState state)
    {
        if (state.Unclaimed) return null;
        if (state.NationMapIndex > 0) return world.NationByMapIndex(state.NationMapIndex);
        return string.IsNullOrEmpty(state.NationId) ? null : world.NationByTag(state.NationId);
    }

    // Same precedence as RegionNames.DisplayName, using one ForMenu refresh for the whole list.
    internal static string Caption(Campaign world, ScenarioState state, HistoricalMapLettering lettering) =>
        state is null ? null : RegionPartCaption.For(world, state, lettering) ??
            lettering?.RegionName(state) ?? state.DisplayName;

    private static int Compare(Hit a, Hit b)
    {
        var order = a.Rank.CompareTo(b.Rank);
        if (order != 0) return order;
        order = Loc.Culture.CompareInfo.Compare(a.Name, b.Name, CompareOptions.IgnoreCase);
        if (order != 0) return order;
        order = string.CompareOrdinal(a.Tag, b.Tag);
        return order != 0 ? order : a.MapIndex.CompareTo(b.MapIndex);
    }

    private sealed class Query
    {
        internal const int Missing = 3;
        private const CompareOptions Fold = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        private static readonly CompareInfo Names = CultureInfo.InvariantCulture.CompareInfo;
        private readonly string _needle;
        private readonly bool _ascii;
        private readonly bool _foldable;
        private readonly IReadOnlyDictionary<string, string>[] _tables;

        internal Query(string needle)
        {
            _needle = needle;
            _ascii = System.Text.Ascii.IsValid(needle);
            _foldable = Names.Compare(needle, "", Fold) != 0;
            _tables = Loc.LoadedNameTables();
        }

        // Match the current map, the state ID's translation, and the original spelling
        // used by Deals.DealSummary. Consult only tables already in memory.
        internal (int Rank, string Alias) Match(ScenarioState state, string caption)
        {
            int best = Rank(caption);
            if (best == 0 || _needle.Length == 0) return (best, null);
            string alias = null;
            Consider(state.Name);
            Consider(state.DisplayName);
            Consider(Loc.Get(state.Name));
            foreach (var table in _tables)
            {
                if (best == 0) break;
                Consider(table.GetValueOrDefault(state.NameLookupKey));
                Consider(table.GetValueOrDefault(state.Name ?? ""));
            }
            return (best, alias);

            void Consider(string name)
            {
                if (string.IsNullOrEmpty(name) || name == caption) return;
                int score = Rank(name);
                if (score >= best) return;
                best = score;
                alias = name;
            }
        }

        private int Rank(string name)
        {
            if (_needle.Length == 0) return 1;
            var offset = name.IndexOf(_needle, StringComparison.OrdinalIgnoreCase);
            if (offset >= 0) return PrefixRank(offset, name.Length == _needle.Length);
            if (!CanFold(name)) return Missing;
            offset = Names.IndexOf(name, _needle, Fold);
            if (offset < 0) return Missing;
            return PrefixRank(offset, Names.Compare(name, _needle, Fold) == 0);
        }

        private bool CanFold(string name) => _foldable && (!_ascii || !System.Text.Ascii.IsValid(name));

        private static int PrefixRank(int offset, bool exact) => exact ? 0 : offset == 0 ? 1 : 2;
    }
}
