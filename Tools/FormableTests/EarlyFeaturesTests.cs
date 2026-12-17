using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class EarlyFeaturesTests
{
    [TestSuite("--early-features-only", Order = 3203, IncludeInDefaultRun = false,
        Description = "Feature gates, HUD, support and doctrine access across historical transitions.")]
    public static void Run()
    {
        try
        {
            foreach (var year in new[] { "1619", "1854" })
            {
                var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                Check(ScenarioWorldCheck.AttachMap(c, out _), year + " map");
                var n = c.Player;
                var air = TacticalDoctrineCatalog.OnShelf(DoctrineSlots.Air).First();
                n.AirExperience = 12f; // an older save could already have banked experience
                var army = n.ArmyExperience;
                c.IsPaused = true;
                MilitaryExperience.Tick(c);
                Check(n.AirExperience == 12f && n.ArmyExperience == army,
                    year + " the paused opening earns no experience");
                c.IsPaused = false;
                MilitaryExperience.Tick(c);
                Check(n.AirExperience == 12f && n.ArmyExperience > army &&
                    !TacticalDoctrines.ShelfEnabled(c, air.Slot) &&
                    TacticalDoctrines.Refusal(c, n, air.Id, air.Nodes[0].Id, false).Length > 0,
                    year + " no passive air gain or doctrine bypass, other services still progress");
                var before = CampaignHudSnapshot.Capture(c, 1);
                Check(!before.DefconEnabled && !before.AviationEnabled && !before.SupportScreenEnabled &&
                    !SupportTypeCatalog.All.Any(t => SupportCore.Enabled(c, t)) &&
                    !Deterrence.IsNuclearEraEnabled(c) && !c.FeatureEnabled("nuclear_strikes") &&
                    before.WorldTension == Math.Clamp(WorldWar.Tension(c) / 100f, 0f, 1f),
                    year + " snapshot keeps world tension independently of modern mechanics");
                c.SetFeature("air_defence", false);
                c.SetFeature("aviation", true);
                c.Date = new GameDate(1925, 1, 1);
                Check(!c.FeatureEnabled("aviation"), year + " neither date nor switch skips the live clock");
                var week = 0;
                void Advance(int latest, string era)
                {
                    typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * 7 * ++week);
                    c.Date = new GameDate(latest, 1, 1);
                    LateModernEra.Tick(c);
                    Check(c.HistoricalEra.Id == era, year + " reaches " + era);
                }
                if (year == "1619")
                {
                    Advance(1720, "absolutism");
                    Advance(1815, "revolutions");
                    Advance(1875, "industrial");
                }
                Advance(1905, "imperialism");
                Check(!MechanicFeatures.ScreenEnabled(c, "Support"), year + " still closed in imperialism");
                Advance(1925, "total_war");
                var next = CampaignHudSnapshot.Capture(c, 2, before);
                Check(next.AviationEnabled && next.SupportScreenEnabled && !next.DefconEnabled &&
                    !c.FeatureEnabled("air_defence") && !c.FeatureEnabled("drones") &&
                    TacticalDoctrines.ShelfEnabled(c, air.Slot) && n.AirExperience == 12f,
                    year + " air opens without free experience or overriding disabled features");
                MilitaryExperience.Tick(c);
                Check(n.AirExperience > 12f, year + " passive gains resume");
                Advance(1960, "cold_war");
                Check(CampaignHudSnapshot.Capture(c, 3, next).DefconEnabled && Deterrence.IsNuclearEraEnabled(c) &&
                    c.FeatureEnabled("nuclear_strikes") && !c.FeatureEnabled("drones"), year + " cold war");
                Advance(1986, "late_cold_war");
                Check(c.FeatureEnabled("drones"), year + " late cold war");
                c.Defines.FeatureScreens["Support"] = "custom_lock";
                Check(!MechanicFeatures.ScreenEnabled(c, "Support"), year + " custom navigation binding still applies");
                using var change = JsonDocument.Parse("{\"features\":{\"aviation\":{\"from_era\":\"multipolar\"}}}");
                Availability.Merge(change.RootElement);
                Check(!c.FeatureEnabled("aviation"), year + " mod moves one threshold");
                Availability.ResetCatalog();
            }
            foreach (var year in new[] { "1986", "2024" })
            {
                var c = ScenarioLibrary.Create(ScenarioLibrary.Find(year), 42);
                Check(c.HistoricalEra is not { Continuous: true } && c.FeatureEnabled("aviation") &&
                    DefconSystem.Enabled(c) && MechanicFeatures.ScreenEnabled(c, "Support"),
                    year + " standalone scenario keeps its own rules");
            }
        }
        finally { ScenarioHistory.UseBase(); }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Early features: " + message);
        Console.WriteLine("PASS early features: " + message);
    }
}
