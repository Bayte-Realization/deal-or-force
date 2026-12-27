// SPDX-License-Identifier: GPL-3.0-only
using System.Linq;
using System.Threading.Tasks;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class ExportVerification
{
    // Use real controls and authoritative commands, but only in an isolated test campaign.
    private async Task VerifyNamedLoansUi(DealOrForceGame game)
    {
        await ConfigureVerificationWindow();
        Loc.Language = System.Environment.GetEnvironmentVariable("DOF_TOUR_LANGUAGE") == "russian" ? "russian" : "english";
        game.Call("RefreshLocalisedText");
        bool touch = Platform.PlatformProfile.Current?.IsTouchPrimary == true;
        bool classic = System.Environment.GetEnvironmentVariable("DOF_ORDER_SHELL") == "classic";
        var world = game.VerificationWorld;
        var borrower = world.NationByTag("POL");
        var lender = world.NationByTag("DEU");
        Check(borrower is not null && lender is not null, "loan smoke fixture has Poland and Germany");
        if (borrower is null || lender is null) return;
        world.ConfigureSinglePlayer(borrower.Id);
        world.IsPaused = true;
        game.VerificationEnableFinancialOrders();
        game.VerificationPause();
        game.ApplySettingChoice("ui_shell", classic ? "classic" : "new");
        await Wait(.4);
        borrower.Treasury = lender.Treasury = 20f;
        borrower.Gdp = lender.Gdp = 500f;
        borrower.CreditConfidence = .8f;
        borrower.EducationSpending = .05f;
        borrower.WeeklyTariffIncome = .001f;
        lender.DebtCondition = borrower.DebtCondition = DebtCondition.Current;
        var relation = CampaignDiplomacy.Get(world, borrower.Id, lender.Id);
        relation.Opinion = 90f;
        game.VerificationOpenLoanFinance();
        await Wait(.2);

        bool Press(string name, bool enabled = true)
        {
            var button = game.FindChild(name, true, false) as Button;
            var usable = button is not null && button.IsVisibleInTree() && (!enabled || !button.Disabled);
            Check(usable, name + " is usable");
            if (usable) button.EmitSignal(BaseButton.SignalName.Pressed);
            return usable;
        }

        if (!Press("FinanceOpenNamedBorrowing")) return;
        await Wait(.15);
        var selector = game.FindChild("NamedLoanLender", true, false) as OptionButton;
        var amount = game.FindChild("NamedLoanAmount", true, false) as SpinBox;
        var lenderIndex = selector?.GetItemIndex(lender.Id) ?? -1;
        Check(lenderIndex >= 0 && amount is not null, "the named-loan controls list the actual lender");
        if (lenderIndex < 0 || amount is null) return;
        selector.Select(lenderIndex);
        selector.EmitSignal(OptionButton.SignalName.ItemSelected, lenderIndex);
        amount.Value = .02;
        var cash = borrower.Treasury + lender.Treasury;
        var terms = game.FindChild("NamedLoanPlan", true, false) as OptionButton;
        var summary = game.FindChild("NamedLoanSummary", true, false) as Label;
        var window = game.FindChild("NamedBorrowingWindow", true, false) as Window;
        var sign = game.FindChild("NamedLoanRequest", true, false) as Button;
        if (window == null || terms == null || summary == null || sign == null)
        {
            Check(false, "real credit workspace exists");
            return;
        }
        void Select(OptionButton choice, int id)
        {
            int index = choice.GetItemIndex(id);
            Check(index >= 0, $"term offered {choice.Name} {id}");
            if (index < 0) return;
            choice.Select(index);
            choice.EmitSignal(OptionButton.SignalName.ItemSelected, index);
        }
        var before = CampaignFingerprint.Of(world);
        foreach (var plan in new[] { LoanPlan.Fixed, LoanPlan.GraceMonth, LoanPlan.CustomsShare, LoanPlan.Education, LoanPlan.GraceQuarter })
        {
            Select(terms, (int)plan);
            await Wait(.2);
            var quote = NamedBorrowing.Quote(world, borrower.Id, lender.Id, .02f, 52, plan);
            var bounds = window.GetVisibleRect().Grow(1f);
            var controls = new Control[] { terms, selector, amount, sign, summary };
            Check(quote.CanSign && !sign.Disabled && selector.GetSelectedId() == lender.Id &&
                summary.Text.Contains(Fmt.ContractMoney(quote.Total)) && !summary.Text.Contains("credit.") &&
                !summary.Text.Contains("named_loan."), $"current price, provider and localized explanation {plan}");
            Check(controls.All(b => bounds.Encloses(b.GetGlobalRect())) && summary.GetVisibleLineCount() == summary.GetLineCount(),
                $"{plan} controls in window {bounds}, text {summary.GetGlobalRect()}, sign {sign.GetGlobalRect()}");
            Check(!touch || controls.Where(b => b != summary).All(b => b.Size.Y >= 44), $"touch controls {plan}");
            if (plan is LoanPlan.Education or LoanPlan.CustomsShare) await Capture("credit-" + plan.ToString().ToLowerInvariant());
        }
        Check(CampaignFingerprint.Of(world) == before && world.IsPaused, "term comparison is read-only");
        if (!Press("NamedLoanRequest")) return;
        await Wait(.15);
        Check(NamedBorrowing.Current(world, borrower.Id, lender.Id) is { Schedule.Plan: LoanPlan.GraceQuarter } loan &&
              loan.LoanOutstanding > .02f && loan.Schedule.NextDay > world.ElapsedDays + 91 &&
              System.MathF.Abs(borrower.Treasury + lender.Treasury - cash) < .0001f,
            "request button opens one real named loan without creating or destroying cash");
        await Capture("credit-signed");
        game.VerificationCloseLoanFinance();
        await Wait(.5);
        await OpenContractFromWatch(game, lender.Id, touch, classic);
        await Wait(.3);
        selector = game.FindChild("NamedLoanLender", true, false) as OptionButton;
        Check(selector?.GetSelectedId() == lender.Id && (game.FindChild("NamedLoanRepayAll", true, false) as Button)?.IsVisibleInTree() == true,
            "outliner opens the selected loan and repayment actions");
        if (!Press("NamedLoanRepayAll")) return;
        await Wait(.08);
        Check(NamedBorrowing.Current(world, borrower.Id, lender.Id) is not null, "payoff requires the visible confirmation step");
        if (!Press("NamedLoanRepayAll")) return;
        await Wait(.12);
        Check(NamedBorrowing.Current(world, borrower.Id, lender.Id) is null && world.IsPaused,
            "confirmed pay-off clears the displayed contract while the map stays paused");
        game.VerificationCloseLoanFinance();

        var council = InternationalOrganizations.Seed(world, "Loan smoke council", "development", new[] { borrower.Id, lender.Id });
        council.Budget = 2f;
        game.Call("OpenScreen", "Conflicts");
        await Wait(.25);
        if (!Press("ConflictTab4")) return;
        await Wait(.12);
        if (!Press("Organization_" + council.Id)) return;
        await Wait(.12);
        var fundAmount = game.FindChild("OrganizationGrantAmount", true, false) as SpinBox;
        Check(fundAmount is not null && fundAmount.IsVisibleInTree(), "common-fund amount is visible");
        if (fundAmount is null) return;
        fundAmount.Value = .25;
        var weeks = game.FindChild("FundTerm", true, false) as OptionButton;
        var grace = game.FindChild("FundDelay", true, false) as OptionButton;
        if (weeks == null || grace == null) { Check(false, "assembly calendar exists"); return; }
        Select(weeks, 104);
        Select(grace, 4);
        await Wait(.2);
        var quoteText = game.FindChild("FundLoanQuote", true, false) as Label;
        Check(quoteText != null && quoteText.Text.Contains(Fmt.ContractMoney(new FundTerms(104, 4).Total(.25f))),
            "fund shows exact terms before a vote");
        var ask = game.FindChild("RequestOrganizationLoan", true, false) as Button;
        if (ask == null) { Check(false, "can request loan from the assembly"); return; }
        for (var parent = grace.GetParent(); parent != null; parent = parent.GetParent())
            if (parent is ScrollContainer scroll) scroll.EnsureControlVisible(ask);
        await Wait(.2);
        for (int i = 0; i < 6; i++)
        {
            var tab = game.FindChild("ConflictTab" + i, true, false) as Button;
            if (tab == null) { Check(false, "conflict navigation " + i); continue; }
            float required = tab.GetThemeFont("font").GetStringSize(tab.Text, HorizontalAlignment.Left,
                -1, tab.GetThemeFontSize("font_size")).X;
            Check(tab.Size.X >= required && VisibleWithoutScroll(tab),
                $"full conflict heading {i} width {tab.Size.X} measured {required}");
        }
        await Capture("credit-vote");
        var budget = council.Budget;
        if (!Press("RequestOrganizationLoan")) return;
        Check(council.Motion is null && council.Budget == budget, "first press confirms terms without spending");
        if (!Press("RequestOrganizationLoan")) return;
        Check(council.Motion is { Kind: OrganizationLoans.Kind, LoanWeeks: 104, LoanGrace: 4 } &&
            council.Loans is null && council.Budget == budget,
            "the organization button opens a vote, not an instant disbursement");
        if (council.Motion == null) return;
        council.Motion.Votes[lender.Id] = true;
        council.Motion.EndsDay = world.ElapsedDays;
        Check(OrganizationLoans.Issue(world, council, council.Motion, borrower), "approved motion can disburse");
        council.Motion = null;
        game.Call("RefreshConflictsScreen", true);
        await Wait(.3);
        game.Call("CloseConflictsScreen");
        await Wait(.4);
        await OpenContractFromWatch(game, fund: council.Id, creditor: -1, classic: classic, touch: touch);
        await Wait(.5);
        var due = council.Loans?.SingleOrDefault();
        var input = game.FindChild("FundRepaymentAmount", true, false) as SpinBox;
        if (input == null || due == null) { Check(false, "assembly early payment input"); return; }
        input.Value = .05;
        var prior = due.Remaining;
        await Capture("credit-fund");
        if (!Press("FundRepay")) return;
        Check(due.Remaining == prior, "fund payment requires confirmation");
        if (!Press("FundRepay")) return;
        Check(due.Remaining == prior - .05f && System.MathF.Abs(council.Budget - (budget - .2f)) < .000001f,
            "confirmed advance goes back to the fund");
    }

    private async Task OpenContractFromWatch(DealOrForceGame game, int creditor, bool touch, bool classic, int fund = -1)
    {
        Button Find(string id) => game.FindChildren(id, "Button", true, false).OfType<Button>().FirstOrDefault(b => b.IsVisibleInTree());
        var world = game.VerificationWorld;
        game.CommitImmediateCampaignWrite(c => c.MarkStrategicChange());
        await Wait(.5);
        string key = fund < 0 ? "Watch_loan_" + creditor : "Watch_fund_loan_" + fund + "_*";
        if (Find(key) == null)
        {
            var toggle = Find(classic ? "OutlinerToggle" : touch ? "ShellBriefingToggle" : "ShellOutlinerToggle");
            if (toggle is not null) await PressRosterTarget(toggle, "watch loan schedule", touch);
            await Wait(.45);
        }
        var item = Find(key);
        if (item == null)
        {
            Check(false, "contract has a visible watch row " + key);
            await Capture("credit-watch-missing");
            return;
        }
        var before = CampaignFingerprint.Of(world);
        Check(!item.AccessibilityName.Contains("credit.") && item.AccessibilityName.Length > 10, "localized credit summary");
        await Capture(fund < 0 ? "credit-watch" : "credit-watch-fund");
        await PressRosterTarget(item, "open credit from watch", touch);
        await Wait(.25);
        Check(CampaignFingerprint.Of(world) == before && world.IsPaused, "reading a loan does not settle it");
    }
}

public partial class DealOrForceGame
{
    internal void VerificationOpenLoanFinance() => OpenSovereignFinance();

    internal void VerificationCloseLoanFinance()
    {
        if (IsInstanceValid(_namedBorrowingWindow))
        {
            _namedBorrowingWindow.Hide();
            _namedBorrowingWindow.QueueFree();
        }
        CloseSovereignFinance();
    }
}
