using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>Monthly budget and investment decisions, separate from war settlement and diplomacy.</summary>
public static partial class AiStatecraft
{
    /// <summary>
    /// Tax, the army's share, what is spent on people, and what is built with the rest.
    ///
    /// Split out of <see cref="Economy"/> so a player can hand this portfolio to their own
    /// civil service and get exactly what every other country in the world gets - see
    /// <see cref="Delegation"/>. Deliberately NOT including the cabinet: a decision is a
    /// thing a country does once and cannot undo, and delegating the budget is not consent
    /// to have your government reformed while you were looking at the map.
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
        if (!fiscal.CanSpend) RaiseTaxes(defines, nation, vat, corporate, incomeNeutral);
        else if (reserves > defines.AiTreasuryComfort * 1.25f &&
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

        if (!nation.IsHuman || Delegation.Holds(nation, Delegation.Construction))
            using (SimProfiler.Measure("    eco:build")) Build(campaign, nation, atWar);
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

    /// <summary>
    /// What a player's own treasury does beside the month every government keeps.
    ///
    /// GovernTheBudget waits for the money to run short: Germany under a delegated treasury kept
    /// every rate where it found it for two years while 450 billion of reserves went to a deficit
    /// of 2.4 billion a week (1 December 2026). A minister the player put in charge closes a
    /// structural deficit while there are still reserves to do it slowly with, and does not sit on
    /// a surplus: people first when the country is unhappy, then schools, then lower taxes.
    /// Only for a country a player has handed over; the computer's own governments keep the rule
    /// the world is balanced on.
    /// </summary>
    internal static void StewardTheTreasury(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null) return;
        var defines = campaign.Defines;
        var fiscal = AiFiscalPolicy.Assess(campaign, nation, defines.AiTreasuryFloor);
        if (fiscal.Reason == AiFiscalReason.InvalidAccounts || nation.Gdp <= 0f) return;
        var spending = MathF.Max(0.01f, nation.WeeklyExpenses);
        var balance = fiscal.WeeklyBalance;
        var reserves = nation.Treasury / nation.Gdp;
        var vat = BudgetCore.Find("value_added_tax");
        var corporate = BudgetCore.Find("corporate_tax");
        var incomeNeutral = BudgetCore.Find("income_tax")?.Neutral ?? 0.22f;

        // At war the month every government keeps is enough: a fighting country taxed further to
        // close its books loses more at home than the deficit costs (Ukraine, 1 December 2026).
        if (AiFiscalPolicy.AtWar(campaign, nation)) return;

        // A deficit the reserves would not carry for the runway. Already answered this month when
        // the treasury is short (GovernTheBudget raised), and never piled on an unsettled country
        // or past the income tax's neutral level.
        if (fiscal.CanSpend && nation.TaxRate <= incomeNeutral && balance < -spending * defines.StaffDeficitShare &&
            nation.Treasury < -balance * defines.StaffRunwayWeeks && nation.Stability >= defines.StaffTaxStabilityFloor)
        {
            RaiseTaxes(defines, nation, vat, corporate, incomeNeutral);
            nation.TaxRate = M.Clamp(nation.TaxRate, defines.AiMinimumTaxRate, defines.AiMaximumTaxRate);
            return;
        }
        if (balance <= spending * defines.StaffSurplusShare || reserves <= defines.AiTreasuryComfort ||
            nation.DebtCondition != DebtCondition.Current) return;

        // A surplus and full coffers: each step is kept only while the month still closes in the black.
        var welfare = nation.WelfareSpending;
        var education = nation.EducationSpending;
        if (nation.Stability < defines.StaffContentStability && welfare < 0.12f)
            nation.WelfareSpending = M.Clamp(welfare + defines.AiSocialStep, 0f, 0.12f);
        else if (education < 0.08f)
            nation.EducationSpending = M.Clamp(education + defines.AiSocialStep * 0.6f, 0f, 0.08f);
        else if (nation.TaxRate > incomeNeutral) nation.TaxRate -= defines.AiTaxStep;
        else if (vat is not null && BudgetCore.RateOf(nation, vat) > 0f)
            BudgetCore.SetRate(nation, vat, BudgetCore.RateOf(nation, vat) - defines.AiTaxStep);
        else nation.TaxRate -= defines.AiTaxStep;
        nation.TaxRate = M.Clamp(nation.TaxRate, defines.AiMinimumTaxRate, defines.AiMaximumTaxRate);
        if (AiFiscalPolicy.Assess(campaign, nation, defines.AiTreasuryFloor).WeeklyBalance < 0f)
        {
            nation.WelfareSpending = welfare;
            nation.EducationSpending = education;
        }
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
        var running = -1;
        var buildingShipyard = false;
        var congested = false;
        ScenarioState[] states = null;

        for (var i = 0; i < starts; i++)
        {
            if (!BuildOne(campaign, nation, atWar, i, limit, ref running, ref buildingShipyard, ref congested, ref states))
                return;
        }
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
        int limit, ref int running, ref bool buildingShipyard, ref bool congested, ref ScenarioState[] states)
    {
        var defines = campaign.Defines;
        var fiscal = AiFiscalPolicy.Assess(campaign, nation, defines.AiBuildTreasuryFloor);
        if (!fiscal.CanSpend) { Count(ConstructionFiscalKey(fiscal.Reason)); return false; }

        if (running < 0)
        {
            running = 0;
            buildingShipyard = false;
            var construction = campaign.Construction;
            for (var ci = 0; ci < construction.Count; ci++)
            {
                var project = construction[ci];
                if (project.NationId != nation.Id) continue;
                running++;
                if (project.Building == BuildingKind.Shipyard) buildingShipyard = true;
            }
            if (running >= limit) { Count("construction_sites_full"); return false; }

            states = campaign.StatesOf(nation);
            if (states.Length == 0) return false;

            congested = false;
            var armies = campaign.Armies;
            for (var ai = 0; ai < armies.Count; ai++)
            {
                var army = armies[ai];
                if (army.NationId == nation.Id && army.SupplyCongestion < 0.75f) { congested = true; break; }
            }
        }
        else
        {
            if (running >= limit) { Count("construction_sites_full"); return false; }
            if (states.Length == 0) return false;
        }

        // A poor country's needs are schools and fields, but not only: one project in three goes
        // to them and the rest to what makes it richer. Answering every month with a university
        // while literacy stood under 0.72 kept India, Nigeria and Brazil building nothing that
        // produces anything for ten years, while the rich world built factories.
        var needsTurn = (campaign.ElapsedDays / 30 + slot) % 3 == 0;
        var mature = nation.Literacy >= .72f && nation.StandardOfLiving >= .55f;
        // A country at war builds guns while it is short of them, and otherwise what it would
        // build at peace.
        var armsTurn = atWar && AiBuilder.ShortOfArms(campaign, nation);
        // A navy waiting on its slipways gets a yard, one at a time and on some months, on the
        // coast that serves it best. The fleet of 2024 was all the yards a country ever had.
        ScenarioState yard = null;
        if (!congested && !armsTurn && !buildingShipyard && (campaign.ElapsedDays / 30 + slot) % 4 == 2 && Shipbuilding.YardsShort(campaign, nation))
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
            !mature && needsTurn && nation.StandardOfLiving < 0.55f ? BuildingKind.Agriculture :
            BuildingKind.CivilianIndustry;

        ScenarioState target = yard;
        // The production-chain planner already understands recipes, deposits and
        // water access. Let a peaceful economy actually use it.
        if (yard is null && !congested && !armsTurn && (mature || !needsTurn))
            AiBuilder.Choose(campaign, nation, states, out wanted, out target);
        // A factory with nobody to work it makes nothing but a thinner spread of the workers the
        // others had: France tripled its civilian industry with 45 million jobs for 38 million
        // workers, and its output per head rose two thirds in ten years by moving them from the
        // fields. Short of hands, a country builds for what it lacks and otherwise waits.
        if (target is null && wanted == BuildingKind.CivilianIndustry && nation.EmployedShare < defines.AiBuildLabourFloor)
        { Count("construction_labour_short"); return false; }

        // Put a generic priority where there is most to gain. A specialized market
        // investment keeps the region selected by the production/deposit planner.
        var bestScore = float.MinValue;
        if (target is null)
        {
            for (var si = 0; si < states.Length; si++)
            {
                var state = states[si];
                var already = state.Buildings.GetValueOrDefault(wanted);
                var score = state.Population / 1_000_000f - already * defines.AiBuildSaturation;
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
        if (campaign.Construction.Count > countBefore)
        {
            running++;
            if (wanted == BuildingKind.Shipyard) buildingShipyard = true;
        }
        Count(ConstructionStartedKey(wanted));
        return true;
    }
}
