// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class OpeningIncomeTests
{
    [TestSuite("--opening-income-only", IncludeInDefaultRun = false,
        Description = "Final historical ground sets household income once and a restored country keeps it.")]
    public static void Run()
    {
        foreach (var year in new[] { "1619", "1854" }) Historical(year);
        foreach (var year in new[] { "1986", "2024" })
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
            Check(c.Nations.Any(n => n.IncomeBaseline > 0), year + " still measures its first market");
        }
    }

    private static void Historical(string year)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
        var opening = c.Nations.Where(n => n.Movement is null && n.Population > 1000).ToArray();
        var provisional = opening.Where(n => c.StatesOf(n).Length == 0).ToArray();
        Check(provisional.Length > 0 && provisional.All(n => n.IncomeBaseline == 0 && n.IncomeFactor == 1),
            year + " residual arms cannot set income before the map");
        Check(opening.All(n => n.IncomeBaseline == 0 && n.IncomeFactor == 1), "provisional economy cleared");
        Check(ScenarioWorldCheck.AttachMap(c, out var error), year + " " + error);
        var real = opening.Where(n => c.StatesOf(n).Any(s => s.Population > 0)).ToArray();
        Check(real.Length > 0 && real.All(n => n.IncomeBaseline > 0 && n.IncomeFactor == 1),
            year + " first real production is the reference");
        var sample = real[0];
        var income = sample.IncomeBaseline;
        MarketSystem.Prime(c);
        Check(sample.IncomeBaseline == income, year + " a second prime preserves the base");
        Restored(c, sample);
    }

    private static void Restored(Campaign c, Nation original)
    {
        original.IncomeBaseline = .25f;
        original.IncomeFactor = 1.75f;
        using var buffer = new MemoryStream();
        SaveSystem.WriteBinary(buffer, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        buffer.Position = 0;
        var copy = SaveSystem.ReadBinary(buffer).Restore();
        Check(ScenarioWorldCheck.AttachMap(copy, out var error), error);
        var n = copy.NationById(original.Id);
        Check(n.IncomeBaseline == .25f && n.IncomeFactor == 1.75f, "day-zero reload must not rebase");
        var next = copy.Nations.First(x => x.Id != n.Id && x.Population > 1000 && copy.HasOwnedLand(x));
        copy.SetPlayer(next.Id);
        copy.SetPlayer(n.Id);
        Check(n.IncomeBaseline == .25f && n.IncomeFactor == 1.75f, "seat changes preserve the country's reference");
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }
}
