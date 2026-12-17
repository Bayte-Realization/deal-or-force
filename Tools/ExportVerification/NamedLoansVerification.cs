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
        var world = game.VerificationWorld;
        var borrower = world.NationByTag("POL");
        var lender = world.NationByTag("DEU");
        Check(borrower is not null && lender is not null, "loan smoke fixture has Poland and Germany");
        if (borrower is null || lender is null) return;
        world.ConfigureSinglePlayer(borrower.Id);
        world.IsPaused = true;
        game.VerificationEnableFinancialOrders();
        game.VerificationPause();
        borrower.Treasury = lender.Treasury = 20f;
        borrower.Gdp = lender.Gdp = 500f;
        borrower.CreditConfidence = .8f;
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
        if (!Press("NamedLoanRequest")) return;
        await Wait(.15);
        Check(NamedBorrowing.Current(world, borrower.Id, lender.Id) is { } loan && loan.LoanOutstanding > .02f &&
              System.MathF.Abs(borrower.Treasury + lender.Treasury - cash) < .0001f,
            "request button opens one real named loan without creating or destroying cash");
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
        var budget = council.Budget;
        if (!Press("RequestOrganizationLoan")) return;
        Check(council.Motion is null && council.Budget == budget, "first press confirms terms without spending");
        if (!Press("RequestOrganizationLoan")) return;
        Check(council.Motion is { Kind: OrganizationLoans.Kind } && council.Loans is null && council.Budget == budget,
            "the organization button opens a vote, not an instant disbursement");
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
