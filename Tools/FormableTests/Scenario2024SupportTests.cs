using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

public static class Scenario2024SupportTests
{
    // Seed 42 without the map at d3b1aad5, before 16_war_support.json.
    private const ulong BeforeSupport = 6841031333957646847UL;

    [TestSuite("--scenario-2024-support-only", Order = 3103, IncludeInDefaultRun = true,
        Description = "Reversing only the new war support estimates restores the 2024 opening without the map")]
    public static void Run()
    {
        var world = Campaign.CreateBootstrap(42);
        var opening = CampaignFingerprint.Of(world);
        var estimates = ReadEstimates();
        var countries = world.Nations.ToDictionary(n => n.Tag, StringComparer.Ordinal);
        foreach (var (tag, support) in estimates)
            if (countries[tag].WarSupport != support)
                throw new Exception($"2024 support mismatch for {tag}");

        // The six explicit values in 00_countries remain in force in both worlds.
        ulong previous;
        try
        {
            foreach (var tag in estimates.Keys) countries[tag].WarSupport = 1f;
            previous = CampaignFingerprint.Of(world);
        }
        finally
        {
            foreach (var (tag, support) in estimates) countries[tag].WarSupport = support;
        }

        if (previous != BeforeSupport || opening == previous)
            throw new Exception($"2024 support rollback failed, opening {opening}, prior {previous}");
        if (CampaignFingerprint.Of(world) != opening)
            throw new Exception("2024 support restoration changed the world");
        Console.WriteLine($"PASS 2024 support {estimates.Count} estimates, opening {opening}, prior {previous}, restored");
    }

    private static Dictionary<string, float> ReadEstimates()
    {
        var file = GameDataLoader.DataFiles("history", "countries", ScenarioHistory.BaseFolder)
            .Single(path => Path.GetFileName(path) == "16_war_support.json");
        using var data = JsonDocument.Parse(File.ReadAllText(file), GameDataLoader.ForgivingJson);
        var estimates = data.RootElement.EnumerateObject().ToDictionary(row => row.Name,
            row => row.Value.GetProperty("war_support").GetSingle(), StringComparer.Ordinal);
        if (estimates.Count != 232)
            throw new Exception($"2024 support expected 232 estimates, found {estimates.Count}");
        return estimates;
    }
}
