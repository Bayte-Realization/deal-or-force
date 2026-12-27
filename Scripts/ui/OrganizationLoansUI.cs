// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private static int FundTarget => IsTouchPrimaryUi ? 44 : 36;

    private void OpenLoanFund(int id)
    {
        _selectedOrganization = id;
        _conflictTab = 4;
        if (_conflictsPageScroll != null) _conflictsPageScroll.ScrollVertical = 0;
        OpenScreen("Conflicts");
    }

    private void AddCommonFundRequest(InternationalOrganization org, Nation payer, SpinBox amount, bool observing)
    {
        if (OrganizationLoans.HasDebt(org, payer.Id)) return;
        var terms = new HBoxContainer { Name = "FundLoanTerms" };
        terms.AddThemeConstantOverride("separation", 6);
        var term = CreditPeriods("FundTerm");
        var delay = new OptionButton { Name = "FundDelay", FitToLongestItem = false };
        delay.AddItem(Tr("credit.immediate"), 0);
        foreach (int d in new[] { 4, 13 }) delay.AddItem(Loc.Format("credit.delay", d), d);
        foreach (var box in new[] { term, delay })
        {
            box.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            box.CustomMinimumSize = new(0, FundTarget);
            box.Disabled = observing;
            terms.AddChild(box);
        }
        _conflictsPage.AddChild(terms);
        var summary = WrappedUltimatumText("", 14);
        summary.Name = "FundLoanQuote";
        _conflictsPage.AddChild(summary);
        var request = ActionButton("Request a common-fund loan", () =>
        {
            var cmd = new OrganizationCommand { IssuerId = payer.Id, OrganizationId = org.Id,
                Action = "propose", Kind = OrganizationLoans.Kind, TargetId = payer.Id, Amount = (float)amount.Value,
                LoanWeeks = term.GetSelectedId(), LoanGrace = delay.GetSelectedId() };
            OrganizationAction(cmd, $"loan:{org.Id}:{cmd.Amount:R}:{cmd.LoanWeeks}:{cmd.LoanGrace}");
        }, 0, FundTarget, iconPath: Icon("decisions"));
        request.Name = "RequestOrganizationLoan";
        _conflictsPage.AddChild(request);

        void Refresh()
        {
            _organizationConfirmation = "";
            var quote = new FundTerms(term.GetSelectedId(), delay.GetSelectedId());
            var value = (float)amount.Value;
            string refusal = OrganizationLoans.Refusal(_campaign, org, payer, payer.Id, value, quote);
            summary.Text = refusal.Length == 0 ? CreditTermsText.Fund(quote, value) + " " + Tr("credit.fund_vote") : refusal;
            request.Disabled = observing || refusal.Length > 0;
        }
        term.ItemSelected += _ => Refresh();
        delay.ItemSelected += _ => Refresh();
        amount.ValueChanged += _ => Refresh();
        Refresh();
    }

    private void AddFundPayment(InternationalOrganization org, OrganizationLoan loan, Nation debtor)
    {
        var next = Math.Max(loan.NextReviewDay, _campaign.ElapsedDays);
        var due = FundTerms.From(loan).Due(loan, next);
        _conflictsPage.AddChild(WrappedUltimatumText(Loc.Format("credit.fund_due",
            Fmt.ContractMoney(loan.Remaining), Fmt.ContractMoney(loan.Total),
            ShellMessageModalView.DispatchDate(_campaign, next), Fmt.ContractMoney(due)), 15));
        if (_observerMode || _campaign.ObserverMode) return;
        float cap = Math.Min(loan.Remaining, debtor.Treasury);
        if (!(cap > 0)) return;
        var pay = new HBoxContainer { Name = "FundPayment" };
        pay.AddThemeConstantOverride("separation", 6);
        _conflictsPage.AddChild(pay);
        var input = new SpinBox { Name = "FundRepaymentAmount", MinValue = 0, MaxValue = cap,
            Step = .000001d, Value = cap, CustomMinimumSize = new(0, FundTarget),
            SizeFlagsHorizontal = SizeFlags.ExpandFill, TooltipText = Ui.Tip(Tr("named_loan.units")) };
        pay.AddChild(input);
        float shownBalance = loan.Remaining;
        // The entire fractional final payment must be reachable even when
        // the display has fewer decimal places than the simulation.
        float Payment() => input.Value >= input.MaxValue - input.Step / 2 ? cap : (float)input.Value;
        var button = ActionButton("", () =>
        {
            float value = Payment();
            OrganizationAction(new OrganizationCommand { IssuerId = debtor.Id, OrganizationId = org.Id,
                Action = OrganizationLoans.Repayment, TargetId = debtor.Id, MotionId = loan.MotionId,
                Amount = value, ExpectedLoanBalance = shownBalance },
                $"repay:{org.Id}:{loan.MotionId}:{value:R}:{shownBalance:R}");
        }, 0, FundTarget, true);
        button.Name = "FundRepay";
        button.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.SizeFlagsStretchRatio = 2;
        pay.AddChild(button);
        void Change()
        {
            _organizationConfirmation = "";
            button.Text = Loc.Format("credit.fund_return", Fmt.ContractMoney(Payment()));
            button.Disabled = Payment() <= 0;
        }
        input.ValueChanged += _ => Change();
        Change();
        _conflictsPage.AddChild(WrappedUltimatumText("credit.fund_advance", 12));
    }
}
