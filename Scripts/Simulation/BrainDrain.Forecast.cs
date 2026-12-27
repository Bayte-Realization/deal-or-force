// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class BrainDrain
{
    internal static int NativeReviews(Campaign c) => Review.Completed(c);

    private sealed partial class Review
    {
        private Forecast _forecast;
        private int _through;
        private bool _ready;

        internal static int Completed(Campaign c) =>
            Books.TryGetValue(c, out var week) ? week._forecast?.Calls ?? 0 : 0;

        public void PrepareWindow(Campaign c, IReadOnlyList<Nation> active, int start)
        {
            if (start < _through) return;
            _ready = false;
            if (active.Count < 512 || _candidates.Count is < 16 or > NativeBrainDrain.MaxHosts) return;
            if (!NativeBrainDrain.Available(out var address)) return;

            // Never project past an interactive pause. An uninterrupted
            // turn can review several consecutive windows together.
            int width = Campaign.IsUnboundedStep
                ? NativeBrainDrain.MaxPairs / _candidates.Count / StageCountries * StageCountries
                : StageCountries;
            _through = start + Math.Min(width, active.Count - start);
            var batch = _forecast ??= new Forecast();
            _ready = batch.Prepare(c, this, active, (start, _through), address);
        }

        private Nation Destination(Campaign c, Nation source, ScenarioState[] states, out double multiplier)
        {
            multiplier = 1.0;
            if (_ready && _forecast.TryApply(source, states, out int index))
            {
#if DOF_KERNEL_TELEMETRY
                if (CheckForecast) Verify(c, source, states, index);
#endif
                if (index < 0) return null;
                var destination = _candidates[index];
                multiplier = destination.DoorMultiplier;
                return destination.Nation;
            }
            if (!UnderPressure(c, source, states)) return null;
            return BestDestinationFromPool(c, source, _candidates, out multiplier);
        }

#if DOF_KERNEL_TELEMETRY
        private static readonly bool CheckForecast =
            Environment.GetEnvironmentVariable("DOF_VERIFY_BRAIN_DRAIN") == "1";

        private void Verify(Campaign c, Nation source, ScenarioState[] states, int index)
        {
            var expected = UnderPressure(c, source, states)
                ? BestDestinationFromPool(c, source, _candidates, out _) : null;
            var actual = index < 0 ? null : _candidates[index].Nation;
            if (expected != actual)
                throw new InvalidOperationException($"Day {c.ElapsedDays}, {source.Tag} migration destination differs.");
            _forecast.VerifyPressure(source.Id, states);
        }
#endif

        private sealed partial class Forecast
        {
            private readonly NativeBrainDrain _data = new();
            private readonly Dictionary<string, int> _names = new(StringComparer.OrdinalIgnoreCase);
            private int[] _senders = Array.Empty<int>();
            private int[] _receivers = Array.Empty<int>();
            private long[] _prior = Array.Empty<long>();
            private int _slots;
            private bool _identityOn;
            public int Calls { get; private set; }

            internal bool Prepare(Campaign c, Review week, IReadOnlyList<Nation> active,
                (int First, int End) range, nint address)
            {
                if (c.Nations.Count > NativeBrainDrain.Limit || c.States.Count > NativeBrainDrain.Limit) return false;
                long pack = KernelTelemetry.Begin();
                Reset(c.Nations.Count);
                _identityOn = IdentityEnabled(c);
                try
                {
                    if (!AddHosts(c, week._candidates)) return false;
                    for (int i = range.First; i < range.End; i++)
                        if (!AddSource(c, active[i], week._war)) return false;
                    if (!_data.Reserve()) return false;
                    ResolveIdentities(c);
                    ReadLinks(c);
                    if (!_data.Forecast(address, c.Defines, pack)) return false;
                    Calls++;
                    return true;
                }
                finally
                {
                    _names.Clear();
                    ClearIdentities();
                }
            }

            private void Reset(int n)
            {
                _data.Clear();
                _slots = n;
                if (_senders.Length < n)
                {
                    _senders = new int[n + 64];
                    _receivers = new int[n + 64];
                    _prior = new long[n + 64];
                }
                Array.Fill(_senders, -1, 0, n);
                Array.Fill(_receivers, -1, 0, n);
            }

            // Receiving skilled households changes local literacy and
            // identity. Re-evaluate that country's live regions at its own
            // turn. Forecasts are never a substitute for the live intake cap.
            internal bool TryApply(Nation source, ScenarioState[] states, out int choice)
            {
                choice = -1;
                int id = source.Id;
                if ((uint)id >= (uint)_slots || _senders[id] < 0 || _prior[id] != source.WeeklyNetMigration)
                    return false;
                var row = _data.Origins[_senders[id]];
                if (row.Country != id || row.End - row.Start != states.Length) return false;
                if (ReadsIdentity(source, row) && HasEditableGroups(states)) return false;
                long apply = KernelTelemetry.Begin();
                var regions = CollectionsMarshal.AsSpan(_data.Regions);
                for (int i = 0; i < states.Length; i++)
                    states[i].BrainDrainPressure = regions[row.Start + i].Pressure;
                choice = row.Destination;
                KernelTelemetry.EndApply(NativeBrainDrain.Kernel, apply);
                return true;
            }

#if DOF_KERNEL_TELEMETRY
            internal void VerifyPressure(int id, ScenarioState[] states)
            {
                int first = _data.Origins[_senders[id]].Start;
                for (int i = 0; i < states.Length; i++)
                    if (BitConverter.SingleToInt32Bits(_data.Regions[first + i].Pressure) !=
                        BitConverter.SingleToInt32Bits(states[i].BrainDrainPressure))
                        throw new InvalidOperationException($"Migration pressure differs at region {states[i].MapIndex}.");
            }
#endif

            private int Code(string value)
            {
                if (value is null) return -1;
                if (!_names.TryGetValue(value, out int index)) _names.Add(value, index = _names.Count);
                return index;
            }

            private bool AddHosts(Campaign c, List<DestCandidate> candidates)
            {
                foreach (var target in candidates)
                {
                    var n = target.Nation;
                    if (c.NationById(n.Id) != n || _receivers[n.Id] >= 0) return false;
                    int first = _data.Peoples.Count;
                    if (target.PrimarySet is not null && !CollectPeoples(target.PrimarySet)) return false;
                    _receivers[n.Id] = _data.Hosts.Count;
                    _data.Hosts.Add(new NativeBrainDrain.Host
                    {
                        Country = n.Id, Continent = Code(n.Continent), Faith = Code(n.DeclaredReligion),
                        Family = Code(StateIdentity.CanonicalFaith(n.DeclaredReligion)),
                        Start = first, End = _data.Peoples.Count,
                        Living = n.StandardOfLiving, Stability = target.StabilityBonus,
                        Productivity = target.ProductivityBonus, OpenDoors = target.OpenDoors,
                        Labour = target.LaborShortagePull
                    });
                }
                return true;
            }

            private bool CollectPeoples(IReadOnlySet<string> peoples)
            {
                if (peoples is not HashSet<string> set || set.Comparer != StringComparer.OrdinalIgnoreCase) return false;
                if (set.Count > NativeBrainDrain.Limit - _data.Peoples.Count) return false;
                foreach (var name in set) _data.Peoples.Add(Code(name));
                return true;
            }

            private bool ReadsIdentity(Nation country, NativeBrainDrain.Origin row) =>
                _identityOn && (row.Faith >= 0 || !string.IsNullOrWhiteSpace(country.DeclaredCulture));

            // A mod can put one mutable household in two regions. The
            // reference walk must see what an earlier move did to it.
            private static bool HasEditableGroups(ScenarioState[] states)
            {
                foreach (var state in states)
                    if (!state.Unclaimed && state.Population > 0 &&
                        !state.TryGetUnexposedSoASlice(out _, out _, out _)) return true;
                return false;
            }

            private bool AddSource(Campaign c, Nation n, HashSet<int> atWar)
            {
                if (n.Movement is not null || n.Population <= 10_000) return true;
                var states = c.StatesOf(n);
                if (states.Length == 0) return true;
                if (c.NationById(n.Id) != n || _senders[n.Id] >= 0) return false;
                if (states.Length > NativeBrainDrain.Limit - _data.Regions.Count) return false;
                if (c.NationByMapIndex(n.MapIndex) != n) return false;
                var source = Describe(n, atWar.Contains(n.Id));
                bool identity = ReadsIdentity(n, source);
                if (identity && HasEditableGroups(states)) return true;
                _senders[n.Id] = _data.Origins.Count;
                _prior[n.Id] = n.WeeklyNetMigration;
                source.Start = _data.Regions.Count;
                AddRegions(n, states, identity);
                source.End = _data.Regions.Count;
                _data.Origins.Add(source);
                return true;
            }

            private NativeBrainDrain.Origin Describe(Nation nation, bool atWar)
            {
                var faith = nation.DeclaredReligion;
                bool declared = !string.IsNullOrWhiteSpace(faith) && !StateIdentity.IsSecular(faith);
                var people = DemographyCatalog.PrimaryCulture(nation.Tag);
                var policy = new Departure(nation, atWar);
                uint flags = policy.War ? NativeBrainDrain.War : 0;
                if (policy.Retention) flags |= NativeBrainDrain.Retention;
                if (policy.Strict) flags |= NativeBrainDrain.Strict;
                if (nation.GovernmentFocus == GovernmentFocus.SocialCohesion) flags |= NativeBrainDrain.Cohesion;
                return new NativeBrainDrain.Origin
                {
                    Country = nation.Id, Continent = Code(nation.Continent), Policies = flags,
                    Faith = declared ? Code(faith) : -1,
                    Family = declared ? Code(StateIdentity.CanonicalFaith(faith)) : -1,
                    Primary = string.IsNullOrEmpty(people) ? -1 : Code(people),
                    Living = nation.StandardOfLiving, Inflation = nation.Inflation,
                    Food = policy.Food
                };
            }
        }
    }
}
