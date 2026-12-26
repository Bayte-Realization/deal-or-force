using System;
using DealOrForce.Simulation;

internal static class HouseholdReadingTests
{
    [TestSuite("--household-reading-only", Order = 3588, IncludeInDefaultRun = false,
        Description = "Household coverage from real regional reviews, current shortages, missing quotes and country changes.")]
    public static void Run()
    {
        var world = new Campaign(541);
        var nation = new Nation { Id = 0, MapIndex = 100, Tag = "HH", Gdp = 100, Treasury = 8, StandardOfLiving = .65f };
        var other = new Nation { Id = 1, MapIndex = 101, Tag = "ZZ", Gdp = 50 };
        world.Nations.Add(nation);
        world.Nations.Add(other);
        ScenarioState Region(int index, int owner, long residents)
        {
            var state = new ScenarioState
            {
                MapIndex = index, NationMapIndex = owner, Population = residents, StandardOfLiving = .6f, Literacy = .8f
            };
            state.PopulationGroups.Add(new PopulationGroup
                { Size = residents, Employment = .9f, Wealth = .4f, StandardOfLiving = .6f });
            world.States.Add(state);
            return state;
        }
        var first = Region(401, 100, 1_000_000);
        var second = Region(402, 100, 3_000_000);
        var foreign = Region(403, 101, 10_000_000);
        foreign.BasicNeedsCoverage = .1f;
        foreign.LastHouseholdReviewDay = 0;
        HouseholdReading Read() => HouseholdReading.Read(world, nation);
        void SetQuote(Commodity good, float supply) => nation.Market[good] = new MarketQuote
            { Commodity = good, Demand = 100, Satisfaction = supply };
        var opening = CampaignFingerprint.Of(world);
        var empty = Read();
        Check(empty.Residents == 4_000_000 && empty.ReviewedResidents == 0 && !empty.Coverage.HasValue,
            "opening 100% defaults are not observed outcomes");
        Check(!empty.HasMarket && empty.MainShortage is null && CampaignFingerprint.Of(world) == opening,
            "reading an empty market creates neither quotes nor reviews");
        SetQuote(Commodity.Food, .8f);
        SetQuote(Commodity.Energy, .65f);
        SetQuote(Commodity.Pharmaceuticals, .5f);
        var market = Read();
        Check(market.HasMarket && market.MainShortage == Commodity.Food && !market.Coverage.HasValue,
            "the largest weighted gap can differ from the lowest raw satisfaction");
        DomesticCrisesTests.Day(world, 7);
        HouseholdEconomy.Review(world, nation, first, 0);
        var partial = Read();
        Check(partial.ReviewedResidents == first.Population && partial.Coverage == first.BasicNeedsCoverage,
            "an unreviewed region is excluded from the denominator");
        float projected = 1 - market.Food.Gap - market.Energy.Gap - market.Medicine.Gap;
        Check(MathF.Abs(projected - first.BasicNeedsCoverage) < .00001f,
            "the three reported weights agree with a live household review");
        SetQuote(Commodity.Food, 1);
        Check(Read().MainShortage == Commodity.Energy && Read().Coverage == partial.Coverage,
            "the latest market changes the bottleneck without rewriting a previous review");
        SetQuote(Commodity.Energy, 1);
        Check(Read().MainShortage == Commodity.Pharmaceuticals, "the current medicine shortage is identified");
        SetQuote(Commodity.Pharmaceuticals, 1);
        HouseholdEconomy.Review(world, nation, second, 0);
        var expected = (first.Population * (double)first.BasicNeedsCoverage + second.Population * (double)second.BasicNeedsCoverage)
            / (first.Population + second.Population);
        var before = CampaignFingerprint.Of(world);
        var reviewed = Read();
        Check(reviewed.Coverage.HasValue && Math.Abs(expected - reviewed.Coverage.Value) < .00001 &&
            reviewed.ReviewedResidents == reviewed.Residents && reviewed.MainShortage is null,
            "unequal populations weight their actual outcomes, independently of a recovered market");
        Check(HouseholdReading.Read(world, other).Coverage == .1f && Read() == reviewed &&
            CampaignFingerprint.Of(world) == before, "switching nations cannot reuse prior observations or change the campaign");
        nation.Market[Commodity.Energy].Demand = 0;
        Check(!Read().HasMarket && Read().Energy.Satisfied is null, "an empty quote does not claim complete supply");
        nation.Market.Remove(Commodity.Food);
        SetQuote(Commodity.Pharmaceuticals, .2f);
        Check(Read().MainShortage is null, "a missing good prevents a categorical ranking");
        world.Defines.HouseholdDynamicsEnabled = false;
        Check(!Read().Enabled && !Read().Coverage.HasValue && Read().ReviewedResidents == 0,
            "disabled reviews cannot expose a stale household figure");
    }

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException("Household reading: " + detail);
        Console.WriteLine("PASS household reading: " + detail);
    }
}
