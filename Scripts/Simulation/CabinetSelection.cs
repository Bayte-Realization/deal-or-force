using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>Choose among vacancies using the modifiers that will actually enter the country's totals.</summary>
internal static class CabinetSelection
{
    internal static (CabinetPortfolioDefinition Office, CabinetOptionDefinition Candidate) Choose(Campaign c, Nation n)
    {
        var mandate = PoliticalCareers.Mandate(c, n);
        var priority = mandate is { Active: true } && mandate.PersonId == PoliticalCareers.Incumbent(c, n)
            ? mandate.Goal : "";
        var debt = Math.Clamp(CountryConditions.DebtRatio(n), 0f, 1.5f);
        var work = CountryConditions.Unemployment(c, n);
        var unrest = Math.Clamp((.65f - n.Stability) / .4f, 0f, 1f);
        var poverty = Math.Clamp((.6f - n.StandardOfLiving) / .4f, 0f, 1f);
        var fiscal = debt + (n.WeeklyBalance < 0 ? .4f : 0f) + (priority == "debt" ? 1f : 0f);
        var jobs = Math.Clamp(4f * work, 0f, 1f) + (priority == "jobs" ? 1f : 0f);
        var prices = Math.Clamp(5f * n.Inflation, 0f, 1f) + (priority == "inflation" ? 1f : 0f);
        CabinetPortfolioDefinition office = null;
        CabinetOptionDefinition candidate = null;
        float best = float.NegativeInfinity;
        int tie = -1;
        foreach (var vacancy in Rulers.AllPortfolios)
        {
            if (n.Cabinet.ContainsKey(vacancy.Id)) continue;
            foreach (var option in vacancy.Options)
            {
                var m = option.Modifiers;
                // Weekly changes are in fractions per week, the other modifiers are multipliers.
                var score = (m.GetValueOrDefault("tax_efficiency") - m.GetValueOrDefault("borrowing_cost")) * fiscal
                    + (m.GetValueOrDefault("construction_speed") + m.GetValueOrDefault("output")) * jobs
                    + (m.GetValueOrDefault("trade_reach") + m.GetValueOrDefault("output")) * (prices + n.ShortageIndex)
                    + m.GetValueOrDefault("research_speed") * (.5f + 1f - n.Literacy)
                    + 520f * ((m.GetValueOrDefault("stability_weekly") - m.GetValueOrDefault("radicalism_weekly")) * unrest
                        + m.GetValueOrDefault("living_weekly") * poverty);
                var rank = Rulers.StableHash(option.Id, c.Seed ^ n.Id);
                if (!float.IsFinite(score) || score < best || score == best && rank <= tie) continue;
                office = vacancy;
                candidate = option;
                best = score;
                tie = rank;
            }
        }
        return (office, candidate);
    }
}
