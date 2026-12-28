// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class ScenarioState
{
    // Weighted mean footprint of one civilian level. A missing value in history
    // and older saves means standard factories. Residents never resize old assets.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float CivilianLevelSize;

    // Per standing level, the part built as workshops and what the treasury
    // paid for that part. Ordinary scenario levels keep their old valuation.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float CivilianWorkshopUnits;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float CivilianWorkshopPaid;
}

public sealed partial class Nation
{
    // Losing the first workshop does not reopen a national founding grant.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FirstWorkshopCompleted;
}

internal static class CivilianSites
{
    private const BuildingKind Plant = BuildingKind.CivilianIndustry;

    // The workforce limit is national, even when building in a very small
    // dependency. A standard plant must fit both one fifth of national labour
    // and half of the largest regional workforce. Labour includes employed
    // residents, so firing workers never makes an order cheaper.
    internal static float OrderSize(Campaign world, Nation nation, ScenarioState site, BuildingKind? kind)
    {
        if (kind != Plant || world?.Defines is not { AdaptiveBuildingScaleEnabled: true } ||
            nation is not { Population: > 0 }) return 1f;
        var states = world.StatesOf(nation);
        if (states.Length == 0) return 1f;
        if (site is null)
            foreach (var region in states)
                if (site is null || region.Population > site.Population) site = region;
        float shifts = BuildingCatalog.Get(Plant).Jobs * ProductionMethods.StaffingMultiplier(nation, Plant) *
            EconomyValueAdded.StaffingScale(world, site, null);
        if (!(shifts > 0f) || !float.IsFinite(shifts)) return 1f;
        double national = 0d, largest = 0d;
        foreach (var region in states)
        {
            double labour = HouseholdEconomy.Labour(region);
            largest = Math.Max(largest, labour);
            national += labour;
            if (national >= shifts * 5d && largest >= shifts * 2d) return 1f;
        }
        // At least one real post. Never vary installed capacity with population.
        double posts = Math.Max(.000001d, Math.Min(largest / 2d, national / 5d));
        return Math.Min(1f, (float)(posts / shifts));
    }

    internal static float LevelSize(ScenarioState state, BuildingKind kind) =>
        kind == Plant && state?.CivilianLevelSize is > 0f and < 1f ? state.CivilianLevelSize : 1f;

    // Quantities, costs and crowding use the same physical capacity. Projected
    // additions can differ from the existing stock. Removals use the mean size.
    internal static float Units(ScenarioState state, BuildingKind kind, int count, float newSize = 1f)
    {
        if (kind != Plant || state is null) return count;
        float oldSize = LevelSize(state, kind);
        if (oldSize == 1f && newSize == 1f) return count;
        int old = Math.Clamp(state.Buildings.GetValueOrDefault(Plant), 0, count);
        return old * oldSize + (count - old) * newSize;
    }

    internal static void Include(ScenarioState state, BuildingKind kind, float size, float paid = 0f)
    {
        if (kind != Plant) return;
        Add(state, 1, size, size < 1f ? size : 0f, size < 1f ? paid : 0f);
    }

    internal static void Absorb(ScenarioState state, ScenarioState child) =>
        Add(state, child.Buildings.GetValueOrDefault(Plant), LevelSize(child, Plant),
            child.CivilianWorkshopUnits, child.CivilianWorkshopPaid);

    private static void Add(ScenarioState state, int count, float size, float units, float paid)
    {
        if (count <= 0) return;
        int old = Math.Max(0, state.Buildings.GetValueOrDefault(Plant));
        float Mean(float a, float b) => old == 0 || a == b ? b :
            (float)((old * (double)a + count * (double)b) / (old + (double)count));
        float mean = Mean(LevelSize(state, Plant), size);
        state.CivilianLevelSize = mean < 1f ? mean : 0f;
        state.CivilianWorkshopUnits = Mean(state.CivilianWorkshopUnits, units);
        state.CivilianWorkshopPaid = Mean(state.CivilianWorkshopPaid, paid);
    }

    internal static float DemolitionBasis(ScenarioState state, float replacement)
    {
        float units = state.CivilianWorkshopUnits;
        float size = LevelSize(state, Plant);
        if (!(units > 0f)) return replacement * size;
        // A richer owner cannot cash in a former owner's lower bill at a new
        // price. Only the stamped share is capped; history keeps its own price.
        float legacy = MathF.Max(0f, size - units);
        return replacement * legacy + MathF.Min(replacement * units, MathF.Max(0f, state.CivilianWorkshopPaid));
    }

    internal static float Remove(ScenarioState state, BuildingKind kind, int standing)
    {
        float size = LevelSize(state, kind);
        if (standing == 1)
        {
            state.Buildings.Remove(kind);
            if (kind == Plant) Clear(state);
        }
        else state.Buildings[kind] = standing - 1;
        return size;
    }

    private static void Clear(ScenarioState state)
    {
        state.CivilianLevelSize = 0f;
        state.CivilianWorkshopUnits = 0f;
        state.CivilianWorkshopPaid = 0f;
    }

    internal static void Carve(Campaign world, ScenarioState parent, ScenarioState child)
    {
        child.CivilianLevelSize = parent.CivilianLevelSize;
        child.CivilianWorkshopUnits = parent.CivilianWorkshopUnits;
        child.CivilianWorkshopPaid = parent.CivilianWorkshopPaid;
        ChangeOwner(world, child, parent.NationMapIndex, child.NationMapIndex);
        if (parent.Buildings.GetValueOrDefault(Plant) <= 0) Clear(parent);
    }

    internal static void ChangeOwner(Campaign world, ScenarioState state, int from, int to)
    {
        if (from == to || !(state.CivilianWorkshopUnits > 0f)) return;
        float amount = state.Buildings.GetValueOrDefault(Plant) * state.CivilianWorkshopUnits *
            BuildingCatalog.Get(Plant).CapacityGain;
        if (world.NationByMapIndex(from) is { } seller)
        {
            amount = MathF.Min(amount, MathF.Max(0f, seller.ConstructionCapacity));
            seller.ConstructionCapacity -= amount;
        }
        if (world.NationByMapIndex(to) is { } buyer) buyer.ConstructionCapacity += amount;
    }

    internal static bool LostSite(Campaign world, ConstructionProject project)
    {
        if (project.Size >= 1f) return false;
        var state = world.StateByMapIndex(project.StateMapIndex);
        if (state is null) return true;
        if (world.NationByMapIndex(state.NationMapIndex)?.Id == project.NationId) return false;
        // Fronts change between weekly market passes. Read today's control.
        HeldRegions.Refresh(world);
        return state.HeldById != project.NationId || !HeldRegions.Administered(world, state);
    }

    internal static float Contractors(Campaign c, Nation n)
    {
        float total = 0f;
        foreach (var state in c.StatesOf(n))
            total += state.Buildings.GetValueOrDefault(Plant) * LevelSize(state, Plant);
        return total;
    }
}
