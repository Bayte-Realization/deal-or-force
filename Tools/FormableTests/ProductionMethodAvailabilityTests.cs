using System;
using System.Collections.Generic;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class ProductionMethodAvailabilityTests
{
    [TestSuite("--production-method-availability-only", Order = 4776, IncludeInDefaultRun = false,
        Description = "Optional production method rules, command refusal, retained selections and mod removal")]
    public static void Run()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            new ModLoader().ApplyCampaignData(c);
            var n = c.NationByTag("ENG");
            var method = ProductionMethods.Find("pm_civilian_mechanized");
            Check(n is not null && method is not null && !n.Landless, "1619 England and standard method");
            c.ConfigureSinglePlayer(n.Id);
            n.Literacy = 1f;
            n.Productivity = 1f;
            n.Technologies.RemoveAll(id => id == "steam_power");
            n.ActiveProductionMethods.Remove(method.BuildingId);
            var command = new SetProductionMethodCommand
            {
                IssuerId = n.Id, BuildingId = method.BuildingId, MethodId = method.Id
            };
            // Replace any optional bookmark rule, including its era window.
            Merge("""{"production_methods":{"pm_civilian_mechanized":{"remove":true}}}""");
            Check(ProductionMethods.CanUse(c, n, method, out _), "no rule leaves existing requirements intact");
            Merge("""{"production_methods":{"pm_civilian_mechanized":{"requires_technologies":["steam_power"]}}}""");
            var fp = CampaignFingerprint.Of(c);
            var rng = c.Random.State;
            Check(!ProductionMethods.CanUse(c, n, method, out var reason) && reason.Length > 0 &&
                  reason == Availability.Refusal(c, n, Availability.ProductionMethods, method.Id), "reason for refusal");
            command.Apply(c);
            Check(fp == CampaignFingerprint.Of(c) && rng == c.Random.State &&
                  ProductionMethods.ActiveFor(n, method.Building)?.Id != method.Id, "locked command is inert");
            n.Technologies.Add("steam_power");
            Check(ProductionMethods.CanUse(c, n, method, out _), "national discovery opens a method");
            command.Apply(c);
            Check(ProductionMethods.ActiveFor(n, method.Building)?.Id == method.Id, "command accepted");
            Merge("""{"production_methods":{"pm_civilian_mechanized":{"enabled":false}}}""");
            Check(!ProductionMethods.CanUse(c, n, method, out _) &&
                  ProductionMethods.ActiveFor(n, method.Building)?.Id == method.Id, "accepted choice survives a rule change");
            new SetProductionMethodCommand
            {
                IssuerId = n.Id, BuildingId = method.BuildingId,
                MethodId = ProductionMethods.DefaultFor(method.Building).Id
            }.Apply(c);
            Check(ProductionMethods.ActiveFor(n, method.Building)?.IsDefault == true, "return to baseline");
            Merge("""{"production_methods":{"pm_civilian_mechanized":{"remove":true}}}""");
            n.Literacy = 0f;
            Check(!ProductionMethods.CanUse(c, n, method, out _), "literacy requirement survives removal");
            n.Literacy = 1f;
            Check(ProductionMethods.CanUse(c, n, method, out _), "mod can remove the table entry");
            Console.WriteLine("PASS production method availability");
        }
        finally
        {
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ScenarioContent.Clear();
            Availability.ResetCatalog();
        }
    }

    private static void Merge(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var errors = new List<string>();
        Availability.Merge(doc.RootElement, errors);
        Check(errors.Count == 0, string.Join(" / ", errors));
    }

    private static void Check(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException("Production methods: " + detail);
    }
}
