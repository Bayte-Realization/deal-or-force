// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>After the final territorial settlement a former government has no sovereign issuer.</summary>
internal static class LandlessFinance
{
    // A movement may have just acquired a province while its political
    // transition is still pending. Occupation alone never changes ownership.
    internal static bool CashOnly(Campaign campaign, Nation nation)
    {
        if (campaign?.ProvinceMap is null) return nation.Landless;
        return (nation.Landless || campaign.Fallen.Contains(nation.Id)) && !campaign.HasOwnedLand(nation);
    }

    // Called after any successor has assumed the treasury and bond book. An
    // unassigned or contested capital on its own does not retire the issuer.
    internal static void Retire(Campaign campaign, Nation nation)
    {
        campaign.Fallen.Add(nation.Id);
        EndState(campaign, nation);
    }

    internal static void EndState(Campaign campaign, Nation nation)
    {
        if (!CashOnly(campaign, nation)) return;
        CloseBonds(nation);
        DischargeLoans(campaign, new HashSet<int> { nation.Id });
    }

    // Disk migrations run once, after ownership overrides and returning exiles.
    // Peers joining a live campaign receive the host's books unchanged.
    internal static void RepairSave(Campaign campaign)
    {
        var ended = new HashSet<int>();
        foreach (var nation in campaign.Nations)
        {
            if (!CashOnly(campaign, nation)) continue;
            CloseBonds(nation);
            ended.Add(nation.Id);
        }
        if (ended.Count != 0) DischargeLoans(campaign, ended);
    }

    internal static void CloseBonds(Nation n)
    {
        n.DebtInitialized = true;
        n.DebtMechanicActive = false;
        n.PublicDebt = n.DebtArrears = n.PaymentArrears = 0f;
        n.DebtSpreadAnnual = n.DebtInterestWeekly = n.DebtIssuedWeekly = 0f;
        n.DebtMissedWeeks = n.DebtCrisisWeeks = n.DebtRestructuringProgress = 0;
        n.DebtRestructuringLastDay = -9999;
        n.DebtCondition = DebtCondition.Current;
        n.CreditConfidence = .75f;
        LimitSpending(n);
    }

    internal static void SettleCash(Nation nation, float balance)
    {
        nation.Treasury += balance;
        float unfunded = LimitSpending(nation);
        nation.WeeklyBalance = balance + unfunded;
    }

    // Reconcile the budget with actual spending. The unpaid part buys nothing,
    // moves no cash to a creditor and cannot turn into next week's arrears.
    private static float LimitSpending(Nation nation)
    {
        if (nation.Treasury >= 0f || !float.IsFinite(nation.Treasury)) return 0f;
        float shortfall = -nation.Treasury;
        MoneyLedger.Book(nation, MoneyFlow.BillsDeferred, shortfall);
        nation.Treasury = 0f;
        return shortfall;
    }

    private static void DischargeLoans(Campaign campaign, HashSet<int> borrowers)
    {
        foreach (var pair in campaign.Relations.Values) Release(pair, borrowers);
        foreach (var pair in campaign.DormantRelations.Values) Release(pair, borrowers);
        foreach (var organization in campaign.Organizations)
        {
            if (organization.Loans is not { Count: > 0 }) continue;
            foreach (var loan in organization.Loans)
            {
                if (loan.Remaining <= 0f || !borrowers.Contains(loan.BorrowerId)) continue;
                loan.WrittenOff += loan.Remaining;
                loan.Remaining = 0f;
            }
        }
    }

    private static void Release(DiplomaticRelation pair, HashSet<int> borrowers)
    {
        if (pair.LoanLender < 0) return;
        int borrower = pair.LoanLender == pair.A ? pair.B : pair.A;
        if (borrowers.Contains(borrower)) DiplomaticGestures.CloseLoan(pair);
    }
}
