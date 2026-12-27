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

    private void OpenNamedBorrowing() => OpenLoanAccount(-1);

    private void OpenLoanAccount(int partyId)
    {
        if (_isLoading || _observerMode || _campaign?.Player is not { } player ||
            IsInstanceValid(_namedBorrowingWindow)) return;
        var (window, shell, _) = CampaignIdentityWindow("NamedBorrowingWindow", "named_loan.title",
            new Vector2I(940, 600), () => false);
        _namedBorrowingWindow = window;
        new LoanDesk(this, _campaign, player.Id).Build(window, shell, partyId);
        window.PopupCentered();
    }

    private static OptionButton CreditPeriods(string name)
    {
        var term = new OptionButton { Name = name, FitToLongestItem = false };
        foreach (var weeks in new[] { NamedBorrowing.ShortWeeks, NamedBorrowing.StandardWeeks, NamedBorrowing.LongWeeks })
            term.AddItem(Loc.Format("named_loan.weeks", weeks), weeks);
        term.Select(1);
        return term;
    }

    // One instance per window. No menu state is copied to the campaign and
    // a stale panel cannot issue orders for the next country or loaded save.
    private sealed class LoanDesk(DealOrForceGame game, Campaign world, int playerId)
    {
        private readonly record struct Provider(int Id, string Tag, string Name, bool Open, float Maximum);
        private const Control.SizeFlags Expand = Control.SizeFlags.ExpandFill;
        private readonly List<Provider> _providers = new();
        private readonly LineEdit _search = new() { Name = "NamedLoanLenderSearch", PlaceholderText = Tr("credit.filter") };
        private readonly OptionButton _lenders = new() { Name = "NamedLoanLender", FitToLongestItem = false };
        private readonly OptionButton _term = CreditPeriods("NamedLoanTerm");
        private readonly OptionButton _plan = new() { Name = "NamedLoanPlan", FitToLongestItem = false };
        private readonly SpinBox _amount = new() { Name = "NamedLoanAmount", MinValue = NamedBorrowing.Minimum,
            MaxValue = 1_000_000, Step = .001, Value = .01 };
        private readonly Label _summary = WrappedUltimatumText("", 14);
        private readonly Label _name = WrappedUltimatumText("", 18);
        private readonly Label _cap = WrappedUltimatumText("", 13);
        private readonly Label _ledger = WrappedUltimatumText("", 13);
        private readonly Label _feedback = WrappedUltimatumText("", 13);
        private Button _all, _eligible, _request, _max, _repay, _payoff;
        private bool _readyOnly;
        private float _balance, _available;
        private int _selected = -1;
        private NamedLoanQuote _quote;
        private (int Lender, float Payment, bool All)? _confirmation;
        private CreditExposure _exposure;
        private int _lastRead = -1;
        private int Target => IsTouchPrimaryUi ? 44 : 36;
        private LoanPlan Plan => (LoanPlan)_plan.GetSelectedId();
        private bool Valid => ReferenceEquals(game._campaign, world) && world.Player?.Id == playerId &&
            !game._observerMode && !world.ObserverMode;

        internal void Build(Window window, VBoxContainer shell, int partyId)
        {
            _ledger.Name = "NamedLoanLedger";
            _ledger.TooltipText = Ui.Tip(Tr("credit.ledger_tip"));
            _ledger.LabelSettings.FontColor = Ui.Colour("text.accent");
            shell.AddChild(_ledger);
            var scroll = new ScrollContainer { SizeFlagsHorizontal = Expand, SizeFlagsVertical = Expand,
                HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
            shell.AddChild(scroll);
            var cols = new GridContainer { Columns = window.Size.X >= 780 ? 2 : 1, SizeFlagsHorizontal = Expand };
            cols.AddThemeConstantOverride("h_separation", 20);
            scroll.AddChild(cols);
            BuildChoices(Column(cols));
            BuildQuote(Column(cols));
            _feedback.Name = "NamedLoanFeedback";
            _feedback.LabelSettings.FontColor = Ui.Colour("text.accent");
            shell.AddChild(_feedback);
            Bind();
            UpdateOffers();
            if (partyId < 0 || _lenders.GetItemIndex(partyId) < 0) return;
            _lenders.Select(_lenders.GetItemIndex(partyId));
            Refresh();
        }

        private static VBoxContainer Column(GridContainer columns)
        {
            var col = new VBoxContainer { SizeFlagsHorizontal = Expand };
            col.AddThemeConstantOverride("separation", 8);
            columns.AddChild(col);
            return col;
        }

        private HBoxContainer Line(VBoxContainer rows, params Control[] children)
        {
            var line = new HBoxContainer { SizeFlagsHorizontal = Expand };
            line.AddThemeConstantOverride("separation", 6);
            rows.AddChild(line);
            foreach (var item in children)
            {
                item.CustomMinimumSize = new(0, Target);
                item.SizeFlagsHorizontal = Expand;
                line.AddChild(item);
            }
            return line;
        }

        private Button Make(string name, string key, Action action, bool primary = false)
        {
            var b = game.ActionButton(key, action, 0, Target, primary);
            b.Name = name;
            b.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            return b;
        }

        private void BuildChoices(VBoxContainer col)
        {
            col.AddChild(Title("credit.provider", 15, Ui.Colour("text.accent")));
            _all = Make("NamedLoanAll", "", () => SwitchFilter(false));
            _eligible = Make("NamedLoanEligible", "", () => SwitchFilter(true));
            Line(col, _all, _eligible);
            Line(col, _search);
            Line(col, _lenders);
            col.AddChild(Title("credit.terms", 15, Ui.Colour("text.accent")));
            foreach (var plan in Enum.GetValues<LoanPlan>()) _plan.AddItem(CreditTermsText.Plan(plan), (int)plan);
            _plan.SizeFlagsStretchRatio = 1.65f;
            Line(col, _plan, _term);
            col.AddChild(WrappedUltimatumText("named_loan.units", 13));
            _max = Make("NamedLoanMax", "credit.maximum", Maximum);
            _amount.SizeFlagsStretchRatio = 1.6f;
            Line(col, _amount, _max);
            col.AddChild(_cap);
            Line(col, Make("NamedLoanRefresh", "credit.refresh", UpdateOffers));
        }

        private void BuildQuote(VBoxContainer col)
        {
            _name.Name = "NamedLoanIdentity";
            _name.LabelSettings.FontColor = Ui.Colour("text.accent");
            col.AddChild(_name);
            _summary.Name = "NamedLoanSummary";
            _summary.LabelSettings.LineSpacing = 3;
            col.AddChild(_summary);
            _request = Make("NamedLoanRequest", "credit.sign", Request, true);
            _repay = Make("NamedLoanRepay", "named_loan.repay", () => Repay(false));
            _payoff = Make("NamedLoanRepayAll", "named_loan.repay_all", () => Repay(true), true);
            Line(col, _request, _repay, _payoff).Name = "NamedLoanActions";
            var note = WrappedUltimatumText("credit.source", 12);
            note.LabelSettings.FontColor = Ui.Colour("text.muted");
            col.AddChild(note);
        }

        private void Bind()
        {
            _search.TextChanged += _ => Filter();
            _lenders.ItemSelected += _ => Refresh();
            _plan.ItemSelected += _ => UpdateOffers();
            _term.ItemSelected += _ => UpdateOffers();
            _amount.ValueChanged += _ => Refresh();
            _search.FocusEntered += () => { if (_providers.Count == 0) UpdateOffers(); };
        }

        private bool Read(Action work)
        {
            if (!Valid) return false;
            if (world.AccessGate.IsHeldByCurrentThread) { work(); return true; }
            if (!world.TryEnterRead(10, requestWindowOnMiss: true)) return false;
            try { work(); return true; }
            finally { world.ExitRead(); }
        }

        private void UpdateOffers()
        {
            _providers.Clear();
            if (!Read(ReadOffers)) { Busy(); return; }
            _providers.Sort(static (a, b) =>
            {
                if (a.Open != b.Open) return a.Open ? -1 : 1;
                if (a.Maximum != b.Maximum) return b.Maximum.CompareTo(a.Maximum);
                int byName = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
                return byName != 0 ? byName : a.Id.CompareTo(b.Id);
            });
            _all.Text = Loc.Format("credit.all", _providers.Count);
            _eligible.Text = Loc.Format("credit.eligible", _providers.Count(x => x.Maximum > 0));
            Filter();
        }

        private void ReadOffers()
        {
            ReadExposure();
            foreach (var n in world.Nations)
            {
                if (n == null || n.Id == playerId) continue;
                bool active = Loan(n.Id) != null;
                if (!active && !NamedBorrowing.IsLender(world, n)) continue;
                var q = active ? default : Preview(n.Id, NamedBorrowing.Minimum);
                string name = Loc.Format(n.Movement == null ? "named_loan.country" : "named_loan.movement", n.DisplayName);
                _providers.Add(new(n.Id, n.Tag, name, active, q.Maximum));
            }
        }

        private void ReadExposure()
        {
            _exposure = CreditExposure.Read(world, playerId);
            _lastRead = world.ElapsedDays;
            _ledger.Text = Loc.Format("credit.ledger", Fmt.Money((float)_exposure.Bilateral),
                Fmt.Money((float)_exposure.Funds), Fmt.Money(world.Player.Treasury));
        }

        private DiplomaticRelation Loan(int other)
        {
            var r = CampaignDiplomacy.Peek(world, playerId, other);
            return r is { LoanOutstanding: > 0f, LoanLender: >= 0 } ? r : null;
        }

        private NamedLoanQuote Preview(int lender, float amount) =>
            NamedBorrowing.Preview(world, playerId, lender, amount, _term.GetSelectedId(), Plan, _exposure);

        private void SwitchFilter(bool eligible)
        {
            _readyOnly = eligible;
            Filter();
        }

        private void Filter()
        {
            int previous = _lenders.Selected >= 0 ? _lenders.GetSelectedId() : -1;
            _lenders.Clear();
            StyleButton(_all, !_readyOnly);
            StyleButton(_eligible, _readyOnly);
            string filter = _search.Text.Trim();
            foreach (var row in _providers)
            {
                if (_readyOnly && row.Maximum <= 0) continue;
                if (!row.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase) &&
                    !row.Tag.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                string prefix = row.Open ? "◆  " : row.Maximum > 0 ? "+  " : "";
                _lenders.AddItem(prefix + row.Name, row.Id);
            }
            if (_lenders.ItemCount > 0) _lenders.Select(Math.Max(0, _lenders.GetItemIndex(previous)));
            Refresh();
        }

        private void Busy()
        {
            _feedback.Text = Tr("named_loan.busy");
            _max.Disabled = _request.Disabled = _repay.Disabled = _payoff.Disabled = true;
        }

        private void Refresh()
        {
            _feedback.Text = _cap.Text = _name.Text = "";
            _confirmation = null;
            _quote = default;
            _balance = _available = 0;
            _selected = _lenders.Selected >= 0 ? _lenders.GetSelectedId() : -1;
            _term.Visible = _plan.Visible = true;
            _repay.Visible = _payoff.Visible = false;
            _request.Visible = true;
            _max.Disabled = _request.Disabled = _repay.Disabled = _payoff.Disabled = true;
            if (_selected < 0) { _summary.Text = Tr("named_loan.no_lender"); return; }
            if (!Read(ReadContract)) Busy();
        }

        private void ReadContract()
        {
            var party = world.NationById(_selected);
            if (party == null) { Busy(); return; }
            if (_lastRead != world.ElapsedDays) ReadExposure();
            _name.Text = DiplomaticBrief.Name(party);
            _available = world.Player.Treasury;
            if (Loan(_selected) is { } loan)
            {
                ShowBalance(party, loan);
                return;
            }
            _quote = Preview(_selected, (float)_amount.Value);
            _summary.Text = CreditTermsText.Offer(world, _quote);
            _request.Disabled = !_quote.CanSign;
            _max.Disabled = _quote.Maximum < NamedBorrowing.Minimum;
            if (_quote.Maximum > 0) _cap.Text = Loc.Format("credit.headroom", Fmt.ContractMoney(_quote.Maximum));
        }

        private void ShowBalance(Nation party, DiplomaticRelation loan)
        {
            bool lending = loan.LoanLender == playerId;
            _balance = loan.LoanOutstanding;
            _term.Visible = _plan.Visible = false;
            _request.Visible = false;
            _repay.Visible = _payoff.Visible = !lending;
            _summary.Text = CreditTermsText.Contract(world, lending ? party : world.Player, loan, lending);
            _cap.Text = CreditTermsText.Plan(loan.Schedule?.Plan ?? LoanPlan.Fixed);
            if (loan.Schedule != null) _cap.Text += "  ·  " + Loc.Format("named_loan.weeks", loan.Schedule.Weeks);
            if (lending) return;
            _repay.Disabled = _amount.Value > Math.Min(_balance, _available);
            _payoff.Disabled = _balance > _available;
            _max.Disabled = MathF.Min(_available, _balance) < NamedBorrowing.Minimum;
        }

        private void Maximum()
        {
            var cap = _balance > 0 ? MathF.Min(_balance, _available) : _quote.Maximum;
            var input = Math.Floor(cap * 1000d + .00001d) / 1000d;
            if (input >= NamedBorrowing.Minimum) _amount.Value = input;
        }

        private void Commit(NamedBorrowingCommand cmd, string success)
        {
            if (!Valid) { Busy(); return; }
            game.CommitImmediateCampaignCommand(cmd);
            _readyOnly = false;
            UpdateOffers();
            _feedback.Text = !cmd.Processed ? Tr("named_loan.sent_host") :
                cmd.Refusal.Length == 0 ? Tr(success) : CreditTermsText.Refused(world, new(cmd.Refusal, 0, 0, 0, 0, 0));
        }

        private void Request()
        {
            if (_quote.CanSign && _selected >= 0)
                Commit(NamedBorrowingCommand.Accept(playerId, _selected, _quote), "named_loan.signed");
        }

        private void Repay(bool all)
        {
            if (_selected < 0 || _balance <= 0) return;
            var payment = all ? _balance : (float)_amount.Value;
            if (payment <= 0f || payment > _balance || payment > _available) return;
            var proposal = (_selected, payment, all);
            if (_confirmation != proposal)
            {
                _confirmation = proposal;
                _feedback.Text = Loc.Format("named_loan.confirm_repay", Fmt.ContractMoney(payment));
                return;
            }
            Commit(new NamedBorrowingCommand { IssuerId = playerId, LenderId = _selected,
                Amount = payment, IsRepayment = true, ExpectedOutstanding = _balance }, "named_loan.paid");
        }
    }
}
