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
public sealed class QueueConstructionCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int StateMapIndex { get; init; }
    public BuildingKind Building { get; init; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var nation = campaign.NationById(IssuerId);
        if (nation is null) return;

        // Three full scans with three closures, for an order the AI gives eight times a
        // day: the state by map index over seventeen hundred, the country's projects over
        // six hundred, and the highest id over the same six hundred again.
        ScenarioState state = null;
        foreach (var candidate in campaign.States)
            if (candidate.MapIndex == StateMapIndex) { state = candidate; break; }
        // Its own regions, and those it administers although another owns them (HeldRegions):
        // held ground is built on as one's own.
        if (ConstructionAdmission.Refusal(campaign, nation, state, Building).Length > 0) return;

        var highest = 0;
        foreach (var project in campaign.Construction)
        {
            if (project.Id > highest) highest = project.Id;
        }

        var cost = ConstructionCost.Of(campaign, nation, state, Building);
        campaign.Construction.Add(new ConstructionProject
        {
            Id = highest + 1,
            NationId = nation.Id,
            StateMapIndex = state.MapIndex,
            Building = Building,
            // What building costs in this country (ConstructionCost), and what its modifiers make
            // of it: cheaper, and quicker, while a construction drive or a war economy lasts.
            Cost = cost,
            DurationDays = ConstructionCost.WorkDays(campaign, nation, Building)
        });
        campaign.MarkStrategicChange();
    }
}

/// <summary>
/// Pull a building down.
///
/// The exact inverse of a project completing, which is the only way it can be right: the
/// same gain is taken back, scaled by the same geography - an inland port that only ever
/// delivered a fraction only ever takes that fraction away again - and a quarter of the
/// original price comes back as scrap.
///
/// Nothing stops a country demolishing its last farm. That is a decision with consequences
/// rather than an illegal move, and a game that refuses it is a game arguing with the
/// player about their own country.
/// </summary>
public sealed class DemolishBuildingCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int StateMapIndex { get; init; }
    public BuildingKind Building { get; init; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var nation = campaign.NationById(IssuerId);
        if (nation is null) return;

        ScenarioState state = null;
        foreach (var candidate in campaign.States)
            if (candidate.MapIndex == StateMapIndex) { state = candidate; break; }
        if (state is null || state.NationMapIndex != nation.MapIndex) return;

        var standing = state.Buildings.GetValueOrDefault(Building);
        if (standing <= 0) return;

        var definition = BuildingCatalog.Get(Building);
        var yield = Waterfront.Yield(campaign, state.MapIndex, Building);
        if (standing == 1) state.Buildings.Remove(Building);
        else state.Buildings[Building] = standing - 1;

        // GDP falls on its own as the building's output leaves the market; nothing to take back.
        nation.ConstructionCapacity = MathF.Max(0f, nation.ConstructionCapacity - definition.CapacityGain * yield);
        { var ledgerBefore = nation.Treasury; nation.Treasury += ConstructionCost.Of(campaign, nation, state, Building) * campaign.Defines.DemolitionRefund; MoneyLedger.Book(nation, MoneyFlow.Construction, nation.Treasury - ledgerBefore); }

        if (Building == BuildingKind.University)
        {
            state.Literacy = M.Clamp01(state.Literacy - BuildingCatalog.UniversityRegionalLiteracy);
            nation.Literacy = M.Clamp01(nation.Literacy - BuildingCatalog.UniversityNationalLiteracy);
            nation.Productivity = MathF.Max(0.1f, nation.Productivity - BuildingCatalog.UniversityProductivity);
        }
        if (Building == BuildingKind.Hospital)
            state.StandardOfLiving = M.Clamp01(state.StandardOfLiving - BuildingCatalog.HospitalLiving);

        campaign.MarkStrategicChange();
    }
}

/// <summary>
/// Call a site off before it is finished.
///
/// What has been spent is spent - the money went into the ground - and what has not is
/// still in the treasury, so cancelling costs exactly the progress made. The twelve-project
/// limit is what makes this worth having: a queue nobody can clear is a queue that has to
/// be got right first time.
/// </summary>
public sealed class CancelConstructionCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int ProjectId { get; init; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var nation = campaign.NationById(IssuerId);
        if (nation is null) return;
        var project = campaign.Construction.Find(candidate =>
            candidate.Id == ProjectId && candidate.NationId == nation.Id);
        if (project is null) return;
        campaign.Construction.Remove(project);
        campaign.MarkStrategicChange();
    }
}
