using System;
using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
#if NET9_0_OR_GREATER
using System.Numerics.Tensors;
#endif
using System.Runtime.InteropServices;
using System.Text.Json;
using ZeroAlloc.Collections;

namespace DealOrForce.Simulation;
public static class ConstructionSystem
{
    public static void Tick(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(ConstructionSystem))) return;
        if (!campaign.StepOpensNewDay) return;

        CapitalDepreciation.Week(campaign);

        if (campaign.Construction.Count == 0) return;
        var workingMap = GroupSites(campaign);
        var nations = campaign.Nations;
        for (var n = 0; n < nations.Count; n++)
        {
            var nation = nations[n];
            if (!workingMap.TryGetValue(nation.Id, out var sites) || sites.Count == 0) continue;
            TickNationSites(campaign, nation, sites);
        }
    }

    private static Dictionary<int, List<ConstructionProject>> GroupSites(Campaign campaign)
    {
        var construction = campaign.Construction;
        var workingMap = _working ??= new Dictionary<int, List<ConstructionProject>>();
        foreach (var list in workingMap.Values) list.Clear();
        for (var i = 0; i < construction.Count; i++)
        {
            var item = construction[i];
            // A lost project is cancelled on the same sunk-cost terms as a
            // manual cancellation. A settled administrator still has the site.
            if (CivilianSites.LostSite(campaign, item))
            {
                construction.RemoveAt(i--);
                campaign.MarkStrategicChange();
                continue;
            }
            if (!workingMap.TryGetValue(item.NationId, out var list))
                workingMap[item.NationId] = list = new List<ConstructionProject>();
            list.Add(item);
        }
        return workingMap;
    }

    private static void TickNationSites(Campaign campaign, Nation nation, List<ConstructionProject> sites)
    {
        sites.Sort(CompareProjectById);
        var working = ConstructionCost.WorkingSites(campaign, nation);
        var pace = ConstructionCost.Pace(campaign, nation);

        if (nation.InstantConstruction)
        {
            CompleteImmediately(campaign, nation, sites);
            return;
        }

        ConstructionQueue.Reset(sites);
        var floor = DailyBalanceFloor(campaign, nation);
        var count = Math.Min(working, sites.Count);
        for (var s = 0; s < count; s++)
        {
            var project = sites[s];
            var step = AdvanceSite(nation, project, pace, floor);
            if (step == SiteStep.Stop) break;
            if (step == SiteStep.Complete) Complete(campaign, nation, project);
        }
        ConstructionQueue.Settle(campaign, sites);
    }

    private static void CompleteImmediately(Campaign campaign, Nation nation, List<ConstructionProject> sites)
    {
        for (var s = 0; s < sites.Count; s++)
        {
            var project = sites[s];
            project.Paid = project.Cost;
            project.ProgressDays = project.DurationDays;
            Complete(campaign, nation, project);
        }
    }

    // Fix one lower balance for all sites today. Round it up when rounding
    // down would let the treasury pay more than the daily limit.
    private static float DailyBalanceFloor(Campaign campaign, Nation nation)
    {
        double limit = ConstructionQueue.WeeklyCeiling(campaign, nation) / 7d;
        float floor = (float)(nation.Treasury - limit);
        if ((double)nation.Treasury - floor > limit) floor = MathF.BitIncrement(floor);
        return floor;
    }

    // Waiting describes this site. The step determines what happens to the
    // queue: a corrupt account blocks it, an unchargeable price uses one slot.
    private enum SiteStep { Next, Complete, Stop }

    private static SiteStep AdvanceSite(Nation nation, ConstructionProject project, float pace, float floor)
    {
        if (!ValidAccounts(nation, project))
        {
            project.Waiting = ConstructionQueue.Invalid;
            return SiteStep.Stop;
        }

        var instalment = PaymentDue(project, pace);
        double allowance = (double)nation.Treasury - floor;
        if (instalment.Due > 0f && !(allowance > 1e-7f))
        {
            project.Waiting = ConstructionQueue.Budget;
            return SiteStep.Next;
        }

        var paid = Math.Min(instalment.Due, Math.Min(allowance, Math.Max(0f, nation.Treasury)));
        if (instalment.Outstanding > 0f && paid <= 0f)
        {
            project.Waiting = ConstructionQueue.Treasury;
            return SiteStep.Stop;
        }

        if (paid > 0f && InitialPriceRoundsAway(nation, project))
        {
            project.Waiting = ConstructionQueue.Invalid;
            return SiteStep.Next;
        }

        return ApplyPayment(nation, project, instalment, paid);
    }

    // Work follows the funded share of today's instalment. CreditPayment
    // tracks the actual treasury debit, including any rounding difference.
    private static SiteStep ApplyPayment(Nation nation, ConstructionProject project, Instalment instalment, double paid)
    {
        var ledgerBefore = nation.Treasury;
        nation.Treasury = (float)(ledgerBefore - paid);
        MoneyLedger.Book(nation, MoneyFlow.BuildingSites, nation.Treasury - ledgerBefore);
        if (paid > 0f) CreditPayment(project, ledgerBefore, nation.Treasury, paid >= instalment.Outstanding);
        project.ProgressDays += instalment.WorkFor(paid);
        project.Waiting = ConstructionQueue.Working;
        return project.Progress >= .999f && project.Paid >= project.Cost ? SiteStep.Complete : SiteStep.Next;
    }

    private static bool ValidAccounts(Nation nation, ConstructionProject project)
    {
        if (!ValidAmount(project.Cost) || !ValidAmount(project.Paid)) return false;
        if (!float.IsFinite(project.WorkshopPaymentRemainder) || !float.IsFinite(project.ProgressDays)) return false;
        return float.IsFinite(nation.Treasury) && float.IsFinite(nation.ConstructionCapacity);
    }

    private static bool ValidAmount(float amount) => float.IsFinite(amount) && amount >= 0f;

    private readonly record struct Instalment(float Pace, float Outstanding, float Due)
    {
        internal float WorkFor(double paid) =>
            Due > 0f ? Pace * MathF.Min(1f, (float)(paid / Due)) : Pace;
    }

    private static Instalment PaymentDue(ConstructionProject project, float pace)
    {
        var required = project.Cost / Math.Max(1, project.DurationDays);
        // The saved remainder also carries the low digits for standard sites.
        var outstanding = (float)Math.Max(0d, project.Cost - (double)project.Paid - project.WorkshopPaymentRemainder);
        // The schedule's 99.9% tolerance must not forgive the last instalment.
        var due = project.ProgressDays + pace >= project.DurationDays * .999f
            ? outstanding : Math.Min(outstanding, required * pace);
        return new Instalment(pace, outstanding, due);
    }

    // An entire positive price below the resolution of this balance cannot
    // be charged. Do not promise work for a zero debit.
    private static bool InitialPriceRoundsAway(Nation nation, ConstructionProject project) =>
        project.Paid == 0f && nation.Treasury - project.Cost == nation.Treasury;

    // Only credit money that really moved. Keep the low digits when adding
    // many small debits, so a treasury equal to the quote can finish the job.
    private static void CreditPayment(ConstructionProject project, float before, float after, bool final)
    {
        double total = project.Paid + (double)project.WorkshopPaymentRemainder + ((double)before - after);
        // A final debit rounded to the nearest balance can fall short by less
        // than half a step. Keep that difference without billing it forever.
        project.Paid = final && total > 0d ? project.Cost : (float)Math.Min(project.Cost, total);
        project.WorkshopPaymentRemainder = (float)(total - project.Paid);
    }

    private static readonly Comparison<ConstructionProject> CompareProjectById = static (a, b) => a.Id.CompareTo(b.Id);
    [ThreadStatic] private static Dictionary<int, List<ConstructionProject>> _working;

    private static void Complete(Campaign campaign, Nation nation, ConstructionProject project)
    {
        var state = campaign.StateByMapIndex(project.StateMapIndex);
        if (state is not null) AddBuilding(campaign, nation, state, project);
        campaign.Construction.Remove(project);
    }

    private static void AddBuilding(Campaign campaign, Nation nation, ScenarioState state, ConstructionProject project)
    {
        var definition = BuildingCatalog.Get(project.Building);
        // An inland yard cost what a coastal one cost and is worth a fraction of it. That
        // is the whole of the compromise: the building is allowed, the geography is priced.
        var yield = Waterfront.Yield(campaign, state.MapIndex, project.Building);
        MarketSystem.PreserveOpeningJobs(campaign, state, project.Building);
        CivilianSites.Include(state, project.Building, project.Size, PaidTowardSite(nation, project));
        state.Buildings[project.Building] = state.Buildings.GetValueOrDefault(project.Building) + 1;
        if (campaign.PoliticalRosters is not null)
            PoliticalMandates.RecordEmploymentProject(campaign, nation, state, project);
        campaign.Chronicle.Record(campaign, "construction_completed", nation.Id, subject: definition.Name, place: state.Name, isPublic: false);
        // No step in GDP here. GDP is the market value of what the country sells (MarketSystem's
        // gross output), and the new building is in that from next week's market for as long as
        // it stands and sells; a one-off `gdp_gain` added on top was pulled back out by
        // GdpConvergenceRate within two months, so the number the build list showed was a lie.
        var owner = project.Size < 1f ? campaign.NationByMapIndex(state.NationMapIndex) ?? nation : nation;
        owner.ConstructionCapacity += definition.CapacityGain * yield * project.Size;
        if (project.Size < 1f && owner == nation) nation.FirstWorkshopCompleted = true;
        ApplyBuildingBenefits(nation, state, project.Building);
    }

    // Only the amount actually funded can contribute to the workshop's
    // future demolition value. An instant build has no treasury debit.
    private static float PaidTowardSite(Nation nation, ConstructionProject project)
    {
        if (nation.InstantConstruction) return 0f;
        var received = project.Paid + project.WorkshopPaymentRemainder;
        return MathF.Min(received, project.Cost);
    }

    private static void ApplyBuildingBenefits(Nation nation, ScenarioState state, BuildingKind building)
    {
        if (building == BuildingKind.University)
        {
            state.Literacy = M.Clamp01(state.Literacy + BuildingCatalog.UniversityRegionalLiteracy);
            nation.Literacy = M.Clamp01(nation.Literacy + BuildingCatalog.UniversityNationalLiteracy);
            nation.Productivity += BuildingCatalog.UniversityProductivity;
        }
        if (building == BuildingKind.Hospital)
            state.StandardOfLiving = M.Clamp01(state.StandardOfLiving + BuildingCatalog.HospitalLiving);
        if (string.Equals(BuildingCatalog.IdOf(building), "SemiconductorFab", StringComparison.OrdinalIgnoreCase))
        {
            state.Literacy = M.Clamp01(state.Literacy + 0.008f);
            nation.Productivity = M.Clamp(nation.Productivity + 0.004f, 0.15f, 4f);
        }
    }
}
