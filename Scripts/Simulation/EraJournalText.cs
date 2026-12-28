using System;
using System.Collections.Generic;
using System.Numerics;

namespace DealOrForce.Simulation;

// Read under the campaign gate. Nothing in the returned view owns live nations,
// refers to a mutable list of discoveries or submits a research command.
internal sealed record EraChapterText(string Heading, string Reason, string Timing, string[] Evidence,
    string Country, string ProjectId, string ProjectLabel, bool Completed, string MarkerId)
{
    public string[] StatusKeys { get; init; } = Array.Empty<string>();

    // A prerequisite can still be legal after its parent project closes.
    // Recheck the route, not just the button, when the campaign gate reopens.
    internal TechnologyDefinition Recheck(Campaign world, Nation nation)
    {
        if (ProjectId.Length == 0) return null;
        var step = LateModernEra.JournalProject(world, nation, TechnologyCatalog.Of(MarkerId));
        return step?.Id == ProjectId ? step : null;
    }
}

public sealed partial class LateModernEra
{
    private static string Percent(double share) => share.ToString("0.##%", Loc.InterfaceCulture);

    // A closed chapter explains the signs the clock kept, even if a pact
    // expired or literacy fell later. A deadline alone is never a sign.
    private static string PassageCauses(ulong met, bool literacy)
    {
        var labels = new List<string>(3);
        if ((met & Technology) != 0) labels.Add(Loc.Get("era.log.cause_adoption"));
        if ((met & Commerce) != 0) labels.Add(Loc.Get("era.log.cause_trade"));
        if ((met & Society) != 0) labels.Add(Loc.Get(literacy ? "era.log.cause_literacy" : "era.log.cause_centres"));
        return labels.Count < 2 ? string.Join("", labels) :
            Loc.Format("era.log.cause_pair", string.Join(", ", labels.ToArray(), 0, labels.Count - 1), labels[^1]);
    }

    // Only the explicit government condition is safe to name. Other trigger
    // requirements may still be unmet even if the form of government changes.
    private static bool GovernmentBlocks(Nation nation, TechnologyDefinition project) =>
        project.Gate?.Trigger?.RejectsGovernment(nation.Government) == true ||
        Availability.RuleOf(Availability.Technologies, project.Id)?.Trigger?.RejectsGovernment(nation.Government) == true;

    private static string LocalResearch(Campaign world, Nation nation, TechnologyDefinition project,
        TechnologyDefinition step, string name)
    {
        if (project is null) return "";
        string reader = nation.DisplayName;
        if (nation.HasTechnology(project.Id)) return Loc.Format("era.log.known", reader, name);
        if (step == project) return Loc.Format("era.story.open", reader, name);
        if (step is not null) return Loc.Format("era.story.via", reader, name, Loc.Get(step.Name));
        if (GovernmentBlocks(nation, project)) return Loc.Format("era.story.government", reader, name);
        if (ResearchWorkspace.Status(nation, project, world) == ResearchWorkspace.State.Active)
            return Loc.Format("era.story.active", reader, name);
        // A missing prerequisite cannot explain a scenario or era lock.
        string why = Availability.Refusal(world, nation, project);
        if (why.Length == 0) why = ResearchSystem.Refusal(world, nation, project);
        return Loc.Format("era.log.unknown", reader, name) + " " +
            (why.Length > 0 ? why : Loc.Get("This is disabled by the scenario."));
    }

    // Only suggest a reachable step in this discovery's own dependency chain.
    // Mods can add a prerequisite through availability or make a cycle.
    internal static TechnologyDefinition JournalProject(Campaign world, Nation nation, TechnologyDefinition target)
    {
        if (target is null || nation.HasTechnology(target.Id) || GovernmentBlocks(nation, target) ||
            string.Equals(nation.CurrentResearch, target.Id, StringComparison.OrdinalIgnoreCase)) return null;
        if (ResearchWorkspace.CanStart(world, nation, target)) return target;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { target.Id };
        var pending = new Queue<TechnologyDefinition>();
        pending.Enqueue(target);
        void Add(string id)
        {
            if (seen.Add(id) && TechnologyCatalog.Of(id) is { } next && !nation.HasTechnology(id))
                pending.Enqueue(next);
        }
        while (pending.TryDequeue(out var item))
        {
            if (item != target && GovernmentBlocks(nation, item)) continue;
            if (item != target && ResearchWorkspace.CanStart(world, nation, item)) return item;
            var gate = Availability.Verdict(world, nation, item, out var missing);
            if (gate == AvailabilityVerdict.NeedsTechnology) Add(missing);
            else if (gate != AvailabilityVerdict.None) continue;
            foreach (var id in item.Requires) Add(id);
        }
        return null;
    }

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
            var step = JournalProject(world, nation, project);
            string country = LocalResearch(world, nation, project, step, tech);
            string action = step?.Id ?? "";
            string caption = step is null ? "" : Loc.Format(step == project ? "era.log.open" : "era.log.step", Loc.Get(step.Name));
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
                        "", Array.Empty<string>(), country, action, caption, true, rule.Technology));
                    return;
                }
                string date = row.Date.Display(world.Calendar);
                string causes = PassageCauses(met, rule.Literacy > 0);
                if (forced)
                    reason = Loc.Format("era.log.forced", date, gate.Latest, count, gate.Required);
                else if (project is not null && (met & Technology) == 0)
                    reason = Loc.Format("era.story.path", date, causes, tech);
                else if (project is not null && !string.IsNullOrWhiteSpace(row.Adoption?.Leader))
                    reason = Loc.Format("era.story.adopter", date, causes, row.Adoption.Date.Display(world.Calendar),
                        tech, Loc.Get(row.Adoption.Leader));
                else reason = Loc.Format("era.log.natural", date, count, gate.Required, causes);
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
                if (bit == Technology && (!completed || forced || project is null) &&
                    !string.IsNullOrWhiteSpace(first?.Leader))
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
            result.Add(new(heading, reason, timing, evidence.ToArray(), country, action, caption, completed, rule.Technology)
                { StatusKeys = statuses.ToArray() });
        }
    }
}
