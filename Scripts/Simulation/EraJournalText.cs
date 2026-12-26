using System;
using System.Collections.Generic;
using System.Numerics;

namespace DealOrForce.Simulation;

// Read under the campaign gate. Nothing in the returned view owns live nations,
// refers to a mutable list of discoveries or submits a research command.
internal sealed record EraChapterText(string Heading, string Reason, string Timing, string[] Evidence,
    string Country, string ProjectId, string ProjectLabel, bool Completed)
{
    public string[] StatusKeys { get; init; } = Array.Empty<string>();
}

public sealed partial class LateModernEra
{
    private static string Percent(double share) => share.ToString("0.##%", Loc.InterfaceCulture);

    internal IReadOnlyList<EraChapterText> JournalFor(Campaign world, Nation nation)
    {
        var result = new List<EraChapterText>(Ladder.Length);
        if (world?.HistoricalEra != this || nation is null) return result;
        int opening = Continuous ? HistoricalStart(world) : 0;
        // Start with the most recent change. Keep the next gate directly below
        // it, even in a long campaign with many older chapters.
        if (Clock.Index > opening) Add(Clock.Index, true);
        if (Clock.Index + 1 < Ladder.Length) Add(Clock.Index + 1, false);
        for (int i = Clock.Index - 1; i > opening; --i) Add(i, true);
        return result;

        void Add(int index, bool completed)
        {
            var gate = Ladder[index];
            var rule = Rule(index - 1, world.Defines);
            var row = _journal.Find(r => r.Stage == gate.Id);
            var project = TechnologyCatalog.Of(rule.Technology);
            string tech = project is null ? Loc.Get("era.log.missing_project") : Loc.Get(project.Name);
            bool known = project is not null && nation.HasTechnology(project.Id);
            string country = project is null ? "" :
                Loc.Format(known ? "era.log.known" : "era.log.unknown", nation.DisplayName, tech);
            string action = project is null || known ? "" : project.Id;
            string caption = action.Length == 0 ? "" : Loc.Format("era.log.open", tech);
            string name = EraSets.NameOf(gate.Id);
            string heading = completed
                ? Loc.Format("era.log.crossing", EraSets.NameOf(Ladder[index - 1].Id), name)
                : Loc.Format("era.log.next", name);
            var met = completed ? row?.Met ?? 0 : Clock.Met;
            int count = BitOperations.PopCount(met);
            bool forced = (Clock.Forced & (1UL << index)) != 0;
            string reason;
            if (completed)
            {
                if (row is null)
                {
                    // A legacy clock records which transitions were forced, but
                    // cannot tell us the date or the contributing observations.
                    result.Add(new(heading, Loc.Get(forced ? "era.log.old_forced" : "era.log.old"),
                        "", Array.Empty<string>(), country, action, caption, true));
                    return;
                }
                reason = forced
                    ? Loc.Format("era.log.forced", row.Date.Display(world.Calendar), gate.Latest, count, gate.Required)
                    : Loc.Format("era.log.natural", row.Date.Display(world.Calendar), count, gate.Required);
            }
            else if (world.Date.Year < gate.From)
                reason = Loc.Format("era.log.early", gate.From, count, gate.Required);
            else if (count >= gate.Required || !FreeProgression && world.Date.Year >= gate.Latest)
                reason = Loc.Get("era.log.review");
            else
                reason = Loc.Format("era.log.wait", count, gate.Required, EraSets.NameOf(Id));

            string timing = completed ? "" : FreeProgression
                ? Loc.Format("era.log.free", gate.From, gate.Latest)
                : Loc.Format("era.log.calendar", gate.From, gate.Latest);
            var evidence = new List<string>(4);
            var statuses = new List<string>(4);
            void Line(string text, string status)
            {
                statuses.Add(status);
                evidence.Add(text);
            }
            bool beforeWindow = Continuous && world.Date.Year < gate.From - ObservationLeadYears;
            var now = completed ? default : Observe(world);
            if (!completed)
            {
                if (beforeWindow) Line(Loc.Format("era.log.window", gate.From - ObservationLeadYears), "note");
                else if (!now.HasBase) Line(Loc.Get("era.log.base"), "note");
                else if ((now.Signs & ~met) != 0) reason += " " + Loc.Get("era.log.next_check");
            }
            void Sign(ulong bit, EraEvidence first, string label, double value, double target, bool percentage)
            {
                if ((met & bit) == 0)
                {
                    if (!now.HasBase)
                    {
                        Line(Loc.Format("era.log.missing", label), "missing");
                        return;
                    }
                    // Only the clock grants a sign. Today's survey can already
                    // pass a threshold before this gate's first weekly review.
                    bool ready = (now.Signs & bit) != 0;
                    string progress = percentage ? Percent(value) : value.ToString("0", Loc.InterfaceCulture);
                    if (ready && !percentage)
                        // The pact and centre loops stop as soon as the target is reached.
                        progress = Loc.Format("era.log.at_least", progress);
                    else if (!ready && percentage && progress == Percent(target))
                        progress = Loc.Format("era.log.below", progress);
                    else if (percentage && value > 0 && progress == Percent(0))
                        progress = Loc.Format("era.log.below", Percent(.0001));
                    Line(Loc.Format(ready ? "era.log.ready" : "era.log.pending", label, progress),
                        ready ? "ready" : "missing");
                    return;
                }
                var stamp = first is null ? Loc.Get("era.log.earlier") : first.Date.Display(world.Calendar);
                if (first is not null && (bit == Technology || bit == Society && rule.Literacy > 0))
                    stamp += " · " + Percent(first.Value);
                var line = Loc.Format("era.log.earned", label, stamp);
                if (bit == Technology && !string.IsNullOrWhiteSpace(first?.Leader))
                    line += " " + Loc.Format("era.log.leader", Loc.Get(first.Leader));
                Line(line, "earned");
            }

            Sign(Technology, row?.Adoption,
                Loc.Format("era.log.adoption", tech, Percent(row?.Adoption?.Threshold ?? rule.Adoption)),
                now.Adoption, rule.Adoption, true);
            int pactGoal = row?.Trade is { } pact ? (int)pact.Threshold : now.RequiredPacts;
            Sign(Commerce, row?.Trade, pactGoal > 0
                ? Loc.Format("era.log.pacts", pactGoal)
                : Loc.Format("era.log.trade_share", Percent(rule.Trade)),
                now.Pacts, pactGoal, false);
            if (rule.Literacy > 0)
                Sign(Society, row?.Society, Loc.Format("era.log.literacy", Percent(row?.Society?.Threshold ?? rule.Literacy)),
                    now.Literacy, rule.Literacy, true);
            else
                Sign(Society, row?.Society, Loc.Format("era.log.centres", CentresNeeded, Percent(CentreShare)),
                    now.Centres, CentresNeeded, false);
            result.Add(new(heading, reason, timing, evidence.ToArray(), country, action, caption, completed)
                { StatusKeys = statuses.ToArray() });
        }
    }
}
