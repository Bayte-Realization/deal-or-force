// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;

namespace DealOrForce.Simulation;

// A scoped historical split must keep the original job totals. A small church
// falling under the group threshold cannot turn a clerk into a farm worker.
internal readonly struct OpeningFaithMix
{
    internal readonly IReadOnlyList<(string Religion, float Share)> Families;
    private readonly IReadOnlyList<(string Religion, float Share)> _previous;

    private OpeningFaithMix(IReadOnlyList<(string Religion, float Share)> original, FaithSetting profile = null)
    {
        Families = profile?.Faiths ?? original;
        _previous = profile is null ? null : original;
    }

    internal static OpeningFaithMix For(string culture, string region, Nation nation)
    {
        if (nation?.OpeningFaith is not { } source || culture is null)
            return new(DemographyCatalog.FaithOf(culture, region, nation?.Tag));
        if (DemographyCatalog.HasFaithTable(region, nation.Tag))
            return new(DemographyCatalog.FaithOf(culture, region, nation.Tag));
        source.Peoples.TryGetValue(culture, out var profile);
        return new(DemographyCatalog.OpeningBasis(culture), profile);
    }

    internal long Credited(long workers, long floor) =>
        _previous is null ? workers : Included(_previous, 0, workers, floor);

    internal long Share(int index, long workers, long floor)
    {
        if (_previous is null || index != 0) return (long)(workers * Families[index].Share);
        return workers - Included(Families, 1, workers, floor);
    }

    private static long Included(IReadOnlyList<(string Religion, float Share)> shares,
        int first, long workers, long floor)
    {
        long count = 0;
        for (var index = first; index < shares.Count; index++)
        {
            var size = (long)(workers * shares[index].Share);
            if (size >= floor) count += size;
        }
        return count;
    }
}
