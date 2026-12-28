using System;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// A country's alerts read as matters: how bad each one is today, and one sentence on why it
/// counts now. The alert itself (CampaignAlerts) says what there is; this says what it costs to
/// leave it, in the country's own figures. Reads the campaign and changes nothing.
/// </summary>
public static class PlayerMatters
{
    /// <summary>An alert with its place in the ranking and the sentence that goes under its title.</summary>
    public sealed record Entry(CampaignAlert Alert, Matter Matter, string Title, string Why);

    /// <summary>The family of an alert: what stands before the colon in its id.</summary>
    public static string FamilyOf(string alertId)
    {
        var colon = alertId.IndexOf(':');
        return colon > 0 ? alertId[..colon] : alertId;
    }

    public static Entry Of(Campaign c, Nation n, CampaignAlert alert, int daysLeft)
    {
        var family = FamilyOf(alert.Id);
        if (family == "war") return War(c, n, alert, daysLeft, CapitalPeril.Of(c, n));
        var key = family;
        var severity = alert.Group switch
        {
            CampaignAlertGroup.Must => 0.9f, CampaignAlertGroup.Should => 0.6f,
            CampaignAlertGroup.Important => 0.5f, _ => 0.3f
        };
        var why = daysLeft >= 0 ? Deadline(family, daysLeft) : "";
        switch (family)
        {
            case "event":
            case "ultimatum":
            case "peace":
            case "deal":
            case "assistance":
            case "vote":
            case "election_calendar":
                severity = 0.6f;
                break;
            case "nuclear_struck":
            case "election_handover":
            case "military_plot":
                severity = 1f;
                break;
            case "promise":
                severity = alert.Situation is { Priority: SituationPriority.Opportunity } ? 0.1f : 0.6f;
                break;
            case "financing":
                Finances(c, n, ref severity, ref why);
                break;
            case "debt_distress":
                severity = n.DebtCondition switch { DebtCondition.Default => 1f, DebtCondition.Insolvent => 0.9f, _ => 0.55f };
                Finances(c, n, ref severity, ref why, keepSeverity: true);
                break;
            case "construction_frozen":
                severity = 0.7f;
                why = Loc.Format("matter.why.construction_frozen", ConstructionQueue.Sites(c, n).Count);
                break;
            case "unassigned_divisions":
                UnassignedDivisions(c, n, ref severity, ref why);
                break;
            case "supply":
                Supply(c, n, ref severity, ref why);
                break;
            case "active_battles":
            {
                var battles = c.Battles.Count(b => !b.Ended && (b.AttackerId == n.Id || b.DefenderId == n.Id));
                severity = Math.Clamp(battles / 6f, 0.2f, 1f);
                why = Loc.Format("matter.why.battles", battles);
                break;
            }
            case "standoff":
                if (c.NationById(alert.TargetId) is { } rival && CampaignDiplomacy.Peek(c, n.Id, rival.Id) is { } hot)
                {
                    severity = Math.Clamp(hot.Tension / 100f, 0f, 1f);
                    if (why.Length == 0) why = Loc.Format("matter.why.standoff", hot.Tension.ToString("0", Loc.Culture));
                }
                break;
            case "shortage":
                if (alert.Situation?.Good is { } good && n.Market.TryGetValue(good, out var quote))
                {
                    severity = Math.Clamp(1f - quote.Satisfaction, 0f, 1f);
                    why = Loc.Format("matter.why.shortage", Fmt.Percent(Math.Clamp(quote.Satisfaction, 0f, 1f)));
                }
                break;
            case "research_idle":
                if (Delegation.Holds(n, Delegation.Research)) { key = "research_idle.delegated"; severity = 0.2f; }
                else severity = 0.6f;
                why = Loc.Format("matter.why.research_idle", ResearchSystem.AvailableTo(c, n).Count());
                break;
            case "cabinet_vacancies":
            {
                var posts = Math.Max(1, Rulers.AllPortfolios.Count);
                var empty = Rulers.AllPortfolios.Count(p => !n.Cabinet.ContainsKey(p.Id));
                severity = Math.Clamp(empty / (float)posts, 0f, 1f);
                why = Loc.Format("matter.why.cabinet", empty, posts);
                break;
            }
            case "available_decisions":
            {
                var ready = DecisionCatalog.All.FirstOrDefault(d => DecisionCatalog.BlockReason(c, n, d).Length == 0);
                severity = 0.5f;
                if (!string.IsNullOrEmpty(ready.Name)) why = Loc.Format("matter.why.decision", Loc.Get(ready.Name));
                break;
            }
            case "unspent_pp":
                severity = Math.Clamp((n.PoliticalPoints - 60f) / 140f, 0.1f, 1f);
                why = Loc.Format("matter.why.unspent_pp", n.PoliticalPoints.ToString("0", Loc.Culture));
                break;
            case "unspent_army_xp":
                severity = Math.Clamp((n.ArmyExperience - 35f) / 100f, 0.1f, 1f);
                why = Loc.Format("matter.why.unspent_xp", n.ArmyExperience.ToString("0", Loc.Culture));
                break;
        }
        return new(alert, new(alert.Id, key, severity, daysLeft), alert.Title,
            string.IsNullOrWhiteSpace(why) ? alert.Summary ?? "" : why);
    }

    /// <summary>What happens when the days run out. A dated matter always says so.</summary>
    public static string Deadline(string family, int daysLeft)
    {
        var key = "matter.after." + family;
        return Loc.Format(Loc.Has(key) ? key : "matter.after.other", daysLeft);
    }

    internal static Entry War(Campaign c, Nation n, CampaignAlert alert, int daysLeft, CapitalPeril.Reading peril)
    {
        StrategicWar war = null;
        var open = Warfare.OpenWars(c);
        for (var i = 0; i < open.Count && war is null; i++)
            if (open[i].Id == alert.TargetId) war = open[i];
        if (war is null)
            return new(alert, new(alert.Id, "war.even", 0.3f, daysLeft), alert.Title, alert.Summary ?? "");

        if (alert.GovernmentReviewDays > 0)
            return new(alert, new(alert.Id, "war.capital_lost", 1f, alert.GovernmentReviewDays), alert.Title, alert.Summary);

        var score = war.IsAttacking(n.Id) ? war.WarScore : -war.WarScore;
        var points = score.ToString("+0;−0;0", Loc.Culture);
        var threatened = peril.Danger > 0f && war.EnemiesOf(n.Id).Contains(peril.EnemyId);
        string key, why;
        float severity;
        if (threatened && peril.Fallen)
        {
            key = "war.capital_lost";
            severity = 1f;
            why = Loc.Format("matter.why.war_capital_lost", CountryNames.Capital(n), points);
        }
        else if (threatened)
        {
            key = "war.capital_danger";
            severity = peril.Danger;
            why = Loc.Format("matter.why.war_capital_danger", CountryNames.Capital(n), peril.Provinces, points);
        }
        else if (score <= -8f)
        {
            key = "war.losing";
            severity = Math.Clamp(-score / 60f, 0.1f, 1f);
            why = Loc.Format("matter.why.war_losing", points, Fmt.People(war.IsAttacking(n.Id) ? war.AttackerLosses : war.DefenderLosses));
        }
        else if (score >= 25f)
        {
            key = "war.winning";
            severity = Math.Clamp(score / 100f, 0f, 1f);
            why = Loc.Format("matter.why.war_winning", points);
        }
        else
        {
            key = "war.even";
            severity = 0.4f;
            why = Loc.Format("matter.why.war_even", points, Math.Max(0, c.ElapsedDays - war.StartedDay));
        }
        var name = WarNames.Of(c, war);
        return new(alert, new(alert.Id, key, severity, daysLeft), string.IsNullOrWhiteSpace(name) ? alert.Title : name, why);
    }

    private static void Finances(Campaign c, Nation n, ref float severity, ref string why, bool keepSeverity = false)
    {
        var sheet = SovereignBalanceSheet.Read(c, n);
        var revenue = MathF.Max(0.0001f, sheet.RevenuePerWeek);
        float own;
        if (sheet.FundingGapAtCurrentLimits > 0.000001f)
        {
            own = 0.7f + 0.3f * Math.Clamp(sheet.FundingGapAtCurrentLimits / revenue, 0f, 1f);
            why = Loc.Format("matter.why.money_gap", Fmt.Money(sheet.FundingGapAtCurrentLimits));
        }
        else if (sheet.Arrears > 0.000001f)
        {
            own = 0.55f + 0.45f * Math.Clamp(sheet.Arrears / (revenue * 4f), 0f, 1f);
            why = Loc.Format("matter.why.money_arrears", Fmt.Money(sheet.Arrears));
        }
        else if (sheet.CashRunwayWeeks is { } weeks)
        {
            own = Math.Clamp(1f - weeks / MathF.Max(1f, c.Defines.SituationCashRunwayWeeks * 2f), 0.1f, 1f);
            why = Loc.Format("matter.why.money_runway", weeks.ToString("0.0", Loc.Culture), Fmt.MoneyDelta(sheet.BudgetBalance));
        }
        else
        {
            own = severity;
            why = Loc.Format("matter.why.money_interest", Fmt.Money(sheet.InterestPerWeek), Fmt.Percent(sheet.ServiceRatio));
        }
        if (!keepSeverity) severity = own;
    }

    private static void UnassignedDivisions(Campaign c, Nation n, ref float severity, ref string why)
    {
        int idle = 0, all = 0;
        for (var i = 0; i < c.Armies.Count; i++)
        {
            var army = c.Armies[i];
            if (army.NationId != n.Id) continue;
            all++;
            if (army.FrontLineId < 0 && army.AssignedWarId < 0 && !army.DirectOrder && !army.Training && !army.InBattle) idle++;
        }
        severity = Math.Clamp(idle / (float)Math.Max(1, all), 0.1f, 1f);
        why = Loc.Format("matter.why.unassigned", idle, all);
    }

    private static void Supply(Campaign c, Nation n, ref float severity, ref string why)
    {
        int cut = 0, all = 0;
        var lowest = 1f;
        for (var i = 0; i < c.Armies.Count; i++)
        {
            var army = c.Armies[i];
            if (army.NationId != n.Id) continue;
            all++;
            if (army.CutOff) cut++;
            if (army.SupplyLevel < lowest) lowest = army.SupplyLevel;
        }
        severity = Math.Clamp(cut / (float)Math.Max(1, all) * 2f + (1f - lowest) * 0.5f, 0.1f, 1f);
        why = Loc.Format("matter.why.supply", cut, Fmt.Percent(Math.Clamp(lowest, 0f, 1f)));
    }
}
