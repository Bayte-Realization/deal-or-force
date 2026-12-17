using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class EarlyColonyTests
{
    [TestSuite("--early-colonies-only", Order = 3186, IncludeInDefaultRun = false,
        Description = "Historical settlement prices, AI starts, payment, refusal, reload and present-day controls.")]
    public static void Run()
    {
        try
        {
            CheckOpening("1619", "ENG");
            CheckOpening("1854", "GBR");
            foreach (var year in new[] { "1986", "2024" })
            {
                var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                Check(ColonisationCore.Cost(c, null) == c.Defines.ColonisationCostBase &&
                      ColonisationCore.AiMonthlyChance(c) == c.Defines.AiColonisationChancePerMonth,
                    year + " keeps the original expedition price and AI rate");
            }
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void CheckOpening(string year, string tag)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        Check(ScenarioWorldCheck.AttachMap(c, out _), year + " attached");
        var n = c.NationByTag(tag);
        var target = c.States.First(s => ColonisationCore.IsUnclaimed(s) && string.IsNullOrEmpty(s.Treaty) &&
            ColonisationCore.Provinces(c, s) == 1 && !ColonisationCore.Claims(s, n) && ColonisationCore.Reaches(c, n, s));
        var cost = ColonisationCore.CostFor(c, n, target);
        var cash = n.Treasury;
        var scale = year == "1619" ? c.Defines.PreindustrialColonyCostScale : c.Defines.IndustrialColonyCostScale;
        Check(cost > 0 && cost == (c.Defines.ColonisationCostBase + c.Defines.ColonisationCostPerProvinceRoot) * scale &&
              cash >= c.Defines.AiColonisationTreasuryMultiple * cost, year + " opening treasury covers the reserve");
        var chance = c.Defines.AiColonisationChancePerMonth;
        c.Defines.AiColonisationChancePerMonth = 0;
        Check(ColonisationCore.AiMonthlyChance(c) == 0, year + " disabling AI expeditions still works");
        c.Defines.AiColonisationChancePerMonth = chance;

        ColoniseCommand Send()
        {
            var command = new ColoniseCommand { IssuerId = n.Id, StateMapIndex = target.MapIndex };
            command.Apply(c);
            return command;
        }
        n.Treasury = 0;
        Check(ColonisationCore.Refusal(c, n, target).Length > 0 && !Send().Started &&
              n.Treasury == 0 && target.ColonistMapIndex == 0, year + " no free expedition");
        n.Treasury = cash;
        Check(Send().Started && !Send().Started && n.Treasury == cash - cost &&
              target.ColonistMapIndex == n.MapIndex, year + " quote and single debit agree");
        Check(ScenarioWorldCheck.Run(c, 4) == null && target.ColonisationProgress is > 0 and < 1,
            year + " settlement advances in real ticks");
        if (year == "1619")
            Check(c.States.Any(s => s != target && ColonisationCore.Colonist(c, s) is { IsHuman: false }),
                "1619 AI starts an independent expedition with ordinary funds and rolls");

        var hash = CampaignFingerprint.Of(c);
        var progress = target.ColonisationProgress;
        target.ColonisationProgress = 0;
        Check(CampaignFingerprint.Of(c) != hash, year + " settlement progress changes the fingerprint");
        target.ColonisationProgress = progress;
        var result = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
        var restored = result.Campaign;
        Check(result.Success && ScenarioWorldCheck.AttachMap(restored, out _), year + " reload and map");
        var site = restored.States.Single(s => s.MapIndex == target.MapIndex);
        Check(site.ColonisationProgress == progress && site.ColonistMapIndex == n.MapIndex &&
              CampaignFingerprint.Of(restored) == hash, year + " the same expedition resumes after loading");

        // Isolate the last settlement step on this disposable copy. The full,
        // unaccelerated campaign is observed separately by SimBench --colonies-trace.
        site.ColonisationProgress = 1f - 1f / ColonisationCore.DaysFor(restored, restored.NationByTag(tag), site);
        ColonisationCore.Tick(restored);
        var province = restored.ProvinceMap.ProvincesOfState(site.MapIndex)[0];
        Check(site.ColonisedDay == restored.ElapsedDays && !site.Unclaimed && site.ColonistMapIndex == 0 &&
              site.NationId == tag && site.Population > 0 && restored.ProvinceMap.ProvinceToNation[province] == n.MapIndex &&
              restored.ProvinceController[province] == n.MapIndex, year + " settlers, ownership and control arrive together");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS early colony " + message);
    }
}
