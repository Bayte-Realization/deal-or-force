// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace DealOrForce.Simulation;

public static partial class BrainDrain
{
    // A review can outlive its current frame or be abandoned halfway
    // through a source batch. The receiving pool and all running totals
    // belong to that world until the iterator is disposed.
    private sealed partial class Review : IDisposable
    {
        private static readonly ConditionalWeakTable<Campaign, Review> Books = new();
        private readonly HashSet<int> _war = new();
        private readonly Dictionary<int, (int SourceId, long Moved)> _top = new();
        private readonly Dictionary<int, long> _room = new();
        private readonly Dictionary<int, List<ScenarioState>> _receptions = new();
        private readonly List<List<ScenarioState>> _spare = new();
        private readonly List<DestCandidate> _candidates = new();
        private readonly List<(ScenarioState State, float Score)> _scores = new();
        private bool _busy;
        private float _maximum, _education;

        public static Review Begin(Campaign world)
        {
            var book = Books.GetValue(world, static _ => new Review());
            if (book._busy) book = new Review();
            book._busy = true;
            return book;
        }

        public void Dispose()
        {
            foreach (var list in _receptions.Values)
            {
                list.Clear();
                _spare.Add(list);
            }
            _receptions.Clear();
            _top.Clear();
            _room.Clear();
            _war.Clear();
            _scores.Clear();
            _candidates.Clear();
            _busy = false;
        }

        public IReadOnlyList<Nation> Prepare(Campaign c)
        {
            var wars = Warfare.LiveWars(c);
            for (int i = 0; i < wars.Count; i++)
            {
                _war.Add(wars[i].AttackerId);
                _war.Add(wars[i].DefenderId);
            }
            foreach (var state in c.States)
            {
                state.ReviewNetMigration = 0;
                state.BrainDrainPressure = 0f;
            }
            var active = c.ActiveNations;
            for (int i = 0; i < active.Count; i++)
            {
                var country = active[i];
                country.WeeklyNetMigration = 0;
                country.BrainDrainRate = 0f;
                country.BrainDrainDestinationId = -1;
                country.BrainGainSourceId = -1;
            }
            _maximum = M.Clamp(c.Defines.BrainDrainMaxWeeklyShare, 0f, .005f);
            _education = M.Clamp(c.Defines.BrainDrainLiteracyWeight, 0f, 1f);
            CollectDestinations(c, active);
            return active;
        }

        private void CollectDestinations(Campaign c, IReadOnlyList<Nation> active)
        {
            for (int i = 0; i < active.Count; i++)
            {
                var n = active[i];
                if (n.Movement is not null || n.Population <= 0) continue;
                if (n.Stability < .52f || _war.Contains(n.Id)) continue;
                if (ModifierSystem.Has(n, "strict_border_controls")) continue;
                if (c.StatesOf(n).Length > 0) _candidates.Add(new DestCandidate(n));
            }
        }

        private List<ScenarioState> Receptions(Campaign c, Nation destination)
        {
            if (_receptions.TryGetValue(destination.Id, out var saved)) return saved;
            int last = _spare.Count - 1;
            var list = last < 0 ? new List<ScenarioState>(Math.Max(1, c.Defines.BrainDrainReceptionRegions))
                : _spare[last];
            if (last >= 0) _spare.RemoveAt(last);
            FillReceptionStates(c, destination, list, _scores);
            _receptions.Add(destination.Id, list);
            return list;
        }

        public void Migrate(Campaign c, Nation source)
        {
            if (source.Movement is not null || source.Population <= 10_000) return;
            var states = c.StatesOf(source);
            if (states.Length == 0 || !UnderPressure(c, source, states)) return;

            var destination = BestDestinationFromPool(c, source, _candidates, out double multiplier);
            if (destination is null) return;
            var reception = Receptions(c, destination);
            if (reception.Count == 0) return;
            MoveHouseholds(c, new Route(source, destination, multiplier), states, reception);
        }

        private bool UnderPressure(Campaign c, Nation source, ScenarioState[] states)
        {
            bool atWar = _war.Contains(source.Id);
            float food = source.Market.TryGetValue(Commodity.Food, out var quote) ? Math.Clamp(quote.Satisfaction, 0f, 1f) : 1f;
            float retain = ModifierSystem.Has(source, "talent_retention") ? .22f : 0f;
            bool strict = ModifierSystem.Has(source, "strict_border_controls");
            bool pressured = false;
            foreach (var state in states)
            {
                state.BrainDrainPressure = state.Unclaimed || state.Population <= 0 ? 0f :
                    CalculatePressureCore(c, source, state, atWar, food, retain, strict, explain: null);
                if (state.BrainDrainPressure >= .08f) pressured = true;
            }
            return pressured;
        }

        private readonly record struct Route(Nation Source, Nation Destination, double Multiplier);

        private void MoveHouseholds(Campaign c, Route route, ScenarioState[] states, List<ScenarioState> reception)
        {
            var destination = route.Destination;
            if (!_room.TryGetValue(destination.Id, out long room))
                room = (long)(destination.Population * (double)M.Clamp(c.Defines.BrainDrainMaxIntakeWeeklyShare, 0f, .002f));

            long total = 0;
            double weighted = 0;
            int arrivals = 0;
            foreach (var state in states)
            {
                // The product is single precision, the accumulator double.
                weighted += state.BrainDrainPressure * state.Population;
                if (state.BrainDrainPressure < .08f || state.Population <= 5_000) continue;
                long requested = (long)Math.Round(state.Population * (double)state.BrainDrainPressure * _maximum * route.Multiplier);
                requested = Math.Clamp(requested, 0L, Math.Min(state.Population / 50L, room));
                if (requested <= 0) continue;
                var receiving = reception[arrivals++ % reception.Count];
                long moved = InternalMigration.Move(state, receiving, requested, withinCountry: false);
                if (moved <= 0) continue;
                AdjustRegions(c, state, receiving, moved);
                room -= moved;
                total += moved;
            }
            _room[destination.Id] = room;
            if (total > 0) AdjustCountries(c, route, states, (total, weighted));
        }

        private void AdjustRegions(Campaign c, ScenarioState source, ScenarioState destination, long moved)
        {
            MovementRules.MarkPeopleStateDirty(c, source);
            MovementRules.MarkPeopleStateDirty(c, destination);
            source.ReviewNetMigration -= moved;
            destination.ReviewNetMigration += moved;
            float share = (float)(moved / (double)Math.Max(1L, source.Population));
            source.Literacy = M.Clamp(source.Literacy - share * _education * source.Literacy, .05f, .999f);
            destination.Literacy = M.Clamp(destination.Literacy + share * _education * .5f * source.Literacy, .05f, .999f);
        }

        private static long Population(ScenarioState[] states)
        {
            long count = 0;
            foreach (var state in states) count += state.Population;
            return Math.Max(1L, count);
        }

        private void AdjustCountries(Campaign c, Route route, ScenarioState[] states, (long Total, double Weighted) flow)
        {
            var source = route.Source;
            var destination = route.Destination;
            long total = flow.Total;
            source.Population = Population(states);
            destination.Population = Population(c.StatesOf(destination));
            source.WeeklyNetMigration -= total;
            source.CumulativeNetMigration -= total;
            destination.WeeklyNetMigration += total;
            destination.CumulativeNetMigration += total;
            source.BrainDrainDestinationId = destination.Id;
            if (!_top.TryGetValue(destination.Id, out var previous) || total > previous.Moved)
                _top[destination.Id] = (source.Id, total);

            source.BrainDrainRate = -M.Clamp01((float)(flow.Weighted / Math.Max(1.0, source.Population)));
            float sent = (float)(total / (double)Math.Max(1L, source.Population));
            source.Literacy = M.Clamp(source.Literacy - sent * _education * source.Literacy, .05f, .999f);
            source.Productivity = M.Clamp(source.Productivity * (1f - sent * _education * .4f), .15f, 4f);
            float gained = (float)(total / (double)Math.Max(1L, destination.Population));
            destination.Literacy = M.Clamp(destination.Literacy + gained * _education * .6f * source.Literacy, .05f, .999f);
            destination.Productivity = M.Clamp(destination.Productivity * (1f + gained * _education * .3f), .15f, 4f);
        }

        public void CreditDestinations(Campaign c)
        {
            foreach (var (id, (sourceId, _)) in _top)
            {
                var destination = c.NationById(id);
                if (destination is null) continue;
                destination.BrainGainSourceId = sourceId;
                if (destination.WeeklyNetMigration <= 0) continue;
                float gain = (float)(destination.WeeklyNetMigration / (double)Math.Max(1L, destination.Population));
                destination.BrainDrainRate = M.Clamp(gain / MathF.Max(.00001f, _maximum) * .35f, .01f, 1f);
            }
        }
    }
}
