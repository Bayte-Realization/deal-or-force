using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Paired campaigns. A free level isolates operation from construction cost and lead time.</summary>
internal static class SmallEconomyReport
{
    private const int Start = 190;
    private const string Sample = "PSE SRB LUX BHR MLT SGP BLZ QAT KWT LBN ARM SVN CYP URY ISL ALB EST BRN MNE MKD BTN";
    private const string Flag = "--small-economies";
    private readonly record struct Result(float Gdp, float Staffing, float Balance, float Debt, int Levels);

    [SimBenchReport(Flag, SimBenchPhase.PreCampaign, Order = 554,
        Description = "Paired 2024 neutral starts. Supply a building id, installed or paid, and optionally one country tag.")]
    internal static int Run(SimBenchContext ctx)
    {
        var mode = ctx.Arg(Flag, 2);
        if (ctx.Days < Start || mode is not ("installed" or "paid") ||
            !Enum.TryParse<BuildingKind>(ctx.Arg(Flag), true, out var kind) || !Enum.IsDefined(kind))
        {
            Console.Error.WriteLine("Example: 546 42 --small-economies CivilianIndustry paid PSE");
            return 2;
        }
        var seat = ctx.Arg(Flag, 3)?.ToUpperInvariant();
        string[] tags = seat is null ? Sample.Split(' ') : [seat];
        var control = StartWorld(ctx.Seed, seat);
        var stamp = CampaignFingerprint.Of(control);
        var baseline = Finish(control, tags, kind, ctx.Days);
        var trial = StartWorld(ctx.Seed, seat);
        if (CampaignFingerprint.Of(trial) != stamp) throw new InvalidOperationException("The paired starts differ.");
        var receipts = tags.ToDictionary(tag => tag, tag => Treat(trial, tag, kind, mode));
        var results = Finish(trial, tags, kind, ctx.Days);
        Console.WriteLine($"SMALL_ECONOMIES seed={ctx.Seed} day={ctx.Days} start={Start} building={kind} mode={mode} paired={stamp:X16}");
        Console.WriteLine("tag,order,gdp_control,gdp_trial,staff_control,staff_trial,weekly_control,weekly_trial,debt_control,debt_trial,levels_control,levels_trial");
        foreach (var tag in tags)
        {
            var a = baseline[tag];
            var b = results[tag];
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{tag},{receipts[tag]},{a.Gdp:R},{b.Gdp:R},{a.Staffing:R},{b.Staffing:R},{a.Balance:R},{b.Balance:R},{a.Debt:R},{b.Debt:R},{a.Levels},{b.Levels}"));
        }
        return 0;
    }

    private static Campaign StartWorld(int seed, string seat)
    {
        var campaign = ScenarioLibrary.Create(ScenarioLibrary.Find("2024_neutral"), seed);
        if (!ScenarioWorldCheck.AttachMap(campaign, out var note)) throw new InvalidOperationException(note);
        var player = campaign.NationByTag(seat ?? "PSE") ?? throw new ArgumentException("Unknown tag: " + seat);
        campaign.ConfigureSinglePlayer(player.Id);
        campaign.Defines.HoursPerTick = 24;
        Advance(campaign, Start - 1);
        return campaign;
    }

    private static void Advance(Campaign c, int end)
    {
        for (var day = c.ElapsedDays; day < end; day++)
        {
            c.IsPaused = false;
            c.TickDay();
        }
        if (c.ElapsedDays != end) throw new InvalidOperationException("Campaign stopped before the checkpoint.");
    }

    private static string Treat(Campaign c, string tag, BuildingKind kind, string mode)
    {
        var n = c.NationByTag(tag);
        var site = c.StatesOf(n).ToArray().OrderByDescending(state => state.Population).FirstOrDefault();
        if (site is null || n.Population >= 10_000_000) return "excluded";
        if (mode == "installed")
        {
            site.Buildings[kind] = site.Buildings.GetValueOrDefault(kind) + 1;
            return "installed";
        }
        var count = c.Construction.Count;
        new QueueConstructionCommand { IssuerId = n.Id, StateMapIndex = site.MapIndex, Building = kind }.Apply(c);
        return c.Construction.Count == count + 1 ? "queued" : "refused";
    }

    private static Dictionary<string, Result> Finish(Campaign c, string[] tags, BuildingKind kind, int day)
    {
        Advance(c, day);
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
