using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;
using static DealOrForce.Simulation.EraAudit;

namespace DealOrForce.Tools;

/// <summary>Compare successive end-of-day populations. A change of form has two stock effects but one event.</summary>
internal sealed partial class EraTransitionsReport
{
    // Same seat handover as CountrySelectionUI.BeginObserving, before any --warm days.
    // Returning null lets the selected report run normally, including an independent fingerprint control.
    [SimBenchReport("--era-all-ai", SimBenchPhase.PreWarm,
        Description = "Give all seats to the AI for --era-transitions, --era-trace or --era-audit.")]
    public static int? ObserveWithAi(SimBenchContext ctx)
    {
        if (!ctx.Mapped || !(ctx.Has("--era-transitions") || ctx.Has("--era-trace") || ctx.Has("--era-audit")))
        {
            Console.Error.WriteLine("--era-all-ai needs a map and --era-transitions, --era-trace or --era-audit.");
            return 2;
        }
        var c = ctx.Campaign;
        foreach (var n in c.Nations) n.IsHuman = false;
        c.HumanSeats.Clear();
        c.SetPlayer(-1);
        c.ObserverMode = true;
        FrontPlanner.AssignAi(c);
        Console.WriteLine("ERA_ALL_AI observer=true");
        return null;
    }

    [SimBenchReport("--era-transitions", SimBenchPhase.PostOpening, Order = 98995,
        Description = "Daily changes in countries, movements, alliances, organizations, memberships and wars. " +
                      "Optional --out <csv> writes both censuses and every transition. See --era-all-ai.")]
    public static int Run(SimBenchContext ctx)
    {
        var path = ctx.Arg("--out");
        if (!ctx.Mapped || ctx.Has("--out") && (string.IsNullOrWhiteSpace(path) || path.StartsWith("--", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("--era-transitions requires a map. Supply a CSV path after --out or omit it.");
            return 2;
        }
        using var csv = path is null ? null : new StreamWriter(path);
        var report = new EraTransitionsReport(ctx, csv);
        return report.Measure(ctx.Days);
    }

    private sealed class Counts
    {
        internal int Start, Enter, Return, Exit, ConvertIn, ConvertOut, ShortLived, Final;
        internal bool Balanced => Start + Enter + ConvertIn - Exit - ConvertOut == Final;
    }

    private readonly Campaign _world;
    private readonly TextWriter _csv;
    private readonly string _run;
    private readonly int _start;
    private readonly Dictionary<string, Counts> _counts = new();
    private readonly HashSet<(Key, string)> _seen = new();
    private Dictionary<Key, State> _before = new(), _after = new();
    private int _changes;

    private EraTransitionsReport(SimBenchContext ctx, TextWriter csv)
    {
        _world = ctx.Campaign;
        _csv = csv;
        _start = _world.ElapsedDays;
        var scenario = string.IsNullOrEmpty(_world.ScenarioId) ? ScenarioHistory.BaseScenarioId : _world.ScenarioId;
        var humans = _world.Nations.Count(_world.IsHumanControlled);
        _run = $"{CsvEscape(scenario)},{ctx.Seed},{humans},{(_world.ObserverMode ? 1 : 0)}";
        foreach (var kind in new[] { Country, Movement, Alliance, Organization, Member, War, Civil })
            _counts.Add(kind, new Counts());
        Console.WriteLine($"ERA_TRANSITIONS_BEGIN scenario={scenario} seed={ctx.Seed} days={ctx.Days} " +
                          $"start={Date} era={Era} humans={humans} observer={_world.ObserverMode}");
        _csv?.WriteLine("scenario,seed,humans,observer,day,date,era,phase,from_kind,to_kind,id,peer_id," +
                        "name,peer,detail,evidence,related_id,return,observed_days,opening_spell");
    }

    private string Date => FormattableString.Invariant($"{_world.Date.Year:D4}-{_world.Date.Month:D2}-{_world.Date.Day:D2}");
    private string Era => _world.HistoricalEra?.Id ?? "-";

    private void Opening()
    {
        Capture(_before);
        foreach (var (key, state) in _before)
        {
            _counts[state.Kind].Start++;
            _seen.Add((key, state.Kind));
            Write("start", key, default, state);
        }
        Console.WriteLine("ERA_TRANSITIONS_OPEN " + string.Join(" ", _counts.Select(x => $"{x.Key}={x.Value.Start}")));
    }

    private int Measure(int days)
    {
        Opening();
        _world.IsPaused = false;
        for (var day = 1; day <= days; day++)
        {
            _world.TickDay();
            if (_world.ElapsedDays != _start + day || !string.IsNullOrEmpty(_world.SimulationFault))
            {
                Console.Error.WriteLine($"ERA_TRANSITIONS_FAIL day={day} at={_world.ElapsedDays} {_world.SimulationFault}");
                return 1;
            }
            ObserveDay();
        }
        foreach (var (key, state) in _before)
        {
            _counts[state.Kind].Final++;
            Write("end", key, default, state);
        }
        foreach (var (kind, n) in _counts)
            Console.WriteLine($"ERA_TRANSITIONS kind={kind} start={n.Start} enter={n.Enter} convert_in={n.ConvertIn} " +
                              $"returned={n.Return} exit={n.Exit} convert_out={n.ConvertOut} closed_30d={n.ShortLived} " +
                              $"end={n.Final} balanced={n.Balanced}");
        Console.WriteLine($"ERA_TRANSITIONS_END date={Date} era={Era} changes={_changes} fingerprint={CampaignFingerprint.Of(_world)}");
        return _counts.Values.All(n => n.Balanced) ? 0 : 1;
    }

    private void ObserveDay()
    {
        Capture(_after);
        foreach (var (key, old) in _before)
            if (!_after.ContainsKey(key)) Change(key, old, default);
        foreach (var (key, now) in _after)
        {
            _before.TryGetValue(key, out var old);
            if (old.Kind != now.Kind) Change(key, old, now);
        }
        (_before, _after) = (_after, _before);
    }

    private void Change(Key key, State old, State now)
    {
        var returned = now.Kind != null && !_seen.Add((key, now.Kind));
        if (old.Kind != null)
        {
            var n = _counts[old.Kind];
            if (now.Kind == null) n.Exit++; else n.ConvertOut++;
            if (old.Since > _start && _world.ElapsedDays - old.Since <= 30) n.ShortLived++;
        }
        if (now.Kind != null)
        {
            var n = _counts[now.Kind];
            if (old.Kind == null) n.Enter++; else n.ConvertIn++;
            if (returned) n.Return++;
        }
        _changes++;
        var evidence = Evidence(key, old, now);
        if (evidence.Related < 0) evidence.Related = null;
        Write("change", key, old, now, evidence, returned);
        var tally = _counts[now.Kind ?? old.Kind];
        if ((now.Kind == null ? tally.Exit : old.Kind == null ? tally.Enter : tally.ConvertIn) <= 2)
            Console.WriteLine($"ERA_CHANGE date={Date} from={old.Kind ?? "-"} to={now.Kind ?? "-"} " +
                              $"name={now.Name ?? old.Name} peer={now.Peer ?? old.Peer} evidence={evidence.Kind}");
    }

    private void Write(string phase, Key key, State old, State now, (string Kind, int? Related) evidence = default, bool returned = false)
    {
        if (_csv == null) return;
        var identity = now.Kind == null ? old : now;
        var spell = old.Kind == null ? now : old;
        _csv.WriteLine($"{_run},{_world.ElapsedDays},{Date},{CsvEscape(Era)},{phase},{old.Kind},{now.Kind}," +
                       $"{key.Id},{key.Peer},{CsvEscape(identity.Name)},{CsvEscape(identity.Peer)},{CsvEscape(identity.Detail)}," +
                       $"{evidence.Kind},{evidence.Related},{(returned ? 1 : 0)},{_world.ElapsedDays - spell.Since}," +
                       $"{(spell.Since == _start ? 1 : 0)}");
    }
}
