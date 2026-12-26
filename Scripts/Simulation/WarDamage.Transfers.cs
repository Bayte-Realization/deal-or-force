// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class WarDamage
{
    internal static int NativeDisplacementReviews(Campaign c) =>
        Ledgers.TryGetValue(c, out var ledger) ? ledger.Transfers?.Reviews ?? 0 : 0;

    // One world in an unrestricted step. A smoothed step pauses between
    // short runs of consecutive countries, with no pending transfers or
    // borrowed group lists when the frame ends.
    private sealed class TransferWindow
    {
        private readonly NativeWarDisplacement _batch = new();
        private readonly List<Nation> _countries = new();
        private readonly List<ScenarioState> _states = new();
        private readonly List<Nation> _owners = new();
        private readonly Dictionary<ScenarioState, int> _slots = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);
        private readonly List<string> _claims = new();
        private List<PopulationGroup>[] _groups = Array.Empty<List<PopulationGroup>>();
        private ushort[] _cultures = Array.Empty<ushort>();
        private ushort[] _religions = Array.Empty<ushort>();
        private ushort[] _professions = Array.Empty<ushort>();
        private bool _damage;
        public int Reviews { get; private set; }

        public bool TryRun(Campaign c, Ledger ledger, IReadOnlyList<Nation> active, int start, nint address,
            ref HashSet<int> atWar, ref bool recounted, out int end)
        {
            long pack = KernelTelemetry.Begin();
            try
            {
                if (!Collect(c, ledger, active, start, ref atWar, out end) || !Prepare(c))
                {
                    KernelTelemetry.RecordFallback(NativeWarDisplacement.Kernel, KernelFallbackReason.InvalidArgs);
                    return false;
                }
                if (!_batch.Compute(address, c.Defines, _labels.Count, pack)) return false;
                long apply = KernelTelemetry.Begin();
                if (_damage && !recounted)
                {
                    Recount(c, ledger);
                    recounted = true;
                }
                Publish(c);
                Reviews++;
                KernelTelemetry.EndApply(NativeWarDisplacement.Kernel, apply);
                return true;
            }
            finally
            {
                _batch.Clear();
                _countries.Clear();
                _states.Clear();
                _owners.Clear();
                _slots.Clear();
                _labels.Clear();
                _claims.Clear();
                Array.Clear(_groups);
                _damage = false;
            }
        }

        private bool Collect(Campaign c, Ledger ledger, IReadOnlyList<Nation> active, int start,
            ref HashSet<int> atWar, out int end)
        {
            int stop = Campaign.IsUnboundedStep ? active.Count : Math.Min(active.Count, start + 128);
            end = start;
            while (end < stop)
            {
                var country = active[end++];
                var states = c.StatesOf(country);
                bool damage = false, displaced = false;
                foreach (var state in states)
                {
                    if (state.WarDamage > 0) damage = true;
                    if (state.Displaced.Count != 0) displaced = true;
                }
                if (!damage && !displaced) continue;
                var actor = new NativeWarDisplacement.Actor { First = _batch.Order.Count };
                foreach (var state in states)
                    if (!Add(state, country)) return false;
                actor.End = _batch.Order.Count;
                if (damage)
                {
                    _damage = true;
                    atWar ??= CountriesAtWar(c, ledger);
                    foreach (var map in CampaignDiplomacy.Neighbours(c, country.MapIndex))
                    {
                        var neighbour = c.NationByMapIndex(map);
                        if (neighbour is null || neighbour.Population <= 0 || atWar.Contains(neighbour.Id)) continue;
                        // A return in an earlier country can repopulate an empty
                        // destination. Test its weight at the actual turn.
                        foreach (var state in c.StatesOf(neighbour))
                            if (!Add(state, null)) return false;
                    }
                }
                actor.AbroadEnd = _batch.Order.Count;
                _countries.Add(country);
                _batch.Actors.Add(actor);
                if (!Campaign.IsUnboundedStep && _states.Count >= 96) break;
            }
            return _countries.Count != 0;
        }

        private bool Add(ScenarioState state, Nation owner)
        {
            if (_batch.Order.Count >= NativeWarDisplacement.Limit) return false;
            if (!_slots.TryGetValue(state, out int slot))
            {
                if (_states.Count == ushort.MaxValue) return false;
                slot = _states.Count;
                _slots.Add(state, slot);
                _states.Add(state);
                _owners.Add(owner);
            }
            else if (owner is not null)
            {
                if (_owners[slot] is not null) return false;
                _owners[slot] = owner;
            }
            _batch.Order.Add(slot);
            return true;
        }

        private int Label(string value)
        {
            if (value is null) return -1;
            if (_labels.TryGetValue(value, out int index)) return index;
            if (_labels.Count > ushort.MaxValue) return -1;
            index = _labels.Count;
            _labels.Add(value, index);
            return index;
        }

        private bool Index(IReadOnlyList<string> table, ref ushort[] slots)
        {
            if (slots.Length < table.Count) slots = new ushort[table.Count + 32];
            for (int i = 0; i < table.Count; i++)
            {
                int id = Label(table[i]);
                if (id < 0) return false;
                slots[i] = (ushort)id;
            }
            return true;
        }

        private bool Prepare(Campaign c)
        {
            var population = c.Population;
            _labels.Add("", 0);
            if (!Index(population.Cultures, ref _cultures) ||
                !Index(population.Religions, ref _religions) ||
                !Index(population.Professions, ref _professions)) return false;
            int rows = 0, existing = 0;
            for (int i = 0; i < _states.Count; i++)
            {
                var state = _states[i];
                var owner = _owners[i];
                int count = state.PopulationGroupCount;
                int list = state.ReadRawListUnchecked().Count;
                if ((uint)count > ushort.MaxValue || rows > NativeWarDisplacement.Limit - count ||
                    existing > NativeWarDisplacement.Limit - list) return false;
                int first = _claims.Count;
                if (owner is not null && state.Displaced.Count > 0)
                {
                    if (state.Displaced.Count > NativeWarDisplacement.Limit - first) return false;
                    foreach (var culture in state.Displaced.Keys) _claims.Add(culture);
                    if (_claims.Count - first > 1)
                        _claims.Sort(first, _claims.Count - first, StringComparer.Ordinal);
                    for (int j = first; j < _claims.Count; j++)
                    {
                        int key = Label(_claims[j]);
                        if (key < 0) return false;
                        _batch.Keys.Add(new NativeWarDisplacement.Ledger
                            { Culture = key, Waiting = state.Displaced[_claims[j]] });
                    }
                }
                _batch.Regions.Add(new NativeWarDisplacement.Region
                {
                    Population = state.Population, Damage = state.WarDamage, Living = state.StandardOfLiving,
                    Recovery = owner is not null && state.WarDamage > 0f ? RebuiltPerWeek(c, owner, state) : 0f,
                    First = rows, Count = count, KeyStart = first, KeyCount = _claims.Count - first,
                    Flags = (Safe(c, state) ? NativeWarDisplacement.Safe : 0) |
                        (state.DisplacedOwner == state.NationMapIndex ? NativeWarDisplacement.HomeOwner : 0)
                });
                rows += count;
                existing += list;
            }
            _batch.Reserve(rows);
            return PackResidents(population, existing);
        }

        private bool PackResidents(PopulationSoA pop, int existing)
        {
            // A mod can put the same mutable resident object in several
            // slots. A later materialization can also reuse old handles.
            // Those unusual layouts must use the original reference walk.
            int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, 2 * existing));
            var seen = ArrayPool<PopulationGroup>.Shared.Rent(capacity);
            Array.Clear(seen, 0, capacity);
            try
            {
                int cursor = 0;
                foreach (var state in _states)
                {
                    var current = state.ReadRawListUnchecked();
                    foreach (var group in current)
                    {
                        if (group is null) return false;
                        int slot = RuntimeHelpers.GetHashCode(group) & (capacity - 1);
                        while (seen[slot] is not null)
                        {
                            if (ReferenceEquals(seen[slot], group)) return false;
                            slot = (slot + 1) & (capacity - 1);
                        }
                        seen[slot] = group;
                    }
                    int offset = 0, length = 0;
                    bool columns = false;
                    if (state._populationSoa is { } source && state._populationSoaSlot >= 0)
                    {
                        int slot = state._populationSoaSlot;
                        if (!ReferenceEquals(source, pop) || !pop.TryGetStateSlice(slot, out offset, out length))
                            return false;
                        columns = state.HasDetachedOrStaleGroups(pop.GetStateRevision(slot));
                    }
                    int count = columns ? length : current.Count;
                    for (int i = 0; i < count; i++)
                    {
                        var edited = columns ? null : current[i];
                        int raw = offset + i;
                        int culture, religion, trade;
                        if (i < length && (columns ||
                            (ReferenceEquals(edited.Culture, pop.GetCulture(pop.RawCultureId[raw])) &&
                             ReferenceEquals(edited.Religion, pop.GetReligion(pop.RawReligionId[raw])) &&
                             ReferenceEquals(edited.Profession, pop.GetProfession(pop.RawProfessionId[raw])))))
                        {
                            int ci = pop.RawCultureId[raw], ri = pop.RawReligionId[raw], ti = pop.RawProfessionId[raw];
                            culture = ci < pop.Cultures.Count ? _cultures[ci] : 0;
                            religion = ri < pop.Religions.Count ? _religions[ri] : 0;
                            trade = ti < pop.Professions.Count ? _professions[ti] : 0;
                        }
                        else
                        {
                            culture = Label(edited.Culture);
                            religion = Label(edited.Religion);
                            trade = Label(edited.Profession);
                            if ((culture | religion | trade) < 0) return false;
                        }
                        if (!columns && ((uint)edited.Class > 15 || (uint)edited.Sector > 15)) return false;
                        byte work = columns ? pop.RawClassAndSector[raw] :
                            PopulationSoA.PackClassAndSector(edited.Class, edited.Sector);
                        ref var row = ref _batch.Rows[cursor++];
                        row.Size = columns ? pop.RawSize[raw] : edited.Size;
                        row.Kind = (ushort)culture | ((ulong)religion << 16) | ((ulong)trade << 32) | ((ulong)work << 48);
                    }
                }
                return true;
            }
            finally
            {
                ArrayPool<PopulationGroup>.Shared.Return(seen, clearArray: true);
            }
        }

        private void Publish(Campaign campaign)
        {
            if (_groups.Length < _states.Count) _groups = new List<PopulationGroup>[_states.Count + 32];
            for (int si = 0; si < _states.Count; si++)
            {
                // Expose exactly the lists the reference path read. The
                // getter reuses any live group handles retained by the UI.
                if ((_batch.Regions[si].Flags & NativeWarDisplacement.Read) != 0)
                    _groups[si] = _states[si].PopulationGroups;
            }

            int cursor = 0;
            for (int ai = 0; ai < _countries.Count; ai++)
            {
                var country = _countries[ai];
                var actor = _batch.Actors[ai];
                for (int pos = actor.First; pos < actor.End; pos++)
                {
                    int slot = _batch.Order[pos];
                    var state = _states[slot];
                    var entry = _batch.Regions[slot];
                    state.WarDamage = entry.Damage;
                    state.StandardOfLiving = entry.Living;
                    if ((entry.Flags & NativeWarDisplacement.ClearLedger) != 0) state.Displaced.Clear();
                    if ((entry.Flags & NativeWarDisplacement.AdoptOwner) != 0)
                        state.DisplacedOwner = state.NationMapIndex;
                    if ((entry.Flags & NativeWarDisplacement.Returned) != 0)
                    {
                        for (int j = entry.KeyStart; j < entry.KeyStart + entry.KeyCount; j++)
                        {
                            long left = _batch.Keys[j].Waiting;
                            if (left <= 0) state.Displaced.Remove(_claims[j]);
                            else state.Displaced[_claims[j]] = left;
                        }
                    }
                }

                for (; cursor < actor.EventEnd; cursor++)
                {
                    ref readonly var move = ref _batch.Events[cursor];
                    int source = (int)(move.Source >> 16);
                    var from = _states[source];
                    var group = _groups[source][(ushort)move.Source];
                    if (move.Destination == NativeWarDisplacement.Settled)
                    {
                        from.Displaced[group.Culture] = from.Displaced.GetValueOrDefault(group.Culture) + move.People;
                        continue;
                    }
                    int target = (int)(move.Destination >> 16);
                    int position = (ushort)move.Destination;
                    var receiving = _groups[target];
                    group.Size -= move.People;
                    from.Population = Math.Max(0, from.Population - move.People);
                    _states[target].Population += move.People;
                    if (position == receiving.Count) receiving.Add(NewArrival(group, move.People));
                    else receiving[position].Size += move.People;
                }
                // A later neighbour may send more people here. The cost
                // is due now, at this country's own population and damage.
                if (actor.Worst >= 0) ConsiderRebuilding(campaign, country, _states[actor.Worst]);
            }

            // MarkPeopleStateDirty sets a bit. One write per affected
            // region suffices before returning to the simulation loop.
            for (int si = 0; si < _states.Count; si++)
                if ((_batch.Regions[si].Flags & NativeWarDisplacement.Dirty) != 0)
                    MovementRules.MarkPeopleStateDirty(campaign, _states[si]);
        }
    }
}
