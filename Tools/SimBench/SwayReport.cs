using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// Foreign sway over a run, steps 9-11 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md (II.3, II.4, II.5,
/// II.9, II.10): the passive base and the programmes. Every 90 days: how many countries have stakes,
/// presence, weight and spheres, how the points and spheres spread between powers, which sources
/// make the passive base, the programmes running by kind and who runs them, how the largest holder
/// and the spheres' holders change, the pair terms of opinion; at the end the bands (the snowball's
/// ceiling, the kinds' spread, the small countries at work) and what the ForeignSway line of the
/// day's profile costs. Distributions, not means: a mechanic with one outcome looks exactly like a
/// working mechanic in a log.
/// </summary>
internal static class SwayReport
{
    private static readonly string[] SourceNames =
        { "trade", "mission", "organisations", "overlord", "aid", "proxy", "identity", "esteem" };

    [SimBenchReport("--sway", SimBenchPhase.PostOpening, Order = 399,
        Description = "Tick N days (default 3650); every 90 days print the spread of foreign sway's stakes, sources, thresholds, spheres, programmes by kind and opinion terms; at the end the bands of steps 9 and 10 (snowball, kinds, small countries) and the cost of the ForeignSway pass")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var days = ctx.IntArg("--sway", 3650);
        var every = Math.Max(1, ctx.IntArg("--sway-every", 90));
        if (ctx.Has("--without-sway-responses")) c.Defines.SwayResponsesEnabled = false;
        c.IsPaused = false;
        Console.WriteLine($"SWAY seed {ctx.Seed}, {days} days, a snapshot every {every}; enabled {ForeignSway.Enabled(c)}; version {c.SwayVersion}");
        // The first day fills the world (II.8); its cost is the migration's, reported apart.
        SimProfiler.Reset();
        c.TickDay();
        if (!string.IsNullOrEmpty(c.SimulationFault)) { Console.WriteLine("SWAY FAIL " + c.SimulationFault); return 1; }
        var fill = SimProfiler.All.FirstOrDefault(s => s.Name == "foreign sway");
        Console.WriteLine($"SWAY_TIES day {c.ElapsedDays}: trade agreements {c.Relations.Values.Count(r => r.TradeAgreement)}, " +
                          $"missions {c.Relations.Values.Count(r => r.MissionByA != null || r.MissionByB != null)}, " +
                          $"proxy backings in force {c.Sponsorships.Count(s => !s.Ended)}, organisations {c.Organizations.Count(o => !o.Dissolved)}, " +
                          $"subjects {c.Nations.Count(n => n.IsSubject)}");
        Console.WriteLine($"SWAY_FILL day {c.ElapsedDays}: version {c.SwayVersion}, {fill?.TotalMilliseconds ?? 0:0.000} ms, {fill?.AllocatedBytes ?? 0:N0} bytes");
        var start = Holders(c);
        var previousStakes = Pairs(c);
        var firstSnapshot = Snapshot(c, 0, start, start, previousStakes, previousStakes);
        var snapshots = new List<Shot> { firstSnapshot };
        SimProfiler.Reset();
        var dayMs = new List<float>(days);
        var dayBytes = new List<float>(days);
        double lastMs = 0;
        long lastBytes = 0;
        var previousHolders = start;
        // Every holder each country's sphere has had over the run, by country (II.10: spheres that changed holder).
        var sphereHolders = new Dictionary<int, HashSet<int>>();
        NoteSpheres(c, sphereHolders);
        var seam = new Seam();
        // Step 12 (II.12): who was independent and who were the three first powers at the start.
        var startIndependent = c.Nations.Count(n => n is not null && ForeignSway.IsCountry(c, n) && !n.IsSubject);
        var topThree = c.Nations.Where(n => n is not null && ForeignSway.IsCountry(c, n) && !n.IsSubject)
            .OrderByDescending(n => n.Gdp).ThenBy(n => n.Id).Take(3).Select(n => n.Id).ToArray();
        for (var day = 1; day <= days; day++)
        {
            c.TickDay();
            if (!string.IsNullOrEmpty(c.SimulationFault)) { Console.WriteLine("SWAY FAIL " + c.SimulationFault); return 1; }
            if (SimProfiler.All.FirstOrDefault(s => s.Name == "foreign sway") is { } today)
            {
                dayMs.Add((float)(today.TotalMilliseconds - lastMs));
                dayBytes.Add(today.AllocatedBytes - lastBytes);
                lastMs = today.TotalMilliseconds;
                lastBytes = today.AllocatedBytes;
            }
            if (day % 7 == 0) NoteSpheres(c, sphereHolders);
            if (day % 7 == 0) NotePull(c, seam);
            if (day % every != 0 && day != days) continue;
            var holders = Holders(c);
            var stakes = Pairs(c);
            snapshots.Add(Snapshot(c, day, start, previousHolders, previousStakes, stakes));
            SeamSnapshot(c, day, seam);
            previousHolders = holders;
            previousStakes = stakes;
        }

        var sample = SimProfiler.All.FirstOrDefault(s => s.Name == "foreign sway");
        Console.WriteLine($"SWAY_COST days={days} ms={sample?.TotalMilliseconds ?? 0:0.0} mean_ms_per_day={(sample?.TotalMilliseconds ?? 0) / Math.Max(1, days):0.0000} " +
                          $"alloc_bytes={sample?.AllocatedBytes ?? 0:N0} mean_bytes_per_day={(sample?.AllocatedBytes ?? 0) / (double)Math.Max(1, days):0}");
        Console.WriteLine($"SWAY_COST per day: ms {Bands(dayMs, digits: 4)}; bytes {Bands(dayBytes, digits: 0)}");
        foreach (var part in SimProfiler.All.Where(s => s.Name.Trim().StartsWith("sway:", StringComparison.Ordinal)))
            Console.WriteLine($"SWAY_COST part {part.Name.Trim()}: mean {part.TotalMilliseconds / Math.Max(1, days):0.0000} ms, {part.AllocatedBytes / (double)Math.Max(1, days):0} bytes a day");
        var median = dayMs.Count == 0 ? 0f : dayMs.OrderBy(v => v).ElementAt(dayMs.Count / 2);
        var steadyBytes = dayBytes.Count == 0 ? 0f : dayBytes.OrderBy(v => v).ElementAt(dayBytes.Count / 2);

        // The bands of step 9 (the passive base: spread, sources, turnover) and of step 10 (II.10: the
        // snowball's ceiling, the kinds of programme, the small countries at work), and the cost.
        var last = snapshots[^1];
        var counters = c.SwayCounters;
        var activeResponses = c.Nations.Where(n => n.SwayStakes is { Count: > 0 }).SelectMany(n => n.SwayStakes);
        Console.WriteLine(FormattableString.Invariant(
            $"SWAY_REVIEWS seed={ctx.Seed} day={c.ElapsedDays} counterBand={counters.HostileReviews} weight={counters.WeightReviews} peak={counters.StrongestHostile:0.##} restrictionBand={counters.RestrictionReviews} vigilant={counters.VigilantReviews} eligible={counters.AffordableReviews}"));
        Console.WriteLine(FormattableString.Invariant(
            $"SWAY_RESPONSE seed={ctx.Seed} day={c.ElapsedDays} enabled={ForeignSway.ResponsesOn(c)} restrictions={counters.Restrictions} campaigns={counters.CountersStarted} renewals={counters.CounterRenewals} unpaid={counters.CounterLapses} points={counters.ResponsePoints:0.###} registry={c.Nations.Count(n => n.Laws.Values.Any(l => l.Id == ForeignSway.RegistryLaw))} active={activeResponses.Count(s => s.CounteredUntilDay >= 0)} blocked={activeResponses.Count(s => ForeignSway.Restricted(c, s))} fingerprint={CampaignFingerprint.Of(c)}"));
        var kinds = ForeignSwayCatalog.Programmes;
        var started = kinds.Select(k => counters.StartedByComputer[k.Index]).ToArray();
        var startedAll = Math.Max(1, started.Sum());
        var startShares = started.Select(v => v / (float)startedAll).ToArray();
        var runningAll = Math.Max(1, last.RunningByKind.Sum());
        var runningShares = last.RunningByKind.Select(v => v / (float)runningAll).ToArray();
        // The kinds' share of programme time over the run: what ran at each 90-day snapshot, summed. A
        // share of starts measures how long a kind lasts as much as how often it is chosen (an investment
        // ends after 12 weeks, the others run until stopped), so the ceiling of II.10 is read from time.
        var weeksByKind = new long[kinds.Count];
        foreach (var shot in snapshots.Skip(1))
            for (var k = 0; k < weeksByKind.Length && k < shot.RunningByKind.Length; k++) weeksByKind[k] += shot.RunningByKind[k];
        var weeksAll = Math.Max(1L, weeksByKind.Sum());
        var timeShares = weeksByKind.Select(v => v / (float)weeksAll).ToArray();
        var everSphere = sphereHolders.Count(h => h.Value.Count > 0);
        var changedSphere = sphereHolders.Count(h => h.Value.Count > 1);
        var sphereTurnover = everSphere == 0 ? 0f : changedSphere / (float)everSphere;
        Console.WriteLine($"SWAY_PROGRAMMES_RUN days={days}: started by the computer {string.Join(" ", kinds.Select(k => $"{k.Id} {counters.StartedByComputer[k.Index]}"))}; " +
                          $"by the player {string.Join(" ", kinds.Select(k => $"{k.Id} {counters.StartedByKind[k.Index] - counters.StartedByComputer[k.Index]}"))}; " +
                          $"stopped {counters.Stopped} (computer {counters.StoppedByComputer}); ended unpaid {counters.EndedUnpaid}, at war {counters.EndedAtWar}; " +
                          $"public campaigns by the computer {counters.OutreachByComputer}; weeks paid {counters.WeeksPaid}, unpaid {counters.WeeksUnpaid}; money {counters.MoneyPaid:0.0}");
        Console.WriteLine($"SWAY_SPHERES_RUN: {everSphere} countries had a sphere at some week, {changedSphere} of them under more than one holder ({Pc(sphereTurnover)})");
        var all = snapshots.Skip(1).ToList();
        var late = all.Skip(all.Count / 4).ToList();
        var creating = new[] { (int)SwaySource.TradeAgreement, (int)SwaySource.Mission, (int)SwaySource.Overlord, (int)SwaySource.Aid, (int)SwaySource.ProxySponsor };
        var endHolders = Holders(c);
        var both = endHolders.Keys.Where(start.ContainsKey).ToList();
        var holderChanged = both.Count == 0 ? 0f : both.Count(id => start[id] != endHolders[id]) / (float)both.Count;
        var bands = new List<(string Name, string Value, bool Ok)>
        {
            ("countries with a stake 50-100%", Pc(last.WithStake), last.WithStake is >= .5f and <= 1f),
            ("countries with someone's presence 20-90%", Pc(last.WithPresence), last.WithPresence is >= .2f and <= .9f),
            ("countries with presence of two powers or more >= 5%", Pc(last.MultiPresence), last.MultiPresence >= .05f),
            ("points of the two largest powers < 50% (every snapshot)", Pc(all.Max(s => s.TopTwoShare)), all.All(s => s.TopTwoShare < .5f)),
            ("largest stake held by one power in <= 25% of countries (every snapshot)", Pc(all.Max(s => s.TopHolderShare)), all.All(s => s.TopHolderShare <= .25f)),
            ("powers with presence somewhere >= 15", last.PowersWithPresence.ToString(CultureInfo.InvariantCulture), last.PowersWithPresence >= 15),
            ("each creating source in >= 0.5% of stakes, none in all (< 95%)",
                string.Join(" ", creating.Select(i => $"{SourceNames[i]} {Pc(last.SourceShare[i])}")),
                creating.All(i => last.SourceShare[i] >= .005f && last.SourceShare[i] < .95f)),
            ("largest holder changed over the run in >= 5% of countries held at both ends", $"{Pc(holderChanged)} of {both.Count}", holderChanged >= .05f),
            ("largest holder changes every 90 days (median >= 1 country)", Median(all.Select(s => (float)s.HolderChanged)).ToString("0", CultureInfo.InvariantCulture),
                Median(all.Select(s => (float)s.HolderChanged)) >= 1f),
            ("stakes entering and leaving each 90 days (median >= 1)",
                $"in {Median(all.Select(s => (float)s.Entered))} out {Median(all.Select(s => (float)s.Left))}",
                Median(all.Select(s => (float)s.Entered)) >= 1 && Median(all.Select(s => (float)s.Left)) >= 1),
            // Step 12: the leverages raise the level past the passive cap (debt up to +15, arms +10).
            ("at most 6 stakes and passive <= 25 everywhere (+ the leverages' 25 with the thresholds on)", $"stakes {all.Max(s => s.MostStakes)} passive {all.Max(s => s.MostPassive):0.00}",
                all.All(s => s.MostStakes <= 6 && s.MostPassive <= c.Defines.SwayPassiveCap +
                    (ForeignSway.ThresholdsOn(c) ? c.Defines.DebtLeverageStake + c.Defines.MilLeverageStake : 0f) + .0001f)),
            // Step 10 (II.10): the snowball's ceiling.
            ("one power holds <= 25% of all spheres (every snapshot from the third year with >= 4 spheres)",
                Pc(late.Where(s => s.Tiers[3] >= 4).Select(s => s.TopSphereShare).DefaultIfEmpty(0f).Max()),
                late.Where(s => s.Tiers[3] >= 4).All(s => s.TopSphereShare <= .25f)),
            ("powers with at least one sphere 6-15", last.PowersWithSphere.ToString(CultureInfo.InvariantCulture), last.PowersWithSphere is >= 6 and <= 15),
            ("countries with two powers or more above presence >= 25%", Pc(last.MultiPresence), last.MultiPresence >= .25f),
            ("countries without anyone's weight 30-60%", Pc(last.WithoutWeight), last.WithoutWeight is >= .3f and <= .6f),
            ("spheres that changed holder over the run >= 10%", $"{Pc(sphereTurnover)} of {everSphere}", sphereTurnover >= .1f),
            ("computer countries below the median GDP running a programme >= 30%", Pc(last.SmallRunning), last.SmallRunning >= .3f),
            ("each kind >= 5% of the computer's starts",
                string.Join(" ", kinds.Select((k, i) => $"{k.Id} {Pc(startShares[i])}")),
                startShares.All(v => v >= .05f)),
            ("each kind >= 5% of programme time over the run, the most frequent < 45%",
                string.Join(" ", kinds.Select((k, i) => $"{k.Id} {Pc(timeShares[i])}")),
                timeShares.All(v => v >= .05f) && timeShares.Max() < .45f),
            ("each kind >= 5% of the programmes running at the end",
                string.Join(" ", kinds.Select((k, i) => $"{k.Id} {Pc(runningShares[i])}")),
                runningShares.All(v => v >= .05f)),
            // Step 11 (II.10): the seam with the parties.
            ("programmes found out a year 5-30", $"{counters.Exposed / (days / 365f):0.0} ({string.Join(" ", kinds.Select(k => $"{k.Id} {counters.ExposedByKind[k.Index]}"))})",
                counters.Exposed / (days / 365f) is >= 5f and <= 30f),
            ("a party's share from abroad within min(15 points, half the party) (every snapshot)", $"max {seam.MostOverCap:0.000000} over, largest {Pc(seam.MostForeign)}",
                seam.MostOverCap <= 1e-6f),
            ("the outside push on an ideology within 0.015 a week (every week)", $"largest {seam.MostPull:0.0000}", seam.MostPull <= c.Defines.ForeignPullWeeklyCap + 1e-7f),
            ("backed parties both rise and fall between snapshots (each >= 20% of the moves)",
                $"rose {seam.Rose} fell {seam.Fell}", seam.Rose + seam.Fell > 0 && seam.Rose >= .2f * (seam.Rose + seam.Fell) && seam.Fell >= .2f * (seam.Rose + seam.Fell)),
            ("parties backed in power and in opposition (each >= 10% of the backed, late snapshots)",
                $"ruling or partner {seam.BackedGoverning} opposition {seam.BackedOpposition}",
                seam.BackedGoverning + seam.BackedOpposition > 0 && seam.BackedGoverning >= .1f * (seam.BackedGoverning + seam.BackedOpposition) &&
                seam.BackedOpposition >= .1f * (seam.BackedGoverning + seam.BackedOpposition)),
            ("ForeignSway line: median <= 0.15 ms a day", $"{median:0.0000} ms", median <= .15f),
            ("no steady garbage: median day <= 1 KB", $"{steadyBytes:0} bytes", steadyBytes <= 1024f)
        };
        Step12(c, days, startIndependent, topThree, last, bands);
        foreach (var (name, value, ok) in bands)
            Console.WriteLine($"SWAY_BAND {(ok ? "PASS" : "MISS")} {name}: {value}");
        Console.WriteLine($"SWAY_BANDS seed {ctx.Seed}: {bands.Count(b => b.Ok)} of {bands.Count} held");
        return 0;
    }

    /// <summary>What the seam with the parties did over the run (step 11): the caps' extremes and the outcomes of backing.</summary>
    /// <summary>
    /// Step 12 (II.12, "Замеры разнообразия"): the influence asks over the run - put and answered by kind,
    /// the pace of the first powers, the snowball's ceiling, the shares of land, satellites and leases with
    /// spheres (the era's shift is read by running with other norms through --define), the satellites a
    /// backed coup made and what became of them, the freedom of a solvent steady country and of one that
    /// invited a counterweight, and the share of changes of power backed from abroad.
    /// </summary>
    private static void Step12(Campaign c, int days, int startIndependent, int[] topThree, Shot last, List<(string Name, string Value, bool Ok)> bands)
    {
        if (!ForeignSway.ThresholdsOn(c)) { Console.WriteLine("SWAY_ASKS thresholds off"); return; }
        var counters = c.SwayCounters;
        var asks = counters.Asks;
        var years = Math.Max(1f, days / 365f);
        foreach (var group in asks.GroupBy(a => a.Ask).OrderBy(g => g.Key, StringComparer.Ordinal))
            Console.WriteLine($"SWAY_ASKS {group.Key}: put {group.Count()} " +
                              string.Join(" ", group.GroupBy(a => a.Outcome).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}")) +
                              $"; to free countries {group.Count(a => a.Free)}; readiness {Bands(group.Where(a => a.Result != InfluenceAsk.Counterweight && a.Outcome != "paper").Select(a => a.Readiness).ToList(), digits: 2)}");
        bool Subjugation(InfluenceAskRecord a) => a.Outcome == "accepted" &&
            (a.Result == InfluenceAsk.Join || (a.Result == InfluenceAsk.CreateSubject && InfluenceAsks.Find(a.Ask)?.FromSubjectKind.Length == 0));
        var subjugations = asks.Where(Subjugation).ToList();
        var byAsker = subjugations.GroupBy(a => a.AskerId).Select(g => (Id: g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ToList();
        Console.WriteLine($"SWAY_ASKS_PACE days={days}: peaceful subjugations {subjugations.Count} by {byAsker.Count} powers; most by one " +
                          $"{(byAsker.Count == 0 ? "-" : $"{c.NationById(byAsker[0].Id)?.Tag} {byAsker[0].Count}")}; first three powers " +
                          string.Join(" ", topThree.Select(id => $"{c.NationById(id)?.Tag} {subjugations.Count(a => a.AskerId == id)}")) +
                          $"; ruling changes {counters.RulingChanges}, backed {counters.RulingChangesBacked}; coups backed {counters.CoupsBacked}; splinters backed {counters.SplintersBacked}");
        var perDecade = topThree.Select(id => subjugations.Count(a => a.AskerId == id) / (years / 10f)).ToArray();
        var lostIndependence = subjugations.Select(a => a.TargetId).Distinct().Count();
        var lostShare = startIndependent == 0 ? 0f : lostIndependence / (float)startIndependent;
        // The era's mix (II.12, 2): land (plebiscites, joins) : satellites : leases and spheres held at the end.
        var land = asks.Count(a => a.Outcome == "accepted" && a.Result is InfluenceAsk.RegionVote or InfluenceAsk.Join);
        var satellites = asks.Count(a => a.Outcome == "accepted" && a.Result == InfluenceAsk.CreateSubject && InfluenceAsks.Find(a.Ask)?.SubjectKind == "satellite");
        var protectorates = asks.Count(a => a.Outcome == "accepted" && a.Result == InfluenceAsk.CreateSubject && InfluenceAsks.Find(a.Ask)?.SubjectKind == "protectorate");
        var leases = asks.Count(a => a.Outcome == "accepted" && a.Result == InfluenceAsk.LeaseRegion);
        Console.WriteLine($"SWAY_ASKS_MIX: land {land} : satellites {satellites} : protectorates {protectorates} : leases {leases} + spheres at the end {last.Tiers[3]} " +
                          $"(norms: annex_infamy_mult {c.Defines.AnnexInfamyMult}, sponsorship_mult {c.Defines.SponsorshipMult}, subject_creation_infamy {c.Defines.SubjectCreationInfamy})");
        // Imperial indigestion (II.12, 3): satellites a backed coup made, and whether they were lost or their regime overthrown by the end.
        var coupSatellites = asks.Where(a => a.AfterCoup && a.Outcome == "accepted").ToList();
        var indigested = coupSatellites.Count(a => c.NationById(a.TargetId) is not { } t || !t.IsSubject || t.OverlordId != a.AskerId ||
                                                  !ForeignSway.ClientGovernment(c, t, a.AskerId));
        var indigestion = coupSatellites.Count == 0 ? 0f : indigested / (float)coupSatellites.Count;
        // Freedom of choice (II.12, 4).
        var freeYes = asks.Count(a => a.Free && a.Outcome == "accepted" && a.Result != InfluenceAsk.Counterweight);
        var invited = asks.Where(a => a.Result == InfluenceAsk.Counterweight && a.Outcome == "accepted").Select(a => a.AskerId).Distinct().ToList();
        var stillFree = invited.Count(id => c.NationById(id) is { IsSubject: false } n && ForeignSway.IsCountry(c, n));
        var freedShare = invited.Count == 0 ? 1f : stillFree / (float)invited.Count;
        var backedShare = counters.RulingChanges == 0 ? 0f : counters.RulingChangesBacked / (float)counters.RulingChanges;
        var outcomes = asks.Where(a => a.Result != InfluenceAsk.Counterweight).GroupBy(a => a.Outcome).ToDictionary(g => g.Key, g => g.Count());
        bands.Add(("asks both accepted and refused (each >= 10% of the answered)",
            $"accepted {outcomes.GetValueOrDefault("accepted")} refused {outcomes.GetValueOrDefault("refused")}",
            outcomes.GetValueOrDefault("accepted") >= .1f * (outcomes.GetValueOrDefault("accepted") + outcomes.GetValueOrDefault("refused")) &&
            outcomes.GetValueOrDefault("refused") >= .1f * (outcomes.GetValueOrDefault("accepted") + outcomes.GetValueOrDefault("refused")) &&
            outcomes.GetValueOrDefault("accepted") > 0));
        bands.Add(("snowball's ceiling: each of the first three powers subjugates <= 1.5 a decade without war",
            string.Join(" ", topThree.Select((id, i) => $"{c.NationById(id)?.Tag} {perDecade[i]:0.0}")), perDecade.All(v => v <= 1.5f)));
        bands.Add(("independent countries lost to peaceful means < 8% in 50 years (pro rata)",
            $"{lostIndependence} of {startIndependent} ({Pc(lostShare)}, {Pc(lostShare * 50f / years)} at 50 years)", lostShare * 50f / years < .08f));
        bands.Add(("pace: the busiest power subjugates one country in 7-10 years or slower, and somebody does in 10 years",
            byAsker.Count == 0 ? "none" : $"{byAsker[0].Count} in {years:0} years",
            byAsker.Count > 0 && byAsker[0].Count / years * 7f <= 1.5f));
        bands.Add(("imperial indigestion: 30-45% of the satellites made after a backed coup lost or overthrown",
            $"{indigested} of {coupSatellites.Count} ({Pc(indigestion)})", coupSatellites.Count > 0 && indigestion is >= .3f and <= .45f));
        bands.Add(("freedom of choice: no solvent steady country ever says yes", freeYes.ToString(CultureInfo.InvariantCulture), freeYes == 0));
        bands.Add(("freedom of choice: a country that invited a counterweight stays independent >= 75%",
            $"{stillFree} of {invited.Count} ({Pc(freedShare)})", invited.Count > 0 && freedShare >= .75f));
        bands.Add(("changes of power backed from abroad 5-20% of all", $"{counters.RulingChangesBacked} of {counters.RulingChanges} ({Pc(backedShare)})",
            backedShare is >= .05f and <= .2f));
    }

    private sealed class Seam
    {
        public float MostPull, MostOverCap = float.NegativeInfinity, MostForeign;
        public int Rose, Fell, BackedGoverning, BackedOpposition, Snapshots;
        public readonly Dictionary<string, float> LastSupport = new();
    }

    /// <summary>Each week: the largest outside push any country's parties would take (the cap's check).</summary>
    private static void NotePull(Campaign c, Seam seam)
    {
        foreach (var n in c.Nations)
        {
            if (!ForeignSway.IsCountry(c, n) || n.Parties is not { Initialized: true } || n.SwayStakes is not { Count: > 0 }) continue;
            var (_, pull) = PartyPolitics.ForeignPullOf(c, n);
            foreach (var v in pull) seam.MostPull = MathF.Max(seam.MostPull, MathF.Abs(v));
        }
    }

    /// <summary>
    /// Every snapshot: the parties backed from abroad (by place and standing), their share from abroad,
    /// how many rose and fell since the last snapshot, the countries pulled and in backlash, what was found out.
    /// </summary>
    private static void SeamSnapshot(Campaign c, int day, Seam seam)
    {
        var d = c.Defines;
        var backed = new List<(Party Party, Nation Nation)>();
        int pulled = 0, lashed = 0, running = 0;
        var mask = ForeignSway.PartyMask();
        var pullMask = 0;
        foreach (var k in ForeignSwayCatalog.Programmes) if (k.IdeologyPull) pullMask |= k.Bit;
        foreach (var n in c.Nations)
        {
            if (!ForeignSway.IsCountry(c, n)) continue;
            if (n.SwayStakes is { } stakes)
            {
                if (stakes.Any(s => (s.Programmes & pullMask) != 0)) pulled++;
                if (stakes.Any(s => s.BacklashUntilDay > c.ElapsedDays)) lashed++;
                running += stakes.Count(s => (s.Programmes & mask) != 0);
            }
            if (n.Parties?.Parties is not { } parties) continue;
            foreach (var p in parties)
            {
                seam.MostOverCap = MathF.Max(seam.MostOverCap, p.ForeignSupport - ForeignSway.ForeignCap(d, p.Support));
                seam.MostForeign = MathF.Max(seam.MostForeign, p.ForeignSupport);
                if (p.ForeignSupport > 0f) backed.Add((p, n));
            }
        }
        var late = day >= 365;
        int rose = 0, fell = 0;
        foreach (var (p, _) in backed)
        {
            if (seam.LastSupport.TryGetValue(p.Id, out var was))
            {
                if (p.Support > was + .002f) rose++;
                else if (p.Support < was - .002f) fell++;
            }
            if (!late) continue;
            if (p.Role is PartyRole.Ruling or PartyRole.Partner) seam.BackedGoverning++;
            else seam.BackedOpposition++;
        }
        seam.Rose += rose;
        seam.Fell += fell;
        seam.Snapshots++;
        seam.LastSupport.Clear();
        foreach (var (p, _) in backed) seam.LastSupport[p.Id] = p.Support;
        // Where covert funding could run: every network of a computer, and why its own check refuses it there.
        var covert = ForeignSwayCatalog.Programmes.FirstOrDefault(k => k.CovertOperation.Length > 0);
        var why = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var networks = 0;
        if (covert is not null)
            foreach (var owner in c.Nations)
            {
                if (!ForeignSway.IsCountry(c, owner) || c.IsHumanControlled(owner) || owner.IntelNetworks.Count == 0) continue;
                foreach (var (targetId, strength) in owner.IntelNetworks.OrderBy(x => x.Key))
                {
                    networks++;
                    var host = c.NationById(targetId);
                    var party = host is null ? null : ForeignSway.ChooseParty(c, owner, host, covert, out _);
                    var refusal = party is null ? "no_close_party" :
                        ForeignSway.Check(c, owner.Id, targetId, SwayAction.Start, covert.Id, partyId: party.Id).ToString();
                    if (strength < .4f) refusal = "network_under_0.4";
                    why[refusal] = why.GetValueOrDefault(refusal) + 1;
                }
            }
        Console.WriteLine($"SWAY_COVERT day +{day}: {networks} networks of computers; covert funding there: {string.Join(", ", why.Select(w => $"{w.Key} {w.Value}"))}");
        var shares = backed.Select(b => b.Party.ForeignSupport).ToList();
        var supports = backed.Select(b => b.Party.Support).ToList();
        var counters = c.SwayCounters;
        Console.WriteLine($"SWAY_SEAM day +{day}: {running} stakes back a party; {backed.Count} parties backed " +
                          $"(ruling {backed.Count(b => b.Party.Role == PartyRole.Ruling)}, partner {backed.Count(b => b.Party.Role == PartyRole.Partner)}, " +
                          $"opposition {backed.Count(b => b.Party.Role == PartyRole.Opposition)}; underground or banned {backed.Count(b => b.Party.Status != PartyStatus.Legal)}); " +
                          $"from abroad {Bands(shares, digits: 4)}; their support {Bands(supports, digits: 3)}; since the last snapshot rose {rose} fell {fell}; " +
                          $"countries pulled by culture and media {pulled}, in backlash {lashed}; found out so far {counters.Exposed}, parties gone {counters.PartyGone}, banned {counters.PartyBanned}");
    }

    private sealed class Shot
    {
        public float WithStake, WithPresence, MultiPresence, TopTwoShare, TopHolderShare, HolderChangedSinceStart;
        public float TopSphereShare, WithoutWeight, SmallRunning;
        public int PowersWithPresence, Entered, Left, MostStakes, HolderChanged, PowersWithSphere;
        public int[] RunningByKind = new int[ForeignSwayCatalog.Programmes.Count];
        public float MostPassive;
        public int[] Tiers = new int[4];
        public float[] SourceShare = new float[ForeignSway.SourceCount];
    }

    private static Shot Snapshot(Campaign c, int day, Dictionary<int, int> start, Dictionary<int, int> previous,
        HashSet<long> previousStakes, HashSet<long> stakes)
    {
        var shot = new Shot();
        var countries = c.Nations.Where(n => ForeignSway.IsCountry(c, n)).ToList();
        var perCountry = new List<float>();
        var largest = new List<float>();
        var passive = new List<float>();
        var weekly = new List<float>();
        var points = new Dictionary<int, float>();
        var presence = new HashSet<int>();
        var spheres = new Dictionary<int, int>();
        var runners = new Dictionary<int, int>();
        int withStake = 0, withPresence = 0, multi = 0, withoutWeight = 0;
        foreach (var n in countries)
        {
            if (n.SwayStakes is not { } any || !any.Any(s => s.Tier >= 2)) withoutWeight++;
            var list = n.SwayStakes;
            var count = list?.Count ?? 0;
            perCountry.Add(count);
            shot.MostStakes = Math.Max(shot.MostStakes, count);
            if (count == 0) continue;
            withStake++;
            var present = 0;
            foreach (var s in list)
            {
                points[s.Actor] = points.GetValueOrDefault(s.Actor) + s.Stake;
                shot.Tiers[Math.Min((int)s.Tier, 3)]++;
                passive.Add(s.Passive);
                weekly.Add(s.WeeklyDelta);
                shot.MostPassive = MathF.Max(shot.MostPassive, s.Passive);
                if (s.Tier == 3) spheres[s.Actor] = spheres.GetValueOrDefault(s.Actor) + 1;
                if (s.Programmes != 0)
                {
                    runners[s.Actor] = runners.GetValueOrDefault(s.Actor) + System.Numerics.BitOperations.PopCount((uint)s.Programmes);
                    for (var k = 0; k < shot.RunningByKind.Length; k++)
                        if ((s.Programmes & (1 << k)) != 0) shot.RunningByKind[k]++;
                }
                if (s.Tier < 1) continue;
                present++;
                presence.Add(s.Actor);
            }
            if (present > 0) withPresence++;
            if (present > 1) multi++;
            largest.Add(ForeignSway.Largest(n).Stake);
        }
        var total = points.Values.Sum();
        var topTwo = points.Values.OrderByDescending(v => v).Take(2).Sum();
        shot.WithStake = countries.Count == 0 ? 0 : withStake / (float)countries.Count;
        shot.WithPresence = countries.Count == 0 ? 0 : withPresence / (float)countries.Count;
        shot.MultiPresence = countries.Count == 0 ? 0 : multi / (float)countries.Count;
        shot.TopTwoShare = total <= 0 ? 0 : topTwo / total;
        shot.PowersWithPresence = presence.Count;
        shot.WithoutWeight = countries.Count == 0 ? 0 : withoutWeight / (float)countries.Count;
        shot.PowersWithSphere = spheres.Count;
        var sphereCount = spheres.Values.Sum();
        shot.TopSphereShare = sphereCount == 0 ? 0f : spheres.Values.Max() / (float)sphereCount;
        // The computer's countries below the median GDP, and how many of them run a programme somewhere.
        var computer = countries.Where(n => !c.IsHumanControlled(n)).ToList();
        var medianGdp = computer.Count == 0 ? 0f : computer.Select(n => n.Gdp).OrderBy(g => g).ElementAt(computer.Count / 2);
        var small = computer.Where(n => n.Gdp < medianGdp).ToList();
        shot.SmallRunning = small.Count == 0 ? 0f : small.Count(n => runners.ContainsKey(n.Id)) / (float)small.Count;
        var places = countries.Sum(n => ForeignSway.Places(n));
        var used = runners.Values.Sum();
        var perRunner = runners.Values.Select(v => (float)v).ToList();
        var sphereLeaders = spheres.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Take(5)
            .Select(p => $"{c.NationById(p.Key)?.Tag ?? "?"} {p.Value}");
        var census = ForeignSway.SourceCensus(c, out var counted);
        for (var i = 0; i < census.Length; i++) shot.SourceShare[i] = counted == 0 ? 0 : census[i] / (float)counted;
        var holders = Holders(c);
        var changed = holders.Count(h => start.TryGetValue(h.Key, out var was) && was != h.Value);
        var sinceLast = holders.Count(h => previous.TryGetValue(h.Key, out var was) && was != h.Value);
        shot.HolderChangedSinceStart = start.Count == 0 ? 0 : changed / (float)start.Count;
        shot.HolderChanged = sinceLast;
        var byHolder = holders.GroupBy(h => h.Value).Select(g => (Actor: g.Key, Count: g.Count())).OrderByDescending(g => g.Count).ToList();
        shot.TopHolderShare = holders.Count == 0 || byHolder.Count == 0 ? 0f : byHolder[0].Count / (float)holders.Count;
        shot.Entered = stakes.Count(p => !previousStakes.Contains(p));
        shot.Left = previousStakes.Count(p => !stakes.Contains(p));
        var terms = c.Relations.Values.Where(r => r.SwayOpinion != 0f).Select(r => r.SwayOpinion).ToList();
        var leaders = points.OrderByDescending(p => p.Value).Take(5)
            .Select(p => $"{c.NationById(p.Key)?.Tag ?? "?"} {(total <= 0 ? 0 : p.Value / total):P1}");

        Console.WriteLine($"SWAY day +{day}: {countries.Count} countries; with a stake {Pc(shot.WithStake)}, with presence {Pc(shot.WithPresence)}, " +
                          $"with two powers present {Pc(shot.MultiPresence)}; powers present somewhere {shot.PowersWithPresence}; " +
                          $"tiers 0/1/2/3 {shot.Tiers[0]}/{shot.Tiers[1]}/{shot.Tiers[2]}/{shot.Tiers[3]}");
        Console.WriteLine($"SWAY_SPREAD day +{day}: stakes per country {Bands(perCountry, digits: 0)}; largest stake {Bands(largest, digits: 1)}; " +
                          $"passive {Bands(passive, digits: 1)}; weekly change {Bands(weekly, digits: 2, signed: true)}");
        Console.WriteLine($"SWAY_POWERS day +{day}: two largest hold {Pc(shot.TopTwoShare)} of {total:0} points; first five {string.Join(", ", leaders)}; " +
                          $"largest stake held most often by {(byHolder.Count == 0 ? "-" : c.NationById(byHolder[0].Actor)?.Tag)} in {Pc(shot.TopHolderShare)} of {holders.Count} countries");
        Console.WriteLine($"SWAY_SOURCES day +{day} ({counted} stakes): " +
                          string.Join(" ", SourceNames.Select((n, i) => $"{n} {Pc(shot.SourceShare[i])}")));
        Console.WriteLine($"SWAY_TURNOVER day +{day}: largest holder changed since the last snapshot in {sinceLast}, since the start in {changed} of {start.Count}; " +
                          $"stakes entered {shot.Entered}, left {shot.Left}");
        Console.WriteLine($"SWAY_OPINION day +{day}: {terms.Count} pairs with a term, {Bands(terms, digits: 2)}");
        Console.WriteLine($"SWAY_PROGRAMMES day +{day}: {used} running ({string.Join(" ", ForeignSwayCatalog.Programmes.Select(k => $"{k.Id} {shot.RunningByKind[k.Index]}"))}) " +
                          $"of {places} places; {runners.Count} powers run one, per power {Bands(perRunner, digits: 0)}; " +
                          $"computer countries below the median GDP running one {Pc(shot.SmallRunning)} of {small.Count}");
        Console.WriteLine($"SWAY_SPHERES day +{day}: {sphereCount} spheres held by {shot.PowersWithSphere} powers ({string.Join(", ", sphereLeaders)}); " +
                          $"largest holder's share {Pc(shot.TopSphereShare)}; countries without anyone's weight {Pc(shot.WithoutWeight)}");
        return shot;
    }

    /// <summary>Each sphere's holder this week, added to the holders that country's sphere has had.</summary>
    private static void NoteSpheres(Campaign c, Dictionary<int, HashSet<int>> holders)
    {
        foreach (var n in c.Nations)
            if (ForeignSway.IsCountry(c, n) && ForeignSway.Largest(n) is { Tier: 3 } sphere)
            {
                if (!holders.TryGetValue(n.Id, out var set)) holders[n.Id] = set = new HashSet<int>();
                set.Add(sphere.Actor);
            }
    }

    /// <summary>For each country with a stake, the power holding its largest.</summary>
    private static Dictionary<int, int> Holders(Campaign c)
    {
        var holders = new Dictionary<int, int>();
        foreach (var n in c.Nations)
            if (ForeignSway.IsCountry(c, n) && ForeignSway.Largest(n) is { } top) holders[n.Id] = top.Actor;
        return holders;
    }

    private static HashSet<long> Pairs(Campaign c)
    {
        var set = new HashSet<long>();
        foreach (var n in c.Nations)
            if (n?.SwayStakes is { } list)
                foreach (var s in list) set.Add(((long)n.Id << 32) | (uint)s.Actor);
        return set;
    }

    private static string Pc(float share) => (share * 100f).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    private static float Median(IEnumerable<float> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted.Length == 0 ? 0f : sorted[sorted.Length / 2];
    }

    private static string Bands(IReadOnlyCollection<float> values, bool signed = false, int digits = 3)
    {
        if (values.Count == 0) return "(none)";
        var sorted = values.OrderBy(v => v).ToArray();
        float At(double q) => sorted[(int)Math.Round(q * (sorted.Length - 1))];
        var shape = digits == 0 ? "0" : "0." + new string('0', digits);
        string F(float v) => v.ToString(signed ? $"+{shape};-{shape};{shape}" : shape, CultureInfo.InvariantCulture);
        return $"min {F(sorted[0])} p10 {F(At(.1))} p50 {F(At(.5))} p90 {F(At(.9))} max {F(sorted[^1])}";
    }
}
