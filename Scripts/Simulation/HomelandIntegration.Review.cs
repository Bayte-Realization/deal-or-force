// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class HomelandIntegration
{
    private static readonly ConditionalWeakTable<Campaign, ReviewBook> Reviews = new();

    internal static int NativeReviews(Campaign c) =>
        Reviews.TryGetValue(c, out var book) ? book.Completed : 0;

    // Only uninterrupted simulation days can share a roster across the
    // normal regional yields. A suspended step always sees live titles.
    private static ReviewBook Prepare(Campaign c, Dictionary<int, Nation> owners)
    {
        if (c.Nations.Count is < 512 or > NativeHomelandReview.Limit ||
            c.States.Count is < 512 or > NativeHomelandReview.Limit) return null;
        int fade = c.Defines.HomelandFadeYears;
        if (fade <= 0 || c.ElapsedDays < unchecked(fade * 365)) return null;
        if (!NativeHomelandReview.Available(out var address)) return null;
        var book = Reviews.GetValue(c, static _ => new ReviewBook());
        return book.Start(c, owners, address) ? book : null;
    }

    private sealed class ReviewBook : IDisposable
    {
        private readonly NativeHomelandReview _batch = new();
        private readonly List<Nation> _countries = new();
        private readonly Dictionary<string, int> _tags = new(StringComparer.OrdinalIgnoreCase);
        private int[] _byId = Array.Empty<int>();
        private int _next, _changes;
        private bool _busy;
        public int Completed { get; private set; }

        public bool Start(Campaign c, Dictionary<int, Nation> owners, nint address)
        {
            if (_busy) return false;
            _busy = true;
            bool prepared = false;
            try
            {
                long pack = KernelTelemetry.Begin();
                if (!CollectHolders(c) || !CollectRegions(c, owners)) return false;
                if (!_batch.Review(c, address, pack)) return false;
                _changes = c.HomelandChanges;
                _next = 0;
                Completed++;
                prepared = true;
                return true;
            }
            finally
            {
                if (!prepared) Dispose();
            }
        }

        public void Dispose()
        {
            _countries.Clear();
            _tags.Clear();
            _batch.Clear();
            _busy = false;
        }

        private bool CollectHolders(Campaign c)
        {
            int n = c.Nations.Count;
            if (_byId.Length < n) _byId = new int[n + 64];
            for (int i = 0; i < n; i++)
            {
                var country = c.Nations[i];
                if (country.Id != i) return false;
                _byId[i] = -1;
                if (country.Population <= 0 || country.Movement is not null) continue;
                _byId[i] = _countries.Count;
                _countries.Add(country);
                if (!AddTitles(c, country)) return false;
            }
            return true;
        }

        private bool AddTitles(Campaign c, Nation country)
        {
            var entries = _batch.Titles;
            var holder = new NativeHomelandReview.Holder { Country = country.Id, Start = entries.Count };
            if (c.Homelands.TryGetValue(country.Id, out var home))
            {
                if (home is null || home.Count > NativeHomelandReview.Limit - entries.Count) return false;
                entries.AddRange(home);
            }
            holder.HomeEnd = entries.Count;
            var renounced = country.RenouncedTerritoryOrigins;
            if (renounced.Comparer != EqualityComparer<int>.Default ||
                renounced.Count > NativeHomelandReview.Limit - entries.Count) return false;
            foreach (int origin in renounced) entries.Add(origin);
            holder.RenouncedEnd = entries.Count;
            var held = c.StatesOf(country);
            if (held.Length > NativeHomelandReview.Limit - entries.Count) return false;
            foreach (var state in held) entries.Add(TerritorialClaims.Origin(state));
            holder.HeldEnd = entries.Count;
            _batch.Holders.Add(holder);
            return true;
        }

        // Most late scenarios use remembered region ids exclusively.
        // Only a named core requires matching mod tags by spelling.
        private bool AddCores(List<string> tags)
        {
            if (tags.Count == 0) return true;
            if (_tags.Count == 0 && !IndexTags()) return false;
            if (tags.Count > NativeHomelandReview.Limit - _batch.Titles.Count) return false;
            foreach (var tag in tags)
                if (tag is not null && _tags.TryGetValue(tag, out var slot)) _batch.Titles.Add(slot);
            return true;
        }

        private bool IndexTags()
        {
            for (int i = 0; i < _countries.Count; i++)
            {
                var name = _countries[i].Tag;
                if (name is null || !_tags.TryAdd(name, i)) return false;
            }
            return true;
        }

        private bool CollectRegions(Campaign c, Dictionary<int, Nation> owners)
        {
            var entries = _batch.Titles;
            foreach (var state in c.States)
            {
                if (!Due(c, state)) continue;
                int first = entries.Count;
                if (!AddCores(state.CoreTags)) return false;
                var owner = owners.GetValueOrDefault(state.NationMapIndex);
                if (owner is not null && c.NationById(owner.Id) != owner) return false;
                _batch.Regions.Add(new NativeHomelandReview.Region
                {
                    Map = state.MapIndex, Origin = TerritorialClaims.Origin(state), Nation = state.NationMapIndex,
                    Tracked = state.TrackedOwnerMapIndex, Since = state.OwnerSinceDay,
                    Owner = owner is null ? -1 : _byId[owner.Id],
                    AcceptanceOf = state.AcceptanceOf, Acceptance = state.Acceptance, Radicalism = state.Radicalism,
                    CoreStart = first, CoreEnd = entries.Count
                });
            }
            return true;
        }

        public bool Apply(Campaign c, ScenarioState region)
        {
            // A new title may affect another piece of this very origin.
            // From the first change onward use the live records.
            if (c.HomelandChanges != _changes || _next >= _batch.Regions.Count) return false;
            var row = _batch.Regions[_next++];
            if (region.MapIndex != row.Map || region.NationMapIndex != row.Nation) return false;
            if (row.Decision == NativeHomelandReview.Track)
            {
                region.TrackedOwnerMapIndex = row.Tracked;
                region.OwnerSinceDay = row.Since;
                return true;
            }
            if (row.Owner < 0) return false;
            var owner = _countries[row.Owner];
            if (row.Decision != 0 && Integrates(c, region, owner, row.Decision))
            {
                GainHomeland(c, owner, region);
                Fade(c, owner, region, c.ElapsedDays - Math.Max(0, region.OwnerSinceDay));
            }
            else ApplyClaims(c, owner, region, row);
            return true;
        }

        private static bool Integrates(Campaign c, ScenarioState region, Nation owner, int decision)
        {
            // Keep the original population read, including the exposure
            // behaviour of an edited list, even for certain integration.
            var own = 1f - EconomySystem.ForeignShare(region, owner.Tag);
            return decision == NativeHomelandReview.Settled || own >= c.Defines.HomelandIntegrationOwnShare;
        }

        private void ApplyClaims(Campaign c, Nation owner, ScenarioState region, NativeHomelandReview.Region row)
        {
            for (int i = row.First; i < row.End; i++)
            {
                int slot = _batch.Claims[i];
                var claimant = _countries[slot < 0 ? ~slot : slot];
                if (c.HomelandChanges != _changes &&
                    TerritorialClaims.TitleOf(c, claimant, region) != TerritorialTitle.Homeland) continue;
                if (1f - EconomySystem.ForeignShare(region, claimant.Tag) >= c.Defines.HomelandFadeOwnShare) continue;
                if (slot >= 0) LoseHomeland(c, owner, region, claimant);
            }
        }
    }
}
