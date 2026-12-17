using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

// Each line starts at an accepted construction order. Match delivery by project
// identity, since a cancelled site's numeric id can subsequently be reused.
internal sealed class EmploymentDecisionLog : IDisposable
{
    private sealed class Row
    {
        internal int Day, Nation, Start, Due, Site, Source, Region, Finished = -1;
        internal string Tag, StateId, Ordinary, Chosen, Outcome = "active";
        internal bool Redirected;
        internal float Cost, Paid, WorkersAtOpening;
        internal float? WorkerDelta;
    }

    private readonly Campaign _campaign;
    private readonly string _path;
    private readonly Dictionary<ConstructionProject, Row> _pending = new();
    private readonly Dictionary<(int Nation, int Start), List<Row>> _open = new();
    private readonly List<Row> _orders = new();

    internal EmploymentDecisionLog(Campaign c, string path)
    {
        _campaign = c;
        _path = path;
        c.EmploymentOrdered += Ordered;
        c.EmploymentCompleted += Completed;
    }

    public void Dispose()
    {
        _campaign.EmploymentOrdered -= Ordered;
        _campaign.EmploymentCompleted -= Completed;
    }

    private static string Quote(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
    private static float Workers(ScenarioState state) =>
        HouseholdEconomy.Labour(state) * HouseholdEconomy.Employment(state) * 1_000_000f;

    private void Ordered(Nation n, PoliticalMandates.EmploymentAdvice advice, ConstructionProject project)
    {
        if (PoliticalCareers.Mandate(_campaign, n) is not { Active: true, Goal: "jobs" } m) return;
        int days = m.DueDay - Math.Clamp(_campaign.Defines.PopularityReviewDays, 1, 28) - _campaign.ElapsedDays;
        string Plan(PoliticalMandates.EmploymentPlan plan)
        {
            var actual = PoliticalMandates.ProjectEmployment(_campaign, n, plan, days);
            return FormattableString.Invariant($"{plan.Region.MapIndex},{Quote(BuildingCatalog.IdOf(plan.Kind))},{plan.Cost:R},{plan.CompletionDays},{plan.Additional:R},{plan.Score:R},{actual.ExpectedWorkers * 1_000_000f:R}");
        }
        var row = new Row
        {
            Day = _campaign.ElapsedDays, Nation = n.Id, Tag = n.Tag, Start = m.StartDay, Due = m.DueDay,
            Site = project.Id, Source = advice.SourceId, Region = project.StateMapIndex,
            StateId = advice.Selected.Region.Id, Redirected = advice.Redirected, Cost = project.Cost,
            Ordinary = Plan(advice.Domestic), Chosen = Plan(advice.Selected)
        };
        _orders.Add(row);
        _pending.Add(project, row);
        if (!_open.TryGetValue((n.Id, m.StartDay), out var list)) _open[(n.Id, m.StartDay)] = list = new();
        list.Add(row);
    }

    private void Completed(Nation nation, ScenarioState state, ConstructionProject project)
    {
        if (!_pending.Remove(project, out var row) || row.Nation != nation.Id || nation.InstantConstruction ||
            state.Id != row.StateId || state.NationMapIndex != nation.MapIndex ||
            !(project.Cost > 0 && project.Paid >= project.Cost * .999f && project.Progress >= .999f)) return;
        row.Finished = _campaign.ElapsedDays;
        row.Paid = project.Paid;
        row.WorkersAtOpening = Workers(state);
    }

    internal void Close(Nation nation, PoliticalMandate mandate)
    {
        if (!_open.Remove((nation.Id, mandate.StartDay), out var rows)) return;
        foreach (var row in rows)
        {
            row.Outcome = mandate.LastOutcome;
            if (row.Finished < 0 || _campaign.ElapsedDays - row.Finished < Math.Clamp(_campaign.Defines.EconomyTickDays, 1, 365))
                continue;
            var state = _campaign.StateByMapIndex(row.Region);
            if (state is not null && state.Id == row.StateId && state.NationMapIndex == nation.MapIndex)
                row.WorkerDelta = Workers(state) - row.WorkersAtOpening;
        }
    }

    internal void Print()
    {
        using var output = new StreamWriter(_path, false, new UTF8Encoding(false));
        output.WriteLine("day,nation_id,tag,start,due,project_id,source_id,redirected,ordinary_region,ordinary_kind,ordinary_cost,ordinary_days,ordinary_drop,ordinary_score,ordinary_workers,chosen_region,chosen_kind,chosen_cost,chosen_days,chosen_drop,chosen_score,chosen_workers,paid_completion_day,paid_at_completion,observed_local_worker_delta_at_close,outcome");
        foreach (var x in _orders)
            output.WriteLine(FormattableString.Invariant($"{x.Day},{x.Nation},{Quote(x.Tag)},{x.Start},{x.Due},{x.Site},{x.Source},{x.Redirected},{x.Ordinary},{x.Chosen},{x.Finished},{x.Paid:R},{x.WorkerDelta:R},{x.Outcome}"));
        Console.WriteLine($"JOBS_ORDERS accepted={_orders.Count} with_source={_orders.Count(r => r.Source >= 0)} redirected={_orders.Count(r => r.Redirected)} paid_redirected={_orders.Count(r => r.Redirected && r.Finished >= 0)} observed_redirected={_orders.Count(r => r.Redirected && r.WorkerDelta.HasValue)}");
    }
}
