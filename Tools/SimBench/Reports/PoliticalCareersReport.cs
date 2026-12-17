using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// Run twice with identical inputs, adding "control" after --political-careers for the unmodified world.
/// Only ticks and the simulation fault guard run inside the timer unless mandate tracking is requested.
/// A change of cabinet that was reversed between them need not count as a different government.
/// </summary>
internal static class PoliticalCareersReport
{
    [SimBenchReport("--political-careers", SimBenchPhase.PreWarm, Order = 98700,
        Description = "Political careers, parties, mandates and cost per day. Add control for the same run without activation. Optional --warm <days>, --mandate-outcomes [--mandate-ledger <file.csv>] [--jobs-decisions <file.csv>], --without-debt-examples, --without-jobs-examples.")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        if (ctx.Has("--without-debt-examples")) c.Defines.DebtExamplesEnabled = false;
        if (ctx.Has("--without-jobs-examples")) c.Defines.JobsExamplesEnabled = false;
        var ledger = ctx.Arg("--mandate-ledger");
        var decisions = ctx.Arg("--jobs-decisions");
        if (ctx.Has("--jobs-decisions") && (!ctx.Has("--mandate-outcomes") ||
            string.IsNullOrWhiteSpace(decisions) || decisions.StartsWith("--", StringComparison.Ordinal) ||
            string.Equals(decisions, ledger, StringComparison.OrdinalIgnoreCase)))
            return Fail("--jobs-decisions needs --mandate-outcomes and a separate CSV path");
        if (ctx.Has("--mandate-ledger") && (!ctx.Has("--mandate-outcomes") ||
            string.IsNullOrWhiteSpace(ledger) || ledger.StartsWith("--", StringComparison.Ordinal)))
            return Fail("--mandate-ledger needs --mandate-outcomes and a CSV path");
        var mode = ctx.Arg("--political-careers");
        if (mode is not (null or "on" or "control") && !mode.StartsWith("--", StringComparison.Ordinal))
            return Fail("expected --political-careers [on|control]");
        bool control = mode == "control";
        if (control && PoliticalCareers.Enabled(c))
            return Fail("control requires a campaign with political careers off");

        var timer = Stopwatch.StartNew();
        if (!control && !PoliticalCareers.Enabled(c))
        {
            var issuer = Live(c, c.Player) ? c.Player : c.Nations.FirstOrDefault(n => Live(c, n));
            if (issuer is null) return Fail("no eligible country");
            string refusal = PoliticalCareers.EnableRefusal(c, issuer);
            if (!string.IsNullOrEmpty(refusal)) return Fail(refusal);
            PoliticalCareers.Begin(c, issuer);
            if (!PoliticalCareers.Enabled(c)) return Fail("activation failed");
        }
        timer.Stop();
        int warm = Math.Max(0, ctx.IntArg("--warm", 0));
        string scenario = string.IsNullOrEmpty(c.ScenarioId) ? ScenarioHistory.BaseScenarioId : c.ScenarioId;
        Emit($"CAREERS_BEGIN scenario={scenario} seed={c.Seed} mode={(control ? "control" : "on")} mapped={ctx.Mapped} days={ctx.Days} warm={warm} setup_ms={timer.Elapsed.TotalMilliseconds:F3}");
        c.IsPaused = false;
        using var jobsLog = decisions is null ? null : new EmploymentDecisionLog(c, decisions);
        var outcomes = ctx.Has("--mandate-outcomes") ? new MandateObserver(c, jobsLog) : null;
        if (!Advance(c, warm, outcomes)) return 1;
        int first = c.ElapsedDays;
        var opening = Census(c, "start");
        long allocated = GC.GetTotalAllocatedBytes(false);
        timer.Restart();
        if (!Advance(c, ctx.Days, outcomes)) return 1;
        timer.Stop();
        allocated = GC.GetTotalAllocatedBytes(false) - allocated;

        var fingerprint = CampaignFingerprint.Of(c);
        var rng = c.Random.State;
        var closing = Census(c, "end");
        Compare(opening, closing, first);
        outcomes?.Print(c, ledger);
        jobsLog?.Print();
        if (outcomes is not null) RegionalTotals(c);
        int examples = 0, adoptions = 0, following = 0;
        int jobs = 0, borrowed = 0, applying = 0, completed = 0;
        foreach (var country in c.Nations)
        {
            var mandate = PoliticalCareers.Mandate(c, country);
            if (mandate?.Example is { } record) { examples++; adoptions += record.Adopted; }
            if (mandate?.Audit is { SourceId: >= 0 }) following++;
            if (mandate?.JobsExample is { } project) { jobs++; borrowed += project.Adopted; }
            if (mandate?.JobsAudit is { SourceId: >= 0 } audit)
            {
                applying++;
                if (audit.FinishedDay >= 0 && audit.Kind == audit.ImportedKind) completed++;
            }
        }
        Emit($"DEBT_EXAMPLES enabled={c.Defines.DebtExamplesEnabled} published_latest={examples} adoptions_of_latest={adoptions} imported_latest={following}");
        Emit($"JOBS_EXAMPLES enabled={c.Defines.JobsExamplesEnabled} published_latest={jobs} adoptions_of_latest={borrowed} imported_latest={applying} same_kind_completed_latest={completed}");
        var snapshot = SaveSystem.ExportNetworkSnapshot(c, "");
        long bytes = snapshot.LongLength;
        if (CampaignFingerprint.Of(c) != fingerprint || c.Random.State != rng)
            return Fail("reading the closing report or snapshot changed the campaign");
        Emit($"CAREERS_END day={c.ElapsedDays} ms_day={timer.Elapsed.TotalMilliseconds / ctx.Days:F3} allocated_bytes_day={allocated / ctx.Days} snapshot_bytes={bytes} fingerprint={fingerprint} rng={rng}");
        if (ctx.Has("--career-reload"))
        {
            var imported = SaveSystem.ImportNetworkSnapshot(snapshot, "");
            if (!imported.Success) return Fail(imported.Warning);
            var restored = CampaignFingerprint.Of(imported.Campaign);
            if (restored != fingerprint) return Fail($"reloaded fingerprint {restored} != {fingerprint}");
            Emit($"CAREERS_RELOAD_OK fingerprint={restored}");
        }
        return 0;
    }

    // Include former countries. Disappearing from the latest political census
    // must not erase the agreements they concluded earlier in the campaign.
    private static void RegionalTotals(Campaign c)
    {
        long tracked = 0, opened = 0, coalition = 0, relief = 0, deals = 0, rejected = 0;
        long kept = 0, broken = 0, walkouts = 0, active = 0;
        foreach (var n in c.Nations)
        {
            var s = RegionalPolitics.Stats(c, n);
            tracked += s.Tracked;
            opened += s.Opened;
            coalition += s.Coalition;
            relief += s.Relief;
            deals += s.Deals;
            rejected += s.Rejected;
            kept += s.Kept;
            broken += s.Broken;
            walkouts += s.Walkouts;
            active += s.Active;
        }
        Emit($"CAREERS_REGIONS tracked={tracked} opened={opened} coalition={coalition} relief={relief} deals={deals} rejected={rejected} kept={kept} broken={broken} walkouts={walkouts} active={active}");
    }

    private static bool Advance(Campaign c, int days, MandateObserver outcomes)
    {
        var start = c.ElapsedDays;
        for (int i = 1; i <= days; i++)
        {
            c.TickDay();
            outcomes?.Observe(c);
            if (c.ElapsedDays == start + i && string.IsNullOrEmpty(c.SimulationFault)) continue;
            Fail($"day={c.ElapsedDays} expected={start + i} {c.SimulationFault}");
            return false;
        }
        return true;
    }

    private static bool Live(Campaign c, Nation n) =>
        n is { Population: > 0, Movement: null } && !c.Fallen.Contains(n.Id) && !c.IsRetired(n);

    private sealed record Country(string Tag, string Ruling, int Person, int LastElection,
        int Kept, int Broken, int Interrupted, IReadOnlyList<PoliticalLeaderView> Leaders);

    private static Dictionary<int, Country> Census(Campaign c, string phase)
    {
        bool enabled = PoliticalCareers.Enabled(c);
        var countries = new Dictionary<int, Country>();
        int parties = 0, activeMandates = 0, incumbents = 0;
        foreach (var n in c.Nations)
        {
            if (!Live(c, n)) continue;
            var mandate = enabled ? PoliticalCareers.Mandate(c, n) : null;
            int person = enabled ? PoliticalCareers.Incumbent(c, n) : 0;
            if (person > 0) incumbents++;
            if (mandate is { Active: true }) activeMandates++;
            parties += n.Parties?.Parties?.Count ?? 0;
            countries.Add(n.Id, new Country(n.Tag, PartyPolitics.RulingOf(n)?.Id ?? "", person,
                n.Elections?.LastDay ?? -1, mandate?.Kept ?? 0, mandate?.Broken ?? 0, mandate?.Interrupted ?? 0,
                enabled ? PoliticalCareers.Leaders(c, n) : Array.Empty<PoliticalLeaderView>()));
        }
        var states = countries.Values;
        // The view includes predecessors and the non-partisan head of state, too.
        var records = states.SelectMany(n => n.Leaders).ToArray();
        var leaders = records.Where(p => !string.IsNullOrEmpty(p.PartyId)).ToArray();
        var trust = leaders.Length == 0 ? "-" : FormattableString.Invariant($"{leaders.Average(p => p.Trust):F4}");
        Emit($"CAREERS_CENSUS phase={phase} day={c.ElapsedDays} countries={states.Count} parties={parties} registry={c.Characters.Count} leaders={leaders.Length} incumbents={incumbents} mean_trust={trust} terms={records.Sum(p => p.Terms)} wins={records.Sum(p => p.Victories)} defeats={records.Sum(p => p.Defeats)}");
        Emit($"CAREERS_MANDATES phase={phase} active={activeMandates} kept={states.Sum(n => n.Kept)} broken={states.Sum(n => n.Broken)} interrupted={states.Sum(n => n.Interrupted)}");
        return countries;
    }

    private static void Compare(Dictionary<int, Country> opening, Dictionary<int, Country> closing, int first)
    {
        int common = 0, switched = 0, replaced = 0, mostEvents = -1;
        Country sample = null;
        foreach (var (id, current) in closing)
        {
            if (!opening.TryGetValue(id, out var previous)) continue;
            common++;
            bool newParty = previous.Ruling.Length > 0 && current.Ruling.Length > 0 && current.Ruling != previous.Ruling;
            bool newLeader = previous.Person > 0 && current.Person > 0 && current.Person != previous.Person;
            if (newParty) switched++;
            if (newLeader) replaced++;
            int events = (newParty ? 1 : 0) + (newLeader ? 1 : 0) + (current.LastElection > first ? 1 : 0)
                + current.Kept - previous.Kept + current.Broken - previous.Broken + current.Interrupted - previous.Interrupted;
            if (events <= mostEvents || current.Leaders.Count == 0) continue;
            sample = current;
            mostEvents = events;
        }
        Emit($"CAREERS_CHANGE common_countries={common} countries_with_ballot={closing.Values.Count(n => n.LastElection > first)} different_ruling_party={switched} different_incumbent={replaced}");
        if (sample is null) return;
        var leader = sample.Leaders.OrderByDescending(p => p.History.Length).ThenByDescending(p => p.Incumbent).First();
        Emit($"CAREERS_SAMPLE country={sample.Tag} person={leader.PersonId} terms={leader.Terms} wins={leader.Victories} defeats={leader.Defeats} trust={leader.Trust:F3} name={leader.Name} party={leader.PartyName} role={leader.Role}");
        foreach (string entry in leader.History.Take(4).Reverse())
            Console.WriteLine("CAREERS_HISTORY " + entry.ReplaceLineEndings(" "));
    }

    private static void Emit(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));
    private static int Fail(string reason)
    {
        Console.WriteLine("CAREERS_FAIL " + reason);
        return 1;
    }
}
