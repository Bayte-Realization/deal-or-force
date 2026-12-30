using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// What a delegated treasury spends on each line, as a share of output, when it can afford to.
    /// Moved towards a step at a time and only while the month still closes at the treasury's aim;
    /// a line the player already set higher is kept as long as it is paid for.
    /// </summary>
    public float StaffHealthTarget { get; set; } = 0.035f;
    public float StaffEducationTarget { get; set; } = 0.045f;
    /// <summary>The education target while literacy is under the AI's maturity line (0.72).</summary>
    public float StaffEducationCatchUp { get; set; } = 0.062f;
    public float StaffInfrastructureTarget { get; set; } = 0.032f;
    public float StaffResearchTarget { get; set; } = 0.018f;
    /// <summary>The research target of a literate country (literacy 0.85 and above).</summary>
    public float StaffResearchMatureTarget { get; set; } = 0.030f;
    /// <summary>Welfare above its neutral rate while the country is unsettled.</summary>
    public float StaffWelfareUnrestTopUp { get; set; } = 0.025f;
    /// <summary>The share of each spending target a squeezed treasury still keeps (welfare keeps four fifths of neutral).</summary>
    public float StaffSpendingFloorShare { get; set; } = 0.5f;
    /// <summary>One move of a delegated treasury: this much of one line's rate.</summary>
    public float StaffRateStep { get; set; } = 0.005f;
    /// <summary>Moves a delegated treasury makes in a month, all lines together.</summary>
    public int StaffMonthlyMoves { get; set; } = 12;
    /// <summary>Moves one line may take in a month, so the budget changes as a budget does and not overnight.</summary>
    public int StaffMovesPerLine { get; set; } = 3;
}

/// <summary>One line a delegated treasury moved on its last month.</summary>
public sealed class TreasuryMove
{
    public string Line = "";
    public float From;
    public float To;
}

public sealed partial class Nation
{
    /// <summary>What a delegated treasury changed on its last month, line by line: the budget screen shows it.</summary>
    public List<TreasuryMove> TreasuryMoves = new();

    /// <summary>The day of that month, or -1 before the treasury's first.</summary>
    public int TreasuryMonthDay = -1;

    /// <summary>
    /// What the treasury aimed the month's balance at: "short" (bills to pay or debt in trouble),
    /// "rebuild" (reserves under comfort), "war_chest" (a war spent from reserves), "spend_down"
    /// (reserves past comfort handed back) or "steady".
    /// </summary>
    public string TreasuryAim = "";
}

/// <summary>
/// The delegated treasury: a finance minister who sets every tax and every spending line.
///
/// It used to be the month every computer government keeps (GovernTheBudget), and that month waits
/// for the money to run out: it raised the income tax, the consumption tax and the tax on firms
/// when the treasury ran short, cut welfare when broke, and never touched health, roads, research,
/// the payroll levy, royalties or state enterprise at all. A player who handed the treasury over
/// watched nothing move for years (4 December 2026) and read it, fairly, as a switch that did
/// nothing.
///
/// So the delegated treasury runs a budget, by the same rules and through the same lines:
///
///   - the army costs what the situation is worth - war, threat or peace - by the rule every
///     government keeps;
///   - the month aims at a BALANCE: a surplus while bills are owed or reserves are thin, the
///     reserves spent down over years when they are past comfort or a war needs them, nothing
///     either way otherwise;
///   - short of it, it raises the tax that costs least for what it brings in (the consumption tax
///     before the income tax, the tax on firms last) up to comfort, then trims spending above its
///     norms, then to its floors, and only then taxes past comfort - and an unsettled country
///     that can still pay its way is cut, not taxed;
///   - past it, it shares the surplus: a step towards its norms (welfare first in unrest, then
///     health, schools, roads and research), then a step off the most damaging tax, and so on -
///     each step kept only while the month still closes at the aim;
///   - a step at a time (StaffRateStep, StaffMovesPerLine) so the budget changes as a budget does;
///   - and it writes down what it moved (TreasuryMoves), so the screen can say so.
///
/// It never touches the central bank's key rate: that is the bank's, or the player's if they took it.
/// The computer's own governments keep GovernTheBudget, which the world is balanced on.
/// </summary>
public static partial class AiStatecraft
{
    internal static void RunTheTreasury(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null || nation.Gdp <= 0f || !float.IsFinite(nation.Gdp)) return;
        var fiscal = AiFiscalPolicy.Assess(campaign, nation, campaign.Defines.AiTreasuryFloor);
        if (fiscal.Reason == AiFiscalReason.InvalidAccounts) { Count("treasury_invalid_accounts"); return; }
        if (PoliticalCareers.Mandate(campaign, nation) is { Active: true, Goal: "debt" } && !AiFiscalPolicy.AtWar(campaign, nation))
        {
            PoliticalMandates.PayDownDebt(campaign, nation, fiscal);
            fiscal = AiFiscalPolicy.Assess(campaign, nation, campaign.Defines.AiTreasuryFloor);
        }
        var month = new TreasuryMonth(campaign, nation, fiscal);
        month.Run();
        Count("treasury_month_" + nation.TreasuryAim);
    }

    /// <summary>One month of a delegated treasury: its aim, its norms, and the steps it takes towards both.</summary>
    private sealed class TreasuryMonth
    {
        private const float Epsilon = 0.00005f;

        private readonly Campaign _campaign;
        private readonly Nation _nation;
        private readonly Defines _d;
        private readonly AiFiscalAssessment _fiscal;
        private readonly bool _atWar, _threatened, _unrest;
        private readonly float _weeklyOutput, _step, _incomeNeutral;
        private readonly int _perLine;
        private readonly List<BudgetLine> _lines = new(BudgetCore.FiscalLines);
        private readonly List<BudgetLine> _taxes = new();
        private readonly List<(BudgetLine Line, float Target, float Floor)> _norms = new();
        private readonly Dictionary<string, int> _moves = new(StringComparer.OrdinalIgnoreCase);
        private float _aim, _tolerance;
        private string _aimKey = "steady";

        public TreasuryMonth(Campaign campaign, Nation nation, AiFiscalAssessment fiscal)
        {
            _campaign = campaign;
            _nation = nation;
            _d = campaign.Defines;
            _fiscal = fiscal;
            _atWar = AiFiscalPolicy.AtWar(campaign, nation);
            _threatened = !_atWar && (nation.WarPlanTargetId >= 0 || Threatened(campaign, nation));
            _unrest = nation.Stability < _d.AiStabilityConcern || RadicalismCore.NeedsAttention(campaign, nation);
            _weeklyOutput = nation.Gdp / 52f;
            _step = M.Clamp(_d.StaffRateStep, 0.001f, 0.05f);
            _perLine = Math.Max(1, _d.StaffMovesPerLine);
            _incomeNeutral = BudgetCore.Find("income_tax")?.Neutral ?? 0.22f;
            foreach (var line in _lines)
                if (line.Side == BudgetSide.Revenue && line.Charge == BudgetBasis.Output) _taxes.Add(line);
        }

        public void Run()
        {
            var before = new float[_lines.Count];
            for (var i = 0; i < _lines.Count; i++) before[i] = Rate(_lines[i]);

            SetTheArmy();
            SetTheAim();
            SetTheNorms();

            // An unsettled country that can still pay its way is cut, not taxed.
            var taxable = !(_nation.Stability < _d.StaffTaxStabilityFloor && _fiscal.CanSpend);
            // A surplus is shared: a step towards the norms, then a step of relief, and so on.
            var spendFirst = true;
            for (var move = Math.Max(0, _d.StaffMonthlyMoves); move > 0; move--)
            {
                var balance = Balance();
                if (balance < _aim - _tolerance)
                {
                    // Taxes to comfort before the player's own priorities are touched; then spending
                    // above its norm, then to its floor; only then taxes past comfort.
                    if (taxable && RaiseTax(ComfortCap)) continue;
                    if (Cut(toFloor: false)) continue;
                    if (Cut(toFloor: true)) continue;
                    if (taxable && RaiseTax(HardCap)) continue;
                    break;
                }
                if (balance > _aim + _tolerance && (spendFirst ? Spend() || LowerTax() : LowerTax() || Spend()))
                {
                    spendFirst = !spendFirst;
                    continue;
                }
                break;
            }

            WriteDown(before);
        }

        // ---------------------------------------------------------------- the month's settings

        /// <summary>The army, by the rule every government keeps.</summary>
        private void SetTheArmy()
        {
            if (BudgetCore.Find("armed_forces") is not { PlayerSet: true } army) return;
            if (TreasuryInstructions.Protected(_campaign, _nation, army.Id)) return;
            var target = _atWar ? _d.AiWartimeMilitarySpending
                : _threatened ? _d.AiTenseMilitarySpending : _d.AiPeacetimeMilitarySpending;
            BudgetCore.SetRate(_nation, army, M.Lerp(Rate(army), target, 0.35f));
        }

        /// <summary>The weekly balance the month aims at, and the band around it that counts as there.</summary>
        private void SetTheAim()
        {
            var spending = MathF.Max(0.0001f, BudgetCore.Evaluate(_nation, _weeklyOutput, _atWar).Expenses);
            var comfort = _nation.Gdp * _d.AiTreasuryComfort;
            var highDebt = _nation.Gdp > 0f && _nation.PublicDebt > _nation.Gdp * 0.85f;
            if (!_fiscal.CanSpend || _nation.DebtCondition != DebtCondition.Current)
                (_aim, _aimKey) = (spending * (highDebt ? 0.06f : 0.04f), "short");
            else if (_nation.Treasury < comfort)
                (_aim, _aimKey) = (spending * (highDebt ? 0.04f : 0.025f), "rebuild");
            else if (highDebt)
                (_aim, _aimKey) = (spending * 0.02f, "steady");
            else if (_atWar)
                (_aim, _aimKey) = (-MathF.Min(spending * 0.15f, _nation.Treasury / 104f), "war_chest");
            else
            {
                var spendDownCap = _nation.Treasury > comfort * 1.6f ? 0.08f : 0.05f;
                _aim = -MathF.Min(spending * spendDownCap, (_nation.Treasury - comfort) / 130f);
                _aimKey = _aim < -spending * 0.005f ? "spend_down" : "steady";
            }
            if (!_atWar && !_unrest && PoliticalMandates.ProtectBalance(_campaign, _nation) &&
                _aim < spending * .02f)
                (_aim, _aimKey) = (spending * .02f, "steady");
            _tolerance = spending * 0.01f;
        }

        /// <summary>Spending norms, in the order a surplus is spent on them (a deficit cuts them in reverse).</summary>
        private void SetTheNorms()
        {
            var floorShare = M.Clamp(_d.StaffSpendingFloorShare, 0f, 1f);
            if (BudgetCore.Find("welfare") is { } welfare)
                Norm("welfare", welfare.Neutral + (_unrest ? _d.StaffWelfareUnrestTopUp : 0f), welfare.Neutral * 0.8f);
            var education = _nation.Literacy < 0.72f ? _d.StaffEducationCatchUp : _d.StaffEducationTarget;
            if (_nation.Literacy < 0.72f) Norm("education", education, education * floorShare);
            Norm("health_care", _d.StaffHealthTarget, _d.StaffHealthTarget * floorShare);
            if (_nation.Literacy >= 0.72f) Norm("education", education, education * floorShare);
            var infraTarget = _d.StaffInfrastructureTarget + (_nation.ShortageIndex > 0.15f ? 0.008f : 0f);
            Norm("infrastructure", infraTarget, _d.StaffInfrastructureTarget * floorShare);
            var research = _nation.Literacy >= 0.85f ? _d.StaffResearchMatureTarget : _d.StaffResearchTarget;
            Norm("research", research, research * floorShare);
        }

        private void Norm(string id, float target, float floor)
        {
            if (BudgetCore.Find(id) is not { PlayerSet: true, Side: BudgetSide.Expense } line || BudgetCore.IsKeyRate(line)) return;
            if (TreasuryInstructions.Protected(_campaign, _nation, line.Id)) return;
            _norms.Add((line, M.Clamp(target, line.Minimum, line.Maximum),
                M.Clamp(MathF.Min(floor, target), line.Minimum, line.Maximum)));
        }

        // ---------------------------------------------------------------- the moves

        /// <summary>The tax that costs least for what it raises, below the cap: tried, priced, kept.</summary>
        private bool RaiseTax(Func<BudgetLine, float> cap)
        {
            BudgetLine best = null;
            var bestPrice = float.MaxValue;
            var start = Balance();
            foreach (var tax in _taxes)
            {
                var rate = Rate(tax);
                var ceiling = MathF.Max(cap(tax), Floor(tax));
                if (!CanMove(tax) || rate >= ceiling - Epsilon) continue;
                BudgetCore.SetRate(_nation, tax, MathF.Min(ceiling, rate + _step));
                var raised = Balance() - start;
                BudgetCore.SetRate(_nation, tax, rate);
                if (raised <= 0f) continue;
                var price = Harm(tax, rate + _step) * _step / raised;
                if (price < bestPrice) (bestPrice, best) = (price, tax);
            }
            return best is not null && Shift(best, MathF.Min(MathF.Max(cap(best), Floor(best)), Rate(best) + _step));
        }

        /// <summary>
        /// The tax that does most harm, above its floor - kept only while the month still closes at
        /// the aim, so relief never has to be taken back by a rise.
        /// </summary>
        private bool LowerTax()
        {
            BudgetLine worst = null;
            var worstHarm = float.MinValue;
            foreach (var tax in _taxes)
            {
                var rate = Rate(tax);
                if (!CanMove(tax) || rate <= Floor(tax) + Epsilon) continue;
                // The consumption tax before the income tax at neutral: relief a household feels.
                var harm = Harm(tax, rate);
                if (tax.Id == "income_tax" && rate <= _incomeNeutral) harm *= 0.5f;
                if (harm > worstHarm) (worstHarm, worst) = (harm, tax);
            }
            return worst is not null && Keep(worst, MathF.Max(Floor(worst), Rate(worst) - _step));
        }

        /// <summary>Spending towards its norm, kept only while the month still closes at the aim.</summary>
        private bool Spend()
        {
            foreach (var (line, target, _) in _norms)
                if (CanMove(line) && Rate(line) < target - Epsilon && Keep(line, MathF.Min(target, Rate(line) + _step)))
                    return true;
            return false;
        }

        /// <summary>A cut, from the last norm to the first: down to the norm, or down to the floor.</summary>
        private bool Cut(bool toFloor)
        {
            for (var i = _norms.Count - 1; i >= 0; i--)
            {
                var (line, target, floor) = _norms[i];
                var limit = toFloor ? floor : target;
                if (CanMove(line) && Rate(line) > limit + Epsilon && Shift(line, MathF.Max(limit, Rate(line) - _step)))
                    return true;
            }
            return false;
        }

        // ---------------------------------------------------------------- what the moves rest on

        private float Rate(BudgetLine line) => BudgetCore.RateOf(_nation, line);
        private float Balance() => BudgetCore.Evaluate(_nation, _weeklyOutput, _atWar).Balance;
        private bool CanMove(BudgetLine line) => _moves.GetValueOrDefault(line.Id) < _perLine;
        private void Moved(BudgetLine line) => _moves[line.Id] = _moves.GetValueOrDefault(line.Id) + 1;

        /// <summary>Move a line, and count it if it moved.</summary>
        private bool Shift(BudgetLine line, float to)
        {
            var from = Rate(line);
            BudgetCore.SetRate(_nation, line, to);
            if (MathF.Abs(Rate(line) - from) < Epsilon) return false;
            Moved(line);
            return true;
        }

        /// <summary>Move a line only if the month still closes at the aim afterwards.</summary>
        private bool Keep(BudgetLine line, float to)
        {
            var from = Rate(line);
            BudgetCore.SetRate(_nation, line, to);
            if (MathF.Abs(Rate(line) - from) >= Epsilon && Balance() >= _aim - _tolerance) { Moved(line); return true; }
            BudgetCore.SetRate(_nation, line, from);
            return false;
        }

        private float Floor(BudgetLine tax) => tax.Id == "income_tax" ? MathF.Max(tax.Minimum, _d.AiMinimumTaxRate) : tax.Minimum;

        private float ComfortCap(BudgetLine tax) => tax.Id switch
        {
            "income_tax" => MathF.Min(tax.ResentedAbove > 0f ? tax.ResentedAbove : 1f, _incomeNeutral + 0.06f),
            "value_added_tax" => _d.AiConsumptionTaxCeiling,
            "corporate_tax" => _d.AiCorporateTaxCeiling,
            _ => tax.ResentedAbove > 0f ? tax.ResentedAbove : tax.Neutral + (tax.Maximum - tax.Neutral) * 0.25f
        };

        private float HardCap(BudgetLine tax) => tax.Id == "income_tax"
            ? _d.AiMaximumTaxRate
            : MathF.Min(tax.Maximum, ComfortCap(tax) * 1.5f);

        /// <summary>
        /// What a tax costs the country per point, read from its own line: growth, and living,
        /// radicalism and stability weighted ten times (thirty in unrest) - the consumption tax
        /// costs no growth but is felt in every shop - plus what resentment adds past its threshold.
        /// </summary>
        private float Harm(BudgetLine tax, float rate)
        {
            var social = MathF.Max(0f, -tax.Living) + MathF.Max(0f, tax.Radicalism) + MathF.Max(0f, -tax.Stability);
            if (tax.ResentedAbove > 0f && rate >= tax.ResentedAbove)
                social += MathF.Max(0f, -tax.ResentedLiving) + MathF.Max(0f, tax.ResentedRadicalism);
            return MathF.Max(0f, -tax.Growth) + social * (_unrest ? 30f : 10f) + 0.001f;
        }

        /// <summary>Every line that moved, for the budget screen, and the aim it moved for.</summary>
        private void WriteDown(float[] before)
        {
            _nation.TreasuryMoves.Clear();
            for (var i = 0; i < _lines.Count; i++)
            {
                var now = Rate(_lines[i]);
                if (MathF.Abs(now - before[i]) >= 0.0005f)
                    _nation.TreasuryMoves.Add(new TreasuryMove { Line = _lines[i].Id, From = before[i], To = now });
            }
            _nation.TreasuryMonthDay = _campaign.ElapsedDays;
            _nation.TreasuryAim = _aimKey;
            if (_nation.TreasuryMoves.Count > 0)
                DiagnosticLogs.Write("orders", $"TREASURY nation={_nation.Tag} aim={_aimKey} moves={_nation.TreasuryMoves.Count}");
        }
    }
}
