using System;
using DealOrForce.Simulation;

internal static class ExportMineSaveTests
{
    [TestSuite("--export-mine-save-only", IncludeInDefaultRun = true,
        Description = "Keep the chosen export investment rule when a campaign is restored.")]
    public static void Run()
    {
        foreach (var scenario in new[] { "2024", "custom" })
        foreach (var enabled in new[] { true, false })
        {
            var c = new Campaign(792) { ScenarioId = scenario };
            c.AddNation(new Nation { Tag = "AAA", Name = "Supplier", MapIndex = 1, Population = 10000 });
            c.Defines.AiBuildExportMines = enabled;
            var save = SaveSystem.CampaignSave.Capture(c, "");
            if (scenario == "2024" && (save.ScenarioRules != null || save.ExportMinesActive.HasValue != enabled))
                throw new Exception("Legacy base saves must remain unmarked when export planning is off");
            if (scenario != "2024" && (save.ScenarioRules == null || save.ExportMinesActive.HasValue))
                throw new Exception("A scenario must keep the flag in its own rules");
            if (save.Restore().Defines.AiBuildExportMines != enabled)
                throw new Exception($"Export investment changed on load ({scenario}, {enabled})");
        }
        Console.WriteLine("PASS export mines: old, enabled and scenario-specific rules survive restoration");
    }
}
