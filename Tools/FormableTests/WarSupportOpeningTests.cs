// SPDX-License-Identifier: GPL-3.0-only
using System;
using DealOrForce.Simulation;

internal static class WarSupportOpeningTests
{
    [TestSuite("--war-support-opening-only", IncludeInDefaultRun = false,
        Description = "2024 support history, civil-war floors and saved maximum support")]
    internal static void Run()
    {
        if (new Nation().WarSupport != 1f)
            throw new Exception("Old saves rely on the original WarSupport default.");
        Check("2024_neutral", false);
        Check("2024", true);
        Console.WriteLine("PASS 2024 support history and saved values");
    }

    private static void Check(string scenario, bool factions)
    {
        var c = ScenarioLibrary.Create(ScenarioLibrary.Find(scenario), 42);
        if (!ScenarioWorldCheck.AttachMap(c, out var error)) throw new Exception(error);
        foreach (var n in c.Nations)
        {
            if (n.Movement is not null || !string.IsNullOrEmpty(n.FactionId) || n.Population <= 0) continue;
            if (!(n.WarSupport > 0 && n.WarSupport < 1))
                throw new Exception($"Missing opening support for {scenario} {n.Tag}");
        }

        // Two formerly omitted entries, an existing entry and a faction-war minimum.
        void Expect(string tag, float value)
        {
            var n = c.NationByTag(tag);
            if (n is null || MathF.Abs(n.WarSupport - value) > 1e-6f)
                throw new Exception($"Unexpected opening support for {scenario} {tag}");
        }
        Expect("CHN", .73f);
        Expect("NGA", .47f);
        Expect("UKR", .88f);
        Expect("ISR", factions ? .81f : .65f);
        if (!factions) return;

        c.NationByTag("CHN").WarSupport = 1f;
        c.NationByTag("NGA").WarSupport = .123f;
        const string label = "support-test";
        var snapshot = SaveSystem.ExportNetworkSnapshot(c, label);
        var loaded = SaveSystem.ImportNetworkSnapshot(snapshot, label);
        if (!loaded.Success || loaded.Campaign.NationByTag("CHN").WarSupport != 1f ||
            loaded.Campaign.NationByTag("NGA").WarSupport != .123f)
            throw new Exception("Scenario history overwrote campaign support.");
    }
}
