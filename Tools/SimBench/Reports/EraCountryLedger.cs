// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Keeps an observation per country and date, including entities that
/// lost territory. Read the actual daily floor, rather than inferring a crisis
/// or recovery from a pair of year-end values.</summary>
internal sealed class EraCountryLedger : IDisposable
{
    private readonly StreamWriter _rows;
    private readonly Dictionary<int, Window> _windows = new();
    private readonly Dictionary<int, int> _construction = new(), _armies = new();

    private sealed class Window
    {
        internal int Days, AtZero, AtRisk, QueuedDays, Completed;
        internal float Minimum = 1f;
        internal int FirstZero = -1, FirstRecovery = -1;

        internal void Read(Nation n, int day, bool building)
        {
            Days++;
            if (building) QueuedDays++;
            Minimum = MathF.Min(Minimum, n.Stability);
            if (n.Stability <= .1f) AtRisk++;
            if (n.Stability <= 0f)
            {
                AtZero++;
                if (FirstZero < 0) FirstZero = day;
            }
            if (FirstZero >= 0 && FirstRecovery < 0 && n.Stability >= .05f) FirstRecovery = day;
        }

        internal void Next()
        {
            Days = AtZero = AtRisk = QueuedDays = Completed = 0;
            Minimum = 1f;
        }
    }

    internal EraCountryLedger(string prefix, Campaign c)
    {
        string path = Path.GetFullPath(prefix + "_countries.csv");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _rows = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
        _rows.WriteLine("seed,day,id,tag,land,movement,retired,human,at_war,subject,days_landed,days_at_zero,days_at_risk,min_stability,first_zero,first_recovery,stability,population,gdp,treasury,balance,debt,arrears,inflation,tax,staffed,living,literacy,productivity,manpower,army_xp,political_credit,technologies,research,builds,divisions,food_demand,food_filled,energy_demand,energy_filled,arms_demand,arms_filled,government,ideology,fallen,landless,days_with_queue,completed");
        Observe(c, true);
    }

    private Window For(int id)
    {
        if (!_windows.TryGetValue(id, out var span)) _windows[id] = span = new Window();
        return span;
    }

    public void Observe(Campaign c, bool sample, IReadOnlyList<ChronicleEntry> events = null, int first = 0)
    {
        // A queue can empty between snapshots. A lost or cancelled site is not a completion.
        _construction.Clear();
        foreach (var site in c.Construction) _construction[site.NationId] = _construction.GetValueOrDefault(site.NationId) + 1;
        for (int i = first; i < (events?.Count ?? 0); ++i)
            if (events[i].Kind == "construction_completed") For(events[i].ActorId).Completed++;
        if (sample)
        {
            _armies.Clear();
            foreach (var unit in c.Armies)
                if (unit.Personnel > 0) _armies[unit.NationId] = _armies.GetValueOrDefault(unit.NationId) + 1;
        }
        foreach (var n in c.Nations)
        {
            bool land = n.RetiredDay < 0 && c.HasOwnedLand(n);
            var span = For(n.Id);
            if (land) span.Read(n, c.ElapsedDays, _construction.ContainsKey(n.Id));
            if (!sample) continue;
            Write(c, n, span, land);
            span.Next();
        }
        if (sample) _rows.Flush();
    }

    private static string Quote(string value) => EraAudit.CsvEscape(value ?? "");

    private void Write(Campaign c, Nation n, Window w, bool land)
    {
        bool war = c.Wars.Exists(a => !a.Ended && a.Involves(n.Id));
        int projects = _construction.GetValueOrDefault(n.Id), forces = _armies.GetValueOrDefault(n.Id);
        float? minimum = w.Days == 0 ? null : w.Minimum;
        var food = n.Market.GetValueOrDefault(Commodity.Food);
        var energy = n.Market.GetValueOrDefault(Commodity.Energy);
        var arms = n.Market.GetValueOrDefault(Commodity.Arms);
        _rows.Write(FormattableString.Invariant(
            $"{c.Seed},{c.ElapsedDays},{n.Id},{Quote(n.Tag)},{land},{n.Movement != null},{n.RetiredDay >= 0},{n.IsHuman},{war},{Quote(n.SubjectType)},{w.Days},{w.AtZero},{w.AtRisk},{minimum:R},{w.FirstZero},{w.FirstRecovery},"));
        _rows.Write(FormattableString.Invariant(
            $"{n.Stability:R},{n.Population},{n.Gdp:R},{n.Treasury:R},{n.WeeklyBalance:R},{n.PublicDebt:R},{n.PaymentArrears:R},{n.Inflation:R},{n.TaxRate:R},{n.EmployedShare:R},{n.StandardOfLiving:R},{n.Literacy:R},{n.Productivity:R},"));
        _rows.Write(FormattableString.Invariant(
            $"{n.ManpowerReserve:R},{n.ArmyExperience:R},{n.PoliticalPoints:R},{n.Technologies.Count},{Quote(n.CurrentResearch)},{projects},{forces},{food?.Demand:R},{food?.Satisfaction:R},{energy?.Demand:R},{energy?.Satisfaction:R},{arms?.Demand:R},{arms?.Satisfaction:R},{Quote(n.Government)},{Quote(n.Ideology)}"));
        _rows.WriteLine(FormattableString.Invariant($",{c.Fallen.Contains(n.Id)},{n.Landless},{w.QueuedDays},{w.Completed}"));
    }

    public void Dispose() => _rows.Dispose();
}
