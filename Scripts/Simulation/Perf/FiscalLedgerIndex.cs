using System;
using System.Collections.Generic;
using System.Threading;

namespace DealOrForce.Simulation;

internal sealed partial class CampaignCaches
{
    private FiscalLedgerIndex _fiscalLedger;
    public FiscalLedgerIndex FiscalLedger => LazyInitializer.EnsureInitialized(ref _fiscalLedger)!;
}

/// <summary>
/// The building sites of each country and the open papers each country has written, in the
/// order of the campaign's own lists, so a fiscal assessment reads one country's rows instead
/// of walking everybody's. Valid while the lists have not changed structurally
/// (<see cref="RevisionList{T}.Revision"/> and count); the rows are the live objects, so the
/// fields that change in place (paid, state, expiry) are read as they stand.
///
/// Laid out by country in one array (a stable counting sort), two sets taken in turn: a rebuild
/// writes the set nobody is reading and, once the sets have grown to the size of the world,
/// allocates nothing. Country ids are positions in the campaign's list, so they are small.
/// </summary>
internal sealed class FiscalLedgerIndex
{
    private const int IdLimit = 1 << 22;

    private sealed class Layout<T> where T : class
    {
        public object Source;
        public int Revision = -1, Count = -1;
        public int[] Start = Array.Empty<int>();   // Start[id] .. Start[id + 1] in Rows
        public T[] Rows = Array.Empty<T>();
        public int[] Cursor = Array.Empty<int>();
        public int Ids, RowCount;
    }

    private readonly object _gate = new();
    private readonly Layout<ConstructionProject>[] _siteSets = { new(), new() };
    private readonly Layout<DealOffer>[] _paperSets = { new(), new() };
    private volatile Layout<ConstructionProject> _sites;
    private volatile Layout<DealOffer> _papers;

    /// <summary>The sites of one country, in the campaign list's order: the rows are
    /// <c>rows[start .. start + count]</c>.</summary>
    public int SitesOf(Campaign c, int nationId, out ConstructionProject[] rows, out int start)
    {
        var list = c.Construction;
        var layout = _sites;
        if (layout is null || !ReferenceEquals(layout.Source, list) || layout.Revision != list.Revision || layout.Count != list.Count)
        {
            lock (_gate)
            {
                layout = _sites;
                if (layout is null || !ReferenceEquals(layout.Source, list) || layout.Revision != list.Revision || layout.Count != list.Count)
                {
                    var next = ReferenceEquals(layout, _siteSets[0]) ? _siteSets[1] : _siteSets[0];
                    Build(next, list, list.Revision, static project => project.NationId);
                    _sites = layout = next;
                }
            }
        }
        return Slice(layout, nationId, out rows, out start);
    }

    /// <summary>Every paper this country wrote, whatever its state, in the campaign list's order.</summary>
    public int PapersFrom(Campaign c, int nationId, out DealOffer[] rows, out int start)
    {
        var list = c.DealOffers;
        var layout = _papers;
        if (layout is null || !ReferenceEquals(layout.Source, list) || layout.Revision != list.Revision || layout.Count != list.Count)
        {
            lock (_gate)
            {
                layout = _papers;
                if (layout is null || !ReferenceEquals(layout.Source, list) || layout.Revision != list.Revision || layout.Count != list.Count)
                {
                    var next = ReferenceEquals(layout, _paperSets[0]) ? _paperSets[1] : _paperSets[0];
                    Build(next, list, list.Revision, static paper => paper.FromId);
                    _papers = layout = next;
                }
            }
        }
        return Slice(layout, nationId, out rows, out start);
    }

    private static int Slice<T>(Layout<T> layout, int nationId, out T[] rows, out int start) where T : class
    {
        rows = layout.Rows;
        if ((uint)nationId >= (uint)layout.Ids) { start = 0; return 0; }
        start = layout.Start[nationId];
        return layout.Start[nationId + 1] - start;
    }

    private static void Build<T>(Layout<T> into, List<T> list, int revision, Func<T, int> idOf) where T : class
    {
        var ids = 0;
        for (var i = 0; i < list.Count; i++)
        {
            var id = idOf(list[i]);
            if (id >= 0 && id < IdLimit && id >= ids) ids = id + 1;
        }
        if (into.Start.Length < ids + 1) into.Start = new int[Math.Max(ids + 1, into.Start.Length * 2)];
        Array.Clear(into.Start, 0, ids + 1);
        var rows = 0;
        for (var i = 0; i < list.Count; i++)
        {
            var id = idOf(list[i]);
            if (id < 0 || id >= IdLimit) continue;
            into.Start[id + 1]++;
            rows++;
        }
        for (var id = 0; id < ids; id++) into.Start[id + 1] += into.Start[id];
        if (into.Rows.Length < rows) into.Rows = new T[Math.Max(rows, into.Rows.Length * 2)];
        else if (into.RowCount > rows) Array.Clear(into.Rows, rows, into.RowCount - rows);
        // Placed in list order within each country: a cursor per country, walked by Start.
        var cursor = into.Cursor.Length >= ids ? into.Cursor : (into.Cursor = new int[Math.Max(ids, into.Cursor.Length * 2)]);
        Array.Copy(into.Start, cursor, ids);
        for (var i = 0; i < list.Count; i++)
        {
            var row = list[i];
            var id = idOf(row);
            if (id < 0 || id >= IdLimit) continue;
            into.Rows[cursor[id]++] = row;
        }
        into.Ids = ids;
        into.RowCount = rows;
        into.Source = list;
        into.Revision = revision;
        into.Count = list.Count;
    }
}
