// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class DiplomaticRelation
{
    // Only hosts that have a live grant can contribute an otherwise neutral
    // passage. A weak upper bound also covers loaded and dormant relations.
    // A different campaign or a replaced object can add an extra candidate,
    // never a permission: the caller rechecks this campaign's current pair.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DiplomaticRelation, WeakReference<DiplomaticRelation>>
        PassageGrants = new();
    [ThreadStatic] private static List<WeakReference<DiplomaticRelation>> _grantReaders;
    [ThreadStatic] private static int _grantReaderVersion;

    private void TrackPassageGrant()
    {
        if (_militaryAccessByA || _militaryAccessByB)
            PassageGrants.GetValue(this, static grant => new WeakReference<DiplomaticRelation>(grant));
        else PassageGrants.Remove(this);
    }

    internal static void PossiblePassageHosts(List<int> hosts, int guest = -1) =>
        ReadPassageGrants(hosts, guest, null);

    // Supply prepares all guests together, once between opportunities for new orders.
    internal static void PossiblePassagePairs(List<(int Guest, int Host)> pairs) =>
        ReadPassageGrants(null, -1, pairs);

    private static void ReadPassageGrants(List<int> hosts, int guest, List<(int Guest, int Host)> pairs)
    {
        // Enumerating the weak table locks and allocates an enumerator for
        // every route. Reuse weak handles until a grant changes. Even when a
        // save is being restored, read both IDs and both directions live.
        var version = RouteAccessMutationVersion;
        var readers = _grantReaders;
        if (readers is null || _grantReaderVersion != version)
        {
            readers = _grantReaders ??= new List<WeakReference<DiplomaticRelation>>();
            readers.Clear();
            foreach (var pair in PassageGrants) readers.Add(pair.Value);
            _grantReaderVersion = version;
        }
        for (var i = 0; i < readers.Count; i++)
        {
            if (!readers[i].TryGetTarget(out var relation)) continue;
            // A permits B to enter A. Omit grants to other guests before
            // crossing the ABI. The live campaign still verifies every pair.
            if (relation.MilitaryAccessByA && (guest < 0 || relation.B == guest))
            {
                hosts?.Add(relation.A);
                pairs?.Add((relation.B, relation.A));
            }
            if (relation.MilitaryAccessByB && (guest < 0 || relation.A == guest))
            {
                hosts?.Add(relation.B);
                pairs?.Add((relation.A, relation.B));
            }
        }
    }
}
