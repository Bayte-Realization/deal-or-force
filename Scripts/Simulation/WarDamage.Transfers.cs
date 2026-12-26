// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class WarDamage
{
    internal static int NativeDisplacementReviews(Campaign c) =>
        Ledgers.TryGetValue(c, out var ledger) ? ledger.NativeReviews : 0;

    // A window ends between countries, with no pending transfers or
    // borrowed group lists. Limit it even when the frame clock is off
    // so the working set depends on local traffic, not the world map.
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
        private PopulationGroup[] _seen;

        public bool TryRun(ref ReviewWeek week, int start, nint address)
        {
            long pack = KernelTelemetry.Begin();
            try
            {
                if (!Collect(ref week, start))
                {
                    KernelTelemetry.RecordFallback(NativeWarDisplacement.Kernel, KernelFallbackReason.InvalidArgs);
                    return false;
                }
                if (!Simulate(week.World, address, pack)) return false;
                long apply = KernelTelemetry.Begin();
                if (_damage) week.RecountOnce();
                Publish(week.World);
                week.Ledger.NativeReviews++;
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

        private bool Simulate(Campaign c, nint address, long pack)
        {
            // A burst of arrivals can outgrow either scratch array. Repack
            // once from the untouched world, then use the reference path.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!Prepare(c))
                {
                    KernelTelemetry.RecordFallback(NativeWarDisplacement.Kernel, KernelFallbackReason.InvalidArgs);
                    return false;
                }
                if (_batch.Compute(address, c.Defines, _labels.Count, pack)) return true;
                if (!_batch.CanRetry) return false;
                pack = KernelTelemetry.Begin();
                _batch.ResetData();
                _labels.Clear();
                _claims.Clear();
            }
            return false;
        }

        private bool Collect(ref ReviewWeek week, int start)
        {
            int stop = Campaign.IsUnboundedStep ? week.Active.Count : Math.Min(week.Active.Count, start + 128);
            week.NextWindow = start;
            while (week.NextWindow < stop)
            {
                var country = week.Active[week.NextWindow++];
                var states = week.World.StatesOf(country);
                var work = Needed(states);
                if (work == Work.None) continue;
                if (!IncludeCountry(ref week, country, states, work)) return false;
                if (_states.Count >= 192) break;
            }
            return _countries.Count != 0;
        }

        private bool IncludeCountry(ref ReviewWeek week, Nation nation, ScenarioState[] states, Work work)
        {
            var actor = new NativeWarDisplacement.Actor { First = _batch.Order.Count };
            if (!AddStates(states, nation)) return false;
            actor.End = _batch.Order.Count;
            if ((work & Work.Damage) != 0 && !AddNeighbours(ref week, nation)) return false;
            actor.AbroadEnd = _batch.Order.Count;
            _countries.Add(nation);
            _batch.Actors.Add(actor);
            return true;
        }

        private bool AddNeighbours(ref ReviewWeek week, Nation country)
        {
            _damage = true;
            var atWar = week.AtWar;
            var c = week.World;
            foreach (var map in CampaignDiplomacy.Neighbours(c, country.MapIndex))
            {
                var neighbour = c.NationByMapIndex(map);
                if (neighbour is not { Population: > 0 } || atWar.Contains(neighbour.Id)) continue;
                // A return in an earlier country can repopulate an empty
                // destination. Test its weight at the actual turn.
                if (!AddStates(c.StatesOf(neighbour), null)) return false;
            }
            return true;
        }

        private bool AddStates(ScenarioState[] states, Nation owner)
        {
            foreach (var state in states)
                if (!Add(state, owner)) return false;
            return true;
        }

        private bool Add(ScenarioState state, Nation owner)
        {
            if (_batch.Order.Count >= NativeWarDisplacement.Limit) return false;
            int slot = Slot(state);
            if (slot < 0) return false;
            if (owner is not null)
            {
                if (_owners[slot] is not null) return false;
                _owners[slot] = owner;
            }
            _batch.Order.Add(slot);
            return true;
        }

        private int Slot(ScenarioState state)
        {
            if (_slots.TryGetValue(state, out int slot)) return slot;
            if (_states.Count == ushort.MaxValue) return -1;
            slot = _states.Count;
            _slots.Add(state, slot);
            _states.Add(state);
            _owners.Add(null);
            return slot;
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
            if (!Index(population.Cultures, ref _cultures)) return false;
            if (!Index(population.Religions, ref _religions)) return false;
            if (!Index(population.Professions, ref _professions)) return false;
            int rows = 0, existing = 0;
            for (int i = 0; i < _states.Count; i++)
            {
                if (!DescribeRegion(c, i, ref rows, ref existing)) return false;
            }
            _batch.Reserve(rows);
            return PackResidents(population, existing);
        }

        private bool DescribeRegion(Campaign c, int i, ref int rows, ref int existing)
        {
            var state = _states[i];
            var owner = _owners[i];
            int count = state.PopulationGroupCount;
            int list = state.ReadRawListUnchecked().Count;
            if (!Fits(rows, count) || !Fits(existing, list)) return false;
            int first = _claims.Count;
            if (owner is not null && !CollectClaims(state)) return false;
            int flags = Safe(c, state) ? NativeWarDisplacement.Safe : 0;
            if (state.DisplacedOwner == state.NationMapIndex) flags |= NativeWarDisplacement.HomeOwner;
            _batch.Regions.Add(new NativeWarDisplacement.Region
            {
                Population = state.Population, Damage = state.WarDamage, Living = state.StandardOfLiving,
                Recovery = owner is not null && state.WarDamage > 0f ? RebuiltPerWeek(c, owner, state) : 0f,
                First = rows, Count = count, KeyStart = first, KeyCount = _claims.Count - first, Flags = flags
            });
            rows += count;
            existing += list;
            return true;
        }

        private static bool Fits(int total, int count) =>
            (uint)count <= ushort.MaxValue && total <= NativeWarDisplacement.Limit - count;

        private bool CollectClaims(ScenarioState state)
        {
            int first = _claims.Count;
            if (state.Displaced.Count > NativeWarDisplacement.Limit - first) return false;
            foreach (var culture in state.Displaced.Keys) _claims.Add(culture);
            if (_claims.Count - first > 1)
                CollectionsMarshal.AsSpan(_claims)[first..].Sort(OrdinalClaims);
            for (int j = first; j < _claims.Count; j++)
            {
                var culture = _claims[j];
                int key = Label(culture);
                if (key < 0) return false;
                _batch.Keys.Add(new NativeWarDisplacement.Ledger { Culture = key, Waiting = state.Displaced[culture] });
            }
            return true;
        }

        private bool PackResidents(PopulationSoA pop, int existing)
        {
            // A mod can put one mutable resident object in several slots.
            // A later materialization can also reuse old handles. Detect
            // aliases before publication and retain managed semantics.
            int capacity = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, existing + existing / 2 + 1));
            var seen = NativeWarDisplacement.Borrow(ref _seen, capacity);
            if (seen != _seen) Array.Clear(seen, 0, capacity);
            try
            {
                for (int i = 0; i < _states.Count; i++)
                {
                    var state = _states[i];
                    if (!UniqueHandles(state, seen.AsSpan(0, capacity))) return false;
                    if (!PackState(pop, state, _batch.Regions[i].First)) return false;
                }
                return true;
            }
            finally
            {
                if (seen == _seen) Array.Clear(seen, 0, capacity);
                else ArrayPool<PopulationGroup>.Shared.Return(seen, clearArray: true);
            }
        }

        private static bool UniqueHandles(ScenarioState state, Span<PopulationGroup> seen)
        {
            foreach (var group in state.ReadRawListUnchecked())
                if (group is null || !RegisterHandle(group, seen)) return false;
            return true;
        }

        private static bool RegisterHandle(PopulationGroup group, Span<PopulationGroup> seen)
        {
            int mask = seen.Length - 1;
            int slot = RuntimeHelpers.GetHashCode(group) & mask;
            while (seen[slot] is not null)
            {
                if (ReferenceEquals(seen[slot], group)) return false;
                slot = (slot + 1) & mask;
            }
            seen[slot] = group;
            return true;
        }

        private bool PackState(PopulationSoA pop, ScenarioState state, int first)
        {
            int offset = 0, length = 0;
            int slot = state._populationSoaSlot;
            if (slot >= 0 && state._populationSoa is { } source)
            {
                if (!ReferenceEquals(source, pop) || !pop.TryGetStateSlice(slot, out offset, out length))
                    return false;
                if (state.HasDetachedOrStaleGroups(pop.GetStateRevision(slot)))
                {
                    PackColumns(pop, offset, _batch.Rows.AsSpan(first, length));
                    return true;
                }
            }
            return PackList(pop, state.ReadRawListUnchecked(), (offset, length), first);
        }

        // Even after a flush an editor may retain a live list handle.
        private bool PackList(PopulationSoA pop, List<PopulationGroup> groups, (int Offset, int Length) source, int first)
        {
            for (int i = 0; i < groups.Count; i++)
            {
                int raw = i < source.Length ? source.Offset + i : -1;
                if (!PackGroup(pop, groups[i], raw, ref _batch.Rows[first + i])) return false;
            }
            return true;
        }

        private void PackColumns(PopulationSoA pop, int offset, Span<NativeWarDisplacement.Resident> rows)
        {
            for (int i = 0; i < rows.Length; i++)
            {
                int raw = offset + i;
                rows[i].Size = pop.RawSize[raw];
                rows[i].Kind = RowNames(pop, raw) | ((ulong)pop.RawClassAndSector[raw] << 48);
            }
        }

        private bool PackGroup(PopulationSoA pop, PopulationGroup group, int raw, ref NativeWarDisplacement.Resident row)
        {
            if ((uint)group.Class > 15 || (uint)group.Sector > 15) return false;
            ulong names;
            if (raw >= 0 && SameNames(group, pop, raw))
                names = RowNames(pop, raw);
            else
            {
                int culture = Label(group.Culture), religion = Label(group.Religion), trade = Label(group.Profession);
                if ((culture | religion | trade) < 0) return false;
                names = Names(culture, religion, trade);
            }
            row.Size = group.Size;
            row.Kind = names | ((ulong)PopulationSoA.PackClassAndSector(group.Class, group.Sector) << 48);
            return true;
        }

        private static bool SameNames(PopulationGroup g, PopulationSoA pop, int raw) =>
            ReferenceEquals(g.Culture, pop.GetCulture(pop.RawCultureId[raw])) &&
            ReferenceEquals(g.Religion, pop.GetReligion(pop.RawReligionId[raw])) &&
            ReferenceEquals(g.Profession, pop.GetProfession(pop.RawProfessionId[raw]));

        private ulong RowNames(PopulationSoA pop, int raw)
        {
            int ci = pop.RawCultureId[raw], ri = pop.RawReligionId[raw], ti = pop.RawProfessionId[raw];
            return Names(ci < pop.Cultures.Count ? _cultures[ci] : 0,
                ri < pop.Religions.Count ? _religions[ri] : 0,
                ti < pop.Professions.Count ? _professions[ti] : 0);
        }

        private static ulong Names(int culture, int religion, int trade) =>
            (ushort)culture | ((ulong)religion << 16) | ((ulong)trade << 32);

        private void ExposeReadGroups()
        {
            if (_groups.Length < _states.Count) _groups = new List<PopulationGroup>[_states.Count + 32];
            for (int si = 0; si < _states.Count; si++)
            {
                // Expose exactly the lists the reference path read. The
                // getter reuses any live group handles retained by the UI.
                if ((_batch.Regions[si].Flags & NativeWarDisplacement.Read) != 0)
                    _groups[si] = _states[si].PopulationGroups;
            }
        }

        private void Publish(Campaign campaign)
        {
            ExposeReadGroups();
            int cursor = 0;
            for (int ai = 0; ai < _countries.Count; ai++)
            {
                var actor = _batch.Actors[ai];
                for (int pos = actor.First; pos < actor.End; pos++) ApplyRegion(_batch.Order[pos]);
                for (; cursor < actor.EventEnd; cursor++) ApplyTransfer(in _batch.Events[cursor]);
                // A later neighbour may send more people here. The cost is
                // due now, at this country's own population and damage.
                if (actor.Worst >= 0) ConsiderRebuilding(campaign, _countries[ai], _states[actor.Worst]);
            }

            MarkDirty(campaign);
        }

        // MarkPeopleStateDirty sets a bit. One write per affected region
        // suffices before returning to the simulation loop.
        private void MarkDirty(Campaign campaign)
        {
            for (int si = 0; si < _states.Count; si++)
                if ((_batch.Regions[si].Flags & NativeWarDisplacement.Dirty) != 0)
                    MovementRules.MarkPeopleStateDirty(campaign, _states[si]);
        }

        private void ApplyRegion(int slot)
        {
            var state = _states[slot];
            var entry = _batch.Regions[slot];
            state.WarDamage = entry.Damage;
            state.StandardOfLiving = entry.Living;
            if ((entry.Flags & NativeWarDisplacement.ClearLedger) != 0) state.Displaced.Clear();
            if ((entry.Flags & NativeWarDisplacement.AdoptOwner) != 0)
                state.DisplacedOwner = state.NationMapIndex;
            if ((entry.Flags & NativeWarDisplacement.Returned) == 0) return;
            for (int j = entry.KeyStart; j < entry.KeyStart + entry.KeyCount; j++)
            {
                long left = _batch.Keys[j].Waiting;
                if (left <= 0) state.Displaced.Remove(_claims[j]);
                else state.Displaced[_claims[j]] = left;
            }
        }

        private void ApplyTransfer(in NativeWarDisplacement.Transfer move)
        {
            int source = (int)(move.Source >> 16);
            var from = _states[source];
            var group = _groups[source][(ushort)move.Source];
            if (move.Destination == NativeWarDisplacement.Settled)
            {
                from.Displaced[group.Culture] = from.Displaced.GetValueOrDefault(group.Culture) + move.People;
                return;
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
    }
}
