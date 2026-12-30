// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using DealOrForce.Modding;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;
using DealOrForce.Simulation.Kernels;

internal static class EarlyEquipmentTests
{
    private readonly record struct Kit(float Arms, float Steel = 0, float Vehicles = 0, float Electronics = 0);
    private readonly record struct Formation(string Id, float Divisions = 1f);
    private static readonly Formation Guns = new("artillery_corps");
    private static readonly Formation Marines = new("marine_brigade");
    private static readonly Formation Pike = new("pike_and_shot", .2f);
    private static readonly Formation Rifle = new("rifle_infantry", .4f);

    [TestSuite("--early-equipment-only", IncludeInDefaultRun = false,
        Description = "Dated replacement kits, saved formation weights, market openings and modern control")]
    public static void Run()
    {
        var old = (NativeKernelsLoader.EnableEquipment, NativeEquipment.EnableQueues);
        try
        {
            foreach (var year in new[] { "1619", "1854", "1986", "2024" })
            {
                var history = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                new ModLoader().ApplyCampaignData(history);
                CheckYear(history, false);
                CheckYear(history, true);
                if (year == "1854") CustomOpening(history);
            }
            Console.WriteLine("PASS early replacement kits and modern controls");
        }
        finally
        {
            (NativeKernelsLoader.EnableEquipment, NativeEquipment.EnableQueues) = old;
            ScenarioHistory.UseBase();
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            Availability.ResetCatalog();
            EraSets.ResetCatalog();
        }
    }

    private static Campaign Fixture(Campaign history)
    {
        var c = EquipmentReplenishmentTests.Fixture();
        c.ScenarioMeta = history.ScenarioMeta;
        c.ScenarioFlags = history.ScenarioFlags;
        c.HistoryFolder = history.HistoryFolder;
        c.InheritedIdentity = history.InheritedIdentity;
        c.HistoricalEra = history.HistoricalEra;
        return c;
    }

    private static void CheckYear(Campaign history, bool native)
    {
        NativeKernelsLoader.EnableEquipment = NativeEquipment.EnableQueues = native;
        var c = Fixture(history);
        switch (c.IdentityFolder)
        {
            case "1619":
                Deliver(c, Pike, new(1.6f));
                Deliver(c, new(Pike.Id), new(1.6f));
                Deliver(c, Guns, new(3.5f));
                Deliver(c, Marines, new(2.3f));
                Missing(c, Pike, "Arms");
                Stage(c, 3, 0);
                Deliver(c, Pike, new(1.2f, .4f));
                Missing(c, Pike, "Steel");
                break;
            case "1854":
                Deliver(c, Rifle, new(1.2f, .4f));
                Deliver(c, Marines, new(1.6f, .7f));
                Deliver(c, Guns, new(2f, 1.5f));
                Openings(c);
                break;
            default:
                Deliver(c, Guns, new(2f, 1.5f, .6f, .4f));
                Missing(c, Guns, "MotorVehicles");
                Missing(c, Marines, "Electronics");
                break;
        }
    }

    private static void Stage(Campaign c, int index, int day)
    {
        c.RestoreRuntimeState(c.Date, day, true, c.Random.State, 0, null, 0, 1, 0, true,
            null, null, null, null);
        c.HistoricalEra = LateModernEra.Restore(c, new EraClock(index, 0, day, 0, 0));
    }

    private static void Openings(Campaign c)
    {
        Stage(c, 4, 728);
        Deliver(c, Guns, new(2f, 1.5f, .3f));
        Missing(c, Guns, "MotorVehicles");
        Stage(c, 6, 0);
        Deliver(c, Guns, new(2f, 1.5f, .6f));
        Stage(c, 6, 546);
        Deliver(c, Guns, new(2f, 1.5f, .6f, .2f));
        Missing(c, Guns, "Electronics");
        Stage(c, 6, 1092);
        Deliver(c, Guns, new(2f, 1.5f, .6f, .4f));
    }

    private static void CustomOpening(Campaign history)
    {
        using var rules = JsonDocument.Parse("""
            {"market_opening":{"Electronics":{"era":"industrial","earlier":"ConsumerGoods","share":0.30}}}
            """);
        var errors = new List<string>();
        HistoricalMarkets.Merge(rules.RootElement, errors);
        Check(errors.Count == 0, "valid mod");
        var c = Fixture(history);
        Deliver(c, Guns, new(2f, 1.5f, 0f, .4f));
        Missing(c, Guns, "Electronics");
    }

    private static Army Prepare(Campaign c, Formation template)
    {
        var a = c.Armies[0];
        a.TemplateId = template.Id;
        a.Divisions = template.Divisions;
        a.Personnel = a.MaxPersonnel = (int)MathF.Round(a.Divisions * MilitaryBootstrap.DivisionSize);
        a.Equipment = .2f;
        var n = c.Nations[0];
        n.DailyEquipmentReplacement.Clear();
        foreach (var id in EquipmentLogistics.Goods) n.Stockpiles[id] = 1f;
        Check(EquipmentLogistics.DailyLimit(c, a) > 0f, "eligible fixture " + template);
        return a;
    }

    private static void Missing(Campaign c, Formation template, string material)
    {
        var a = Prepare(c, template);
        var n = c.Nations[0];
        n.Stockpiles[material] = 0f;
        EquipmentLogistics.ReplenishDay(c);
        Check(a.Equipment == .2f && n.DailyEquipmentReplacement.Count == 0, template + " missing " + material);
    }

    private static void Deliver(Campaign c, Formation template, Kit kit)
    {
        var a = Prepare(c, template);
        var n = c.Nations[0];
        var rates = new[] { kit.Arms, kit.Vehicles, kit.Steel, kit.Electronics };
        for (var i = 0; i < rates.Length; i++)
            if (rates[i] == 0) n.Stockpiles[EquipmentLogistics.Goods[i]] = 0;
        var before = (a.TemplateId, a.Personnel, a.MaxPersonnel, a.Divisions, n.Treasury, c.Random.State);
        var limit = EquipmentLogistics.DailyLimit(c, a);
        EquipmentLogistics.ReplenishDay(c);
        Check(MathF.Abs(a.Equipment - .2f - limit) < 1e-6f, template + " received full daily share");
        Check(before == (a.TemplateId, a.Personnel, a.MaxPersonnel, a.Divisions, n.Treasury, c.Random.State),
            "no conversion, personnel, money or random draw");
        for (var i = 0; i < rates.Length; i++)
        {
            var id = EquipmentLogistics.Goods[i];
            var debit = rates[i] * template.Divisions * (a.Equipment - .2f);
            Check(MathF.Abs(n.DailyEquipmentReplacement.GetValueOrDefault(id) - debit) < 1e-6f, template + " " + id);
            var opening = rates[i] == 0 ? 0f : 1f;
            Check(MathF.Abs(opening - n.Stockpiles[id] - debit) < 1e-6f, "stock " + id);
        }
    }

    private static void Check(bool passed, string message)
    {
        if (!passed) throw new InvalidDataException("Replacement kit " + message);
    }
}
