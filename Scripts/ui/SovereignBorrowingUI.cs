// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

public partial class DealOrForceGame
{
    private Window _namedBorrowingWindow;

    private void OpenNamedBorrowing()
    {
        if (_isLoading || _observerMode || _campaign?.Player is not { } player ||
            IsInstanceValid(_namedBorrowingWindow)) return;
        var world = _campaign;
        var playerId = player.Id;
        var (window, shell, _) = CampaignIdentityWindow("NamedBorrowingWindow", "named_loan.title",
            new Vector2I(620, 520), () => false);
        _namedBorrowingWindow = window;
        var scroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        shell.AddChild(scroll);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(rows);
        rows.AddChild(WrappedUltimatumText("named_loan.separate", 13));
        var search = new LineEdit { Name = "NamedLoanLenderSearch", PlaceholderText = Tr("named_loan.search") };
        rows.AddChild(search);
        var lenders = new OptionButton { Name = "NamedLoanLender", FitToLongestItem = false };
        rows.AddChild(lenders);
        var term = new OptionButton { Name = "NamedLoanTerm" };
        foreach (var weeks in new[] { NamedBorrowing.ShortWeeks, NamedBorrowing.StandardWeeks, NamedBorrowing.LongWeeks })
            term.AddItem(Loc.Format("named_loan.weeks", weeks), weeks);
        term.Select(1);
        rows.AddChild(term);
        rows.AddChild(WrappedUltimatumText("named_loan.units", 12));
        var amount = new SpinBox { Name = "NamedLoanAmount", MinValue = NamedBorrowing.Minimum,
            MaxValue = 1_000_000, Step = .001, Value = .01 };
        rows.AddChild(amount);
        var summary = WrappedUltimatumText("", 13);
        summary.Name = "NamedLoanSummary";
        rows.AddChild(summary);
        var actions = new HFlowContainer { Name = "NamedLoanActions" };
        rows.AddChild(actions);
        Action clickMaximum = null, clickRequest = null, clickRepay = null, clickRepayAll = null;
        var limits = ActionButton("named_loan.max", () => clickMaximum?.Invoke(), 0, 34);
        actions.AddChild(limits);
        var request = ActionButton("named_loan.request", () => clickRequest?.Invoke(), 0, 36, true);
        request.Name = "NamedLoanRequest";
        actions.AddChild(request);
        var repay = ActionButton("named_loan.repay", () => clickRepay?.Invoke(), 0, 36);
        repay.Name = "NamedLoanRepay";
        actions.AddChild(repay);
        var repayAll = ActionButton("named_loan.repay_all", () => clickRepayAll?.Invoke(), 0, 36);
        repayAll.Name = "NamedLoanRepayAll";
        actions.AddChild(repayAll);
        var feedback = WrappedUltimatumText("", 12);
        feedback.Name = "NamedLoanFeedback";
        rows.AddChild(feedback);
        var catalogue = new List<(int Id, string Label, bool ActiveLoan, bool Known)>();
        NamedLoanQuote shownQuote = default;
        float showedBalance = 0f, showedCash = 0f;
        int exposureDay = -1;
        double cachedExposure = 0d;
        var lastTerm = term.GetSelectedId();
        var lastShownLender = -1;
        var confirmedRepayment = (Lender: -1, Amount: 0f, All: false);

        bool Valid() => ReferenceEquals(_campaign, world) && world.Player?.Id == playerId && !_observerMode;
        bool WithRead(Action work)
        {
            if (!Valid()) return false;
            if (world.AccessGate.IsHeldByCurrentThread) { work(); return true; }
            if (!world.TryEnterRead(10, requestWindowOnMiss: false)) return false;
            try { work(); return true; }
            finally { world.ExitRead(); }
        }

        void ReadCatalogue()
        {
            catalogue.Clear();
            if (!WithRead(() =>
            {
                foreach (var n in world.Nations)
                {
                    if (n.Id == playerId) continue;
                    bool active = NamedBorrowing.Current(world, playerId, n.Id) is not null;
                    if (!active && !NamedBorrowing.IsLender(world, n)) continue;
                    var relation = CampaignDiplomacy.Peek(world, playerId, n.Id);
                    bool known = relation?.Opinion >= 20f || n.Movement?.RecognisedBy.Contains(playerId) == true;
                    var caption = n.Movement is not null ? "named_loan.movement" : "named_loan.country";
                    catalogue.Add((n.Id, Loc.Format(caption, n.DisplayName), active, known));
                }
            })) feedback.Text = Tr("named_loan.busy");
        }

        void Filter()
        {
            var previous = lenders.GetSelectedId();
            lenders.Clear();
            var filter = search.Text.Trim();
            foreach (var row in catalogue.OrderByDescending(row => row.ActiveLoan).ThenByDescending(row => row.Known)
                         .ThenBy(row => row.Label, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Id))
            {
                if (!row.Label.Contains(filter, StringComparison.CurrentCultureIgnoreCase)) continue;
                lenders.AddItem(row.Label, row.Id);
            }
            if (lenders.ItemCount > 0) lenders.Select(Math.Max(0, lenders.GetItemIndex(previous)));
            RefreshTerms();
        }

        void RefreshTerms()
        {
            confirmedRepayment = (-1, 0f, false);
            var lenderId = lenders.Selected >= 0 ? lenders.GetSelectedId() : -1;
            var weeks = term.GetSelectedId();
            var requested = (float)amount.Value;
            request.Disabled = repay.Disabled = repayAll.Disabled = limits.Disabled = true;
            shownQuote = default;
            showedBalance = showedCash = 0f;
            lastTerm = weeks;
            lastShownLender = lenderId;
            if (lenderId < 0) { summary.Text = Tr("named_loan.no_lender"); return; }
            if (!WithRead(() =>
            {
                if (NamedBorrowing.Current(world, playerId, lenderId) is { } loan)
                {
                    showedCash = world.Player.Treasury;
                    showedBalance = loan.LoanOutstanding;
                    summary.Text = Loc.Format("named_loan.contract", Fmt.MoneyExact(loan.LoanOutstanding),
                        Fmt.MoneyExact(MathF.Min(loan.LoanWeekly, loan.LoanOutstanding)), loan.LoanMissedWeeks,
                        world.Defines.LoanDefaultWeeks);
                    return;
                }
                if (exposureDay != world.ElapsedDays)
                {
                    cachedExposure = NamedBorrowing.Exposure(world, playerId);
                    exposureDay = world.ElapsedDays;
                }
                shownQuote = NamedBorrowing.Preview(world, playerId, lenderId, requested, weeks, cachedExposure);
                summary.Text = shownQuote.CanSign
                    ? Loc.Format("named_loan.quote", Fmt.MoneyExact(shownQuote.Advance), Fmt.MoneyExact(shownQuote.Total),
                        Fmt.MoneyExact(shownQuote.Weekly), shownQuote.Weeks, Fmt.MoneyExact(shownQuote.Maximum))
                    : shownQuote.Maximum > 0f ? Loc.Format(shownQuote.Refusal, Fmt.MoneyExact(shownQuote.Maximum))
                    : Tr(shownQuote.Refusal);
            })) { summary.Text = Tr("named_loan.busy"); return; }
            term.Disabled = showedBalance > 0f;
            if (showedBalance > 0f)
            {
                repay.Disabled = requested > showedBalance || requested > showedCash;
                repayAll.Disabled = showedBalance > showedCash;
                limits.Disabled = MathF.Min(showedCash, showedBalance) < NamedBorrowing.Minimum;
            }
            else
            {
                request.Disabled = !shownQuote.CanSign;
                limits.Disabled = shownQuote.Maximum < NamedBorrowing.Minimum;
            }
        }

        void SelectMaximum()
        {
            var cap = showedBalance > 0f ? MathF.Min(showedBalance, showedCash) : shownQuote.Maximum;
            var input = Math.Floor(cap * 1000d + .00001d) / 1000d;
            if (input >= NamedBorrowing.Minimum) amount.Value = input;
        }

        void Commit(NamedBorrowingCommand cmd, string success)
        {
            if (!Valid()) { feedback.Text = Tr("named_loan.busy"); return; }
            CommitImmediateCampaignCommand(cmd);
            exposureDay = -1;
            feedback.Text = Tr(!cmd.Processed ? "named_loan.sent_host" : cmd.Refusal.Length == 0 ? success : cmd.Refusal);
            RefreshTerms();
        }

        void RequestDisplayedTerms()
        {
            if (!shownQuote.CanSign || lastShownLender < 0) return;
            Commit(new NamedBorrowingCommand { IssuerId = playerId, LenderId = lastShownLender,
                Amount = shownQuote.Advance, Weeks = lastTerm, AcceptedTotal = shownQuote.Total }, "named_loan.signed");
        }

        void Repay(bool all)
        {
            if (lastShownLender < 0 || showedBalance <= 0f) return;
            var payment = all ? showedBalance : (float)amount.Value;
            if (payment <= 0f || payment > showedBalance || payment > showedCash) return;
            var proposal = (lastShownLender, payment, all);
            if (confirmedRepayment != proposal)
            {
                confirmedRepayment = proposal;
                feedback.Text = Loc.Format("named_loan.confirm_repay", Fmt.MoneyExact(payment));
                return;
            }
            Commit(new NamedBorrowingCommand { IssuerId = playerId, LenderId = lastShownLender,
                Amount = payment, IsRepayment = true, ExpectedOutstanding = showedBalance }, "named_loan.paid");
        }

        clickMaximum = SelectMaximum;
        clickRequest = RequestDisplayedTerms;
        clickRepay = () => Repay(false);
        clickRepayAll = () => Repay(true);
        search.TextChanged += _ => { feedback.Text = ""; Filter(); };
        lenders.ItemSelected += _ => { feedback.Text = ""; RefreshTerms(); };
        term.ItemSelected += _ => { feedback.Text = ""; RefreshTerms(); };
        amount.ValueChanged += _ => { feedback.Text = ""; RefreshTerms(); };
        search.FocusEntered += () => { if (catalogue.Count == 0) { ReadCatalogue(); Filter(); } };
        ReadCatalogue();
        Filter();
        window.PopupCentered();
    }
}
