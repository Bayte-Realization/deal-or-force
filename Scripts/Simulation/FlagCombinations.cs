// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace DealOrForce.Simulation;

public static partial class FlagCatalog
{
    // All clients, including the mod inspector, use the same search order.
    // The inspector lists missing combinations too. In play we only need the
    // names which have art or a rule that could redirect to another sprite.
    private readonly struct FlagCombinations
    {
        private readonly Campaign _campaign;
        private readonly Nation _nation;
        private readonly List<string> _names;
        private readonly List<(string Source, List<string> Values)> _live;
        private readonly bool _resolving;
        private readonly int _identity, _maxSuffix;
        private readonly int[] _order;

        public FlagCombinations(Campaign campaign, Nation nation, List<string> names, bool resolving)
        {
            _campaign = campaign;
            _nation = nation;
            _names = names;
            _resolving = resolving;
            _live = ActiveQualifiers(campaign, nation);
            int combined = Math.Min(MaxCombined, _live.Count);
            _order = Order[combined];
            for (int i = 0; i < combined; ++i)
            {
                if (Identities.Contains(_live[i].Source, StringComparer.OrdinalIgnoreCase)) _identity |= 1 << i;
                int width = 0;
                foreach (var value in _live[i].Values) width = Math.Max(width, value.Length);
                _maxSuffix = checked(_maxSuffix + 1 + width);
            }
        }

        private static List<(string Source, List<string> Values)> ActiveQualifiers(Campaign campaign, Nation nation)
        {
            var live = new List<(string, List<string>)>(Qualifiers.Count);
            foreach (var q in Qualifiers)
            {
                var value = ValueOf(q.Source, campaign, nation);
                if (value.Length == 0 || q.Silent.Contains(value)) continue;
                live.Add((q.Source, Chain(q.Source, value)));
            }
            return live;
        }

        // Prefer more qualifiers, then the earliest combination in file order.
        private static readonly int[][] Order = Enumerable.Range(0, MaxCombined + 1)
            .Select(count => Enumerable.Range(1, (1 << count) - 1)
                .OrderByDescending(bits => BitOperations.PopCount((uint)bits)).ToArray()).ToArray();

        public void National(string stem)
        {
            if (_identity != 0) Append(stem, require: _identity);
            foreach (var source in Identities) Family(source);
            Append(stem, skip: _identity);
            for (int i = MaxCombined; i < _live.Count; ++i) _names.Add(stem + "_" + _live[i].Values[0]);
        }

        public void Borrowed(string stem)
        {
            Append(stem, mode: AliasMode.AliasesOnly);
            for (int i = MaxCombined; i < _live.Count; ++i)
                for (int step = 1; step < _live[i].Values.Count; ++step)
                    _names.Add(stem + "_" + _live[i].Values[step]);
        }

        public void Rebel(string stem) => Append(stem);

        public void Family(string source)
        {
            var family = ValueOf(source, _campaign, _nation);
            if (family.Length == 0) return;
            string stem = $"flag_{Slug(source)}_{family}";
            // A family already names its source. Don't repeat it as a suffix.
            int skip = 0;
            for (int i = 0; i < Math.Min(_live.Count, MaxCombined); ++i)
                if (string.Equals(_live[i].Source, source, StringComparison.OrdinalIgnoreCase))
                    skip |= 1 << i;
            Append(stem, skip: skip, mode: AliasMode.ExactAndAliases);
            _names.Add(stem);
        }

        private int Farthest(int mask)
        {
            int steps = 0;
            for (; mask != 0; mask &= mask - 1)
                steps += _live[BitOperations.TrailingZeroCount((uint)mask)].Values.Count - 1;
            return steps;
        }

        private enum AliasMode { Exact, ExactAndAliases, AliasesOnly }

        private static bool MatchesMask(int mask, int require, int skip)
        {
            if ((mask & skip) != 0) return false;
            return require == 0 || (mask & require) != 0;
        }

        private void Append(string stem, int require = 0, int skip = 0, AliasMode mode = AliasMode.Exact)
        {
            int width = checked(stem.Length + _maxSuffix);
            Span<char> name = width <= 256 ? stackalloc char[width] : new char[width];
            stem.CopyTo(name);
            int nearest = mode == AliasMode.AliasesOnly ? 1 : 0;
            foreach (int mask in _order)
            {
                if (!MatchesMask(mask, require, skip)) continue;
                int farthest = mode == AliasMode.Exact ? 0 : Farthest(mask);
                for (int step = nearest; step <= farthest; ++step) Walk(name, stem.Length, mask, step);
            }
        }

        // Spend exactly the requested number of alias steps, left to right.
        // At most MaxCombined calls deep. A failed lookup creates no partial strings.
        private void Walk(Span<char> name, int at, int mask, int budget)
        {
            if (mask == 0)
            {
                if (budget == 0) Offer(name[..at]);
                return;
            }
            var chain = _live[BitOperations.TrailingZeroCount((uint)mask)].Values;
            name[at++] = '_';
            for (int i = 0; i <= budget && i < chain.Count; ++i)
            {
                chain[i].CopyTo(name[at..]);
                Walk(name, at + chain[i].Length, mask & (mask - 1), budget - i);
            }
        }

        private void Offer(ReadOnlySpan<char> name)
        {
            if (_resolving && !HasArtOrRule(name)) return;
            _names.Add(name.ToString());
        }

        private static bool HasArtOrRule(ReadOnlySpan<char> name) =>
            SpriteCatalog.HasName(name) || ContextRules.GetAlternateLookup<ReadOnlySpan<char>>().ContainsKey(name);
    }
}
