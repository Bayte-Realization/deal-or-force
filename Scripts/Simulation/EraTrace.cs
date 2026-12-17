using System;
using System.Collections.Generic;
using System.Globalization;

namespace DealOrForce.Simulation;

/// <summary>
/// One line a year of how a world is evolving: the instrument of the relay runs of the eras
/// (docs/ERAS_AND_CHARACTERS_DESIGN_RU.md 10.3), printed by <c>SimBench &lt;days&gt; &lt;seed&gt; --scenario &lt;id&gt; --era-trace</c>.
///
/// Step E12 builds the scaffold: the columns are fixed now, in the order the relay compares them, and
/// what the world can already say is measured - people, income per head, literacy, the urban share,
/// countries (with land, and of them the independent ones), the share that holds elections, the share
/// of people under arms, wars open and started, annexations, the cost of a day, the garbage, the save
/// and the heap. A column the eras' core has not built yet (the era and its forced arrivals, the
/// stages, the norms, the generations of units, colonies, peace terms) prints "-" and names the step
/// that fills it, so a trace written today and one written after R2-R10 line up column by column.
///
/// Measuring only reads the world: a trace run and a run without one reach the same fingerprint.
/// </summary>
public static class EraTrace
{
    /// <summary>The columns of a row, in order, and the step of the eras design that fills one still printed as "-".</summary>
    public static readonly IReadOnlyList<(string Name, string Pending)> Columns = new (string, string)[]
    {
        ("year", ""), ("era", "R2"), ("stage_p10", "R4"), ("stage_p50", "R4"), ("stage_p90", "R4"), ("norms", "R5"),
        ("population_bn", ""), ("gdp_per_head", ""), ("literacy", ""), ("urban", ""),
        ("countries", ""), ("independent", ""), ("colonial_population", "R10"), ("elections", ""),
        ("mobilisation", ""), ("unit_generations", "R6"), ("wars_open", ""), ("wars_started", ""), ("annexations", ""),
        ("colonies", "R10"), ("peace_terms", "R4"), ("forced_eras", "R2"),
        ("day_ms", ""), ("alloc_kb_day", ""), ("save_kb", ""), ("heap_mb", "")
    };

    /// <summary>What a row is measured since: the day the window opened and the countries that held land then.</summary>
    public sealed class Window
    {
        public int Day;
        public readonly HashSet<int> Landed = new();
    }

    /// <summary>Open a window on the world as it stands.</summary>
    public static Window Begin(Campaign campaign)
    {
        var window = new Window { Day = campaign?.ElapsedDays ?? 0 };
        if (campaign is null) return window;
        foreach (var nation in campaign.Nations)
            if (campaign.HasOwnedLand(nation)) window.Landed.Add(nation.Id);
        return window;
    }

    /// <summary>
    /// One row: the world as it stands, and what happened since <paramref name="window"/> opened. The cost
    /// figures are the caller's to measure (a NaN or a negative number prints "-").
    /// </summary>
    public static Dictionary<string, string> Measure(Campaign campaign, Window window, double dayMs = double.NaN,
        double allocKbPerDay = double.NaN, long saveBytes = -1)
    {
        var row = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, _) in Columns) row[name] = "-";
        if (campaign is null) return row;
        row["year"] = campaign.Date.Year.ToString(CultureInfo.InvariantCulture);

        if (campaign.HistoricalEra is { } era)
        {
            row["era"] = era.Id;
            if (campaign.EraNorms.Active) row["norms"] = campaign.Date.Year.ToString(CultureInfo.InvariantCulture);
            row["forced_eras"] = era.ForcedCount.ToString(CultureInfo.InvariantCulture);
        }

        double people = 0, gdp = 0, literate = 0;
        var stageOutput = campaign.HistoricalEra is { Continuous: true } ? new double[LateModernEra.StageCount] : null;
        int countries = 0, independent = 0, electing = 0, annexed = 0;
        var elections = ElectoralPolitics.Enabled(campaign);
        foreach (var nation in campaign.Nations)
        {
            var landed = campaign.HasOwnedLand(nation);
            if (!landed)
            {
                if (window is not null && window.Landed.Contains(nation.Id)) annexed++;
                continue;
            }
            if (nation.Movement is not null) continue;
            countries++;
            if (!nation.IsSubject) independent++;
            if (elections && ElectoralPolitics.Eligible(nation)) electing++;
            people += nation.Population;
            if (stageOutput is not null && nation.Population > 0 && float.IsFinite(nation.Gdp) && nation.Gdp > 0)
                stageOutput[LateModernEra.NationalStage(nation)] += nation.Gdp;
            gdp += nation.Gdp;
            literate += nation.Literacy * (double)nation.Population;
        }
        if (stageOutput is not null) WriteStages(row, stageOutput);
        double townsfolk = 0, regionPeople = 0;
        foreach (var state in campaign.States)
        {
            if (state.NationMapIndex <= 0 || state.Population <= 0) continue;
            regionPeople += state.Population;
            townsfolk += state.Urbanization * (double)state.Population;
        }
        long underArms = 0;
        foreach (var army in campaign.Armies) underArms += Math.Max(0, army.Personnel);
        int open = 0, started = 0;
        foreach (var war in campaign.Wars)
        {
            if (!war.Ended) open++;
            if (window is not null && war.StartedDay > window.Day) started++;
        }

        row["population_bn"] = Fixed(people / 1e9, 3);
        row["gdp_per_head"] = people > 0 ? Fixed(gdp * 1e9 / people, 0) : "-";
        row["literacy"] = people > 0 ? Fixed(literate / people, 3) : "-";
        row["urban"] = regionPeople > 0 ? Fixed(townsfolk / regionPeople, 3) : "-";
        row["countries"] = countries.ToString(CultureInfo.InvariantCulture);
        row["independent"] = independent.ToString(CultureInfo.InvariantCulture);
        row["elections"] = countries > 0 ? Fixed(electing / (double)countries, 3) : "-";
        row["mobilisation"] = people > 0 ? Fixed(underArms / people, 4) : "-";
        row["wars_open"] = open.ToString(CultureInfo.InvariantCulture);
        row["wars_started"] = window is null ? "-" : started.ToString(CultureInfo.InvariantCulture);
        row["annexations"] = window is null ? "-" : annexed.ToString(CultureInfo.InvariantCulture);
        if (!double.IsNaN(dayMs) && dayMs >= 0) row["day_ms"] = Fixed(dayMs, 2);
        if (!double.IsNaN(allocKbPerDay) && allocKbPerDay >= 0) row["alloc_kb_day"] = Fixed(allocKbPerDay, 1);
        if (saveBytes >= 0) row["save_kb"] = (saveBytes / 1024).ToString(CultureInfo.InvariantCulture);
        row["heap_mb"] = Fixed(GC.GetTotalMemory(false) / (1024.0 * 1024.0), 1);
        return row;
    }

    /// <summary>A row as one line: <c>ERA_TRACE year=1987 era=- ... heap_mb=812.4</c>, the columns in their order.</summary>
    public static string Format(IReadOnlyDictionary<string, string> row)
    {
        var line = new System.Text.StringBuilder("ERA_TRACE");
        foreach (var (name, _) in Columns)
            line.Append(' ').Append(name).Append('=').Append(row.TryGetValue(name, out var value) ? value : "-");
        return line.ToString();
    }

    /// <summary>The header naming the columns and the steps that fill the ones still printed as "-".</summary>
    public static string Header()
    {
        var line = new System.Text.StringBuilder("ERA_TRACE_COLUMNS");
        foreach (var (name, pending) in Columns)
            line.Append(' ').Append(name).Append(pending.Length > 0 ? "(" + pending + ")" : "");
        return line.ToString();
    }

    // GDP-weighted percentiles. Empty economies do not have a median.
    private static void WriteStages(Dictionary<string, string> row, double[] output)
    {
        double total = 0;
        foreach (var value in output) total += value;
        if (total <= 0) return;
        string Percentile(double fraction)
        {
            double cumulative = 0;
            for (int i = 0; i < output.Length; i++)
            {
                cumulative += output[i];
                if (cumulative >= total * fraction) return LateModernEra.StageId(i);
            }
            return "-";
        }
        row["stage_p10"] = Percentile(.1);
        row["stage_p50"] = Percentile(.5);
        row["stage_p90"] = Percentile(.9);
    }

    private static string Fixed(double value, int digits) =>
        double.IsFinite(value) ? value.ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : "-";
}
