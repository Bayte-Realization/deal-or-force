using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>Monthly budget and investment decisions, separate from war settlement and diplomacy.</summary>
public static partial class AiStatecraft
{
    /// <summary>
    /// Tax, the army's share, what is spent on people, and what is built with the rest.
    ///
    /// The computer's own governments only: a player's delegated treasury runs every line
    /// (RunTheTreasury). Deliberately NOT including the cabinet: a decision is a thing a
    /// country does once and cannot undo.
    /// </summary>
    public static void GovernTheBudget(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null) return;
        var defines = campaign.Defines;
        var atWar = AiFiscalPolicy.AtWar(campaign, nation);
        var fiscal = AiFiscalPolicy.Assess(campaign, nation, defines.AiTreasuryFloor);
        if (fiscal.Reason == AiFiscalReason.InvalidAccounts) { Count("budget_invalid_accounts"); return; }
        var reserves = nation.Gdp <= 0f ? 0f : nation.Treasury / nation.Gdp;

        // Tax. Broke countries tax more; comfortable ones with an unhappy population tax
        // less, because the alternative to a rebate is a riot. And a broke country broadens
        // the base before it raises the rate: a consumption tax first, then the income tax a
        // little past its neutral level, then a tax on firms, and only then the income tax
        // again. Every government used to raise the income tax alone - India to 36 %, past
        // the third of income where it costs more than it raises - with the consumption tax
        // that carries most poor and middle-income budgets (India's GST) left at nought.
        var vat = BudgetCore.Find("value_added_tax");
        var corporate = BudgetCore.Find("corporate_tax");
        var incomeNeutral = BudgetCore.Find("income_tax")?.Neutral ?? 0.22f;
        // A price or debt commitment favours closing a structural deficit
        // before exhausting cash. Unrest, war and emergency expenses still win.
        bool protectBalance = !atWar && PoliticalMandates.ProtectBalance(campaign, nation);
        bool correctDeficit = protectBalance && nation.Stability >= defines.AiStabilityConcern &&
            fiscal.WeeklyBalance < -nation.Gdp * .0001f;
        if (campaign.HistoricalEra is { Continuous: true })
        {
            ReviewHistoricalTaxes(campaign, nation, fiscal, atWar, protectBalance, correctDeficit);
        }
        else if (!fiscal.CanSpend || correctDeficit)
        {
            // During a price pledge, prefer income tax within its ordinary band.
            bool prices = nation.TaxRate < incomeNeutral + .06f && PoliticalMandates.AvoidConsumptionTax(campaign, nation);
            RaiseTaxes(defines, nation, prices ? null : vat, corporate, incomeNeutral);
        }
        else if (!protectBalance && reserves > defines.AiTreasuryComfort * 1.25f &&
                 nation.Stability < 0.55f &&
                 nation.DebtCondition == DebtCondition.Current &&
                 fiscal.WeeklyBalance > MathF.Max(0.01f, nation.WeeklyExpenses * 0.08f))
        {
            // Relief in the reverse order: the income tax above neutral, then the tax every
            // household feels in its shopping.
            if (nation.TaxRate > incomeNeutral) nation.TaxRate -= defines.AiTaxStep;
            else if (vat is not null && BudgetCore.RateOf(nation, vat) > 0f)
                BudgetCore.SetRate(nation, vat, BudgetCore.RateOf(nation, vat) - defines.AiTaxStep);
            else nation.TaxRate -= defines.AiTaxStep;
        }
        nation.TaxRate = M.Clamp(nation.TaxRate, defines.AiMinimumTaxRate, defines.AiMaximumTaxRate);

        // The army costs what the situation is worth.
        bool threatened;
        using (SimProfiler.Measure("    eco:threat"))
            threatened = !atWar && (nation.WarPlanTargetId >= 0 || Threatened(campaign, nation));
        var militaryTarget = atWar
            ? defines.AiWartimeMilitarySpending
            : threatened ? defines.AiTenseMilitarySpending : defines.AiPeacetimeMilitarySpending;
        nation.MilitarySpending = M.Lerp(nation.MilitarySpending, militaryTarget, 0.35f);

        // And the war industry follows the budget it is part of. A country at war runs
        // its plants harder; a country at peace spins them mostly back down. The AI sets
        // the same capacity pool the player uses, by the same rule it sets the military budget
        // by - so the world's economies behave like the player's rather than around it.
        var focusTarget = atWar
            ? defines.AiWartimeArmsFocus
            : threatened ? defines.AiWartimeArmsFocus * 0.5f : defines.AiPeacetimeArmsFocus;
        nation.ArmsFocus = M.Lerp(nation.ArmsFocus, focusTarget, 0.20f);
        // AI policy is quantised by the same capacity allocator as player orders.
        nation.ConvertedCivilianUnits = -1;

        if (!atWar) PoliticalMandates.PayDownDebt(campaign, nation, fiscal);
        // An unhappy country buys quiet, when it can afford it.
        fiscal = AiFiscalPolicy.Assess(campaign, nation, defines.AiTreasuryFloor);
        if ((nation.Stability < defines.AiStabilityConcern || RadicalismCore.NeedsAttention(campaign, nation)) && fiscal.CanSpend)
        {
            var welfareBefore = nation.WelfareSpending;
            var educationBefore = nation.EducationSpending;
            nation.WelfareSpending = M.Clamp(nation.WelfareSpending + defines.AiSocialStep, 0f, 0.18f);
            nation.EducationSpending = M.Clamp(nation.EducationSpending + defines.AiSocialStep * 0.6f, 0f, 0.15f);
            // A monthly promise is recurring spending, not a cheque paid once. Keep
            // the relief only if the resulting budget still has its operating buffer.
            if (!AiFiscalPolicy.Assess(campaign, nation, defines.AiTreasuryFloor).CanSpend)
            {
                nation.WelfareSpending = welfareBefore;
                nation.EducationSpending = educationBefore;
                Count("social_expansion_deferred");
            }
        }
        else if (!fiscal.CanSpend)
        {
            nation.WelfareSpending = M.Clamp(nation.WelfareSpending - defines.AiSocialStep, 0.01f, 0.20f);
        }

        using (SimProfiler.Measure("    eco:build")) Build(campaign, nation, atWar);
    }

    // A treasury can lack cash while its recurring budget is already repairing it.
    // The usual absolute rebate threshold (10 million per week) can exceed an
    // early state's entire weekly output. Compare both directions in GDP units.
    internal static void ReviewHistoricalTaxes(Campaign campaign, Nation nation, AiFiscalAssessment fiscal,
        bool atWar, bool protectBalance, bool correctDeficit)
    {
        var d = campaign.Defines;
        var output = nation.Gdp / 52f;
        if (!(output > 0f) || !float.IsFinite(output) || fiscal.Reason == AiFiscalReason.InvalidAccounts) return;
        // Interest is already in the budget. A new loan is not a recurring
        // surplus, and cash pledged to projects or deals cannot cover a rebate.
        var freeCash = nation.Treasury - MathF.Max(0f, nation.DebtIssuedWeekly) -
            fiscal.Arrears - fiscal.ConstructionPayments - fiscal.DiplomaticPayments;
        var gap = MathF.Max(0f, nation.Gdp * d.AiTreasuryFloor - freeCash);
        var contraction = nation.SettledPlanKnown
            ? MathF.Max(0f, nation.SettledPlanBalance - nation.WeeklyBalance) : 0f;
        var net = fiscal.WeeklyBalance - contraction;
        // Restore a depleted reserve over a year. A small band around the
        // target prevents alternating rises and cuts for tiny plan changes.
        var margin = output * .005f;
        var target = gap / 52f;
        var income = BudgetCore.Find("income_tax");
        var neutral = income?.Neutral ?? .22f;
        var vat = BudgetCore.Find("value_added_tax");
        var corporate = BudgetCore.Find("corporate_tax");
        if (correctDeficit || net < target - margin &&
            (!fiscal.CanSpend || freeCash + net * 52f < nation.Gdp * d.AiTreasuryFloor))
        {
            bool prices = nation.TaxRate < neutral + .06f && PoliticalMandates.AvoidConsumptionTax(campaign, nation);
            RaiseTaxes(d, nation, prices ? null : vat, corporate, neutral);
            return;
        }

        if (protectBalance || atWar || nation.DebtCondition != DebtCondition.Current ||
            fiscal.Arrears > 0f || freeCash < 0f || net <= margin) return;
        // Remove the extraordinary direct levy first, then unwind the market
        // and merchant levies. Keep the current rate if that step is too large.
        BudgetLine line;
        float floor;
        if (income is not null && nation.TaxRate > neutral)
            (line, floor) = (income, MathF.Max(neutral, d.AiMinimumTaxRate));
        else if (vat is not null && BudgetCore.RateOf(nation, vat) > vat.Minimum)
            (line, floor) = (vat, vat.Minimum);
        else if (corporate is not null && BudgetCore.RateOf(nation, corporate) > corporate.Minimum)
            (line, floor) = (corporate, corporate.Minimum);
        else return;
        var before = BudgetCore.RateOf(nation, line);
        var after = MathF.Max(floor, before - d.AiTaxStep);
        if (after >= before || !line.PlayerSet) return;
        var hadRate = nation.PolicyRates.ContainsKey(line.Id);
        BudgetCore.SetRate(nation, line, after);
        var projected = BudgetCore.Evaluate(nation, output, atWar);
        var remaining = projected.Balance - contraction;
        var weeks = Math.Clamp(d.AiFiscalReserveWeeks, 0, 104);
        if (remaining > MathF.Max(margin, projected.Expenses * .08f) &&
            remaining * weeks >= gap) return;
        BudgetCore.SetRate(nation, line, before);
        if (!hadRate) nation.PolicyRates.Remove(line.Id);
    }

    /// <summary>One month's rise, the base broadened before the rate: consumption, income a little past neutral, firms, income.</summary>
    private static void RaiseTaxes(Defines defines, Nation nation, BudgetLine vat, BudgetLine corporate, float incomeNeutral)
    {
        if (vat is not null && BudgetCore.RateOf(nation, vat) < defines.AiConsumptionTaxCeiling)
            BudgetCore.SetRate(nation, vat, BudgetCore.RateOf(nation, vat) + defines.AiTaxStep);
        else if (nation.TaxRate < incomeNeutral + 0.06f)
            nation.TaxRate += defines.AiTaxStep;
        else if (corporate is not null && BudgetCore.RateOf(nation, corporate) < defines.AiCorporateTaxCeiling)
            BudgetCore.SetRate(nation, corporate, BudgetCore.RateOf(nation, corporate) + defines.AiTaxStep);
        else nation.TaxRate += defines.AiTaxStep;
    }

    public static void PlanConstruction(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null || !campaign.FeatureEnabled("construction")) return;
        using (SimProfiler.Measure("    eco:build")) Build(campaign, nation, AiFiscalPolicy.AtWar(campaign, nation));
    }

    /// <summary>
    /// A month's building: one project for an economy of the reference size, more for a larger one
    /// (ConstructionCost.Size) - China does not build what Italy builds - each still only if the
    /// treasury allows it.
    /// </summary>
    private static void Build(Campaign campaign, Nation nation, bool atWar)
    {
        var defines = campaign.Defines;
        var starts = Math.Max(1, (int)MathF.Round(ConstructionCost.Size(campaign, nation) / 2f));
        var limit = ConstructionCost.Limit(campaign, nation, defines.AiMaxConcurrentProjects);
        AiBuilder.Pipeline pending = null;
        ScenarioState supplyDepot = null;
        ScenarioState[] states = null;

        for (var i = 0; i < starts; i++)
        {
            if (!BuildOne(campaign, nation, atWar, i, limit, ref pending, ref supplyDepot, ref states))
                return;
        }
    }

    // Throughput belongs to the source region, not to the biggest city at home.
    // A cut-off formation or an expedition supplied by a foreign hub cannot be
    // rescued by building a road at a random domestic site.
    private static ScenarioState ConstrainedDepot(Campaign c, Nation n, AiBuilder.Pipeline pending)
    {
        if (c.Defines.SupplyPerInfrastructure <= 0f) return null;
        ScenarioState best = null;
        var worst = .75f;
        foreach (var army in c.Armies)
        {
            if (army.NationId != n.Id || army.CutOff || army.SupplyDistance < 0 ||
                army.SupplySourceStateMapIndex < 0 || !(army.SupplyCongestion < worst)) continue;
            var state = c.StateByMapIndex(army.SupplySourceStateMapIndex);
            if (state is null || state.NationMapIndex != n.MapIndex || LakeRegions.IsWaterState(state) ||
                pending.Has(state.MapIndex, BuildingKind.Infrastructure)) continue;
            best = state;
            worst = army.SupplyCongestion;
        }
        return best is not null && BuildingRules.Refusal(c, n, BuildingKind.Infrastructure).Length == 0 &&
            Waterfront.Refusal(c, best.MapIndex, BuildingKind.Infrastructure).Length == 0 ? best : null;
    }

    // Existing sites are saturated. A civilian factory here is a contractor,
    // not a speculative response to unemployment. Wait for one to open before
    // committing to another, and respect the scenario's physical site ceiling.
    private static bool NeedsContractor(Campaign c, Nation n, AiBuilder.Pipeline pending, int limit)
    {
        var d = c.Defines;
        if (!d.ConstructionSitesInParallel || d.ConstructionSitesPerCivilianIndustry <= 0f ||
            pending.Count == 0 || pending.Has(BuildingKind.CivilianIndustry)) return false;
        var working = ConstructionCost.WorkingSites(c, n);
        return pending.Count >= working && working < Math.Min(limit, d.ConstructionSitesMax) &&
            BuildingRules.Refusal(c, n, BuildingKind.CivilianIndustry).Length == 0;
    }

    /// <summary>
    /// One project a month, in the region that most needs it. What a country builds says
    /// what it thinks is wrong with itself: an army that cannot be fed builds roads, a
    /// country at war builds guns, and a country at peace builds the thing that makes it
    /// richer next year.
    /// </summary>
    private static string ConstructionFiscalKey(AiFiscalReason reason) => reason switch
    {
        AiFiscalReason.Ready => "construction_fiscal_Ready",
        AiFiscalReason.InvalidAccounts => "construction_fiscal_InvalidAccounts",
        AiFiscalReason.OverdueBills => "construction_fiscal_OverdueBills",
        AiFiscalReason.DebtWorkout => "construction_fiscal_DebtWorkout",
        AiFiscalReason.ShortRunway => "construction_fiscal_ShortRunway",
        _ => "construction_fiscal_" + reason
    };

    private static string ConstructionStartedKey(BuildingKind building) => building switch
    {
        BuildingKind.Agriculture => "construction_started_Agriculture",
        BuildingKind.CivilianIndustry => "construction_started_CivilianIndustry",
        BuildingKind.Infrastructure => "construction_started_Infrastructure",
        BuildingKind.University => "construction_started_University",
        BuildingKind.Hospital => "construction_started_Hospital",
        BuildingKind.Barracks => "construction_started_Barracks",
        BuildingKind.ExtractionIndustry => "construction_started_ExtractionIndustry",
        BuildingKind.PowerPlant => "construction_started_PowerPlant",
        BuildingKind.ArmsIndustry => "construction_started_ArmsIndustry",
        BuildingKind.Refinery => "construction_started_Refinery",
        BuildingKind.ChemicalPlant => "construction_started_ChemicalPlant",
        BuildingKind.Smelter => "construction_started_Smelter",
        BuildingKind.ElectronicsPlant => "construction_started_ElectronicsPlant",
        BuildingKind.Shipyard => "construction_started_Shipyard",
        BuildingKind.Port => "construction_started_Port",
        BuildingKind.RailNetwork => "construction_started_RailNetwork",
        BuildingKind.ResearchLab => "construction_started_ResearchLab",
        _ => "construction_started_" + building
    };

    private static bool BuildOne(Campaign campaign, Nation nation, bool atWar, int slot,
        int limit, ref AiBuilder.Pipeline pending, ref ScenarioState supplyDepot, ref ScenarioState[] states)
    {
        var defines = campaign.Defines;
        var fiscal = AiFiscalPolicy.Assess(campaign, nation, defines.AiBuildTreasuryFloor);
        if (!fiscal.CanSpend) { Count(ConstructionFiscalKey(fiscal.Reason)); return false; }

        if (pending is null)
        {
            pending = AiBuilder.Pending(campaign, nation);
            if (pending.Count >= limit) { Count("construction_sites_full"); return false; }
            states = campaign.StatesOf(nation);
            if (states.Length == 0) return false;
            supplyDepot = ConstrainedDepot(campaign, nation, pending);
        }
        else if (pending.Count >= limit) { Count("construction_sites_full"); return false; }
        var congested = supplyDepot is not null;

        // A poor country's needs are schools and fields, but not only: one project in three goes
        // to them and the rest to what makes it richer. Answering every month with a university
        // while literacy stood under 0.72 kept India, Nigeria and Brazil building nothing that
        // produces anything for ten years, while the rich world built factories.
        var needsTurn = (campaign.ElapsedDays / 30 + slot) % 3 == 0;
        var mature = nation.Literacy >= .72f && nation.StandardOfLiving >= .55f;
        // A country at war builds guns while it is short of them, and otherwise what it would
        // build at peace.
        var armsTurn = atWar && !pending.Has(BuildingKind.ArmsIndustry) && AiBuilder.ShortOfArms(campaign, nation);
        // A navy waiting on its slipways gets a yard, one at a time and on some months, on the
        // coast that serves it best. The fleet of 2024 was all the yards a country ever had.
        ScenarioState yard = null;
        if (!congested && !armsTurn && !pending.Has(BuildingKind.Shipyard) && (campaign.ElapsedDays / 30 + slot) % 4 == 2 && Shipbuilding.YardsShort(campaign, nation))
        {
            var bestYard = 0f;
            for (var si = 0; si < states.Length; si++)
            {
                var state = states[si];
                var water = Waterfront.Yield(campaign, state.MapIndex, BuildingKind.Shipyard);
                if (water <= 0f) continue;
                var score = water * 4f + state.Population / 2_000_000f - state.Buildings.GetValueOrDefault(BuildingKind.Shipyard) * 0.5f;
                if (score <= bestYard) continue;
                bestYard = score;
                yard = state;
            }
        }
        var wanted =
            congested ? BuildingKind.Infrastructure :
            armsTurn ? BuildingKind.ArmsIndustry :
            yard is not null ? BuildingKind.Shipyard :
            !mature && needsTurn && nation.Literacy < 0.72f ? BuildingKind.University :
            !mature && needsTurn && nation.StandardOfLiving < 0.55f && !pending.Has(BuildingKind.Agriculture) &&
                (!nation.Market.TryGetValue(Commodity.Food, out var food) ||
                (food.Demand > .05f && food.Satisfaction < defines.AiBuildShortage)) ? BuildingKind.Agriculture :
            BuildingKind.CivilianIndustry;

        ScenarioState target = supplyDepot ?? yard;
        var contractor = false;
        PoliticalMandates.EmploymentAdvice jobsAdvice = default;
        // The production-chain planner already understands recipes, deposits and
        // water access. Let a peaceful economy actually use it.
        int pact = !atWar && !congested && yard is null && nation.EmployedShare >= defines.AiBuildLabourFloor
            ? RegionalPolitics.JobsRegion(campaign, nation) : -1;
        if (pact > 0 && campaign.StateByMapIndex(pact) is { } local &&
            local.NationMapIndex == nation.MapIndex &&
            AiFiscalPolicy.CanStartProject(campaign, nation, BuildingKind.CivilianIndustry, fiscal) &&
            RegionalPolitics.NeedsSite(campaign, nation, local))
        {
            target = local;
            wanted = BuildingKind.CivilianIndustry;
        }
        else if (!atWar && !congested && yard is null &&
                 PoliticalMandates.JobsInvestment(campaign, nation, fiscal, out var employer, out var jobsKind, out jobsAdvice))
        {
            target = employer;
            wanted = jobsKind;
        }
        else if (target is null && wanted == BuildingKind.CivilianIndustry)
        {
            contractor = NeedsContractor(campaign, nation, pending, limit) &&
                AiFiscalPolicy.CanStartProject(campaign, nation, wanted, fiscal);
            if (!contractor) AiBuilder.Choose(campaign, nation, states, pending, out wanted, out target);
        }
        // A factory with nobody to work it makes nothing but a thinner spread of the workers the
        // others had: France tripled its civilian industry with 45 million jobs for 38 million
        // workers, and its output per head rose two thirds in ten years by moving them from the
        // fields. Short of hands, a country builds for what it lacks and otherwise waits.
        if (target is null && wanted == BuildingKind.CivilianIndustry && !contractor && nation.EmployedShare < defines.AiBuildLabourFloor)
        { Count("construction_labour_short"); return false; }

        // Put a generic priority where there is most to gain. A specialized market
        // investment keeps the region selected by the production/deposit planner.
        var bestScore = float.MinValue;
        if (target is null)
        {
            var jobs = wanted == BuildingKind.CivilianIndustry ? PoliticalMandates.EmploymentPriority(campaign, nation) : 0f;
            for (var si = 0; si < states.Length; si++)
            {
                var state = states[si];
                if (pending.Has(state.MapIndex, wanted) || LakeRegions.IsWaterState(state) ||
                    Waterfront.Refusal(campaign, state.MapIndex, wanted).Length > 0) continue;
                var already = state.Buildings.GetValueOrDefault(wanted);
                var score = state.Population / 1_000_000f - already * defines.AiBuildSaturation;
                if (jobs > 0f) score += jobs * (1f - M.Clamp01(state.EmploymentTarget)) * (state.Population / 1_000_000f);
                if (score <= bestScore) continue;
                bestScore = score;
                target = state;
            }
        }
        if (target is null) return false;
        if (!AiFiscalPolicy.CanStartProject(campaign, nation, wanted, fiscal))
        { Count("construction_operating_buffer"); return false; }

        var countBefore = campaign.Construction.Count;
        new QueueConstructionCommand
        {
            IssuerId = nation.Id,
            StateMapIndex = target.MapIndex,
            Building = wanted
        }.Apply(campaign);
        if (campaign.Construction.Count == countBefore)
        {
            Count("construction_refused");
            return false;
        }
        pending.Add(campaign.Construction[^1]);
        if (target == supplyDepot) supplyDepot = null;
        if (jobsAdvice.Selected.Region is not null)
            PoliticalMandates.RecordEmploymentAdvice(campaign, nation, jobsAdvice, campaign.Construction[^1]);
        Count(ConstructionStartedKey(wanted));
        return true;
    }
}
