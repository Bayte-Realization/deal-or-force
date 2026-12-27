using System;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>Shared accounting for negotiated independence and armed secession.
/// Region ownership changes do not themselves move national accounts.</summary>
internal static class RegionalResourcePartition
{
    // Negotiated releases reserve ten percent for the parent. Uprisings
    // can take all the ground. Neither path inflates a small territory's share.
    internal static float ReleasedShare(long people, double totalPopulation) =>
        (float)Math.Clamp(people / Math.Max(1d, totalPopulation), 0d, .90d);

    internal static bool ValidAccounts(Nation parent) => parent is not null &&
        float.IsFinite(parent.Gdp) && float.IsFinite(parent.Treasury) && float.IsFinite(parent.ManpowerReserve) &&
        float.IsFinite(parent.PublicDebt) && float.IsFinite(parent.DebtArrears) && float.IsFinite(parent.PaymentArrears);

    internal static bool CanRetain(Nation parent, float share, float fund) =>
        float.IsFinite(fund) && float.IsFinite(Math.Max(0, fund) + Math.Max(0, parent.Treasury) * share);

    internal static void Transfer(Nation parent, Nation born, float share, float retainedFund = 0f)
    {
        if (!ValidAccounts(parent) || !float.IsFinite(share) || share < 0 || share > 1 || !float.IsFinite(retainedFund))
            throw new InvalidOperationException("Invalid regional resource partition.");
        float transferred = Math.Max(0, parent.Treasury) * share;
        float balance = Math.Max(0, retainedFund) + transferred;
        if (!float.IsFinite(balance)) throw new InvalidOperationException("Regional treasury overflow.");

        // The new government inherits physical productive capacity, not a fresh baseline
        // at today's prices. Otherwise a civil war could restart the GDP/output feedback.
        var capacity = ProductionCapacity.Of(parent);
        born.ProductionReferenceInitialized = true;
        born.ProductionReferencePopulation = born.Population;
        born.ProductionReferenceGdp = capacity * share;

        born.Gdp = parent.Gdp * share; parent.Gdp -= born.Gdp;
        born.ManpowerReserve = parent.ManpowerReserve * share; parent.ManpowerReserve -= born.ManpowerReserve;
        // A returning movement already owns its fund. A freshly created tag
        // can only receive the share of the parent, never a second opening grant.
        born.Treasury = balance;
        parent.Treasury -= transferred;
        born.PublicDebt = parent.PublicDebt * share; parent.PublicDebt -= born.PublicDebt;
        born.DebtArrears = parent.DebtArrears * share; parent.DebtArrears -= born.DebtArrears;
        born.PaymentArrears = parent.PaymentArrears * share; parent.PaymentArrears -= born.PaymentArrears;
        born.DebtInitialized = parent.DebtInitialized;
        born.CreditConfidence = parent.CreditConfidence;
        born.DebtCondition = parent.DebtCondition;
        born.DebtMechanicActive = parent.DebtMechanicActive;
        born.DebtSpreadAnnual = parent.DebtSpreadAnnual;
        born.DebtMissedWeeks = parent.DebtMissedWeeks;
        born.DebtCrisisWeeks = parent.DebtCrisisWeeks;
        born.DebtRestructuringProgress = parent.DebtRestructuringProgress;
        born.DebtRestructuringLastDay = parent.DebtRestructuringLastDay;
    }

    internal static void RecountResidents(Campaign c, Nation parent, Nation born)
    {
        born.Population = c.StatesOf(born).Sum(s => s.Population);
        parent.Population = c.StatesOf(parent).Sum(s => s.Population);
        ServicePool.Reconcile(c, parent);
        ServicePool.Reconcile(c, born);
    }
}
