using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DealOrForce.Simulation;

public static partial class MovementRules
{
    private static int AccumulateRegionScratch(MovementPeopleCache cache, ScenarioState region, out ulong signature)
    {
        var stamp = ++cache.CultureStampTick;
        if (stamp == 0)
        {
            Array.Clear(cache.CultureStamp);
            Array.Clear(cache.NewRelStamp);
            stamp = cache.CultureStampTick = 1;
        }
        cache.TouchedCultures.Clear();
        cache.RegionRelCultList.Clear();
        cache.ScratchNewRelIds.Clear();

        signature = DemographyHeader(region);
        var groups = CollectionsMarshal.AsSpan(region.PopulationGroups);
        if (groups.Length == 0) return stamp;

        // The ranks order this region's rows only if they are current now and no new name
        // turns up while it is read; otherwise the rows are compared as text, as they were.
        var ranked = !cache.RawRanksStale;
        var rows = 0;

        string lastCulture = null;
        string lastRawCulture = null;
        var lastCultId = -1;
        var lastCultRank = 0;
        string lastReligion = null;
        var lastRelId = -1;
        var sig = signature;
        uint cultureHash = 0, religionHash = 0;

        for (var gi = 0; gi < groups.Length; gi++)
        {
            var group = groups[gi];
            if (group.Size <= 0) continue;
            if (lastCultId < 0 || !ReferenceEquals(group.Culture, lastCulture))
            {
                lastCulture = group.Culture;
                var raw = FindRawRow(cache, lastCulture);
                if (raw < 0)
                {
                    raw = CanonicalRow(cache, ref lastCulture);
                    group.Culture = lastCulture;
                }
                lastRawCulture = lastCulture ?? "";
                lastCultId = cache.RawCultureId[raw];
                if (lastCultId < 0) cache.RawCultureId[raw] = lastCultId = ResolveCulture(cache, lastRawCulture).Id;
                lastCultRank = cache.RawRank[raw];
                cultureHash = (uint)cache.RawHash[raw];
            }
            if (lastRelId < 0 || !ReferenceEquals(group.Religion, lastReligion))
            {
                lastReligion = group.Religion;
                var raw = FindRawRow(cache, lastReligion);
                if (raw < 0)
                {
                    raw = CanonicalRow(cache, ref lastReligion);
                    group.Religion = lastReligion;
                }
                lastRelId = cache.RawReligionId[raw];
                if (lastRelId < 0) cache.RawReligionId[raw] = lastRelId = ResolveReligion(cache, lastReligion ?? "");
                religionHash = (uint)cache.RawHash[raw];
            }
            sig = MixPopulationGroup(sig, group.Size, cultureHash, religionHash);
            var cultId = lastCultId;
            var relId = lastRelId;

            if (cache.CultureStamp[cultId] != stamp)
            {
                cache.CultureStamp[cultId] = stamp;
                cache.CultureSum[cultId] = group.Size;
                cache.TouchedCultures.Add(cultId);
                cache.CultureRowHead[cultId] = -1;
            }
            else
            {
                cache.CultureSum[cultId] += group.Size;
            }

            if (cache.NewRelStamp[relId] != stamp)
            {
                cache.NewRelStamp[relId] = stamp;
                cache.ScratchNewRelIds.Add(relId);
            }

            // This group's (faith, culture) row: one of the few its culture already has here,
            // or a new one, in the order the pairs are first met.
            var row = cache.CultureRowHead[cultId];
            while (row >= 0 && cache.RowRel[row] != relId) row = cache.RowNext[row];
            if (row >= 0)
            {
                cache.RowSize[row] += group.Size;
                continue;
            }
            if (rows == cache.RowRel.Length)
            {
                var capacity = rows * 2;
                Array.Resize(ref cache.RowRel, capacity);
                Array.Resize(ref cache.RowCult, capacity);
                Array.Resize(ref cache.RowRaw, capacity);
                Array.Resize(ref cache.RowSize, capacity);
                Array.Resize(ref cache.RowNext, capacity);
                Array.Resize(ref cache.RowRank, capacity);
            }
            row = rows++;
            cache.RowRel[row] = relId;
            cache.RowCult[row] = cultId;
            cache.RowRaw[row] = lastRawCulture;
            cache.RowSize[row] = group.Size;
            cache.RowRank[row] = lastCultRank;
            cache.RowNext[row] = cache.CultureRowHead[cultId];
            cache.CultureRowHead[cultId] = row;
        }

        signature = sig;
        var list = cache.RegionRelCultList;
        if (CanonicalPeopleOrder && rows > 1 && ranked && !cache.RawRanksStale)
        {
            // By the name's rank, then by the order met. Two rows of one faith never share a
            // name (one name is one culture, and a faith has one row a culture), so within a
            // faith - the only order the index keeps - this is the order comparing text gives.
            if (cache.RowKeys.Length < rows) cache.RowKeys = new long[cache.RowRel.Length];
            var keys = cache.RowKeys;
            for (var row = 0; row < rows; row++) keys[row] = ((long)cache.RowRank[row] << 32) | (uint)row;
            Array.Sort(keys, 0, rows);
            for (var k = 0; k < rows; k++)
            {
                var row = (int)(uint)keys[k];
                list.Add((cache.RowRel[row], cache.RowCult[row], cache.RowRaw[row], cache.RowSize[row]));
            }
        }
        else
        {
            for (var row = 0; row < rows; row++)
                list.Add((cache.RowRel[row], cache.RowCult[row], cache.RowRaw[row], cache.RowSize[row]));
            if (CanonicalPeopleOrder && rows > 1)
                list.Sort(static (a, b) => string.CompareOrdinal(a.RawCulture, b.RawCulture));
        }
        Array.Clear(cache.RowRaw, 0, rows);
        return stamp;
    }

    private static int[] StorePeopleIds(int[] existing, ReadOnlySpan<int> ids, out int count)
    {
        count = ids.Length;
        if (count == 0) return existing ?? Array.Empty<int>();
        var arr = existing is not null && existing.Length >= count ? existing : new int[Math.Max(16, count + (count >> 1))];
        ids.CopyTo(arr);
        return arr;
    }

    private const int PeopleIndexChunkSize = 128;

    /// <summary>Regions one bounded stage of an index build or patch reads before it asks the frame budget.</summary>
    private const int PeopleIndexStageStates = 128;

    /// <summary>Cultures or faiths one bounded stage of a patch merges before it asks the frame budget.</summary>
    private const int PeopleIndexMergeBatch = 128;

    private sealed class PeopleWorkerScratch
    {
        public int StampTick;
        public int[] CultureStamp = new int[64];
        public long[] CultureSum = new long[64];
        public int[] CultureRowHead = new int[64];
        public int[] NewRelStamp = new int[64];
        public int[] RowRel = new int[64];
        public string[] RowRaw = new string[64];
        public long[] RowSize = new long[64];
        public int[] RowNext = new int[64];
        public long[] RowKeys = new long[64];
        public readonly List<int> TouchedCultures = new();
        public readonly List<int> NewRelIds = new();
    }

    [ThreadStatic] private static PeopleWorkerScratch _peopleWorkerScratch;

    private static void BuildPeopleIndexChunk(Campaign campaign, MovementPeopleCache cache,
        IReadOnlyList<ScenarioState> orderedStates, int start, int end)
    {
        var count = end - start;
        if (count < 48 || !CanonicalPeopleOrder || !DeterministicParallel.Enabled(campaign))
        {
            BuildPeopleIndexBatch(cache, orderedStates, start, end);
            return;
        }
        if (cache.RawRanksStale) RankRawRows(cache);
        if (cache.ParallelSlots.Length < count)
        {
            var oldLen = cache.ParallelSlots.Length;
            Array.Resize(ref cache.ParallelSlots, Math.Max(PeopleIndexChunkSize, count));
            for (var i = oldLen; i < cache.ParallelSlots.Length; i++)
                cache.ParallelSlots[i] = new MovementPeopleCache.ParallelStateSlot();
        }
        var slots = cache.ParallelSlots;
        var cultCap = cache.CanonicalCultures.Count;
        var relCap = cache.ReligionBucketsById.Count;

        DeterministicParallel.ForRange(campaign, start, end, (from, to) =>
        {
            var worker = _peopleWorkerScratch ??= new PeopleWorkerScratch();
            if (worker.CultureStamp.Length < cultCap)
            {
                var nextCap = Math.Max(64, cultCap * 2);
                worker.CultureStamp = new int[nextCap];
                worker.CultureSum = new long[nextCap];
                worker.CultureRowHead = new int[nextCap];
            }
            if (worker.NewRelStamp.Length < relCap)
                worker.NewRelStamp = new int[Math.Max(64, relCap * 2)];

            for (var idx = from; idx < to; idx++)
                AccumulateWorkerSlot(cache, worker, orderedStates[idx], slots[idx - start]);
        }, minItems: 32);

        for (var idx = start; idx < end; idx++)
        {
            var slot = slots[idx - start];
            if (slot.NeedsMainThread)
            {
                // Only this region goes the serial way (see AccumulatePatchSlotsChunk): the ones
                // after it were read against names this region's canonicalisation cannot change.
                BuildPeopleIndexBatch(cache, orderedStates, idx, idx + 1);
                continue;
            }
            cache.StateDemographySigs[idx] = slot.Sig;
            var region = orderedStates[idx];
            if (idx < cache.StateHeaderPop.Length)
            {
                cache.StateHeaderPop[idx] = region?.Population ?? 0L;
                cache.StateHeaderGroupCount[idx] = region?.PopulationGroupCount ?? 0;
            }
            if (region is null || region.PopulationGroupCount == 0)
            {
                cache.StateCultCounts[idx] = 0;
                cache.StateRelCounts[idx] = 0;
                continue;
            }
            for (var ti = 0; ti < slot.CultCount; ti++)
                cache.CultureBucketsById[slot.CultIds[ti]].Add(new CultureRegionBucket(region, slot.CultSums[ti]));
            for (var ri = 0; ri < slot.RelCultCount; ri++)
            {
                var item = slot.RelCults[ri];
                cache.ReligionBucketsById[item.RelId].Add(new ReligionCultureBucket(region, item.RawCulture, item.Size));
            }
            cache.StateCultIds[idx] = StorePeopleIds(cache.StateCultIds[idx], slot.CultIds.AsSpan(0, slot.CultCount), out cache.StateCultCounts[idx]);
            cache.StateRelIds[idx] = StorePeopleIds(cache.StateRelIds[idx], slot.NewRelIds.AsSpan(0, slot.NewRelCount), out cache.StateRelCounts[idx]);
        }
    }

    private static void AccumulateWorkerSlot(MovementPeopleCache cache, PeopleWorkerScratch worker,
        ScenarioState region, MovementPeopleCache.ParallelStateSlot slot)
    {
        slot.NeedsMainThread = false;
        if (region is null || region.PopulationGroupCount == 0)
        {
            slot.Sig = StateDemographySignature(cache, region);
            slot.CultCount = 0;
            slot.RelCultCount = 0;
            slot.NewRelCount = 0;
            return;
        }
        var groups = new PopulationIdentityRows(region);
        var stamp = ++worker.StampTick;
        if (stamp == 0)
        {
            Array.Clear(worker.CultureStamp);
            Array.Clear(worker.NewRelStamp);
            stamp = worker.StampTick = 1;
        }
        worker.TouchedCultures.Clear();
        worker.NewRelIds.Clear();

        var sig = DemographyHeader(region);
        uint cultureHash = 0, religionHash = 0;
        var rows = 0;
        var lastRow = -1;
        var ordered = true;
        string lastCulture = null, lastRawCulture = null, lastReligion = null;
        var lastCultId = -1;
        var lastCultRank = 0;
        var lastRelId = -1;
        var rawCultureIds = cache.RawCultureId;
        var rawReligionIds = cache.RawReligionId;
        var rawRanks = cache.RawRank;
        var rawHash = cache.RawHash;

        for (var gi = 0; gi < groups.Count; gi++)
        {
            var group = groups[gi];
            if (group.Size <= 0) continue;
            var sameCulture = lastCultId >= 0 && ReferenceEquals(group.Culture, lastCulture);
            var sameReligion = lastRelId >= 0 && ReferenceEquals(group.Religion, lastReligion);
            // Adjacent professions can belong to the same community. Keep one stamp
            // contribution per group, but reuse the row we just located.
            if (sameCulture && sameReligion)
            {
                sig = MixPopulationGroup(sig, group.Size, cultureHash, religionHash);
                worker.CultureSum[lastCultId] += group.Size;
                worker.RowSize[lastRow] += group.Size;
                continue;
            }
            if (!sameCulture)
            {
                lastCulture = group.Culture;
                var raw = FindRawRow(cache, lastCulture);
                if (raw < 0 || (lastCultId = rawCultureIds[raw]) < 0 || lastCultId >= worker.CultureStamp.Length)
                {
                    slot.NeedsMainThread = true;
                    return;
                }
                lastRawCulture = lastCulture ?? "";
                lastCultRank = rawRanks[raw];
                cultureHash = (uint)rawHash[raw];
            }
            if (!sameReligion)
            {
                lastReligion = group.Religion;
                var raw = FindRawRow(cache, lastReligion);
                if (raw < 0 || (lastRelId = rawReligionIds[raw]) < 0 || lastRelId >= worker.NewRelStamp.Length)
                {
                    slot.NeedsMainThread = true;
                    return;
                }
                religionHash = (uint)rawHash[raw];
            }
            sig = MixPopulationGroup(sig, group.Size, cultureHash, religionHash);

            var cultId = lastCultId;
            var relId = lastRelId;
            if (worker.CultureStamp[cultId] != stamp)
            {
                worker.CultureStamp[cultId] = stamp;
                worker.CultureSum[cultId] = group.Size;
                worker.TouchedCultures.Add(cultId);
                worker.CultureRowHead[cultId] = -1;
            }
            else
            {
                worker.CultureSum[cultId] += group.Size;
            }
            if (worker.NewRelStamp[relId] != stamp)
            {
                worker.NewRelStamp[relId] = stamp;
                worker.NewRelIds.Add(relId);
            }
            var row = worker.CultureRowHead[cultId];
            while (row >= 0 && worker.RowRel[row] != relId) row = worker.RowNext[row];
            if (row >= 0)
            {
                lastRow = row;
                worker.RowSize[row] += group.Size;
                continue;
            }
            if (rows == worker.RowRel.Length)
            {
                var capacity = rows * 2;
                Array.Resize(ref worker.RowRel, capacity);
                Array.Resize(ref worker.RowRaw, capacity);
                Array.Resize(ref worker.RowSize, capacity);
                Array.Resize(ref worker.RowNext, capacity);
                Array.Resize(ref worker.RowKeys, capacity);
            }
            row = rows++;
            worker.RowRel[row] = relId;
            lastRow = row;
            worker.RowRaw[row] = lastRawCulture;
            worker.RowSize[row] = group.Size;
            var key = ((long)lastCultRank << 32) | (uint)row;
            if (row > 0 && key < worker.RowKeys[row - 1]) ordered = false;
            worker.RowKeys[row] = key;
            worker.RowNext[row] = worker.CultureRowHead[cultId];
            worker.CultureRowHead[cultId] = row;
        }
        slot.Sig = sig;

        // Stable ties are ordered by the original row. Write the final slot
        // directly, without staging and copying the same tuples a second time.
        slot.RelCultCount = rows;
        if (slot.RelCults.Length < rows) slot.RelCults = new (int, string, long)[rows];
        var keys = worker.RowKeys;
        if (!ordered) Array.Sort(keys, 0, rows);
        for (var k = 0; k < rows; k++)
        {
            var row = (int)(uint)keys[k];
            slot.RelCults[k] = (worker.RowRel[row], worker.RowRaw[row], worker.RowSize[row]);
        }
        Array.Clear(worker.RowRaw, 0, rows);

        var cultCount = worker.TouchedCultures.Count;
        slot.CultCount = cultCount;
        if (slot.CultIds.Length < cultCount)
        {
            slot.CultIds = new int[cultCount];
            slot.CultSums = new long[cultCount];
        }
        for (var i = 0; i < cultCount; i++)
        {
            var cid = worker.TouchedCultures[i];
            slot.CultIds[i] = cid;
            slot.CultSums[i] = worker.CultureSum[cid];
        }

        var relCount = worker.NewRelIds.Count;
        slot.NewRelCount = relCount;
        if (slot.NewRelIds.Length < relCount) slot.NewRelIds = new int[relCount];
        CollectionsMarshal.AsSpan(worker.NewRelIds).CopyTo(slot.NewRelIds);
    }

    private static void BuildPeopleIndexBatch(MovementPeopleCache cache, IReadOnlyList<ScenarioState> orderedStates, int start, int end)
    {
        if (cache.RawRanksStale) RankRawRows(cache);
        for (var idx = start; idx < end; idx++)
        {
            var region = orderedStates[idx];
            if (idx < cache.StateHeaderPop.Length)
            {
                cache.StateHeaderPop[idx] = region?.Population ?? 0L;
                cache.StateHeaderGroupCount[idx] = region?.PopulationGroupCount ?? 0;
            }
            if (region is null || region.PopulationGroupCount == 0)
            {
                cache.StateDemographySigs[idx] = region is null ? 0UL : DemographyHeader(region);
                cache.StateCultCounts[idx] = 0;
                cache.StateRelCounts[idx] = 0;
                continue;
            }

            AccumulateRegionScratch(cache, region, out var signature);
            cache.StateDemographySigs[idx] = signature;

            var touched = CollectionsMarshal.AsSpan(cache.TouchedCultures);
            for (var ti = 0; ti < touched.Length; ti++)
            {
                var cultId = touched[ti];
                cache.CultureBucketsById[cultId].Add(new CultureRegionBucket(region, cache.CultureSum[cultId]));
            }

            var relCults = CollectionsMarshal.AsSpan(cache.RegionRelCultList);
            for (var ri = 0; ri < relCults.Length; ri++)
            {
                var item = relCults[ri];
                cache.ReligionBucketsById[item.RelId].Add(new ReligionCultureBucket(region, item.RawCulture, item.Size));
            }

            cache.StateCultIds[idx] = StorePeopleIds(cache.StateCultIds[idx], touched, out cache.StateCultCounts[idx]);
            cache.StateRelIds[idx] = StorePeopleIds(cache.StateRelIds[idx], CollectionsMarshal.AsSpan(cache.ScratchNewRelIds), out cache.StateRelCounts[idx]);
        }
    }

    private static void AddPatchCultOp(MovementPeopleCache cache, int patchTick, int cultId, int mapIndex, ScenarioState region, long size)
    {
        if (cache.PatchCultStamp[cultId] != patchTick)
        {
            cache.PatchCultStamp[cultId] = patchTick;
            cache.PatchCultHead[cultId] = -1;
            cache.PatchCultTail[cultId] = -1;
            cache.TouchedPatchCults.Add(cultId);
        }
        var opIdx = cache.ScratchCultOps.Count;
        cache.ScratchCultOps.Add((mapIndex, region, size));
        cache.ScratchCultOpsNext.Add(-1);
        if (cache.PatchCultHead[cultId] < 0) cache.PatchCultHead[cultId] = opIdx;
        else cache.ScratchCultOpsNext[cache.PatchCultTail[cultId]] = opIdx;
        cache.PatchCultTail[cultId] = opIdx;
    }

    private static void AddPatchRelOp(MovementPeopleCache cache, int patchTick, int relId, int mapIndex, ScenarioState region, string rawCulture, long size)
    {
        if (cache.PatchRelStamp[relId] != patchTick)
        {
            cache.PatchRelStamp[relId] = patchTick;
            cache.PatchRelHead[relId] = -1;
            cache.PatchRelTail[relId] = -1;
            cache.TouchedPatchRels.Add(relId);
        }
        var opIdx = cache.ScratchRelOps.Count;
        cache.ScratchRelOps.Add((mapIndex, region, rawCulture, size));
        cache.ScratchRelOpsNext.Add(-1);
        if (cache.PatchRelHead[relId] < 0) cache.PatchRelHead[relId] = opIdx;
        else cache.ScratchRelOpsNext[cache.PatchRelTail[relId]] = opIdx;
        cache.PatchRelTail[relId] = opIdx;
    }

    private static void AccumulatePatchSlotsBatch(MovementPeopleCache cache, IReadOnlyList<ScenarioState> orderedStates, int patchTick, int start, int end)
    {
        if (cache.RawRanksStale) RankRawRows(cache);
        for (var di = start; di < end; di++)
        {
            var slot = cache.DirtySlots[di];
            var region = orderedStates[slot];
            var stamp = AccumulateRegionScratch(cache, region, out var signature);
            var mapIndex = region.MapIndex;

            var oldCults = cache.StateCultIds[slot];
            var oldCultCount = cache.StateCultCounts[slot];
            if (oldCults is not null)
            {
                for (var oi = 0; oi < oldCultCount; oi++)
                {
                    var oldCultId = oldCults[oi];
                    if (cache.CultureStamp[oldCultId] != stamp)
                        AddPatchCultOp(cache, patchTick, oldCultId, mapIndex, region, 0L);
                }
            }
            var touched = CollectionsMarshal.AsSpan(cache.TouchedCultures);
            for (var ti = 0; ti < touched.Length; ti++)
            {
                var cultId = touched[ti];
                AddPatchCultOp(cache, patchTick, cultId, mapIndex, region, cache.CultureSum[cultId]);
            }

            var relCults = CollectionsMarshal.AsSpan(cache.RegionRelCultList);
            for (var ri = 0; ri < relCults.Length; ri++)
            {
                var item = relCults[ri];
                AddPatchRelOp(cache, patchTick, item.RelId, mapIndex, region, item.RawCulture, item.Size);
            }
            var oldRels = cache.StateRelIds[slot];
            var oldRelCount = cache.StateRelCounts[slot];
            if (oldRels is not null)
            {
                for (var oi = 0; oi < oldRelCount; oi++)
                {
                    var oldRelId = oldRels[oi];
                    if (cache.NewRelStamp[oldRelId] != stamp)
                        AddPatchRelOp(cache, patchTick, oldRelId, mapIndex, region, null, 0L);
                }
            }

            cache.StateCultIds[slot] = StorePeopleIds(cache.StateCultIds[slot], touched, out cache.StateCultCounts[slot]);
            cache.StateRelIds[slot] = StorePeopleIds(cache.StateRelIds[slot], CollectionsMarshal.AsSpan(cache.ScratchNewRelIds), out cache.StateRelCounts[slot]);
            cache.StateDemographySigs[slot] = signature;
            if (slot < cache.StateHeaderPop.Length)
            {
                cache.StateHeaderPop[slot] = region?.Population ?? 0L;
                cache.StateHeaderGroupCount[slot] = region?.PopulationGroupCount ?? 0;
            }
        }
    }

    /// <summary>
    /// The dirty regions of an incremental patch, read side by side and applied in order.
    ///
    /// Reading a region's people (who lives there, under which names, in which order) is the
    /// expensive half of a patch and touches nothing but that region and the index's own name
    /// tables, which nobody writes while it runs - the same read <see cref="BuildPeopleIndexChunk"/>
    /// already does side by side for a full build. The writes - the per-culture and per-faith
    /// operations, the stored ids, the stamps - are then made on this thread, slot by slot in the
    /// same ascending order <see cref="AccumulatePatchSlotsBatch"/> makes them, so the operation
    /// lists, and therefore every bucket list after the merge, are the serial ones. A region whose
    /// names the tables have not met yet (a new name, a string to be made canonical) is handed,
    /// with every region after it, to the serial batch, exactly as the full build does.
    /// </summary>
    private static void AccumulatePatchSlotsChunk(Campaign campaign, MovementPeopleCache cache,
        IReadOnlyList<ScenarioState> orderedStates, int patchTick, int start, int end)
    {
        var count = end - start;
        if (count < 48 || !CanonicalPeopleOrder || !DeterministicParallel.Enabled(campaign))
        {
            AccumulatePatchSlotsBatch(cache, orderedStates, patchTick, start, end);
            return;
        }
        if (cache.RawRanksStale) RankRawRows(cache);
        if (cache.ParallelSlots.Length < count)
        {
            var oldLen = cache.ParallelSlots.Length;
            Array.Resize(ref cache.ParallelSlots, Math.Max(PeopleIndexChunkSize, count));
            for (var i = oldLen; i < cache.ParallelSlots.Length; i++)
                cache.ParallelSlots[i] = new MovementPeopleCache.ParallelStateSlot();
        }
        var slots = cache.ParallelSlots;
        var dirty = cache.DirtySlots;
        var cultCap = cache.CanonicalCultures.Count;
        var relCap = cache.ReligionBucketsById.Count;

        DeterministicParallel.ForRange(campaign, start, end, (from, to) =>
        {
            var worker = _peopleWorkerScratch ??= new PeopleWorkerScratch();
            if (worker.CultureStamp.Length < cultCap)
            {
                var nextCap = Math.Max(64, cultCap * 2);
                worker.CultureStamp = new int[nextCap];
                worker.CultureSum = new long[nextCap];
                worker.CultureRowHead = new int[nextCap];
            }
            if (worker.NewRelStamp.Length < relCap)
                worker.NewRelStamp = new int[Math.Max(64, relCap * 2)];

            for (var di = from; di < to; di++)
                AccumulateWorkerSlot(cache, worker, orderedStates[dirty[di]], slots[di - start]);
        }, minItems: 32);

        for (var di = start; di < end; di++)
        {
            var read = slots[di - start];
            if (read.NeedsMainThread)
            {
                // This one region carries a name object the tables have not met (a group made
                // today by a migration or an assimilation carries its own string): it is read
                // here, by the serial path, which makes the name canonical and resolves it. The
                // regions after it keep their side-by-side reading - a name they did not carry
                // cannot change what they read, and one they did carry sent them here too.
                AccumulatePatchSlotsBatch(cache, orderedStates, patchTick, di, di + 1);
                continue;
            }
            ApplyPatchSlot(cache, orderedStates, patchTick, dirty[di], read);
        }
    }

    /// <summary>
    /// One region's patch from a slot read beside the others: the same operations, in the same
    /// order, that <see cref="AccumulatePatchSlotsBatch"/> writes for it from the shared scratch.
    /// </summary>
    private static void ApplyPatchSlot(MovementPeopleCache cache, IReadOnlyList<ScenarioState> orderedStates,
        int patchTick, int slot, MovementPeopleCache.ParallelStateSlot read)
    {
        var region = orderedStates[slot];
        var stamp = ++cache.CultureStampTick;
        if (stamp == 0)
        {
            Array.Clear(cache.CultureStamp);
            Array.Clear(cache.NewRelStamp);
            stamp = cache.CultureStampTick = 1;
        }
        var cultIds = read.CultIds;
        var cultCount = read.CultCount;
        for (var i = 0; i < cultCount; i++) cache.CultureStamp[cultIds[i]] = stamp;
        var relIds = read.NewRelIds;
        var relCount = read.NewRelCount;
        for (var i = 0; i < relCount; i++) cache.NewRelStamp[relIds[i]] = stamp;
        var mapIndex = region.MapIndex;

        var oldCults = cache.StateCultIds[slot];
        var oldCultCount = cache.StateCultCounts[slot];
        if (oldCults is not null)
        {
            for (var oi = 0; oi < oldCultCount; oi++)
            {
                var oldCultId = oldCults[oi];
                if (cache.CultureStamp[oldCultId] != stamp)
                    AddPatchCultOp(cache, patchTick, oldCultId, mapIndex, region, 0L);
            }
        }
        var sums = read.CultSums;
        for (var ti = 0; ti < cultCount; ti++)
            AddPatchCultOp(cache, patchTick, cultIds[ti], mapIndex, region, sums[ti]);

        var relCults = read.RelCults;
        for (var ri = 0; ri < read.RelCultCount; ri++)
        {
            var item = relCults[ri];
            AddPatchRelOp(cache, patchTick, item.RelId, mapIndex, region, item.RawCulture, item.Size);
        }
        var oldRels = cache.StateRelIds[slot];
        var oldRelCount = cache.StateRelCounts[slot];
        if (oldRels is not null)
        {
            for (var oi = 0; oi < oldRelCount; oi++)
            {
                var oldRelId = oldRels[oi];
                if (cache.NewRelStamp[oldRelId] != stamp)
                    AddPatchRelOp(cache, patchTick, oldRelId, mapIndex, region, null, 0L);
            }
        }

        cache.StateCultIds[slot] = StorePeopleIds(cache.StateCultIds[slot], cultIds.AsSpan(0, cultCount), out cache.StateCultCounts[slot]);
        cache.StateRelIds[slot] = StorePeopleIds(cache.StateRelIds[slot], relIds.AsSpan(0, relCount), out cache.StateRelCounts[slot]);
        cache.StateDemographySigs[slot] = read.Sig;
        if (slot < cache.StateHeaderPop.Length)
        {
            cache.StateHeaderPop[slot] = region?.Population ?? 0L;
            cache.StateHeaderGroupCount[slot] = region?.PopulationGroupCount ?? 0;
        }
    }

    // Dirty slots and bucket rows both follow strict MapIndex order. Walk them once.
    // Replace rows in place until the first insertion or removal shifts the indices,
    // then buffer only the remaining suffix. The list itself is shared with the name index.
    private static void MergePatchCultBatch(MovementPeopleCache cache, int start, int end)
    {
        var scratch = cache.ScratchCultBuckets;
        var ops = CollectionsMarshal.AsSpan(cache.ScratchCultOps);
        var next = CollectionsMarshal.AsSpan(cache.ScratchCultOpsNext);
        for (var ci = start; ci < end; ci++)
        {
            var id = cache.TouchedPatchCults[ci];
            var list = cache.CultureBucketsById[id];
            var rows = CollectionsMarshal.AsSpan(list);
            var cursor = 0;
            var rewriteAt = -1;
            for (var op = cache.PatchCultHead[id]; op >= 0; op = next[op])
            {
                ref readonly var change = ref ops[op];
                var before = cursor;
                while (cursor < rows.Length && rows[cursor].Region.MapIndex < change.MapIndex) cursor++;
                if (rewriteAt >= 0) scratch.AddRange(rows[before..cursor]);
                var found = cursor < rows.Length && rows[cursor].Region.MapIndex == change.MapIndex;
                if (rewriteAt < 0 && found && change.Size > 0)
                {
                    rows[cursor++] = new CultureRegionBucket(change.Region, change.Size);
                    continue;
                }
                if (rewriteAt < 0)
                {
                    rewriteAt = cursor;
                    scratch.Clear();
                }
                if (found) cursor++;
                if (change.Size > 0) scratch.Add(new CultureRegionBucket(change.Region, change.Size));
            }
            if (rewriteAt < 0) continue;
            scratch.AddRange(rows[cursor..]);
            list.RemoveRange(rewriteAt, list.Count - rewriteAt);
            list.AddRange(scratch);
        }
    }

    private static void MergePatchRelBatch(MovementPeopleCache cache, int start, int end)
    {
        var scratch = cache.ScratchRelBuckets;
        var ops = CollectionsMarshal.AsSpan(cache.ScratchRelOps);
        var next = CollectionsMarshal.AsSpan(cache.ScratchRelOpsNext);
        for (var ri = start; ri < end; ri++)
        {
            var id = cache.TouchedPatchRels[ri];
            var list = cache.ReligionBucketsById[id];
            var rows = CollectionsMarshal.AsSpan(list);
            var cursor = 0;
            var rewriteAt = -1;
            var op = cache.PatchRelHead[id];
            while (op >= 0)
            {
                var map = ops[op].MapIndex;
                var before = cursor;
                while (cursor < rows.Length && rows[cursor].Region.MapIndex < map) cursor++;
                if (rewriteAt >= 0) scratch.AddRange(rows[before..cursor]);

                // A region can contribute several cultures to one faith. Consume that
                // region as a unit, preserving the canonical order of the new rows.
                var write = cursor;
                while (cursor < rows.Length && rows[cursor].Region.MapIndex == map) cursor++;
                do
                {
                    ref readonly var change = ref ops[op];
                    op = next[op];
                    if (change.Size <= 0) continue;
                    var row = new ReligionCultureBucket(change.Region, change.RawCulture, change.Size);
                    if (rewriteAt < 0 && write < cursor) rows[write++] = row;
                    else
                    {
                        if (rewriteAt < 0)
                        {
                            rewriteAt = write;
                            scratch.Clear();
                        }
                        scratch.Add(row);
                    }
                } while (op >= 0 && ops[op].MapIndex == map);
                if (rewriteAt < 0 && write < cursor)
                {
                    rewriteAt = write;
                    scratch.Clear();
                }
            }
            if (rewriteAt < 0) continue;
            scratch.AddRange(rows[cursor..]);
            list.RemoveRange(rewriteAt, list.Count - rewriteAt);
            list.AddRange(scratch);
        }
    }

    internal static int PeopleIndexBuilds(Campaign campaign) =>
        campaign is null ? 0 : campaign.MovementPeople.IndexBuilds;

    /// <summary>
    /// The population stamp the people index already stored: one region's signature per
    /// slot, folded together. Empty when the index has not been built. Not a second census.
    /// </summary>
    internal static ulong PopulationStamp(Campaign campaign)
    {
        var cache = campaign?.MovementPeople;
        return cache is null || !cache.Indexed ? 0UL : cache.CachedPopulationStamp;
    }

    private static ulong ComputePopulationStamp(ulong[] values)
    {
        ulong sig = 14695981039346656037UL;
        sig = Mix(sig, (ulong)values.Length);
        for (var i = 0; i < values.Length; i++)
            sig = Mix(sig, values[i]);
        return sig;
    }

    internal static bool NeedsPeopleIndex(Campaign campaign)
    {
        var cache = campaign.MovementPeople;
        return !cache.Indexed || cache.Day != campaign.ElapsedDays || cache.States != campaign.States.Count ||
            cache.OwnershipRevision != campaign.OwnershipRevision;
    }

    internal static IEnumerable<int> EnsurePeopleIndexedStages(Campaign campaign, bool insideMovRules)
    {
        // The stamps that decide what is dirty were the unnamed twenty milliseconds the profile
        // put "after mov:people": named now, beside the index they decide about.
        if (insideMovRules)
        {
            using (SimProfiler.Measure("movements"))
            using (SimProfiler.Measure("  mov:rules"))
            using (SimProfiler.Measure("    mov:people"))
            using (SimProfiler.Measure("      mov:people:stamp"))
                EnsurePeopleCache(campaign);
        }
        else
        {
            using (SimProfiler.Measure("        mov:people:stamp"))
                EnsurePeopleCache(campaign);
        }
        var cache = campaign.MovementPeople;
        if (cache.Indexed) yield break;
        cache.IndexBuilds++;

        var orderedStates = OrderedStatesOf(cache, campaign);
        var totalStates = orderedStates.Count;

        if (cache.IncrementalReady && cache.DirtySlots.Count > 0 && cache.StateDemographySigs.Length == totalStates)
        {
            cache.IncrementalReady = false;
            var patchTick = ++cache.PatchTick;
            if (patchTick == 0)
            {
                Array.Clear(cache.PatchCultStamp);
                Array.Clear(cache.PatchRelStamp);
                patchTick = cache.PatchTick = 1;
            }
            cache.TouchedPatchCults.Clear();
            cache.TouchedPatchRels.Clear();
            cache.ScratchCultOps.Clear();
            cache.ScratchCultOpsNext.Clear();
            cache.ScratchRelOps.Clear();
            cache.ScratchRelOpsNext.Clear();

            // Coarse batches, and a yield only when the frame's slice is spent: a yield decides when
            // a frame ends and nothing else, and the forced one every 32 regions was 24 trips a day
            // through five nested stages (and their profiler scopes) for nothing.
            var dirtyCount = cache.DirtySlots.Count;
            var dirtyBatch = Campaign.IsUnboundedStep ? Math.Max(1, dirtyCount) : PeopleIndexStageStates;
            var di = 0;
            while (di < dirtyCount)
            {
                var batchEnd = Math.Min(dirtyCount, di + dirtyBatch);
                if (insideMovRules)
                {
                    using (SimProfiler.Measure("movements"))
                    using (SimProfiler.Measure("  mov:rules"))
                    using (SimProfiler.Measure("    mov:people"))
                    using (SimProfiler.Measure("      mov:people:index"))
                        AccumulatePatchSlotsChunk(campaign, cache, orderedStates, patchTick, di, batchEnd);
                }
                else
                {
                    using (SimProfiler.Measure("        mov:people:index"))
                        AccumulatePatchSlotsChunk(campaign, cache, orderedStates, patchTick, di, batchEnd);
                }
                di = batchEnd;
                if (di < dirtyCount && Campaign.StageOverdue()) yield return 0;
            }

            var ci = 0;
            var cultCount = cache.TouchedPatchCults.Count;
            var cultBatch = Campaign.IsUnboundedStep ? Math.Max(1, cultCount) : PeopleIndexMergeBatch;
            while (ci < cultCount)
            {
                var batchEnd = Math.Min(cultCount, ci + cultBatch);
                if (insideMovRules)
                {
                    using (SimProfiler.Measure("movements"))
                    using (SimProfiler.Measure("  mov:rules"))
                    using (SimProfiler.Measure("    mov:people"))
                    using (SimProfiler.Measure("      mov:people:index"))
                        MergePatchCultBatch(cache, ci, batchEnd);
                }
                else
                {
                    using (SimProfiler.Measure("        mov:people:index"))
                        MergePatchCultBatch(cache, ci, batchEnd);
                }
                ci = batchEnd;
                if ((ci < cultCount || cache.TouchedPatchRels.Count > 0) && Campaign.StageOverdue()) yield return 0;
            }

            var ri = 0;
            var relCount = cache.TouchedPatchRels.Count;
            var relBatch = Campaign.IsUnboundedStep ? Math.Max(1, relCount) : PeopleIndexMergeBatch;
            while (ri < relCount)
            {
                var batchEnd = Math.Min(relCount, ri + relBatch);
                if (insideMovRules)
                {
                    using (SimProfiler.Measure("movements"))
                    using (SimProfiler.Measure("  mov:rules"))
                    using (SimProfiler.Measure("    mov:people"))
                    using (SimProfiler.Measure("      mov:people:index"))
                        MergePatchRelBatch(cache, ri, batchEnd);
                }
                else
                {
                    using (SimProfiler.Measure("        mov:people:index"))
                        MergePatchRelBatch(cache, ri, batchEnd);
                }
                ri = batchEnd;
                if (ri < relCount && Campaign.StageOverdue()) yield return 0;
            }

            cache.DirtySlots.Clear();
            cache.IncrementalReady = cache.StrictMapIndexOrder && CanonicalPeopleOrder;
            cache.OwnershipRevision = campaign.OwnershipRevision;
            cache.TrackedClockSeq = campaign.SimulationTickClockSeq;
            cache.StepDirtyPrimed = true;
            cache.CachedPopulationStamp = ComputePopulationStamp(cache.StateDemographySigs);
            cache.Indexed = true;
            yield return 0;
            yield break;
        }

        if (cache.StateDemographySigs.Length != totalStates)
        {
            var oldCultIds = cache.StateCultIds;
            var oldRelIds = cache.StateRelIds;
            cache.StateDemographySigs = new ulong[totalStates];
            cache.StateHeaderPop = new long[totalStates];
            cache.StateHeaderGroupCount = new int[totalStates];
            cache.StateCultIds = new int[totalStates][];
            cache.StateRelIds = new int[totalStates][];
            if (oldCultIds is not null)
                Array.Copy(oldCultIds, cache.StateCultIds, Math.Min(oldCultIds.Length, totalStates));
            if (oldRelIds is not null)
                Array.Copy(oldRelIds, cache.StateRelIds, Math.Min(oldRelIds.Length, totalStates));
            cache.StateCultCounts = new int[totalStates];
            cache.StateRelCounts = new int[totalStates];
        }
        else
        {
            if (cache.StateHeaderPop.Length != totalStates)
            {
                cache.StateHeaderPop = new long[totalStates];
                cache.StateHeaderGroupCount = new int[totalStates];
            }
            if (cache.StateCultCounts.Length != totalStates)
            {
                cache.StateCultCounts = new int[totalStates];
                cache.StateRelCounts = new int[totalStates];
            }
        }
        cache.DirtySlots.Clear();
        cache.IncrementalReady = false;

        for (var i = 0; i < cache.CultureBucketsById.Count; i++) cache.CultureBucketsById[i].Clear();
        for (var i = 0; i < cache.ReligionBucketsById.Count; i++) cache.ReligionBucketsById[i].Clear();

        var chunkSize = Campaign.IsUnboundedStep ? Math.Max(totalStates, PeopleIndexChunkSize) : PeopleIndexStageStates;
        var idx = 0;
        while (idx < totalStates)
        {
            var batchEnd = Math.Min(totalStates, idx + chunkSize);
            if (insideMovRules)
            {
                using (SimProfiler.Measure("movements"))
                using (SimProfiler.Measure("  mov:rules"))
                using (SimProfiler.Measure("    mov:people"))
                using (SimProfiler.Measure("      mov:people:index"))
                    BuildPeopleIndexChunk(campaign, cache, orderedStates, idx, batchEnd);
            }
            else
            {
                using (SimProfiler.Measure("        mov:people:index"))
                    BuildPeopleIndexChunk(campaign, cache, orderedStates, idx, batchEnd);
            }
            idx = batchEnd;
            if (idx < totalStates && Campaign.StageOverdue()) yield return 0;
        }
        cache.IncrementalReady = cache.StrictMapIndexOrder && CanonicalPeopleOrder;
        cache.OwnershipRevision = campaign.OwnershipRevision;
        cache.TrackedClockSeq = campaign.SimulationTickClockSeq;
        cache.StepDirtyPrimed = true;
        cache.CachedPopulationStamp = ComputePopulationStamp(cache.StateDemographySigs);
        cache.Indexed = true;
        yield return 0;
    }
}
