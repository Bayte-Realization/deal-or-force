using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

internal static class PlayerBudgetReport
{
    [SimBenchReport("--player-budget", SimBenchPhase.PreWarm, Description = "366 SEED --scenario 2024 --player-budget TAG [--policy-trial | --end-aid (BDI)]")]
    public static int Run(SimBenchContext ctx)
    {
        var c = ctx.Campaign;
        var tag = ctx.Arg("--player-budget");
        if (ctx.Days != 366 || string.IsNullOrWhiteSpace(tag) || ctx.Has("--load") ||
            (ctx.Has("--end-aid") && (tag != "BDI" || ctx.Has("--policy-trial"))))
            throw new InvalidDataException("Use a fresh 366-day 2024 campaign. The aid test is separate and specific to BDI.");
        var n = c.NationByTag(tag);
        if (n is null || n.Landless || n.Population <= 0 || !ctx.Mapped || c.ProvinceMap is null ||
            c.ProvinceMap.EdgeCount == 0 || c.ElapsedDays != 0 || c.ScenarioId != "2024")
            throw new InvalidDataException("Invalid country or map");
        c.ObserverMode = false;
        c.ConfigureSinglePlayer(n.Id);
        c.SetPlayer(n.Id);
        if (c.FeatureEnabled("politics") && !PoliticalCareers.Enabled(c))
            new StartPoliticalCareersCommand { IssuerId = n.Id }.Apply(c);
        DateOnly Date() => new(c.Date.Year, c.Date.Month, c.Date.Day);
        var start = Date();
        var end = start.AddYears(1);
        Console.WriteLine($"CONTROL tag={tag} seed={c.Seed} date={start:yyyy-MM-dd} end={end:yyyy-MM-dd} step_h={c.TickHours} map={c.MapId} provinces={c.ProvinceMap.ProvinceCount} edges={c.ProvinceMap.EdgeCount} careers={PoliticalCareers.Enabled(c)}");
        c.IsPaused = false;
        var pauses = 0;
        if (ctx.Has("--end-aid"))
        {
            var id = c.NationByTag("COD")?.Id ?? throw new InvalidDataException("Missing aid recipient");
            var aid = c.Sponsorships.Single(x => !x.Ended && x.SponsorId == n.Id && x.ClientId == id);
            c.Commands.Enqueue(new SponsorWarCommand { IssuerId = n.Id, ClientId = id, WarId = aid.WarId, Level = 0 });
            c.Commands.ApplyAll(c);
            if (!aid.Ended) throw new Exception("Stop did not end sponsorship");
        }
        if (ctx.Has("--policy-trial"))
        {
            c.Commands.Enqueue(new SetTaxRateCommand { IssuerId = n.Id, Value = .30f });
            c.Commands.Enqueue(new SetPolicyRateCommand { IssuerId = n.Id, LineId = "corporate_tax", Value = .12f });
            c.Commands.Enqueue(new SetPolicyRateCommand { IssuerId = n.Id, LineId = "value_added_tax", Value = .10f });
            c.Commands.ApplyAll(c);
            foreach (var (line, value) in new (string,float)[]{("income_tax", .30f), ("corporate_tax", .12f), ("value_added_tax", .10f)})
            {
                var actual = BudgetCore.RateOf(n, BudgetCore.Find(line));
                if (MathF.Abs(actual-value) > .00001f) throw new Exception($"rate {line}: {actual}, expected {value}");
            }
        }
        var previousClose = n.LedgerClosedDay;
        while (true)
        {
            if (c.Player != n || !n.IsPlayer || !n.IsHuman || c.ObserverMode || c.HumanSeats.Count != 1 ||
                c.Fallen.Contains(n.Id) || c.Nations.Count(x=>x.IsHuman)!=1)
                throw new InvalidDataException($"Lost human control {Date()}");
            var wars = Warfare.OpenWars(c).Where(w=>!w.Ended && w.Involves(n.Id)).Select(w=>
                $"{w.Id}:{c.NationById(w.AttackerId)?.Tag}-{c.NationById(w.DefenderId)?.Tag}").ToArray();
            var atWar = wars.Length>0;
            var week = n.Gdp / 52f;
            var reading = BudgetReading.Of(n,week,atWar);
            var sheet = SovereignBalanceSheet.Read(c,n);
            var floor = BudgetCore.All.Where(l=>l.Side==BudgetSide.Expense).Sum(l=>
                BudgetCore.AmountAtRate(n,l,week,atWar,l.PlayerSet ? l.Minimum : BudgetCore.RateOf(n,l)));
            var rates = BudgetCore.All.Where(l=>l.PlayerSet).ToDictionary(l=>l.Id,l=>BudgetCore.RateOf(n,l));
            var plan = BudgetCore.All.ToDictionary(l=>l.Id,l=>BudgetCore.Amount(n,l,week,atWar)*(l.Side==BudgetSide.Expense ? -1f : 1f));
            var closed = n.LedgerClosedDay != previousClose;
            previousClose = n.LedgerClosedDay;
            var booked = closed && n.LedgerBudgetLastWeek is { } a
                ? BudgetCore.All.Select((l,i)=>(l.Id,amount:a[i])).ToDictionary(t=>t.Id,t=>t.amount) : null;
            var flows = closed ? Enum.GetValues<MoneyFlow>().Where(f=>MoneyLedger.LastWeek(n,f)!=0)
                .ToDictionary(f=>f.ToString(),f=>MoneyLedger.LastWeek(n,f)) : null;
            var owners = Delegation.Portfolios.Where(p=>Delegation.ComputerRuns(n,p)).ToArray();
            Console.WriteLine("PB " + JsonSerializer.Serialize(new {
                tag, date=Date().ToString("yyyy-MM-dd"), day=c.ElapsedDays, snap=Date()==start || Date().Day==1 || Date()==end,
                n.Population,n.Stability,n.StandardOfLiving, n.Gdp,n.Treasury,n.PublicDebt,n.DebtArrears,n.PaymentArrears,n.Inflation,
                n.DebtSpreadAnnual,n.DebtInterestWeekly,n.DebtMissedWeeks,status=n.DebtCondition.ToString(),
                sheet.Principal,sheet.Obligations,sheet.InterestPerWeek,sheet.NewCredit,sheet.Capacity,
                ratio=sheet.DebtRatio(n.Gdp),reading.Revenue,reading.Expenses,reading.Balance,
                reading.PlannedBalance,reading.PlannedRevenue,reading.PlannedExpenses,floor,floorBalance=reading.PlannedRevenue-floor,
                rates,plan,wars,owners,closed,n.LedgerClosedDay,n.LedgerPenaltyLastWeek,booked,flows,paused=c.IsPaused,
                n.IsPlayer,n.IsHuman,c.ObserverMode,rng=c.Random.State}));
            if (Date()>=end) break;
            if (c.IsPaused) { pauses++; c.IsPaused=false; }
            var prev = Date();
            if (!SimulationReportProgress.TickDay(c,out var error)) throw new InvalidDataException(error);
            if (Date()!=prev.AddDays(1)) throw new InvalidDataException("Date discontinuity");
        }
        if (Date()!=end || c.ElapsedDays!=end.DayNumber-start.DayNumber || NumericIntegrity.FirstLiveIssue(c) is not null)
            throw new InvalidDataException("End state invalid");
        Console.WriteLine($"PASS tag={tag} days={c.ElapsedDays} pauses={pauses} fp={CampaignFingerprint.Of(c):X16}");
        return 0;
    }
}
