using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>
/// <c>SimBench &lt;days&gt; &lt;seed&gt; [--scenario &lt;id&gt;] --era-audit [--era-audit-out &lt;prefix&gt;] [--era-audit-save-every &lt;years&gt;] [--era-audit-watch ESH,ENG]</c>:
/// emits exact <see cref="EraTrace"/> rows (100% compatible with <c>Tools/EraLab/plan.py</c>) alongside
/// read-only GDP/value-added decomposition, <see cref="LateModernEra"/> continuous gate signals &amp;
/// first-met dates, per-country birth/disappearance cause ledgers, and GZip save section breakdowns.
/// Leaves <see cref="CampaignFingerprint"/> bit-identical to <c>--era-trace</c>.
/// </summary>
internal static class EraAuditReport
{
    private static readonly (string Key, Func<EraAudit.GateSignalsRow, bool> Predicate, string Threshold)[] TrackedSignals =
    {
        ("glob:digital_education", r => r.DigitalEduGdpShare >= 0.20, ">=0.20 GDP"),
        ("glob:trade_15pct", r => r.LandedCountries >= 2 && r.ActiveTradePacts >= (int)Math.Ceiling(r.LandedCountries * 0.15), ">=ceil(0.15*countries) pacts"),
        ("glob:literacy_80pct", r => r.WeightedLiteracy >= 0.80, ">=0.80 pop-weighted"),
        ("multi:digital_government", r => r.DigitalGovGdpShare >= 0.35, ">=0.35 GDP"),
        ("multi:trade_30pct", r => r.LandedCountries >= 2 && r.ActiveTradePacts >= (int)Math.Ceiling(r.LandedCountries * 0.30), ">=ceil(0.30*countries) pacts"),
        ("multi:four_poles_4pct", r => r.Poles4PctCount >= 4, ">=4 indep poles >=4% GDP")
    };

    [SimBenchReport("--era-audit", SimBenchPhase.PostOpening, Order = 98990,
        Description = "ERA_TRACE, GDP, era signals, country ledger and saves. --era-audit-out <prefix> includes crisis episodes and yearly population in crisis. Add --era-audit-wars for daily ownership changes, settlements and survival. Optional --era-audit-watch ESH,ENG for weekly accounts and --check-economy for economic checks.")]
    public static int Run(SimBenchContext ctx)
    {
        var campaign = ctx.Campaign;
        var checkEconomy = ctx.Has("--check-economy");
        var failures = 0;
        if (checkEconomy)
        {
            failures += BenchChecks.Check("opening output reproduces scenario GDP", BenchChecks.CalibrationHolds(campaign));
            failures += BenchChecks.Check("every nation has an output calibration", BenchChecks.NationsCalibrated(campaign));
        }
        var world = ScenarioWorld.Locate(campaign.ScenarioId);
        var manifest = world?.Manifest;
        var scenarioName = string.IsNullOrEmpty(campaign.ScenarioId) ? ScenarioHistory.BaseScenarioId : campaign.ScenarioId;
        var outPrefix = ctx.Arg("--era-audit-out");
        var periods = string.IsNullOrWhiteSpace(outPrefix) ? null : new EraAudit.CountryPeriods(campaign);
        var auditWars = ctx.Has("--era-audit-wars");
        if (auditWars && (periods is null || campaign.ProvinceMap is null))
        {
            Console.Error.WriteLine("--era-audit-wars requires a province map and --era-audit-out <prefix>.");
            return 1;
        }
        if (ctx.Has("--era-ledger") && periods == null)
        {
            Console.Error.WriteLine("--era-ledger needs --era-audit-out <prefix>.");
            return 2;
        }
        using var ledger = ctx.Has("--era-ledger") ? new EraCountryLedger(outPrefix, campaign) : null;
        var wars = auditWars ? new EraWarAudit(campaign) : null;
        var crises = periods is null ? null : new EraCrisisAudit(campaign);
        var watch = new HashSet<string>((ctx.Arg("--era-audit-watch") ?? "").Split(',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
        void WatchOutput()
        {
            if (watch.Count == 0) return;
            foreach (var n in campaign.Nations)
            {
                if (!watch.Contains(n.Tag)) continue;
                var war = campaign.Wars.Exists(w => !w.Ended && w.Involves(n.Id));
                var regions = campaign.StatesOf(n);
                int held = 0, administered = 0;
                foreach (var state in regions)
                {
                    if (state.HeldById >= 0 && state.HeldById != n.Id) held++;
                    if (HeldRegions.Administered(campaign, state)) administered++;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"ERA_WATCH day={campaign.ElapsedDays} tag={n.Tag} id={n.Id} war={war} regions={regions.Length} held={held} pop={n.Population} gdp={n.Gdp:R} output_scale={n.OutputScale:R} weekly_va={n.WeeklyCommodityValueAdded + n.WeeklyServicesValueAdded:R} administered={administered} goods={n.WeeklyCommodityValueAdded:R} services={n.WeeklyServicesValueAdded:R} stability={n.Stability:R} target={StabilityCore.Preview(campaign,n):R} governance={n.StabilityGovernance:R} inflation={n.Inflation:R} tax={n.TaxRate:R} debt={n.DebtCondition} arrears={n.PaymentArrears:R} treasury={n.Treasury:R} standard={n.StandardOfLiving:R} strain={n.ImperialOverstretch:R} liberty={n.LibertyDesire:R}"));
            }
        }
        var saveEveryYears = ParsePositiveInt(ctx.Arg("--era-audit-save-every"), 1);

        Console.WriteLine($"ERA_TRACE_BEGIN scenario={scenarioName} seed={ctx.Seed} days={ctx.Days} start={campaign.Date} " +
                          $"era_set={Or(manifest?.EraSet)} start_era={Or(manifest?.Era)} mapped={(ctx.Mapped ? "yes" : "no")}");
        Console.WriteLine(EraTrace.Header());

        var traceRows = new List<Dictionary<string, string>>();
        var econRows = new List<EraAudit.EconomyRow>();
        var gateRows = new List<EraAudit.GateSignalsRow>();
        var countrySummaries = new List<EraAudit.CountryWindowSummary>();
        var countryEvents = new List<EraAudit.CountryEvent>();
        var saveSectionRows = new List<(string Label, int Day, int Year, int CompressedBytes, int RawBytes, EraAudit.SaveSectionSize Section)>();
        var firstMet = new Dictionary<string, (int Day, string Date, double Value)>(StringComparer.Ordinal);

        var traceWindow = EraTrace.Begin(campaign);
        var auditWindow = EraAudit.Begin(campaign);

        var day0Snap = CaptureSnapshot(campaign);
        var day0Trace = EraTrace.Measure(campaign, traceWindow, saveBytes: day0Snap.Length > 0 ? day0Snap.Length : -1);
        var day0Econ = EraAudit.MeasureEconomy(campaign);
        var day0Gates = EraAudit.MeasureGateSignals(campaign);
        var (day0Country, _) = EraAudit.ClassifyCountryChanges(campaign, null);

        traceRows.Add(day0Trace);
        econRows.Add(day0Econ);
        gateRows.Add(day0Gates);
        countrySummaries.Add(day0Country);
        RecordSignalFirstMet(day0Gates, campaign.Date, firstMet);
        RecordSaveBreakdown("day0", campaign.ElapsedDays, campaign.Date.Year, day0Snap, saveSectionRows);
        WatchOutput();

        Console.WriteLine(EraTrace.Format(day0Trace));
        Console.WriteLine(FormatEcon(day0Econ));
        Console.WriteLine(FormatGates(day0Gates));
        Console.WriteLine(FormatCountrySummary(day0Country));
        Console.Out.Flush();

        campaign.IsPaused = false;
        var firstDay = campaign.ElapsedDays;
        var rows = 1;
        double milliseconds = 0;
        long allocated = 0;
        var daysInWindow = 0;
        var yearIndex = 0;
        var clock = new Stopwatch();
        var year = campaign.Date.Year;

        for (var day = 1; day <= ctx.Days; day++)
        {
            var before = GC.GetTotalAllocatedBytes(false);
            clock.Restart();
            campaign.TickDay();
            clock.Stop();
            milliseconds += clock.Elapsed.TotalMilliseconds;
            allocated += GC.GetTotalAllocatedBytes(false) - before;
            daysInWindow++;

            if (!string.IsNullOrEmpty(campaign.SimulationFault) || campaign.ElapsedDays != firstDay + day)
            {
                Console.WriteLine($"ERA_TRACE_FAIL day {day}: the world stands at day {campaign.ElapsedDays - firstDay}; {campaign.SimulationFault}");
                Console.Out.Flush();
                return 1;
            }
            var firstEntry = auditWindow.ChronicleEntries.Count;
            EraAudit.ObserveDay(campaign, auditWindow);
            periods?.Observe(campaign, auditWindow, firstEntry);
            crises?.Observe(campaign);
            wars?.Observe(campaign, auditWindow, firstEntry);
            ledger?.Observe(campaign, day % 28 == 0 || day % 365 == 0 || day == ctx.Days,
                auditWindow.ChronicleEntries, firstEntry);

            if (day % 7 == 0 && firstMet.Count < TrackedSignals.Length)
                RecordSignalFirstMet(EraAudit.MeasureGateSignals(campaign), campaign.Date, firstMet);
            if (day % 7 == 0 || day == ctx.Days) WatchOutput();

            var isFinalDay = day == ctx.Days;
            if (campaign.Date.Year == year && !isFinalDay) continue;

            year = campaign.Date.Year;
            yearIndex++;
            crises?.Capture(campaign);
            if (checkEconomy)
            {
                failures += BenchChecks.Check($"day {campaign.ElapsedDays} GDP is finite and nonnegative", BenchChecks.GdpSane(campaign));
                failures += BenchChecks.Check($"day {campaign.ElapsedDays} economy produced output", BenchChecks.EconomyMoved(campaign));
            }
            byte[] snap = Array.Empty<byte>();
            long saveBytes = -1;
            if (isFinalDay || yearIndex % saveEveryYears == 0)
            {
                snap = CaptureSnapshot(campaign);
                saveBytes = snap.Length > 0 ? snap.Length : -1;
            }

            var traceRow = EraTrace.Measure(campaign, traceWindow, milliseconds / daysInWindow, allocated / 1024.0 / daysInWindow, saveBytes);
            var econRow = EraAudit.MeasureEconomy(campaign);
            var gateRow = EraAudit.MeasureGateSignals(campaign);
            var (countrySummary, windowEvents) = EraAudit.ClassifyCountryChanges(campaign, auditWindow);
            if (periods is not null && periods.ActiveCount != countrySummary.LandedCountries)
                throw new InvalidDataException($"Country count differs at day {campaign.ElapsedDays}");

            traceRows.Add(traceRow);
            econRows.Add(econRow);
            gateRows.Add(gateRow);
            countrySummaries.Add(countrySummary);
            countryEvents.AddRange(windowEvents);
            RecordSignalFirstMet(gateRow, campaign.Date, firstMet);

            if (isFinalDay && snap.Length > 0)
                RecordSaveBreakdown("final", campaign.ElapsedDays, campaign.Date.Year, snap, saveSectionRows);

            Console.WriteLine(EraTrace.Format(traceRow));
            Console.WriteLine(FormatEcon(econRow));
            Console.WriteLine(FormatGates(gateRow));
            Console.WriteLine(FormatCountrySummary(countrySummary));
            Console.Out.Flush();

            rows++;
            traceWindow = EraTrace.Begin(campaign);
            auditWindow = EraAudit.Begin(campaign, auditWindow);
            milliseconds = 0;
            allocated = 0;
            daysInWindow = 0;
        }

        foreach (var (key, _, threshold) in TrackedSignals)
        {
            if (firstMet.TryGetValue(key, out var hit))
                Console.WriteLine($"ERA_SIGNAL_FIRST_MET signal={key} day={hit.Day} date={hit.Date} value={EraAudit.F(hit.Value, 4)} threshold=\"{threshold}\"");
            else
                Console.WriteLine($"ERA_SIGNAL_FIRST_MET signal={key} day=- date=- value=- threshold=\"{threshold}\"");
        }

        var fp = CampaignFingerprint.Of(campaign);
        Console.WriteLine($"ERA_TRACE_END rows={rows} fingerprint={fp}");
        Console.Out.Flush();

        if (periods is not null)
        {
            WriteCsvBundle(outPrefix, scenarioName, ctx.Seed, traceRows, econRows, gateRows, countrySummaries, countryEvents, saveSectionRows, firstMet, fp);
            WriteCountryPeriods(outPrefix, periods, campaign.ElapsedDays);
            crises.Write(outPrefix, ctx.Seed);
            wars?.Write(outPrefix, campaign, periods);
        }

        return failures == 0 ? 0 : 1;
    }

    private static void WriteCountryPeriods(string prefix, EraAudit.CountryPeriods periods, int lastDay)
    {
        using var file = new StreamWriter(prefix + "_country_periods.csv", false, new UTF8Encoding(false));
        file.WriteLine("nation_id,tag,period,start_day,end_day,observed_days,start_kind,source_id,end_kind,partner_id");
        foreach (var row in periods.Rows)
        {
            var days = (row.EndDay ?? lastDay) - row.StartDay;
            file.WriteLine(FormattableString.Invariant(
                $"{row.NationId},{EraAudit.CsvEscape(row.Tag)},{row.Number},{row.StartDay},{row.EndDay},{days},{row.StartKind},{row.SourceId},{row.EndKind},{row.PartnerId}"));
        }
    }

    private static void RecordSignalFirstMet(
        EraAudit.GateSignalsRow g,
        GameDate date,
        Dictionary<string, (int Day, string Date, double Value)> firstMet)
    {
        for (var i = 0; i < TrackedSignals.Length; i++)
        {
            var (key, pred, _) = TrackedSignals[i];
            if (firstMet.ContainsKey(key)) continue;
            if (!pred(g)) continue;
            var val = key switch
            {
                "glob:digital_education" => g.DigitalEduGdpShare,
                "glob:trade_15pct" => g.TradePactsPerCountry,
                "glob:literacy_80pct" => g.WeightedLiteracy,
                "multi:digital_government" => g.DigitalGovGdpShare,
                "multi:trade_30pct" => g.TradePactsPerCountry,
                "multi:four_poles_4pct" => g.Poles4PctCount,
                _ => 0.0
            };
            firstMet[key] = (g.Day, date.ToString(), val);
        }
    }

    private static void RecordSaveBreakdown(
        string label,
        int day,
        int year,
        byte[] snap,
        List<(string Label, int Day, int Year, int CompressedBytes, int RawBytes, EraAudit.SaveSectionSize Section)> rows)
    {
        if (snap is null || snap.Length == 0) return;
        var breakdown = EraAudit.InspectSaveBreakdown(snap);
        Console.WriteLine($"ERA_SAVE_BREAKDOWN label={label} day={day} year={year} compressed_kb={breakdown.CompressedBytes / 1024} raw_kb={breakdown.RawJsonBytes / 1024} top_sections={Math.Min(12, breakdown.Sections.Count)}");
        for (var i = 0; i < breakdown.Sections.Count; i++)
        {
            var s = breakdown.Sections[i];
            rows.Add((label, day, year, breakdown.CompressedBytes, breakdown.RawJsonBytes, s));
            if (i < 12)
            {
                var pct = breakdown.RawJsonBytes > 0 ? 100.0 * s.RawUtf8Bytes / breakdown.RawJsonBytes : 0.0;
                Console.WriteLine($"  SAVE_SECTION label={label} prop={s.PropertyName} raw_kb={s.RawUtf8Bytes / 1024} pct={EraAudit.F(pct, 2)} count={s.ElementCount}");
            }
        }
    }

    private static string FormatEcon(EraAudit.EconomyRow e) =>
        $"ERA_ECON year={e.Year} day={e.Day} gdp_bn={EraAudit.F(e.WorldGdpBn, 1)} gdp_head={EraAudit.F(e.GdpPerHead, 0)} " +
        $"gross_bn={EraAudit.F(e.GrossOutputAnnBn, 1)} comm_va_bn={EraAudit.F(e.CommodityVaAnnBn, 1)} serv_va_bn={EraAudit.F(e.ServicesVaAnnBn, 1)} " +
        $"burn_bn={EraAudit.F(e.IntermediateBurnAnnBn, 1)} upkeep_bn={EraAudit.F(e.BuildingUpkeepAnnBn, 1)} target_bn={EraAudit.F(e.EmergentTargetBn, 1)} " +
        $"scale_gdpw={EraAudit.F(e.OutputScaleGdpW, 4)} prod_gdpw={EraAudit.F(e.ProductivityGdpW, 4)} emp_popw={EraAudit.F(e.EmployedSharePopW, 4)} " +
        $"short_gdpw={EraAudit.F(e.ShortageIdxGdpW, 4)} stab_popw={EraAudit.F(e.StabilityPopW, 4)} drift_gdpw={EraAudit.F(e.SecularDriftGdpW, 5)} " +
        $"cond_ex_bgt={EraAudit.F(e.CondTotalExBudget, 5)} low_prod={e.LowProdCountries} bld={e.TotalBuildings} tech_p50={e.TechP50} " +
        $"top_scale={e.TopScaleTag}:{EraAudit.F(e.TopScaleVal, 3)}({EraAudit.F(e.TopScaleGdpBn, 1)}B)";

    private static string FormatGates(EraAudit.GateSignalsRow g) =>
        $"ERA_GATES year={g.Year} day={g.Day} era={g.EraId} next={g.NextEraId} met={g.SignalsMetCount} mask={g.SignalsMetMask} " +
        $"edu_gdp={EraAudit.F(g.DigitalEduGdpShare, 4)} gov_gdp={EraAudit.F(g.DigitalGovGdpShare, 4)} " +
        $"pacts={g.ActiveTradePacts} pacts_per_c={EraAudit.F(g.TradePactsPerCountry, 3)} trade_part={EraAudit.F(g.TradeParticipatingCountriesShare, 3)} " +
        $"lit={EraAudit.F(g.WeightedLiteracy, 4)} poles4={g.Poles4PctCount} norms_active={(g.EraNormsActive ? 1 : 0)}";

    private static string FormatCountrySummary(EraAudit.CountryWindowSummary c) =>
        $"ERA_COUNTRIES year={c.Year} day={c.Day} landed={c.LandedCountries} indep={c.IndependentCountries} subj={c.SubjectCountries} " +
        $"mov_landless={c.LandlessMovements} born={c.BornTotal}(sec={c.BornMovementSecession},peace={c.BornPeacefulIndependence},reb={c.BornCivilWarRebel},rel={c.BornCountryReleased},rest={c.BornRestoration},oth={c.BornOther}) " +
        $"lost={c.LostTotal}(war={c.LostWarAnnexation},union={c.LostPeacefulUnion},reint={c.LostCivilWarReintegration},sec={c.LostSecessionReplacement},ext={c.LostDemographicExtinction},oth={c.LostOther})";

    private static void WriteCsvBundle(
        string outPrefix,
        string scenarioName,
        int seed,
        List<Dictionary<string, string>> traceRows,
        List<EraAudit.EconomyRow> econRows,
        List<EraAudit.GateSignalsRow> gateRows,
        List<EraAudit.CountryWindowSummary> countrySummaries,
        List<EraAudit.CountryEvent> countryEvents,
        List<(string Label, int Day, int Year, int CompressedBytes, int RawBytes, EraAudit.SaveSectionSize Section)> saveSectionRows,
        Dictionary<string, (int Day, string Date, double Value)> firstMet,
        ulong fingerprint)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outPrefix));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        // 1. Standard EraTrace CSV
        var sb = new StringBuilder();
        sb.Append("series");
        foreach (var (name, _) in EraTrace.Columns) sb.Append(',').Append(name);
        sb.Append('\n');
        foreach (var row in traceRows)
        {
            sb.Append(EraAudit.CsvEscape(scenarioName));
            foreach (var (name, _) in EraTrace.Columns)
                sb.Append(',').Append(EraAudit.CsvEscape(row.TryGetValue(name, out var v) ? v : "-"));
            sb.Append('\n');
        }
        File.WriteAllText(outPrefix + "_trace.csv", sb.ToString(), new UTF8Encoding(false));

        // 2. Economy decomposition CSV
        sb.Clear();
        sb.Append("seed,year,day,countries,population_bn,world_gdp_bn,gdp_per_head,gross_ann_bn,comm_va_ann_bn,serv_va_ann_bn,burn_ann_bn,upkeep_ann_bn,emergent_target_bn,output_scale_gdpw,output_scale_popw,productivity_gdpw,productivity_popw,employed_share_popw,shortage_idx_gdpw,stability_popw,inflation_gdpw,secular_drift_gdpw,secular_frontier,era_prod_scale,war_output_factor_popw,cond_const,cond_stability,cond_war,cond_shortage,cond_market,cond_politics,cond_cycle,cond_total_ex_budget,low_prod_countries,troubles_countries,total_buildings,avg_market_price,avg_market_sat,tech_p10,tech_p50,tech_p90\n");
        foreach (var e in econRows)
        {
            sb.Append(seed).Append(',').Append(e.Year).Append(',').Append(e.Day).Append(',').Append(e.Countries).Append(',')
              .Append(EraAudit.F(e.PopulationBn, 4)).Append(',').Append(EraAudit.F(e.WorldGdpBn, 2)).Append(',').Append(EraAudit.F(e.GdpPerHead, 1)).Append(',')
              .Append(EraAudit.F(e.GrossOutputAnnBn, 2)).Append(',').Append(EraAudit.F(e.CommodityVaAnnBn, 2)).Append(',').Append(EraAudit.F(e.ServicesVaAnnBn, 2)).Append(',')
              .Append(EraAudit.F(e.IntermediateBurnAnnBn, 2)).Append(',').Append(EraAudit.F(e.BuildingUpkeepAnnBn, 2)).Append(',').Append(EraAudit.F(e.EmergentTargetBn, 2)).Append(',')
              .Append(EraAudit.F(e.OutputScaleGdpW, 5)).Append(',').Append(EraAudit.F(e.OutputScalePopW, 5)).Append(',')
              .Append(EraAudit.F(e.ProductivityGdpW, 5)).Append(',').Append(EraAudit.F(e.ProductivityPopW, 5)).Append(',')
              .Append(EraAudit.F(e.EmployedSharePopW, 5)).Append(',').Append(EraAudit.F(e.ShortageIdxGdpW, 5)).Append(',')
              .Append(EraAudit.F(e.StabilityPopW, 5)).Append(',').Append(EraAudit.F(e.InflationGdpW, 5)).Append(',')
              .Append(EraAudit.F(e.SecularDriftGdpW, 6)).Append(',').Append(EraAudit.F(e.SecularFrontierPerHead, 1)).Append(',')
              .Append(EraAudit.F(e.EraProductivityScale, 4)).Append(',').Append(EraAudit.F(e.WarOutputFactorPopW, 5)).Append(',')
              .Append(EraAudit.F(e.CondConst, 5)).Append(',').Append(EraAudit.F(e.CondStability, 5)).Append(',').Append(EraAudit.F(e.CondWar, 5)).Append(',')
              .Append(EraAudit.F(e.CondShortage, 5)).Append(',').Append(EraAudit.F(e.CondMarket, 5)).Append(',').Append(EraAudit.F(e.CondPolitics, 5)).Append(',')
              .Append(EraAudit.F(e.CondCycle, 5)).Append(',').Append(EraAudit.F(e.CondTotalExBudget, 5)).Append(',')
              .Append(e.LowProdCountries).Append(',').Append(e.TroublesCountries).Append(',').Append(e.TotalBuildings).Append(',')
              .Append(EraAudit.F(e.AvgMarketPrice, 4)).Append(',').Append(EraAudit.F(e.AvgMarketSatisfaction, 4)).Append(',')
              .Append(e.TechP10).Append(',').Append(e.TechP50).Append(',').Append(e.TechP90).Append('\n');
        }
        File.WriteAllText(outPrefix + "_econ.csv", sb.ToString(), new UTF8Encoding(false));

        // 3. Gate signals CSV
        sb.Clear();
        sb.Append("seed,year,day,era,next_era,signals_met,signals_mask,forced_count,forced_mask,transition,global_factor,partner_factor,digital_edu_gdp_share,digital_gov_gdp_share,active_trade_pacts,landed_countries,pacts_per_country,trade_participating_share,weighted_literacy,poles_4pct_count,era_norms_active,era_norms_anchor_year\n");
        foreach (var g in gateRows)
        {
            sb.Append(seed).Append(',').Append(g.Year).Append(',').Append(g.Day).Append(',')
              .Append(EraAudit.CsvEscape(g.EraId)).Append(',').Append(EraAudit.CsvEscape(g.NextEraId)).Append(',')
              .Append(g.SignalsMetCount).Append(',').Append(g.SignalsMetMask).Append(',').Append(g.ForcedCount).Append(',').Append(g.ForcedMask).Append(',')
              .Append(EraAudit.F(g.Transition, 4)).Append(',').Append(EraAudit.F(g.GlobalFactor, 4)).Append(',').Append(EraAudit.F(g.PartnerFactor, 4)).Append(',')
              .Append(EraAudit.F(g.DigitalEduGdpShare, 5)).Append(',').Append(EraAudit.F(g.DigitalGovGdpShare, 5)).Append(',')
              .Append(g.ActiveTradePacts).Append(',').Append(g.LandedCountries).Append(',').Append(EraAudit.F(g.TradePactsPerCountry, 4)).Append(',')
              .Append(EraAudit.F(g.TradeParticipatingCountriesShare, 4)).Append(',').Append(EraAudit.F(g.WeightedLiteracy, 5)).Append(',')
              .Append(g.Poles4PctCount).Append(',').Append(g.EraNormsActive ? 1 : 0).Append(',').Append(EraAudit.F(g.EraNormsAnchorYear, 1)).Append('\n');
        }
        File.WriteAllText(outPrefix + "_gates.csv", sb.ToString(), new UTF8Encoding(false));

        // 4. Countries yearly summary CSV
        sb.Clear();
        sb.Append("seed,year,day,landed,independent,subjects,landless_movements,total_nations,fallen,born_total,born_secession,born_peaceful_ind,born_civil_rebel,born_released,born_restoration,born_other,lost_total,lost_war_annex,lost_peaceful_union,lost_civil_reint,lost_secession_repl,lost_extinction,lost_other\n");
        foreach (var c in countrySummaries)
        {
            sb.Append(seed).Append(',').Append(c.Year).Append(',').Append(c.Day).Append(',')
              .Append(c.LandedCountries).Append(',').Append(c.IndependentCountries).Append(',').Append(c.SubjectCountries).Append(',')
              .Append(c.LandlessMovements).Append(',').Append(c.TotalNations).Append(',').Append(c.FallenCount).Append(',')
              .Append(c.BornTotal).Append(',').Append(c.BornMovementSecession).Append(',').Append(c.BornPeacefulIndependence).Append(',')
              .Append(c.BornCivilWarRebel).Append(',').Append(c.BornCountryReleased).Append(',').Append(c.BornRestoration).Append(',').Append(c.BornOther).Append(',')
              .Append(c.LostTotal).Append(',').Append(c.LostWarAnnexation).Append(',').Append(c.LostPeacefulUnion).Append(',')
              .Append(c.LostCivilWarReintegration).Append(',').Append(c.LostSecessionReplacement).Append(',').Append(c.LostDemographicExtinction).Append(',').Append(c.LostOther).Append('\n');
        }
        File.WriteAllText(outPrefix + "_countries_yearly.csv", sb.ToString(), new UTF8Encoding(false));

        // 5. Country lifecycle event ledger CSV
        sb.Clear();
        sb.Append("seed,year,day,direction,cause,nation_id,tag,name,related_tag,population,gdp_bn,chronicle_kinds\n");
        foreach (var ev in countryEvents)
        {
            sb.Append(seed).Append(',').Append(ev.Year).Append(',').Append(ev.Day).Append(',')
              .Append(EraAudit.CsvEscape(ev.Direction)).Append(',').Append(EraAudit.CsvEscape(ev.Cause)).Append(',')
              .Append(ev.NationId).Append(',').Append(EraAudit.CsvEscape(ev.Tag)).Append(',').Append(EraAudit.CsvEscape(ev.Name)).Append(',')
              .Append(EraAudit.CsvEscape(ev.RelatedTag)).Append(',').Append(ev.Population).Append(',').Append(EraAudit.F(ev.GdpBn, 2)).Append(',')
              .Append(EraAudit.CsvEscape(ev.ChronicleKinds)).Append('\n');
        }
        File.WriteAllText(outPrefix + "_country_events.csv", sb.ToString(), new UTF8Encoding(false));

        // 6. Save breakdown CSV
        sb.Clear();
        sb.Append("seed,label,day,year,compressed_bytes,raw_json_bytes,property,section_raw_bytes,pct_raw,element_count\n");
        foreach (var r in saveSectionRows)
        {
            var pct = r.RawBytes > 0 ? 100.0 * r.Section.RawUtf8Bytes / r.RawBytes : 0.0;
            sb.Append(seed).Append(',').Append(EraAudit.CsvEscape(r.Label)).Append(',').Append(r.Day).Append(',').Append(r.Year).Append(',')
              .Append(r.CompressedBytes).Append(',').Append(r.RawBytes).Append(',').Append(EraAudit.CsvEscape(r.Section.PropertyName)).Append(',')
              .Append(r.Section.RawUtf8Bytes).Append(',').Append(EraAudit.F(pct, 3)).Append(',').Append(r.Section.ElementCount).Append('\n');
        }
        File.WriteAllText(outPrefix + "_save_sections.csv", sb.ToString(), new UTF8Encoding(false));

        // 7. Signal first-met + final fingerprint metadata CSV
        sb.Clear();
        sb.Append("seed,scenario,fingerprint,signal,first_met_day,first_met_date,first_met_value,threshold\n");
        foreach (var (key, _, threshold) in TrackedSignals)
        {
            if (firstMet.TryGetValue(key, out var hit))
            {
                sb.Append(seed).Append(',').Append(EraAudit.CsvEscape(scenarioName)).Append(',').Append(fingerprint).Append(',')
                  .Append(EraAudit.CsvEscape(key)).Append(',').Append(hit.Day).Append(',').Append(EraAudit.CsvEscape(hit.Date)).Append(',')
                  .Append(EraAudit.F(hit.Value, 5)).Append(',').Append(EraAudit.CsvEscape(threshold)).Append('\n');
            }
            else
            {
                sb.Append(seed).Append(',').Append(EraAudit.CsvEscape(scenarioName)).Append(',').Append(fingerprint).Append(',')
                  .Append(EraAudit.CsvEscape(key)).Append(",,,").Append(',').Append(EraAudit.CsvEscape(threshold)).Append('\n');
            }
        }
        File.WriteAllText(outPrefix + "_signals_first_met.csv", sb.ToString(), new UTF8Encoding(false));
    }

    private static byte[] CaptureSnapshot(Campaign campaign)
    {
        try { return SaveSystem.ExportNetworkSnapshot(campaign, ""); }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Console.WriteLine("  era audit: the save could not be written: " + exception.Message);
            return Array.Empty<byte>();
        }
    }

    private static int ParsePositiveInt(string value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : fallback;

    private static string Or(string value) => string.IsNullOrWhiteSpace(value) ? "-" : value;
}
