// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Shell;

internal static class ContractScheduleTests
{
    [TestSuite("--credit-calendar-only", Order = 1613, IncludeInDefaultRun = true,
        Description = "Dated instalments, discounts and customs collection, reserves, small balances and fund terms.")]
    public static void Run()
    {
        foreach (var weeks in new[] { 26, 52, 104 }) SmallBalances(weeks);
        Deferral();
        Education();
        Customs();
        Unaffordable();
        Funds();
        Reading();
    }

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new Exception("credit calendar: " + message);
        Console.WriteLine("PASS credit calendar " + message);
    }

    private static Campaign Setup()
    {
        var c = NamedBorrowingTests.Fresh();
        CampaignDiplomacy.Get(c, 0, 1).Opinion = 60f;
        c.Nations[0].EducationSpending = .05f;
        c.Nations[2].Movement.RecognisedBy.Add(0);
        return c;
    }

    private static Campaign Restore(Campaign c)
    {
        var saved = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, "credit"), "credit");
        if (!saved.Success) throw new Exception(saved.Warning);
        saved.Campaign.AttachProvinceTopology(c.ProvinceMap.CloneForOverrides());
        return saved.Campaign;
    }

    private static NamedLoanQuote Issue(Campaign c, LoanPlan plan, float amount = .02f, int weeks = 26, int lender = 1)
    {
        var quote = NamedBorrowing.Quote(c, 0, lender, amount, weeks, plan);
        Check(quote.CanSign, $"{plan} quote accepted {quote.Refusal}");
        var request = NamedBorrowingCommand.Accept(0, lender, quote);
        Check(NetworkCommandCodec.TryEncode(request, out var type, out var text), "serializable request");
        if (!NetworkCommandCodec.TryDecode(type, text, out var decoded)) throw new Exception("decode");
        decoded.Apply(c);
        Check(decoded is NamedBorrowingCommand { Refusal.Length: 0 } &&
            NamedBorrowing.Current(c, 0, lender)?.Schedule?.Plan == plan, "host opens the quoted schedule");
        return quote;
    }

    private static void Service(Campaign c, int day)
    {
        DomesticCrisesTests.Day(c, day);
        DiplomaticGestures.Tick(c);
    }

    private static void SmallBalances(int weeks)
    {
        var c = Setup();
        var borrower = c.Nations[0];
        var lender = c.Nations[1];
        borrower.Treasury = .2f;
        lender.Treasury = .1f;
        // A pre-schedule balance must not be forgiven $100,000 early.
        var old = CampaignDiplomacy.Get(c, 0, 1);
        old.LoanLender = 1;
        old.LoanWeekly = .001f / weeks;
        old.LoanOutstanding = .001f;
        for (int i = 0; i < weeks - 1; i++) Service(c, 6 + i * 7);
        Check(old.LoanOutstanding > 0, $"legacy 1m still owes its final instalment at week {weeks - 1}");
        Service(c, weeks * 7 - 1);
        Check(old.LoanLender == -1 && old.LoanOutstanding == 0 &&
            Math.Abs(lender.Treasury - .101) < .000001, $"legacy 1m completes in {weeks} payments");
        borrower.Treasury = 10f;
        lender.Treasury = 1000f;
        var q = Issue(c, LoanPlan.Fixed, .001f, weeks);
        for (int i = 0; i < weeks; i++) Service(c, q.FirstDay + i * 7);
        float final = 1000f - q.Advance + q.Total;
        Check(old.Schedule == null && old.LoanOutstanding == 0 &&
            MathF.Abs(lender.Treasury - final) <= MathF.BitIncrement(final) - final,
            $"small repayments accumulate against a large lender for {weeks} weeks");
    }

    private static void Deferral()
    {
        var c = Setup();
        var baseline = NamedBorrowing.Quote(c, 0, 1, .02f, 26);
        var q = Issue(c, LoanPlan.GraceQuarter);
        var r = NamedBorrowing.Current(c, 0, 1);
        Check(q.FirstDay == 97 && q.Total > baseline.Total, "13 whole weeks before the first payment, with a price");
        var cash = c.Player.Treasury;
        for (int day = 6; day < q.FirstDay; day += 7) Service(c, day);
        Check(c.Player.Treasury == cash && r.LoanMissedWeeks == 0, "grace does not count as missed payments");
        var before = CampaignFingerprint.Of(c);
        r.Schedule.NextDay++;
        Check(CampaignFingerprint.Of(c) != before, "the calendar participates in desync detection");
        r.Schedule.NextDay--;
        var copy = Restore(c);
        var loan = NamedBorrowing.Current(copy, 0, 1);
        Check(loan?.Schedule?.NextDay == q.FirstDay, "schedule survives a network save");
        copy.Nations[1].Name = "Renamed";
        Service(copy, q.FirstDay);
        Service(copy, q.FirstDay);
        Check(loan.LoanOutstanding == q.Total - q.Weekly && loan.Schedule.NextDay == q.FirstDay + 7 &&
            loan.Schedule.LastPaidDay == q.FirstDay && loan.Schedule.LastPaid == q.Weekly,
            "renaming and duplicate service do not charge a second time");
    }

    private static void Education()
    {
        var c = Setup();
        var q = Issue(c, LoanPlan.Education, .012f, 26, 2);
        var pair = NamedBorrowing.Current(c, 0, 2);
        Check(q.Total < q.PriceCeiling && q.Condition == .04f && pair.Schedule.Discounted,
            "a landless movement offers a conditional discount");
        c.Player.EducationSpending = 0;
        Service(c, 6);
        Check(pair.Schedule.WarningDay == 6 && pair.Schedule.Discounted, "a warning leaves one full week to fix it");
        c.Player.EducationSpending = q.Condition;
        Service(c, 13);
        Check(pair.Schedule.WarningDay == -1 && !pair.Schedule.Repriced, "returning to the floor cures the breach");
        c.Player.EducationSpending = .01f;
        Service(c, 20);
        c = Restore(c);
        pair = NamedBorrowing.Current(c, 0, 2);
        var before = pair.LoanOutstanding;
        Service(c, 27);
        Check(pair.Schedule.Repriced && pair.Schedule.WarningDay == -1 &&
            MathF.Abs(before + (q.PriceCeiling - q.Total) - pair.LoanWeekly - pair.LoanOutstanding) < .0000001f,
            "discount loss does not erase the first three payments");
        var now = pair.LoanOutstanding;
        Service(c, 34);
        Check(pair.LoanOutstanding == now - pair.LoanWeekly && pair.Schedule.Surcharge == 0, "only one supplement");
    }

    private static void Customs()
    {
        var c = Setup();
        c.Player.WeeklyTariffIncome = .001f;
        var q = Issue(c, LoanPlan.CustomsShare);
        Check(MathF.Abs(q.Weekly - .0002f) < .0000001f && q.TailWeeks == 13, "quote uses the current tariff line");
        var pair = NamedBorrowing.Current(c, 0, 1);
        Check(NamedBorrowing.Quote(c, 0, 2, .002f, 52, LoanPlan.CustomsShare).Refusal == "credit.customs_used",
            "the same revenue stream cannot be promised twice");
        c.Player.WeeklyTariffIncome = 0;
        Service(c, 6);
        Check(pair.LoanOutstanding == q.Total && pair.LoanMissedWeeks == 0, "no revenue means no instalment");
        c.Player.WeeklyTariffIncome = .005f;
        Service(c, 13);
        Check(MathF.Abs(pair.LoanOutstanding - (q.Total - .001f)) < .0000001f, "actual receipts determine the payment");
        c.Player.WeeklyTariffIncome = 0;
        for (int i = 2; i < q.Weeks; i++) Service(c, 6 + i * 7);
        Check(!pair.Schedule.Indexed && pair.LoanWeekly == pair.LoanOutstanding / 13f, "tail price was known at signature");
        c = Restore(c);
        for (int i = 0; i < q.TailWeeks; i++) Service(c, 6 + (q.Weeks + i) * 7);
        Check(NamedBorrowing.Current(c, 0, 1) == null, "tail settled after restoring the schedule");
    }

    private static void Unaffordable()
    {
        var c = Setup();
        var offer = NamedBorrowing.Quote(c, 0, 1, .1f, 52, LoanPlan.Education);
        c.Defines.ContractEducationFloor = .047f;
        var before = CampaignFingerprint.Of(c);
        var request = NamedBorrowingCommand.Accept(0, 1, offer);
        request.Apply(c);
        Check(request.Refusal == "named_loan.terms_changed" && before == CampaignFingerprint.Of(c),
            "a changed condition invalidates the quote before money moves");
        Check(!NamedBorrowing.Quote(c, 0, 1, .1f, 52, (LoanPlan)99).CanSign, "no unknown plan from a peer");
        c.Defines.ContractCreditLimit = .00001f;
        Check(!NamedBorrowing.Quote(c, 0, 1, .1f, 52).CanSign, "modded credit cap");
    }

    private static void Funds()
    {
        var c = Setup();
        var fund = InternationalOrganizations.Seed(c, "Assembly", "development", new[] { 0, 1 });
        fund.Budget = 5f;
        var proposal = new OrganizationCommand { IssuerId = 0, OrganizationId = fund.Id, TargetId = 0,
            Action = "propose", Kind = OrganizationLoans.Kind, Amount = .25f, LoanWeeks = 26, LoanGrace = 4 };
        proposal.Apply(c);
        Check(proposal.Changed && fund.Motion.LoanGrace == 4 && fund.Budget == 5f, "vote locks terms and takes no cash");
        c = Restore(c);
        fund = c.Organizations.Single(o => o.Name == "Assembly");
        var motion = fund.Motion;
        DomesticCrisesTests.Day(c, motion.EndsDay);
        Check(OrganizationLoans.Issue(c, fund, motion, c.Player) &&
            !OrganizationLoans.Issue(c, fund, motion, c.Player), "one disbursement after a restored motion");
        var loan = fund.Loans.Single();
        float balance = loan.Remaining;
        Check(loan.NextReviewDay == loan.IssuedDay + 35 && new FundTerms(26, 4).Total(.25f) == balance,
            "fund waits four full weeks");
        var repay = new OrganizationCommand { IssuerId = 0, TargetId = 0, MotionId = motion.Id,
            OrganizationId = fund.Id, Amount = .1f, ExpectedLoanBalance = balance, Action = OrganizationLoans.Repayment };
        repay.Apply(c);
        Check(repay.Changed && loan.Remaining == balance - .1f, "borrower can repay the fund in advance");
        var received = fund.Budget;
        repay.Apply(c);
        Check(!repay.Changed && fund.Budget == received, "repeated early payment is rejected");
        DomesticCrisesTests.Day(c, loan.NextReviewDay);
        OrganizationLoans.Service(c, fund);
        Check(loan.Remaining == balance - .1f, "advance counts against the first instalment");
    }

    private static void Reading()
    {
        var c = Setup();
        var q = Issue(c, LoanPlan.Education, .03f);
        c.Player.EducationSpending = .02f;
        Service(c, q.FirstDay);
        var fund = InternationalOrganizations.Seed(c, "Assembly", "development", new[] { 0, 1 });
        fund.Loans = new() { new OrganizationLoan { BorrowerId = 0, IssuedDay = 0, NextReviewDay = 7,
            MotionId = 42, Principal = .1f, Remaining = .105f, Total = .105f } };
        var saved = Loc.Language;
        try
        {
            foreach (var language in new[] { "english", "russian" })
            {
                Loc.Language = language;
                var fingerprint = CampaignFingerprint.Of(c);
                var exposure = CreditExposure.Read(c, 0);
                Check(Math.Abs(exposure.Bilateral - (q.Total - q.Weekly)) < .0000001 &&
                    exposure.Contingent > 0 && exposure.Funds == (double).105f, "price ceiling stays out of current debt");
                DiplomaticWatch.Rows(c, c.Player, out var watch);
                Check(watch.Count == 2 && watch.Single(r => r.TargetId == 1 && r.RouteKind == "ContractLoan").Severity ==
                    ShellAlertSeverity.Warning && watch.Any(r => r.RouteKind == "ContractFund" && r.TargetId == fund.Id),
                    "separate links to lender and fund with warning");
                Check(watch.All(r => !r.Detail.Contains("credit.") && !r.Hint.Contains("credit.")) &&
                    Fmt.ContractMoney(.001f) != Fmt.ContractMoney(0), $"readable small amounts and payments in {language}");
                DiplomaticWatch.Rows(c, c.Nations[1], out var lender);
                Check(lender is { Count: 1 } && lender[0].TargetId == 0, "fund and borrower do not leak to an unrelated lender");
                Check(fingerprint == CampaignFingerprint.Of(c), "reading both ledgers leaves the campaign untouched");
            }
        }
        finally { Loc.Language = saved; }
    }
}
