// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class PresenceGateTests
{
    [TestSuite("--presence-entry-only", IncludeInDefaultRun = false,
        Description = "Check distinct populations, contested borders and available forces before peaceful entry.")]
    public static void Run()
    {
        SharedIdentity();
        DividedRegion();
        MixedCommunity();
        ReadyForces();
        BorderAndBase();
        EvacuationPosition();
        Console.WriteLine("PASS presence entry");
    }

    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Presence entry: " + detail);
    }

    private static bool Open(Campaign c) =>
        LandArrangementSystem.PresenceRefusal(c, c.Nations[0], c.StateByMapIndex(3003)).Length == 0;

    private static void SharedIdentity()
    {
        var c = LandArrangementTests.Fixture();
        var owner = c.Nations[1];
        var holder = c.Nations[0];
        var place = c.StateByMapIndex(3003);
        owner.FoundedCultures.Add("TENANTISH");
        Require(LandArrangementSystem.ProtectedShare(place, holder, owner) == 0f, "shared primary culture");
        var before = CampaignFingerprint.Of(c);
        var order = new LandArrangementCommand { IssuerId = holder.Id, RegionMapIndex = 3003, Action = "send_troops" };
        order.Apply(c);
        Require(!order.Done && !Open(c), "neither order nor menu can use shared identity");
        Require(CampaignFingerprint.Of(c) == before && c.LandArrangements.Count == 0, "no eviction or takeover");
        place.Claims.Add(holder.Tag);
        Require(Open(c), "a territorial claim is independent");
        place.Claims.Clear();
        owner.Stability = c.Defines.PresenceCollapseStability / 2f;
        Require(Open(c), "a collapsing government is a separate ground");
    }

    private static void DividedRegion()
    {
        var c = LandArrangementTests.Fixture();
        var holder = c.Nations[0];
        var target = c.StateByMapIndex(3003);
        target.ParentMapIndex = 3002;
        c.Nations[1].FoundedCultures.Add("tenantish");
        c.Homelands[holder.Id] = new() { 3002 };
        c.ScenarioTerritories[holder.Tag] = c.ProvinceMap.ProvincesOfState(3002).ToArray();
        Require(TerritorialClaims.TitleOf(c, holder, target) == TerritorialTitle.Homeland, "ordinary title kept");
        Require(!Open(c), "a neighbour's opening share is separate");
        target.Claims.Add(holder.Tag);
        Require(Open(c), "specific dispute on the other share");
        target.Claims.Clear();
        target.CoreTags.Add(holder.Tag);
        Require(Open(c), "explicit homeland");
        target.CoreTags.Clear();
        c.ScenarioTerritories[holder.Tag] = c.ProvinceMap.ProvincesOfState(3003).ToArray();
        Require(Open(c), "land actually held at the opening");
    }

    private static void MixedCommunity()
    {
        var c = LandArrangementTests.Fixture();
        var region = c.StateByMapIndex(3003);
        c.Nations[0].FoundedCultures.Add("ownerish");
        region.PopulationGroups.Clear();
        void People(string identity, int size) =>
            region.PopulationGroups.Add(new PopulationGroup { Culture = identity, Profession = "worker", Size = size });
        People("tenantish", 1_000_000);
        People("ownerish", 1_500_000);
        var share = LandArrangementSystem.ProtectedShare(region, c.Nations[0], c.Nations[1]);
        Require(share == .4f, "only unshared population counts, all residents form the denominator");
        region.Radicalism = region.SecessionPressure = 0f;
        region.PoliticalDivergence = -1;
        Require(!Open(c), "a peaceful minority does not suffice");
        region.Radicalism = c.Defines.CrisisConciliationHeat;
        Require(Open(c), "a threatened minority at the threshold qualifies");
        c.Defines.PresenceKinShare = .41f;
        Require(!Open(c), "the authored share still applies");
    }

    private static void ReadyForces()
    {
        var c = LandArrangementTests.Fixture();
        var a = c.Armies[0];
        Require(Open(c), "forces can arrive over controlled ground");
        a.CutOff = true;
        Require(!Open(c), "isolated force");
        a.CutOff = false;
        a.BattleId = 9;
        Require(!Open(c), "battle");
        a.BattleId = -1;
        a.EmbarkedFleetId = 4;
        Require(!Open(c), "embarked");
        a.EmbarkedFleetId = -1;
        a.SupplyLevel = 0f;
        Require(!Open(c), "unsupplied");
        a.SupplyLevel = 1f;
        a.ReadyDay = 1;
        Require(!Open(c), "not ready");
        a.ReadyDay = 0;
        c.Armies[1].Divisions = 10f;
        Require(!Open(c), "a stronger garrison cannot be evicted by this order");
    }

    private static void EvacuationPosition()
    {
        var c = LandArrangementTests.Fixture();
        var home = c.Armies[1];
        var old = home.ProvinceId;
        Require(LandArrangementSystem.SendTroops(c, c.Nations[0], c.StateByMapIndex(3003), out _), "entry");
        var point = c.ProvinceMap.CenterOf(home.ProvinceId);
        Require(home.ProvinceId != old && (home.Latitude, home.Longitude) == point, "evacuation coordinates");
    }

    private static void BorderAndBase()
    {
        var c = LandArrangementTests.Fixture();
        var holder = c.Nations[0];
        var owner = c.Nations[1];
        var map = c.ProvinceMap;
        foreach (var p in map.ProvincesOfState(3002))
            c.SetProvinceController(p, (ushort)owner.MapIndex);
        Require(!Open(c), "a blocked land route");
        owner.FoundedCultures.Add("tenantish");
        var lease = LandArrangementSystem.Grant(c, owner, holder, new[] { 3003 }, 0, 52f, "naval_base", "agreed");
        var stationed = c.Armies[0];
        stationed.ProvinceId = map.ProvincesOfState(3003)[0];
        stationed.StateMapIndex = 3003;
        Require(Open(c), "an operating leased base with its own force");
        Require(!LandArrangementSystem.WouldStay(c, holder, owner, lease), "shared culture cannot justify defying a notice");
    }
}
