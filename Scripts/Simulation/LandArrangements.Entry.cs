// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class LandArrangementSystem
{
    // Only the part of the local population the other government does not also
    // represent can supply this ground for intervention. Do not change war aims.
    internal static float ProtectedShare(ScenarioState region, Nation holder, Nation owner)
    {
        var cultures = WarAims.Cultures(holder);
        cultures.ExceptWith(WarAims.Cultures(owner));
        return WarAims.CultureShare(region, cultures);
    }

    private static bool CanProtect(Campaign c, ScenarioState region, float share)
    {
        if (share <= 0f || share < c.Defines.PresenceKinShare) return false;
        return share > .5f || ProtectionCrisis(c.Defines, region);
    }

    // The same local distress that opens domestic conciliation.
    private static bool ProtectionCrisis(Defines rules, ScenarioState region) =>
        PoliticalCohorts.UnrestHeat(region) >= rules.CrisisConciliationHeat || region.SecessionPressure >= .12f;

    // A partition remembers its original state for peace and restoration. For
    // peacetime deployment that alone is not a title to a neighbour's share.
    internal static TerritorialTitle EntryTitle(Campaign c, Nation holder, ScenarioState region)
    {
        var title = TerritorialClaims.TitleOf(c, holder, region);
        if (title != TerritorialTitle.Homeland || region.ParentMapIndex <= 0) return title;
        if (DirectHomeland(c, holder, region)) return title;
        return region.Claims.Contains(holder.Tag, StringComparer.OrdinalIgnoreCase)
            ? TerritorialTitle.Claim : TerritorialTitle.None;
    }

    private static bool DirectHomeland(Campaign c, Nation holder, ScenarioState region) =>
        region.CoreTags.Contains(holder.Tag, StringComparer.OrdinalIgnoreCase) ||
        c.Homelands.TryGetValue(holder.Id, out var home) && home.Contains(region.MapIndex) ||
        HeldAtStart(c, holder, region);

    private static bool HeldAtStart(Campaign c, Nation holder, ScenarioState region)
    {
        // Maps without opening province evidence retain their ordinary titles.
        if (c.ProvinceMap is null || !c.ScenarioTerritories.TryGetValue(holder.Tag, out var opening)) return true;
        foreach (var province in c.ProvinceMap.ProvincesOfState(region.MapIndex))
            if (Array.IndexOf(opening, province) >= 0) return true;
        return false;
    }

    private static bool ActiveLease(Campaign c, Nation holder, ScenarioState region) =>
        Covering(c, region.MapIndex, holder.Id) is { Kind: Lease } lease &&
        c.NationById(lease.OwnerId)?.MapIndex == region.NationMapIndex && InForce(c, lease);

    private readonly struct EntryForce
    {
        private readonly Campaign World;
        private readonly Nation Holder;
        private readonly ScenarioState Region;
        private readonly int OwnerId;

        public EntryForce(Campaign world, Nation holder, ScenarioState region)
        {
            World = world;
            Holder = holder;
            Region = region;
            OwnerId = world.NationByMapIndex(region.NationMapIndex).Id;
        }

        public string Refusal(bool leased)
        {
            if (World is not { ProvinceMap: not null, ProvinceController: not null }) return Loc.Get("Nowhere to send them.");
            var land = ReachableGround(leased);
            double divisions = 0, power = 0, defence = 0;
            foreach (var army in World.Armies)
            {
                defence += LocalDefence(army);
                if (!land.Contains(army.ProvinceId) || !Ready(army)) continue;
                divisions += army.Divisions;
                power += army.Power;
            }
            return Requirement(divisions, power > defence);
        }

        private string Requirement(double divisions, bool canDisplace)
        {
            if (divisions < World.Defines.PresenceMinimumDivisions)
                return Loc.Format("presence.entry_access", World.Defines.PresenceMinimumDivisions);
            return canDisplace ? "" : Loc.Get("presence.entry_defence");
        }

        private double LocalDefence(Army a)
        {
            if (a.NationId != OwnerId) return 0d;
            if (!OnTarget(a.ProvinceId)) return 0d;
            return a.InBattle ? double.PositiveInfinity : Math.Max(0f, a.Power);
        }

        private bool OnTarget(int province) =>
            province > 0 && province <= World.ProvinceMap.ProvinceCount &&
            World.ProvinceMap.ProvinceToState[province] == Region.MapIndex;

        private bool Ready(Army a) =>
            a is { Personnel: > 0, Strength: > 0, Organisation: > 0, SupplyLevel: > 0, Divisions: > 0,
                InBattle: false, IsMoving: false, CutOff: false, EmbarkedFleetId: < 0, AssignedWarId: < 0 } &&
            a.NationId == Holder.Id && a.ReadyDay <= World.ElapsedDays;

        // Walk back from the border across controlled home territory. A formation
        // stationed in an existing leased base can start inside the region itself.
        private HashSet<int> ReachableGround(bool leased)
        {
            var reached = new HashSet<int>();
            var open = EntryPoints(leased, reached);
            while (open.TryDequeue(out var p))
                foreach (var next in World.ProvinceMap.LandNeighbors[p])
                {
                    if (reached.Contains(next) || !CanApproach(next, p)) continue;
                    reached.Add(next);
                    open.Enqueue(next);
                }
            return reached;
        }

        private Queue<int> EntryPoints(bool leased, HashSet<int> reached)
        {
            var map = World.ProvinceMap;
            var open = new Queue<int>();
            foreach (var p in map.ProvincesOfState(Region.MapIndex))
            {
                if (map.IsWater(p)) continue;
                int control = World.ProvinceController[p];
                if (leased && control == Holder.MapIndex) reached.Add(p);
                if (control == Region.NationMapIndex || reached.Contains(p)) open.Enqueue(p);
            }
            return open;
        }

        private bool CanApproach(int from, int to) =>
            World.ProvinceMap.ProvinceToNation[from] == Holder.MapIndex &&
            World.ProvinceController[from] == Holder.MapIndex &&
            !World.DestroyedProvinces.Contains(from) && !LandCrossings.StepClosed(World, Holder.Id, from, to);
    }
}
