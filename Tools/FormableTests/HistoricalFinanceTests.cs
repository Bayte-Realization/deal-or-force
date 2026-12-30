using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class HistoricalFinanceTests
{
    [TestSuite("--historical-training-ledger-only", Order = 3214, IncludeInDefaultRun = false,
        Description = "Historical drill spending follows size, affordable orders and elapsed hours")]
    public static void TrainingLedger()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "1619 training map");
            var n = c.NationByTag("RUS");
            var d = c.Defines;
            n.IsHuman = true;
            c.Armies.Clear();
            var a = new Army { Id = 0, NationId = n.Id, Divisions = 1f, Training = true };
            var b = new Army { Id = 1, NationId = n.Id, Divisions = 1.5f, Training = true };
            c.Armies.Add(a);
            c.Armies.Add(b);
            var normal = BudgetCore.AmountAtRate(n, BudgetCore.Find("armed_forces"),
                n.Gdp / 52f, false, d.BaselineMilitarySpending);
            var bill = MilitaryExperience.WeeklyTrainingCost(c, n, out var count);
            Check(count == 2 && bill > 0 && MathF.Abs(bill - 2.5f * d.TrainingCostPerDivisionWeek * normal) < bill * 1e-5f,
                "weekly quote follows the ordinary expense and actual divisions");
            n.MilitarySpending = 0f;
            d.TrainingCostPerDivisionWeek *= 2f;
            Check(MilitaryExperience.WeeklyTrainingCost(c, n, out _) == 2f * bill,
                "a mod can double the price and the live budget slider cannot erase it");
            d.TrainingCostPerDivisionWeek *= .5f;
            var openingCash = n.Treasury;
            n.Treasury = 0f;
            c.IsPaused = true;
            MilitaryExperience.Tick(c);
            Check(n.Treasury == 0f, "a paused campaign incurs no charge");
            c.IsPaused = false;
            void SetHour(long hour) => typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, hour);
            SetHour(72);
            foreach (var hours in new[] { 1, 6, 24 })
            {
                d.HoursPerTick = hours;
                n.Treasury = 0f;
                n.LedgerWeek = null;
                for (int h = hours; h <= 72; h += hours)
                {
                    SetHour(h);
                    MilitaryExperience.Tick(c);
                }
                var paid = -n.Treasury;
                Check(MathF.Abs(paid - bill * (3f / 7f)) < bill * 1e-5f, $"partial week at {hours} h per tick");
                MoneyLedger.Close(c, n);
                Check(MathF.Abs(MoneyLedger.LastOut(n, MoneyFlow.Military) + paid) < bill * 1e-5f,
                    "the ledger matches the actual charge");
            }
            Check(openingCash > 0f, "the rounding fixture uses a funded treasury");
            var increment = MathF.BitIncrement(openingCash) - openingCash;
            foreach (var second in new[] { false, true })
            foreach (var hours in new[] { 1, 6, 24 })
            {
                b.Training = second;
                d.HoursPerTick = hours;
                n.Treasury = openingCash;
                n.LedgerWeek = null;
                var quote = MilitaryExperience.WeeklyTrainingCost(c, n, out _);
                for (int h = hours; h <= 168; h += hours)
                {
                    SetHour(336 + h);
                    MilitaryExperience.Tick(c);
                }
                MoneyLedger.Close(c, n);
                var paid = openingCash - n.Treasury;
                Check(paid > 0f && MathF.Abs(paid - quote) <= increment &&
                    MoneyLedger.LastOut(n, MoneyFlow.Military) == -paid,
                    $"funded {hours}h quote {quote:R} matches ledger and cash debit {paid:R}");
            }
            n.IsHuman = false;
            n.Treasury = n.Gdp * .1f;
            SetHour(168);
            MilitaryExperience.Tick(c);
            Check(a.Training && b.Training && n.Treasury < n.Gdp * .1f, "AI pays for affordable training");
            n.Treasury = 0f;
            SetHour(336);
            MilitaryExperience.Tick(c);
            Check(!a.Training && !b.Training && n.Treasury == 0f, "AI stops unaffordable orders before billing");
            a.Training = true;
            c.HistoricalEra = null;
            SetHour(360);
            var nominal = d.TrainingCostPerDivisionWeek / 7f;
            n.Treasury = 2f * nominal;
            MilitaryExperience.Tick(c);
            Check(n.Treasury == nominal, "funded ordinary starts retain nominal prices");
        }
        finally { ScenarioHistory.UseBase(); }
    }

    [TestSuite("--historical-tax-recovery-only", Order = 3213, IncludeInDefaultRun = false,
        Description = "A historical treasury can unwind emergency rates without spending committed cash")]
    public static void TaxRecovery()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            var d = c.Defines;
            var n = c.NationByTag("RUS");
            Check(BudgetReading.MeterFill(.0001f, .0002f) == .5f &&
                BudgetReading.MeterMarker(.0001f, .0002f) == 1f &&
                BudgetReading.MeterFill(0, 0) == 0, "sub-million budgets show their true revenue ratio");
            var small = new Nation { Treasury = .0008f, PublicDebt = .0004f };
            var sheet = new SovereignBalanceSheet { Cash = small.Treasury, Principal = small.PublicDebt };
            var half = sheet.RepaymentShare(2);
            Check(half == .0002f && SovereignFinance.Repay(small, half) == half && small.PublicDebt == half,
                "quick repayment accepts the displayed fraction below ten million");
            Check((sheet with { Cash = .0001f }).RepaymentShare(4) == .0001f,
                "a full payment still respects available cash");
            var vat = BudgetCore.Find("value_added_tax");
            n.IsHuman = false;
            n.SettledPlanKnown = false;
            n.PublicDebt = n.DebtArrears = n.PaymentArrears = n.DebtIssuedWeekly = 0f;
            n.DebtCondition = DebtCondition.Current;
            n.Stability = .45f;
            n.WeeklyTariffIncome = 0f;
            void SetPlan(float outputShare, float cashShare)
            {
                var output = n.Gdp / 52f;
                n.Treasury = n.Gdp * cashShare;
                n.TaxRate = d.AiMaximumTaxRate;
                BudgetCore.SetRate(n, vat, 0f);
                n.WeeklyTradeBalance = 0f;
                var gap = output * outputShare - BudgetCore.Evaluate(n, output, false).Balance;
                var trade = BudgetCore.Find("trade");
                n.WeeklyTradeBalance = gap / (gap < 0f ? trade.LossYield : trade.Yield);
                var actual = BudgetCore.Evaluate(n, output, false).Balance / output;
                Check(Math.Abs(actual - outputShare) < .00001f, $"expected a {outputShare} surplus, found {actual}");
            }
            void Review()
            {
                var live = AiFiscalPolicy.Assess(c, n, d.AiTreasuryFloor);
                AiStatecraft.ReviewHistoricalTaxes(c, n, live, false, false, false);
            }
            // The trade line subsidises imports up to a cap. Use a single levy for
            // these exact margins, independently of the scenario's other receipts.
            n.PolicyRates.Clear();
            foreach (var gdp in new[] { .052f, .52f, 52f })
            {
                n.Gdp = gdp;
                SetPlan(.03f, .02f);
                var before = n.Treasury;
                Review();
                Check(n.TaxRate == d.AiMaximumTaxRate - d.AiTaxStep && n.Treasury == before &&
                    BudgetCore.Evaluate(n, gdp / 52f, false).Balance > 0f, $"funded relief at GDP {gdp}");
            }
            n.Gdp = .34f;
            SetPlan(.01f, .001f);
            var rates = BudgetCore.RatesSignature(n);
            Review();
            Check(BudgetCore.RatesSignature(n) == rates, "thin cash and a fragile surplus keep rebuilding the reserve");
            SetPlan(.006f, .02f);
            Review();
            Check(n.TaxRate == d.AiMaximumTaxRate, "a rebate cannot use up the operating margin");
            SetPlan(.03f, .02f);
            n.PaymentArrears = .001f;
            Review();
            Check(n.TaxRate == d.AiMaximumTaxRate && n.PaymentArrears == .001f, "overdue bills block a rebate");
            n.PaymentArrears = 0f;
            n.DebtIssuedWeekly = n.Treasury;
            Review();
            Check(n.TaxRate == d.AiMaximumTaxRate, "a fresh loan cannot simulate an operating reserve");
            n.DebtIssuedWeekly = 0f;
            n.DebtCondition = DebtCondition.Restructuring;
            Review();
            Check(n.TaxRate == d.AiMaximumTaxRate, "a debt workout blocks relief");
            n.DebtCondition = DebtCondition.Current;
            // Reach a real four percent deficit without assuming unlimited import subsidies.
            BudgetCore.SetRate(n, BudgetCore.Find("infrastructure"), .15f);
            SetPlan(-.04f, 0f);
            Review();
            Check(BudgetCore.RateOf(n, vat) > 0f && n.Treasury == 0f, "a structural shortfall still prompts taxation");
        }
        finally { ScenarioHistory.UseBase(); }
    }

    [TestSuite("--historical-finance-only", Order = 3212, IncludeInDefaultRun = false,
        Description = "Historical tax labels, mint credit limit, era transitions and ordinary monetary rules")]
    public static void Run()
    {
        var oldLanguage = Loc.Language;
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            Loc.Language = "russian";
            var merchant = BudgetCore.Find("corporate_tax");
            var market = BudgetCore.Find("value_added_tax");
            Check(HistoricalFinance.UsesMint(c) && Loc.Get(merchant.NameFor(c)) == "Купеческий сбор" &&
                Loc.Get(market.NameFor(c)) == "Торговый сбор" &&
                Loc.Get(BudgetCore.Find("research").NameFor(c)) == "Учёные",
                "1619 fiscal controls retain their underlying lines");
            var limit = CentralBank.EmissionRange();
            var full = limit * CentralBank.Rule.MintCapacity;
            var player = c.Player;
            var ai = c.Nations.First(n => !n.IsHuman && n.Movement is null && n.Id != player.Id);
            foreach (var n in new[] { player, ai })
            {
                string actor = n == player ? "player" : "AI";
                n.CreditConfidence = 1f;
                n.Treasury = n.MoneyPrinting = n.EmissionMemory = 0f;
                void Control(bool value) =>
                    new SetCentralBankControlCommand { IssuerId = n.Id, GovernmentSets = value }.Apply(c);
                void Request() => new SetEmissionCommand { IssuerId = n.Id, ShareOfOutput = 1f }.Apply(c);
                Control(false);
                Request();
                Check(n.MoneyPrinting == 0f, actor + " cannot debase while control is delegated");
                Control(true);
                Request();
                Check(full > 0 && full < limit && n.MoneyPrinting == full, actor + " full-confidence mint ceiling");
                n.CreditConfidence = 0f;
                var lower = full * .5f;
                Check(CentralBank.EffectiveEmission(c, n) == lower && n.MoneyPrinting == full,
                    actor + " preview quotes the reduced limit without changing orders");
                CentralBank.RunThePress(n, 2f, c);
                Check(n.Treasury == 2f * lower && n.MoneyPrinting == lower && n.EmissionMemory == lower,
                    actor + " settlement rechecks confidence and charges only the actual issue");
                Control(false);
                CentralBank.RunThePress(n, 2f, c);
                Check(n.Treasury == 2f * lower && n.MoneyPrinting == 0 && CentralBank.EmissionCost(n, c) > 0,
                    actor + " stopping leaves the existing confidence penalty");
            }
            var rate = BudgetCore.RateOf(player, merchant);
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(3, 0, 0, 0, 0));
            Check(!HistoricalFinance.UsesMint(c) && HistoricalFinance.UsesEarlyBudget(c) &&
                CentralBank.EmissionRange(c, player) == limit && merchant.NameFor(c) != merchant.Name,
                "industrial credit opens before modern taxation");
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(6, 0, 0, 0, 0));
            Check(market.NameFor(c) == market.Name && BudgetCore.RateOf(player, merchant) == rate,
                "modern line names return without resetting policy");
            foreach (var year in new[] { "1986", "2024" })
            {
                var world = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                Check(!HistoricalFinance.UsesEarlyBudget(world) && !HistoricalFinance.UsesMint(world) &&
                    CentralBank.EmissionRange(world, world.Player) == limit &&
                    BudgetCore.All.All(line => line.NameFor(world) == line.Name &&
                        line.DescriptionFor(world) == line.Description), year + " original rates and wording");
            }
        }
        finally { Loc.Language = oldLanguage; ScenarioHistory.UseBase(); }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        Console.WriteLine("PASS historical finance " + message);
    }
}
