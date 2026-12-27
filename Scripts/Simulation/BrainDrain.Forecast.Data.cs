// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class BrainDrain
{
    private sealed partial class Review
    {
        private sealed partial class Forecast
        {
            private NativeAlienation _identity;
            private Nation[] _owners = Array.Empty<Nation>();
            private ScenarioState[] _states = Array.Empty<ScenarioState>();
            private float[] _scores = Array.Empty<float>();
            private int _attached, _declared;

            private void AddRegions(Nation owner, ScenarioState[] states, bool declared)
            {
                int need = _attached + states.Length;
                if (_states.Length < need)
                {
                    int capacity = Math.Max(need, Math.Max(64, _states.Length * 2));
                    Array.Resize(ref _states, capacity);
                    Array.Resize(ref _owners, capacity);
                    _scores = new float[capacity];
                }
                foreach (var state in states)
                {
                    int row = _attached++;
                    if (state.Unclaimed || state.Population <= 0)
                    {
                        _data.Regions.Add(default);
                        continue;
                    }
                    if (declared)
                    {
                        _owners[row] = owner;
                        _states[row] = state;
                        _declared++;
                    }
                    _data.Regions.Add(new NativeBrainDrain.Region
                    {
                        Active = 1, Damage = state.WarDamage, Stress = state.LivelihoodStress,
                        Stability = state.Stability, Radicalism = state.Radicalism, Employment = state.EmploymentTarget,
                        Divergence = state.PoliticalDivergence, Approval = state.GovernmentApproval,
                        Living = state.StandardOfLiving, Literacy = state.Literacy,
                        Universities = state.Buildings.GetValueOrDefault(BuildingKind.University),
                        Labs = state.Buildings.GetValueOrDefault(BuildingKind.ResearchLab)
                    });
                }
            }

            // Match StateIdentity.RegionAlienation, including its legacy
            // feature override and handling of exposed or detached lists.
            private static bool IdentityEnabled(Campaign c)
            {
                if (c.FeatureOverrides.TryGetValue("state_identity", out bool enabled)) return enabled;
                return c.Defines.Features is null || !c.Defines.Features.TryGetValue("state_identity", out enabled) || enabled;
            }

            private void ResolveIdentities(Campaign c)
            {
                if (_declared == 0) return;
                bool native = _declared >= 64 && NativeAlienation.Available &&
                    (_identity ??= new NativeAlienation()).TryRead(c, _owners, _states, 0, _attached, _scores);
                var regions = CollectionsMarshal.AsSpan(_data.Regions);
                for (int i = 0; i < _attached; i++)
                {
                    if (_states[i] is not { } state) continue;
                    regions[i].Identity = native ? _scores[i] : StateIdentity.RegionAlienation(c, _owners[i], state);
                }
            }

            private void ClearIdentities()
            {
                Array.Clear(_owners, 0, _attached);
                Array.Clear(_states, 0, _attached);
                _attached = _declared = 0;
            }

            private void ReadLinks(Campaign c)
            {
                int count = c.Nations.Count;
                int width = _data.Hosts.Count;
                var origins = CollectionsMarshal.AsSpan(_data.Origins);
                for (int i = 0; i < origins.Length; i++)
                {
                    var n = c.Nations[origins[i].Country];
                    int first = _data.Trades.Count;
                    foreach (var (id, trade) in n.TradePartners)
                    {
                        if ((uint)id >= (uint)count || _receivers[id] < 0) continue;
                        _data.Trades.Add(trade);
                        _data.Links[i * width + _receivers[id]].TradeAt(_data.Trades.Count - first);
                    }
                    origins[i].TradeEnd = _data.Trades.Count;
                }

                // A short on-screen window needs just a few lookups. A
                // world pass visits many of the same pairs twice, so use
                // one ordered scan of each table. Awake entries win.
                long pairs = (long)width * _data.Origins.Count;
                if (pairs * 3 < (long)c.Relations.Count + c.DormantRelations.Count)
                    ReadWindow(c, width);
                else
                {
                    ReadGraph(c.DormantRelations, count, width);
                    ReadGraph(c.Relations, count, width);
                }
            }

            private void ReadWindow(Campaign c, int width)
            {
                var origins = CollectionsMarshal.AsSpan(_data.Origins);
                var hosts = CollectionsMarshal.AsSpan(_data.Hosts);
                for (int i = 0; i < origins.Length; i++)
                {
                    ref readonly var source = ref origins[i];
                    for (int j = 0; j < width; j++)
                    {
                        ref readonly var host = ref hosts[j];
                        if (host.Living <= source.Living + .05f) continue;
                        var relation = CampaignDiplomacy.Peek(c, source.Country, host.Country);
                        _data.Links[i * width + j].SetFlags(Flags(relation));
                    }
                }
            }

            private void ReadGraph(Dictionary<long, DiplomaticRelation> table, int n, int width)
            {
                foreach (var pair in table)
                {
                    int a = (int)(pair.Key >> 32), b = (int)pair.Key;
                    if ((uint)a >= (uint)b || (uint)b >= (uint)n) continue;
                    int sendA = _senders[a], sendB = _senders[b];
                    int hostA = _receivers[a], hostB = _receivers[b];
                    bool ab = (sendA | hostB) >= 0;
                    bool ba = (sendB | hostA) >= 0;
                    if (!ab && !ba) continue;
                    ushort flags = Flags(pair.Value);
                    if (ab) _data.Links[sendA * width + hostB].SetFlags(flags);
                    if (ba) _data.Links[sendB * width + hostA].SetFlags(flags);
                }
            }

            private static ushort Flags(DiplomaticRelation relation)
            {
                if (relation is null) return 0;
                if (relation.EmbargoByA || relation.EmbargoByB || relation.Stance == DiplomaticStance.Rival)
                    return NativeBrainDrain.Barred;
                return relation.Opinion > 15f ? NativeBrainDrain.Friendly : (ushort)0;
            }
        }
    }
}
