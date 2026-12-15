using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DealOrForce.Simulation;

namespace DealOrForce.Tools;

/// <summary>Opt-in only. One row per pledge, including warm-up and governments
/// which later fell. Fiscal accounts are end-of-tick observations. The mandate's
/// own baseline, target and review record decide the verdict, never this observer.</summary>
internal sealed class MandateObserver
{
    private readonly Dictionary<int, int> _seen = new();
    private readonly Dictionary<int, Pledge> _active = new();
    private readonly List<Pledge> _ledger = new();

    private readonly record struct Accounts(float Debt, float Gdp, float Treasury, AiFiscalAssessment Fiscal)
    {
        public static Accounts Read(Campaign c, Nation n) =>
            new(n.PublicDebt, n.Gdp, n.Treasury, AiFiscalPolicy.Assess(c, n, c.Defines.AiTreasuryFloor));

        public bool Valid => Fiscal.Reason != AiFiscalReason.InvalidAccounts && Gdp > 0;
        public string Csv() => Format($"{Debt:R},{Gdp:R},{Treasury:R},{Fiscal.Reserve:R},{Fiscal.WeeklyBalance:R},{Fiscal.Arrears:R},{Fiscal.Reason}");
    }

    private sealed class Pledge
    {
        public int NationId, PersonId, Start, Due, Day, Review;
        public string Tag, Goal, Party, Outcome = "active";
        public float Baseline, Target, LastValue, Price;
        public bool Carried, Met, PriorMet;
        public Accounts Opening, Closing;
        public bool Comparable => !Carried && Opening.Valid && Closing.Valid;

        // Average the two possible orders of replacing debt D and GDP Y in D/Y.
        // The two contributions sum to the change in the ratio (percentage points).
        public (double Debt, double Gdp) Effects()
        {
            double d0 = Math.Max(0, Opening.Debt), d1 = Math.Max(0, Closing.Debt);
            double a = 1d / Math.Max(.01f, Opening.Gdp), b = 1d / Math.Max(.01f, Closing.Gdp);
            return (50d * (d1 - d0) * (a + b), 50d * (d1 + d0) * (b - a));
        }

        public string Csv()
        {
            var effects = Effects();
            string deltas = Comparable ? Format($"{effects.Debt:F6},{effects.Gdp:F6}") : ",";
            return Format($"{NationId},{Quote(Tag)},{PersonId},{Quote(Party)},{Goal},{Start},{Due},{Day},{Outcome},{Carried},{Baseline:R},{Target:R},{LastValue:R},{Review},{PriorMet},{Met},{Price:R},{Opening.Csv()},{Closing.Csv()},{deltas}");
        }
    }

    public MandateObserver(Campaign c) => Collect(c, initial: true);
    public void Observe(Campaign c) => Collect(c, initial: false);

    private void Collect(Campaign c, bool initial)
    {
        foreach (var n in c.Nations)
        {
            if (PoliticalCareers.Mandate(c, n) is not { } m) continue;
            int total = m.Kept + m.Broken + m.Interrupted;
            if (initial) _seen[n.Id] = total;
            if (!m.Active && _seen.GetValueOrDefault(n.Id) == total) continue;
            if (!_active.TryGetValue(n.Id, out var item))
            {
                item = new Pledge
                {
                    NationId = n.Id, Tag = n.Tag, PersonId = m.PersonId, Party = m.PartyId, Goal = m.Goal,
                    Start = m.StartDay, Due = m.DueDay, Baseline = m.Baseline, Target = m.Target,
                    Carried = initial || !m.Active, Review = -1, Opening = Accounts.Read(c, n),
                    Price = initial ? 0f : Math.Clamp(c.Defines.MandateOrganisationCost, 0f, 1f)
                };
                _ledger.Add(item);
                _active.Add(n.Id, item);
            }
            if (item.Review != m.LastReviewDay)
            {
                item.PriorMet = item.Met;
                item.Met = m.MetAtReview;
                item.Review = m.LastReviewDay;
                item.LastValue = m.LastValue;
            }
            if (m.Active) continue;
            item.Outcome = m.LastOutcome;
            item.Day = c.ElapsedDays;
            item.Closing = Accounts.Read(c, n);
            _active.Remove(n.Id);
            _seen[n.Id] = total;
        }
    }

    public void Print(Campaign c, string path)
    {
        foreach (var (id, p) in _active)
        {
            p.Closing = Accounts.Read(c, c.NationById(id));
            p.Day = c.ElapsedDays;
        }
        Console.WriteLine($"MANDATE_TRACK observed={_ledger.Count} active={_active.Count} carried={_ledger.Count(p => p.Carried)} includes_warmup=true");
        foreach (var g in _ledger.Where(p => p.Outcome != "active").GroupBy(p => p.Goal + "_" + p.Outcome).OrderBy(g => g.Key, StringComparer.Ordinal))
            Console.WriteLine($"MANDATE_OUTCOME {g.Key}={g.Count()}");
        foreach (var g in _ledger.GroupBy(p => p.Goal).OrderBy(g => g.Key, StringComparer.Ordinal))
            Console.WriteLine(Format($"MANDATE_PRIORITY goal={g.Key} started={g.Count(p => !p.Carried)} pending={g.Count(p => p.Outcome == "active")} organisation_pp={100d * g.Sum(p => (double)p.Price):F2}"));
        var failed = _ledger.Where(p => p.Goal == "debt" && p.Outcome == "broken").ToArray();
        var rows = failed.Where(p => p.Comparable).ToArray();
        int debtUp = rows.Count(p => p.Closing.Debt > p.Opening.Debt);
        int down = rows.Count(p => p.Closing.Gdp < p.Opening.Gdp);
        int both = rows.Count(p => p.Closing.Debt > p.Opening.Debt && p.Closing.Gdp < p.Opening.Gdp);
        Console.WriteLine($"MANDATE_DEBT broken={failed.Length} comparable={rows.Length} debt_up_only={debtUp - both} gdp_down_only={down - both} both={both} neither={rows.Length - debtUp - down + both} met_last_but_not_sustained={failed.Count(p => p.Met)}");
        if (rows.Length > 0)
        {
            Console.WriteLine(Format($"MANDATE_DEBT_EFFECT mean_debt_pp={rows.Average(p => p.Effects().Debt):F4} mean_gdp_pp={rows.Average(p => p.Effects().Gdp):F4}"));
            Console.WriteLine($"MANDATE_DEBT_CASH below_reserve_start={rows.Count(p => p.Opening.Treasury < p.Opening.Fiscal.Reserve)} below_reserve_end={rows.Count(p => p.Closing.Treasury < p.Closing.Fiscal.Reserve)} deficit_end={rows.Count(p => p.Closing.Fiscal.WeeklyBalance < 0)} arrears_end={rows.Count(p => p.Closing.Fiscal.Arrears > 0)}");
        }
        if (path is null) return;
        using var output = new StreamWriter(path, false, new UTF8Encoding(false));
        output.WriteLine("nation_id,tag,person_id,party,goal,start_day,due_day,observed_until,outcome,carried,baseline,target,last_value,last_review,met_prior,met_last,organisation_cost,debt_start,gdp_start,treasury_start,reserve_start,weekly_balance_start,arrears_start,fiscal_start,debt_end,gdp_end,treasury_end,reserve_end,weekly_balance_end,arrears_end,fiscal_end,debt_effect_pp,gdp_effect_pp");
        foreach (var p in _ledger) output.WriteLine(p.Csv());
    }

    private static string Quote(string value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
    private static string Format(FormattableString line) => FormattableString.Invariant(line);
}
