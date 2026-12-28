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

        var construction = campaign.Construction;
        if (construction.Count == 0) return;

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

        var nations = campaign.Nations;
        for (var n = 0; n < nations.Count; n++)
        {
            var nation = nations[n];
            if (!workingMap.TryGetValue(nation.Id, out var sites) || sites.Count == 0) continue;
            TickNationSites(campaign, nation, sites);
        }
    }

    private static void TickNationSites(Campaign campaign, Nation nation, List<ConstructionProject> sites)
    {
        sites.Sort(CompareProjectById);
        var working = ConstructionCost.WorkingSites(campaign, nation);
        var pace = ConstructionCost.Pace(campaign, nation);

        if (nation.InstantConstruction)
        {
            for (var s = 0; s < sites.Count; s++)
            {
                var project = sites[s];
                project.Paid = project.Cost;
                project.ProgressDays = project.DurationDays;
                Complete(campaign, nation, project);
                campaign.Construction.Remove(project);
            }
            return;
        }

        ConstructionQueue.Reset(sites);
        var allowance = ConstructionQueue.WeeklyCeiling(campaign, nation) / 7f;
        for (var s = 0; s < sites.Count; s++)
        {
            var project = sites[s];
            if (!TryAdvanceSite(campaign, nation, project, pace, ref allowance, ref working)) break;
        }
        ConstructionQueue.Settle(campaign, sites);
    }

    private static bool TryAdvanceSite(
        Campaign campaign,
        Nation nation,
        ConstructionProject project,
        float pace,
        ref float allowance,
        ref int working)
    {
        if (!float.IsFinite(project.Cost) || project.Cost < 0 ||
            !float.IsFinite(project.Paid) || project.Paid < 0 ||
            !float.IsFinite(project.ProgressDays) ||
            !float.IsFinite(nation.Treasury) || !float.IsFinite(nation.ConstructionCapacity))
        {
            project.Waiting = ConstructionQueue.Invalid;
            return false;
        }

        var required = project.Cost / Math.Max(1, project.DurationDays);
        bool workshop = project.Size < 1f;
        var outstanding = workshop
            ? (float)Math.Max(0d, project.Cost - (double)project.Paid - project.WorkshopPaymentRemainder)
            : Math.Max(0f, project.Cost - project.Paid);
        // The schedule's 99.9% tolerance must not forgive the last instalment.
        var due = workshop && project.ProgressDays + pace >= project.DurationDays * .999f
            ? outstanding : Math.Min(outstanding, required * pace);
        if (due > 0f && !(allowance > 1e-7f))
        {
            project.Waiting = ConstructionQueue.Budget;
            return --working > 0;
        }

        var paid = Math.Min(due, Math.Min(allowance, Math.Max(0f, nation.Treasury)));
        if (outstanding > 0f && paid <= 0f)
        {
            project.Waiting = ConstructionQueue.Treasury;
            return false;
        }

        var ledgerBefore = nation.Treasury;
        nation.Treasury -= paid;
        MoneyLedger.Book(nation, MoneyFlow.BuildingSites, nation.Treasury - ledgerBefore);
        allowance -= paid;
        if (workshop) CreditWorkshop(project, ledgerBefore, nation.Treasury);
        else project.Paid += paid;
        project.ProgressDays += due > 0f ? pace * MathF.Min(1f, paid / due) : pace;
        project.Waiting = ConstructionQueue.Working;
        if (project.Progress >= 0.999f && (!workshop || paid >= outstanding || project.Paid >= project.Cost))
        {
            Complete(campaign, nation, project);
            campaign.Construction.Remove(project);
        }
        return --working > 0;
    }

    // Only credit money that really moved. Keep the low digits when adding
    // many small debits, so a treasury equal to the quote can finish the job.
    private static void CreditWorkshop(ConstructionProject project, float before, float after)
    {
        double total = project.Paid + (double)project.WorkshopPaymentRemainder + ((double)before - after);
        project.Paid = (float)Math.Min(project.Cost, total);
        project.WorkshopPaymentRemainder = (float)(total - project.Paid);
    }

    private static readonly Comparison<ConstructionProject> CompareProjectById = static (a, b) => a.Id.CompareTo(b.Id);
    [ThreadStatic] private static Dictionary<int, List<ConstructionProject>> _working;

    private static void Complete(Campaign campaign, Nation nation, ConstructionProject project)
    {
        var state = campaign.StateByMapIndex(project.StateMapIndex);
        if (state is null) return;
        var definition = BuildingCatalog.Get(project.Building);
        // An inland yard cost what a coastal one cost and is worth a fraction of it. That
        // is the whole of the compromise: the building is allowed, the geography is priced.
        var yield = Waterfront.Yield(campaign, state.MapIndex, project.Building);
        CivilianSites.Include(state, project.Building, project.Size, nation.InstantConstruction ? 0f : MathF.Min(project.Paid, project.Cost));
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
        if (project.Building == BuildingKind.University)
        {
            state.Literacy = M.Clamp01(state.Literacy + BuildingCatalog.UniversityRegionalLiteracy);
            nation.Literacy = M.Clamp01(nation.Literacy + BuildingCatalog.UniversityNationalLiteracy);
            nation.Productivity += BuildingCatalog.UniversityProductivity;
        }
        if (project.Building == BuildingKind.Hospital)
            state.StandardOfLiving = M.Clamp01(state.StandardOfLiving + BuildingCatalog.HospitalLiving);
        if (string.Equals(BuildingCatalog.IdOf(project.Building), "SemiconductorFab", StringComparison.OrdinalIgnoreCase))
        {
            state.Literacy = M.Clamp01(state.Literacy + 0.008f);
            nation.Productivity = M.Clamp(nation.Productivity + 0.004f, 0.15f, 4f);
        }
    }
}
