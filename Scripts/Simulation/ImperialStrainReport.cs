// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace DealOrForce.Simulation;

/// <summary>One read of the crisis panel. The simulation owns the weights and the command refusals.</summary>
internal sealed class ImperialStrainReport
{
    internal sealed class Group
    {
        internal float Weight { get; private set; }
        internal float Largest { get; private set; }
        internal ScenarioState Leader { get; private set; }

        internal void Include(Contribution item)
        {
            var (state, weight, _) = item;
            Weight += weight;
            if (weight < Largest) return;
            if (weight == Largest && Leader?.MapIndex < state.MapIndex) return;
            Largest = weight;
            Leader = state;
        }
    }

    internal readonly record struct Contribution(ScenarioState Region, float Weight, Group Cause);

    internal enum Remedy { Autonomy, Settlement }

    internal sealed record Measure(ScenarioState Region, Remedy Action, float Reduction, float Price)
    {
        internal bool Autonomy => Action == Remedy.Autonomy;
        // Compare the load first. Prefer immediate relief, then compare the same
        // kind of expense, then choose a stable region id.
        internal bool PreferredTo(Measure other)
        {
            if (other is null) return true;
            if (Reduction != other.Reduction) return Reduction > other.Reduction;
            if (Autonomy != other.Autonomy) return Autonomy;
            if (Price != other.Price) return Price < other.Price;
            return Region.MapIndex < other.Region.MapIndex;
        }
    }

    private readonly Campaign _world;
    private readonly Nation _owner;
    private readonly ScenarioState _selected;
    private readonly bool _grant;
    private readonly bool _settle;
    internal readonly Group Acceptance = new(), Politics = new();
    internal float Total { get; private set; }
    internal int SubjectCount { get; private set; }
    internal float SubjectWeight { get; private set; }
    internal float SelectedWeight { get; private set; }
    internal bool SelectedPolitical { get; private set; }
    internal Measure Best { get; private set; }
    internal ScenarioState WaitingForCredit { get; private set; }

    internal string WaitingNote()
    {
        if (WaitingForCredit is null) return "";
        return Loc.Get("Grant autonomy") + " · " + WaitingForCredit.DisplayName + "\n" +
            Loc.Get("Political credit") + " · " + Fmt.Number(_owner.PoliticalPoints) + " / " +
            Figure(_world.Defines.AutonomyPoliticalCost);
    }

    private ImperialStrainReport(Campaign world, Nation owner, ScenarioState selected)
    {
        _world = world;
        _owner = owner;
        _selected = selected;
        _grant = Enabled(nameof(GrantRegionalAutonomyCommand));
        _settle = Enabled(nameof(ConciliateRegionCommand)) && world.FeatureEnabled("politics");
    }

    private bool Enabled(string command) =>
        !_world.Defines.FeatureCommands.TryGetValue(command, out var feature) ||
        string.IsNullOrWhiteSpace(feature) || _world.FeatureEnabled(feature);

    internal static ImperialStrainReport Read(Campaign world, Nation owner, ScenarioState selected = null)
    {
        if (owner is null || !ReferenceEquals(world?.Player, owner)) return null;
        if (world.ObserverMode || owner.Movement is not null) return null;
        if (!world.FeatureEnabled("domestic_crises") || !MechanicFeatures.ScreenEnabled(world, "Laws")) return null;
        var report = new ImperialStrainReport(world, owner, selected);
        report.Total = StabilityCore.StrainedWeight(world, owner, null, report);
        return report.Total > world.Defines.BaseImperialCapacity ? report : null;
    }

    internal readonly struct Outlook
    {
        public float BeforeModifiers { get; }
        public float Current { get; }
        public float Projected { get; }
        public float Threshold { get; }

        // Hold the other regions and current modifiers fixed for this comparison.
        internal Outlook(ImperialStrainReport report)
        {
            var capacity = report._world.Defines.BaseImperialCapacity;
            float adjustment = NationalModifiers.OfSlot(report._owner, NationalModifiers.SlotOverstretch);
            float remaining = report.Total - (report.Best?.Reduction ?? 0f);
            float limit = capacity + (1f - M.Clamp01(adjustment)) / StabilityCore.OverstretchPerUnit;
            BeforeModifiers = StabilityCore.LoadPenalty(report.Total, capacity, 0f);
            Current = StabilityCore.LoadPenalty(report.Total, capacity, adjustment);
            Projected = StabilityCore.LoadPenalty(remaining, capacity, adjustment);
            Threshold = adjustment is > -1f and < 1f && remaining >= limit ? limit : 0f;
        }

        public string Description => BeforeModifiers == Current
            ? Loc.Format("strain.severity", Fmt.StabilityPercent(Current))
            : Loc.Format("strain.adjusted", Fmt.StabilityPercent(BeforeModifiers), Fmt.StabilityPercent(Current));

        public string Impact()
        {
            if (Threshold > 0) return Loc.Format("strain.ceiling", Fmt.StabilityPercent(Current), Figure(Threshold));
            var estimate = Fmt.StabilityPercent(Projected);
            return estimate == Fmt.StabilityPercent(Current) ? "" : Loc.Format("strain.preview", estimate);
        }
    }

    internal Outlook Estimate() => new(this);

    internal static string Figure(float value) =>
        value is > 0f and < .001f ? "<" + Fmt.Number(.001f, "0.###") : Fmt.Number(value, "0.###");

    internal static string Summary(float total, int capacity) =>
        Loc.Format("strain.total", Figure(total), capacity);

    internal void Dependencies((int Count, float Weight) subjects) =>
        (SubjectCount, SubjectWeight) = subjects;

    internal void Region(Contribution item)
    {
        var (state, weight, cause) = item;
        if (!(weight > 0f)) return;
        cause.Include(item);
        if (ReferenceEquals(state, _selected))
        {
            SelectedWeight = weight;
            SelectedPolitical = cause == Politics;
        }
        if (cause == Acceptance && _grant)
        {
            var after = ConquestAcceptance.StrainWeight(_world, state, _owner, (state.Radicalism, true));
            Consider(state, Remedy.Autonomy, weight - after);
        }
        if (_settle) Consider(state, Remedy.Settlement, weight - AfterSettlement(item));
    }

    // Isolate only the relief supplied over one programme. Other influences are held fixed.
    private float AfterSettlement(Contribution item)
    {
        var region = item.Region;
        var d = _world.Defines;
        var days = DomesticCrises.ConciliationDuration(d);
        if (item.Cause == Politics)
            return StabilityCore.PoliticalWeight(_world.HistoricalEra?.Continuous == true, _owner, region,
                DomesticCrises.SettledDivergence(d, region, days));
        var anger = DomesticCrises.SettledRadicalism(d, region, days);
        return ConquestAcceptance.StrainWeight(_world, region, _owner, (anger, RegionalAutonomy.Autonomous(region)));
    }

    private void Consider(ScenarioState region, Remedy action, float reduction)
    {
        if (!(reduction > 0f)) return;
        if (Best is not null && reduction < Best.Reduction) return;
        if (!Permitted(region, action)) return;
        var price = action == Remedy.Autonomy ? RegionalAutonomy.WeeklyPrice(_world, _owner, region) :
            DomesticCrises.ConciliationCost(_world, _owner, region);
        var candidate = new Measure(region, action, reduction, price);
        if (candidate.PreferredTo(Best)) Best = candidate;
    }

    private bool Permitted(ScenarioState region, Remedy action)
    {
        if (action == Remedy.Settlement) return DomesticCrises.ConciliationRefusal(_world, _owner, region).Length == 0;
        var refused = RegionalAutonomy.Refusal(_world, _owner, region);
        if (refused == RegionalAutonomy.NoPoints) WaitingForCredit ??= region;
        return refused.Length == 0;
    }
}
