using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Paired campaigns. A free level isolates operation from construction cost and lead time.</summary>
internal static class SmallEconomyReport
{
    private const string OrderDay = "--order-day";
    private const string Sample = "PSE SRB LUX BHR MLT SGP BLZ QAT KWT LBN ARM SVN CYP URY ISL ALB EST BRN MNE MKD BTN";
    private const string Flag = "--small-economies";
    private readonly record struct Result(float Gdp, float Staffing, float Balance, float Debt, int Levels);

    [SimBenchReport(Flag, SimBenchPhase.PreCampaign, Order = 554,
        Description = "Paired 2024 neutral starts. Building id, installed or paid, optional country and --order-day (default 190).")]
    internal static int Run(SimBenchContext ctx)
    {
        var mode = ctx.Arg(Flag, 2);
        var start = ctx.Has(OrderDay) ? ctx.IntArg(OrderDay, -1) : 190;
        if (start < 1 || ctx.Days < start || mode is not ("installed" or "paid") ||
            !Enum.TryParse<BuildingKind>(ctx.Arg(Flag), true, out var kind) || !Enum.IsDefined(kind))
        {
            Console.Error.WriteLine("Example: 546 42 --small-economies CivilianIndustry paid PSE --order-day 190");
            return 2;
        }
        var seat = ctx.Arg(Flag, 3);
        seat = seat is null || seat.StartsWith("--", StringComparison.Ordinal) ? null : seat.ToUpperInvariant();
        string[] tags = seat is null ? Sample.Split(' ') : [seat];
        var control = StartWorld(ctx.Seed, seat, start);
        var stamp = CampaignFingerprint.Of(control);
        var baseline = Finish(control, tags, kind, ctx.Days);
        var trial = StartWorld(ctx.Seed, seat, start);
        if (CampaignFingerprint.Of(trial) != stamp) throw new InvalidOperationException("The paired starts differ.");
        var receipts = tags.ToDictionary(tag => tag, tag => Treat(trial, tag, kind, mode));
        var results = Finish(trial, tags, kind, ctx.Days, receipts.Values);
        Console.WriteLine($"SMALL_ECONOMIES seed={ctx.Seed} day={ctx.Days} start={start} building={kind} mode={mode} paired={stamp:X16}");
        Console.WriteLine("tag,order,gdp_control,gdp_trial,staff_control,staff_trial,weekly_control,weekly_trial,debt_control,debt_trial,levels_control,levels_trial,contract_bn,paid_bn,progress,finished_day");
        foreach (var tag in tags)
        {
            var a = baseline[tag];
            var b = results[tag];
            var r = receipts[tag];
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{tag},{r.Status},{a.Gdp:R},{b.Gdp:R},{a.Staffing:R},{b.Staffing:R},{a.Balance:R},{b.Balance:R},{a.Debt:R},{b.Debt:R},{a.Levels},{b.Levels},{r.Site?.Cost:R},{r.Site?.Paid:R},{r.Site?.Progress:R},{r.FinishedDay}"));
        }
        return 0;
    }

    private static Campaign StartWorld(int seed, string seat, int start)
    {
        var campaign = ScenarioLibrary.Create(ScenarioLibrary.Find("2024_neutral"), seed);
        if (!ScenarioWorldCheck.AttachMap(campaign, out var note)) throw new InvalidOperationException(note);
        var player = campaign.NationByTag(seat ?? "PSE") ?? throw new ArgumentException("Unknown tag: " + seat);
        campaign.ConfigureSinglePlayer(player.Id);
        campaign.Defines.HoursPerTick = 24;
        Advance(campaign, start - 1);
        return campaign;
    }

    private static void Advance(Campaign c, int end, IEnumerable<Receipt> receipts = null)
    {
        for (var day = c.ElapsedDays; day < end; day++)
        {
            c.IsPaused = false;
            c.TickDay();
            if (!string.IsNullOrEmpty(c.SimulationFault)) throw new InvalidOperationException(c.SimulationFault);
            if (receipts is not null)
                foreach (var receipt in receipts) receipt.Observe(c);
        }
        if (c.ElapsedDays != end) throw new InvalidOperationException("Campaign stopped before the checkpoint.");
    }

    // Track the actual contract. Another factory may finish first, or the AI may cancel this one.
    private sealed class Receipt(string status, ConstructionProject site = null)
    {
        public ConstructionProject Site { get; } = site;
        public int? FinishedDay { get; private set; }
        public string Status { get; private set; } = status;

        public void Observe(Campaign c)
        {
            if (Status != "queued" || c.Construction.Contains(Site)) return;
            Status = Site.Progress >= .999f ? "completed" : "cancelled";
            if (Status == "completed") FinishedDay = c.ElapsedDays;
        }
    }

    private static Receipt Treat(Campaign c, string tag, BuildingKind kind, string mode)
    {
        var n = c.NationByTag(tag);
        var site = c.StatesOf(n).ToArray().OrderByDescending(state => state.Population).FirstOrDefault();
        if (site is null || n.Population >= 10_000_000) return new("excluded");
        if (mode == "installed")
        {
            site.Buildings[kind] = site.Buildings.GetValueOrDefault(kind) + 1;
            return new("installed");
        }
        var count = c.Construction.Count;
        new QueueConstructionCommand { IssuerId = n.Id, StateMapIndex = site.MapIndex, Building = kind }.Apply(c);
        return c.Construction.Count == count + 1 ? new("queued", c.Construction[^1]) : new("refused");
    }

    private static Dictionary<string, Result> Finish(Campaign c, string[] tags, BuildingKind kind, int day, IEnumerable<Receipt> receipts = null)
    {
        Advance(c, day, receipts);
        var result = new Dictionary<string, Result>();
        foreach (var tag in tags)
        {
            var n = c.NationByTag(tag);
            var levels = 0;
            foreach (var site in c.StatesOf(n)) levels += site.Buildings.GetValueOrDefault(kind);
            result[tag] = new(n.Gdp, n.EmployedShare, n.WeeklyBalance, n.PublicDebt, levels);
        }
        return result;
    }
}
