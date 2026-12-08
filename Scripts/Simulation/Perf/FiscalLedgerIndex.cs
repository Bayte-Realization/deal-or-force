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
/// </summary>
internal sealed class FiscalLedgerIndex
{
    private static readonly ConstructionProject[] NoSites = Array.Empty<ConstructionProject>();
    private static readonly DealOffer[] NoPapers = Array.Empty<DealOffer>();

    private sealed class SiteSnapshot
    {
        public RevisionList<ConstructionProject> Source;
        public int Revision, Count;
        public Dictionary<int, ConstructionProject[]> ByNation;
    }

    private sealed class PaperSnapshot
    {
        public RevisionList<DealOffer> Source;
        public int Revision, Count;
        public Dictionary<int, DealOffer[]> ByIssuer;
    }

    private readonly object _gate = new();
    private volatile SiteSnapshot _sites;
    private volatile PaperSnapshot _papers;

    /// <summary>The sites of one country, in the campaign list's order. Never null.</summary>
    public ConstructionProject[] SitesOf(Campaign c, int nationId)
    {
        var list = c.Construction;
        var snap = _sites;
        if (snap is null || !ReferenceEquals(snap.Source, list) || snap.Revision != list.Revision || snap.Count != list.Count)
        {
            lock (_gate)
            {
                snap = _sites;
                if (snap is null || !ReferenceEquals(snap.Source, list) || snap.Revision != list.Revision || snap.Count != list.Count)
                {
                    var building = new Dictionary<int, List<ConstructionProject>>();
                    for (var i = 0; i < list.Count; i++)
                    {
                        var project = list[i];
                        if (!building.TryGetValue(project.NationId, out var rows)) building[project.NationId] = rows = new List<ConstructionProject>(2);
                        rows.Add(project);
                    }
                    var frozen = new Dictionary<int, ConstructionProject[]>(building.Count);
                    foreach (var pair in building) frozen[pair.Key] = pair.Value.ToArray();
                    _sites = snap = new SiteSnapshot { Source = list, Revision = list.Revision, Count = list.Count, ByNation = frozen };
                }
            }
        }
        return snap.ByNation.TryGetValue(nationId, out var found) ? found : NoSites;
    }

    /// <summary>Every paper this country wrote, whatever its state, in the campaign list's order. Never null.</summary>
    public DealOffer[] PapersFrom(Campaign c, int nationId)
    {
        var list = c.DealOffers;
        var snap = _papers;
        if (snap is null || !ReferenceEquals(snap.Source, list) || snap.Revision != list.Revision || snap.Count != list.Count)
        {
            lock (_gate)
            {
                snap = _papers;
                if (snap is null || !ReferenceEquals(snap.Source, list) || snap.Revision != list.Revision || snap.Count != list.Count)
                {
                    var building = new Dictionary<int, List<DealOffer>>();
                    for (var i = 0; i < list.Count; i++)
                    {
                        var paper = list[i];
                        if (!building.TryGetValue(paper.FromId, out var rows)) building[paper.FromId] = rows = new List<DealOffer>(2);
                        rows.Add(paper);
                    }
                    var frozen = new Dictionary<int, DealOffer[]>(building.Count);
                    foreach (var pair in building) frozen[pair.Key] = pair.Value.ToArray();
                    _papers = snap = new PaperSnapshot { Source = list, Revision = list.Revision, Count = list.Count, ByIssuer = frozen };
                }
            }
        }
        return snap.ByIssuer.TryGetValue(nationId, out var found) ? found : NoPapers;
    }
}
