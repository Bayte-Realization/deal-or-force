// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Controls;

internal static class LocalIndustryTests
{
    private const BuildingKind Plant = BuildingKind.CivilianIndustry;

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Local industry: " + message);
        Console.WriteLine("PASS " + message);
    }

    private static bool Close(float a, float b) => MathF.Abs(a - b) < .00001f;

    public static void Run()
    {
        var world = ScenarioLibrary.Create(ScenarioLibrary.Find("2024_neutral"), 42);
        Check(ScenarioWorldCheck.AttachMap(world, out var error), "neutral world loads " + error);
        var country = world.NationByTag("PSE");
        world.ConfigureSinglePlayer(country.Id);
        var region = world.StatesOf(country).OrderByDescending(s => s.Population).First();
        var price = ConstructionCost.Quote(world, country, region, Plant);
        Check(price.LocalContribution > 0 && price.Cost >= price.Standard * world.Defines.DemolitionRefund,
            "a small economy can share the first contract, without salvage arbitrage");
        Check(ConstructionCost.Quote(world, country, region, BuildingKind.ElectronicsPlant).LocalContribution == 0,
            "an ordinary project keeps its regional price");
        var foreign = world.StatesOf(world.NationByTag("ALB")).First();
        Check(ConstructionCost.Quote(world, country, foreign, Plant).LocalContribution == 0,
            "a site in a foreign region cannot use the national contribution");
        var share = world.Defines.FirstIndustryGdpShare;
        world.Defines.FirstIndustryGdpShare = 0f;
        Check(ConstructionCost.Of(world, country, region, Plant) == price.Standard, "scenario can switch the contribution off");
        world.Defines.FirstIndustryGdpShare = share;
        var priceBefore = CampaignFingerprint.Of(world);
        var preview = QuickAmountRules.PlanEverywhereConstruction(world, country, new[] { region }, Plant, 3);
        Check(priceBefore == CampaignFingerprint.Of(world) && preview.TotalBuildings == 3 &&
              Close(preview.TotalCost, price.Cost + 2 * price.Standard), "first contract only, also in a three-site preview");
        var actual = BatchActionUndo.ExecuteEverywhereConstruction(world, country, new[] { region }, Plant, 3);
        var contracts = world.Construction.Where(p => p.NationId == country.Id).ToArray();
        Check(contracts.Length == 3 && contracts[0].Cost == price.Cost && contracts.Skip(1).All(p => p.Cost == price.Standard) &&
              Close(contracts.Sum(p => p.Cost), actual.TotalCost), "preview, committed batch and actual site bills agree");
        Check(BatchActionUndo.TryUndo(world, country.Id, out _) && ConstructionCost.Of(world, country, region, Plant) == price.Cost,
            "undo releases the contribution for the next order");
        Staff(world, country);
        Demolish(world, country, region, price);
        TwoRegions(world, world.NationByTag("ALB"));
    }

    private static void Staff(Campaign world, Nation country)
    {
        var weeks = world.Defines.ArmyStaffExpansionWeeks;
        var cost = Attrition.StaffDivisionCost(world, country);
        Check(weeks > 0 && !Attrition.CanExpand(world, country, cost), "the opening deficit protects peacetime savings");
        country.IsHuman = false;
        Check(!Attrition.CanExpand(world, country, cost), "the same protection applies to the computer");
        country.IsHuman = true;
        world.Defines.ArmyStaffExpansionWeeks = 0;
        Check(Attrition.CanExpand(world, country, cost), "scenario can switch peacetime protection off");
        world.Defines.ArmyStaffExpansionWeeks = weeks;
        var order = new RaiseArmyCommand { IssuerId = country.Id, StateMapIndex = country.CapitalStateMapIndex };
        order.Apply(world);
        Check(order.FailureReason.Length == 0 && RecruitmentSystem.InTraining(world, country.Id).Divisions == 1,
            "manual orders remain possible and the staff counts the paid division immediately");
    }

    private static void Demolish(Campaign world, Nation country, ScenarioState region, ConstructionCost.SitePrice price)
    {
        region.Buildings[Plant] = 1;
        Check(ConstructionCost.Quote(world, country, region, Plant).LocalContribution == 0,
            "an existing plant blocks a second contribution");
        var proceeds = ConstructionCost.DemolitionProceeds(world, country, region, Plant);
        new QueueConstructionCommand { IssuerId = country.Id, StateMapIndex = region.MapIndex, Building = Plant }.Apply(world);
        Check(world.Construction.Any(site => site.NationId == country.Id) && proceeds <= price.Cost &&
              ConstructionCost.DemolitionProceeds(world, country, region, Plant) == proceeds,
            "a second order cannot inflate the last plant's demolition quote");
        var before = country.Treasury;
        new DemolishBuildingCommand { IssuerId = country.Id, StateMapIndex = region.MapIndex, Building = Plant }.Apply(world);
        Check(Close(country.Treasury - before, proceeds) && region.Buildings.GetValueOrDefault(Plant) == 0,
            "the demolition command pays exactly the quoted proceeds");
    }

    private static void TwoRegions(Campaign world, Nation country)
    {
        world.ConfigureSinglePlayer(country.Id);
        country.Treasury = 2f;
        var regions = world.StatesOf(country).Where(s => s.Population > 0).ToArray();
        foreach (var region in world.StatesOf(country)) region.Buildings.Remove(Plant);
        Check(regions.Length >= 2 && QuickAmountRules.PlanEverywhereConstruction(world, country,
            Array.Empty<ScenarioState>(), Plant, 1).Items.Count == 0, "an empty selection never expands to the entire country");
        var plan = QuickAmountRules.PlanEverywhereConstruction(world, country, regions, Plant, 1);
        Check(plan.Items.Count >= 2, "two different regions are eligible");
        var first = ConstructionCost.Quote(world, country, plan.Items[0].Region, Plant);
        Check(first.LocalContribution > 0 && plan.Items[0].Cost == first.Cost &&
              plan.Items.Skip(1).All(item => item.Cost == ConstructionCost.Quote(world, country, item.Region, Plant).Standard),
            "one national contribution across regions, with separate regional prices");
        BatchActionUndo.ExecuteEverywhereConstruction(world, country, regions, Plant, 1);
        Check(Close(world.Construction.Where(p => p.NationId == country.Id).Sum(p => p.Cost), plan.TotalCost),
            "a group order charges exactly the previewed total");
    }
}
