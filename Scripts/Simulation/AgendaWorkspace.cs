using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>Read-only agenda projection. No commands, forecasts, caches or second world.</summary>
public static class AgendaWorkspace
{
    public enum Section { Decisions, Promises, Goals, History }
    public enum Filter { All, Ready, Active, Completed }
    public enum Status { Ready, Blocked, Active, Completed }
    public readonly record struct Entry(string Id, string Name, string Description, Status State, string Reason)
    {
        internal string HistoryStatus { get; init; }
    }

    public static List<Entry> Entries(Campaign c, Nation nation, Section section,
        string query = "", Filter filter = Filter.All)
    {
        var result = new List<Entry>();
        if (c is null || nation is null) return result;
        query = (query ?? "").Trim();
        int readyChapters = 0, pendingChapters = 0;
        void Add(string id, string name, string description, Status state, string reason, bool chapter = false,
            string historyStatus = null)
        {
            if (!Matches(filter, state)) return;
            bool Has(string text) => (text ?? "").Contains(query, StringComparison.OrdinalIgnoreCase);
            if (query.Length > 0 && !Has(id) && !Has(Loc.Get(name)) && !Has(Loc.Get(description)) &&
                !(section == Section.History && (Has(reason) || Has(historyStatus)))) return;
            var row = new Entry(id, name, description, state, reason) { HistoryStatus = historyStatus };
            // Put a short-lived opportunity where it can be found on a phone.
            // Keep the relative order of each group, all filters and all IDs.
            if (chapter && state == Status.Ready)
                result.Insert(readyChapters++, row);
            else if (chapter && state == Status.Blocked)
                result.Insert(readyChapters + pendingChapters++, row);
            else result.Add(row);
        }
        switch (section)
        {
            case Section.History:
                foreach (var note in c.DeferredDecisions.Read(c, nation))
                {
                    var row = DecisionNoteText.Describe(c, note);
                    Add(row.Id, row.Name, row.Description, row.State, row.Reason, historyStatus: row.HistoryStatus);
                }
                break;
            case Section.Decisions:
                foreach (var d in DecisionCatalog.All)
                {
                    if (!DecisionCatalog.Visible(c, nation, d)) continue;
                    var reason = DecisionCatalog.BlockReason(c, nation, d);
                    bool done = d.Chapter is not null && nation.DecisionAvailableDay.ContainsKey(d.Id);
                    Add(d.Id, d.Name, d.Description, done ? Status.Completed :
                        reason.Length == 0 ? Status.Ready : Status.Blocked, reason, d.Chapter is not null);
                }
                break;
            case Section.Promises when c.FeatureEnabled("government_promises"):
                foreach (var d in PromiseCatalog.All)
                {
                    var active = nation.Promises.Any(p => p.Id == d.Id);
                    var reason = GovernmentPromises.BlockReason(c, nation, d);
                    Add(d.Id, d.Name, d.Description, active ? Status.Active :
                        reason.Length == 0 ? Status.Ready : Status.Blocked, reason);
                }
                break;
            case Section.Goals when c.FeatureEnabled("strategic_goals"):
                foreach (var d in GoalCatalog.All)
                {
                    var active = nation.Goals.FirstOrDefault(g => g.Id == d.Id);
                    var reason = active is null ? StrategicGoals.BlockReason(c, nation, d) : "";
                    Add(d.Id, d.Name, d.Description, active is not null ?
                        active.CompletedDay >= 0 ? Status.Completed : Status.Active :
                        reason.Length == 0 ? Status.Ready : Status.Blocked, reason);
                }
                break;
        }
        return result;
    }

    private static bool Matches(Filter filter, Status state) => filter switch
    {
        Filter.All => true, Filter.Ready => state == Status.Ready,
        Filter.Active => state == Status.Active, Filter.Completed => state == Status.Completed, _ => false
    };
}
