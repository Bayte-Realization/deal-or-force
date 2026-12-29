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

    private readonly record struct LocalProject(TechnologyDefinition Project, TechnologyDefinition Step, string Name);

    private static string LocalResearch(Campaign world, Nation nation, LocalProject study)
    {
        var (project, step, name) = study;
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

    private static bool Suggestible(Nation nation, TechnologyDefinition target) =>
        target is not null && !nation.HasTechnology(target.Id) && !GovernmentBlocks(nation, target) &&
        !string.Equals(nation.CurrentResearch, target.Id, StringComparison.OrdinalIgnoreCase);

    // Only suggest a reachable step in this discovery's own dependency chain.
    // Mods can add a prerequisite through availability or make a cycle.
    internal static TechnologyDefinition JournalProject(Campaign world, Nation nation, TechnologyDefinition target)
    {
        if (!Suggestible(nation, target)) return null;
        if (ResearchWorkspace.CanStart(world, nation, target)) return target;

        var pending = new ProjectQueue(nation, target);
        while (pending.TryTake(out var item))
        {
            if (item != target && GovernmentBlocks(nation, item)) continue;
            if (item != target && ResearchWorkspace.CanStart(world, nation, item)) return item;
            pending.AddRequirements(world, item);
        }
        return null;
    }

    private readonly struct ProjectQueue
    {
        private readonly Nation _nation;
        private readonly HashSet<string> _seen;
        private readonly Queue<TechnologyDefinition> _pending;

        internal ProjectQueue(Nation nation, TechnologyDefinition target)
        {
            _nation = nation;
            _seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { target.Id };
            _pending = new Queue<TechnologyDefinition>();
            _pending.Enqueue(target);
        }

        internal bool TryTake(out TechnologyDefinition item) => _pending.TryDequeue(out item);

        internal void AddRequirements(Campaign world, TechnologyDefinition item)
        {
            // The availability gate takes priority over the catalogue's prerequisites.
            var gate = Availability.Verdict(world, _nation, item, out var missing);
            if (gate == AvailabilityVerdict.NeedsTechnology) Add(missing);
            else if (gate != AvailabilityVerdict.None) return;
            foreach (var id in item.Requires) Add(id);
        }

        private void Add(string id)
        {
            if (!_seen.Add(id)) return;
            if (TechnologyCatalog.Of(id) is { } next && !_nation.HasTechnology(id)) _pending.Enqueue(next);
        }
    }

    internal IReadOnlyList<EraChapterText> JournalFor(Campaign world, Nation nation)
    {
        var result = new List<EraChapterText>(Ladder.Length);
        if (world?.HistoricalEra != this || nation is null) return result;
        int opening = Continuous ? HistoricalStart(world) : 0;
        // The latest transition, then the next gate, then older chapters in reverse order.
        if (Clock.Index > opening) result.Add(Chapter(world, nation, Clock.Index, true));
        if (Clock.Index + 1 < Ladder.Length) result.Add(Chapter(world, nation, Clock.Index + 1, false));
        for (int i = Clock.Index - 1; i > opening; --i) result.Add(Chapter(world, nation, i, true));
        return result;
    }

    private readonly record struct TransitionFacts(Eras.Gate Gate, Criteria Rule, EraPassage Record, ulong Met);

    private EraChapterText Chapter(Campaign world, Nation nation, int index, bool completed)
    {
        var gate = Ladder[index];
        var rule = Rule(index - 1, world.Defines);
        var row = _journal.Find(r => r.Stage == gate.Id);
        var project = TechnologyCatalog.Of(rule.Technology);
        string tech = project is null ? Loc.Get("era.log.missing_project") : Loc.Get(project.Name);
        var step = JournalProject(world, nation, project);
        var study = new LocalProject(project, step, tech);
        string country = LocalResearch(world, nation, study);
        string action = step?.Id ?? "";
        string caption = step is null ? "" : Loc.Format(step == project ? "era.log.open" : "era.log.step", Loc.Get(step.Name));
        string name = EraSets.NameOf(gate.Id);
        string heading = completed
            ? Loc.Format("era.log.crossing", EraSets.NameOf(Ladder[index - 1].Id), name)
            : Loc.Format("era.log.next", name);
        var met = completed ? row?.Met ?? 0 : Clock.Met;
        bool forced = (Clock.Forced & (1UL << index)) != 0;
        // An older clock can remember the deadline without the observations or date.
        if (completed && row is null)
            return new(heading, Loc.Get(forced ? "era.log.old_forced" : "era.log.old"),
                "", Array.Empty<string>(), country, action, caption, true, rule.Technology);

        var facts = new TransitionFacts(gate, rule, row, met);
        string reason = completed ? PreviousPassage(world, facts, study, forced)
            : CurrentGate(gate, world.Date.Year, BitOperations.PopCount(met));
        string timing = completed ? "" : Loc.Format(FreeProgression ? "era.log.free" : "era.log.calendar", gate.From, gate.Latest);
        var now = completed ? default : Observe(world);
        var signs = new JournalSigns(world, met, now, !completed || forced || project is null);
        if (!completed) reason = AppendOutlook(signs, gate.From, world.Date.Year, reason);
        signs.Describe(facts, tech);
        return new(heading, reason, timing, signs.Evidence.ToArray(), country, action, caption, completed, rule.Technology)
            { StatusKeys = signs.Statuses.ToArray() };
    }

    private static string PreviousPassage(Campaign world, TransitionFacts facts, LocalProject study, bool forced)
    {
        var (gate, rule, row, met) = facts;
        int count = BitOperations.PopCount(met);
        string date = row.Date.Display(world.Calendar);
        string causes = PassageCauses(met, rule.Literacy > 0);
        if (forced) return Loc.Format("era.log.forced", date, gate.Latest, count, gate.Required);
        if (study.Project is not null && (met & Technology) == 0)
            return Loc.Format("era.story.path", date, causes, study.Name);
        if (study.Project is not null && !string.IsNullOrWhiteSpace(row.Adoption?.Leader))
            return Loc.Format("era.story.adopter", date, causes, row.Adoption.Date.Display(world.Calendar),
                study.Name, Loc.Get(row.Adoption.Leader));
        return Loc.Format("era.log.natural", date, count, gate.Required, causes);
    }

    private string CurrentGate(Eras.Gate gate, int year, int count)
    {
        if (year < gate.From) return Loc.Format("era.log.early", gate.From, count, gate.Required);
        bool deadline = !FreeProgression && year >= gate.Latest;
        if (count >= gate.Required || deadline) return Loc.Get("era.log.review");
        return Loc.Format("era.log.wait", count, gate.Required, EraSets.NameOf(Id));
    }

    private string AppendOutlook(JournalSigns signs, int from, int year, string reason)
    {
        if (Continuous && year < from - ObservationLeadYears)
            signs.Line(Loc.Format("era.log.window", from - ObservationLeadYears), "note");
        else if (!signs.Now.HasBase) signs.Line(Loc.Get("era.log.base"), "note");
        else if (signs.HasNewSign) return reason + " " + Loc.Get("era.log.next_check");
        return reason;
    }

    private readonly record struct Indicator(ulong Bit, EraEvidence First, string Label, bool Percentage);

    private readonly struct JournalSigns(Campaign world, ulong met, Reading now, bool showLeader)
    {
        internal readonly List<string> Evidence = new(4);
        internal readonly List<string> Statuses = new(4);
        internal readonly Reading Now = now;
        internal bool HasNewSign => (Now.Signs & ~met) != 0;

        internal void Line(string text, string status)
        {
            Statuses.Add(status);
            Evidence.Add(text);
        }

        internal void Describe(TransitionFacts facts, string tech)
        {
            var rule = facts.Rule;
            var row = facts.Record;
            Sign(new(Technology, row?.Adoption,
                Loc.Format("era.log.adoption", tech, Percent(row?.Adoption?.Threshold ?? rule.Adoption)), true),
                Now.Adoption, rule.Adoption);
            int pactGoal = row?.Trade is { } pact ? (int)pact.Threshold : Now.RequiredPacts;
            string trade = pactGoal > 0 ? Loc.Format("era.log.pacts", pactGoal)
                : Loc.Format("era.log.trade_share", Percent(rule.Trade));
            Sign(new(Commerce, row?.Trade, trade, false), Now.Pacts, pactGoal);
            if (rule.Literacy > 0)
                Sign(new(Society, row?.Society,
                    Loc.Format("era.log.literacy", Percent(row?.Society?.Threshold ?? rule.Literacy)), true),
                    Now.Literacy, rule.Literacy);
            else
                Sign(new(Society, row?.Society, Loc.Format("era.log.centres", CentresNeeded, Percent(CentreShare)), false),
                    Now.Centres, CentresNeeded);
        }

        private void Sign(Indicator sign, double value, double target)
        {
            if ((met & sign.Bit) != 0) Line(Earned(sign), "earned");
            else if (!Now.HasBase) Line(Loc.Format("era.log.missing", sign.Label), "missing");
            else
            {
                // A survey can pass before the weekly clock actually grants the sign.
                bool ready = (Now.Signs & sign.Bit) != 0;
                var progress = Progress(value, target, sign.Percentage, ready);
                Line(Loc.Format(ready ? "era.log.ready" : "era.log.pending", sign.Label, progress),
                    ready ? "ready" : "missing");
            }
        }

        private string Earned(Indicator sign)
        {
            var first = sign.First;
            string stamp = first is null ? Loc.Get("era.log.earlier") : first.Date.Display(world.Calendar);
            if (first is not null && sign.Percentage) stamp += " · " + Percent(first.Value);
            var line = Loc.Format("era.log.earned", sign.Label, stamp);
            if (sign.Bit != Technology || !showLeader) return line;
            if (!string.IsNullOrWhiteSpace(first?.Leader))
                line += " " + Loc.Format("era.log.leader", Loc.Get(first.Leader));
            return line;
        }

        private static string Progress(double value, double target, bool percentage, bool ready)
        {
            if (!percentage)
            {
                // The pact and centre surveys stop as soon as the target is reached.
                string count = value.ToString("0", Loc.InterfaceCulture);
                return ready ? Loc.Format("era.log.at_least", count) : count;
            }
            string progress = Percent(value);
            if (!ready && progress == Percent(target)) return Loc.Format("era.log.below", progress);
            if (value > 0 && progress == Percent(0)) return Loc.Format("era.log.below", Percent(.0001));
            return progress;
        }
    }
}
