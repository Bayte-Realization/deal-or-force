using System;
using System.IO;
using System.Linq;
using DealOrForce.Modding;
using DealOrForce.Simulation;

internal static class ServiceRulesRoundtripTests
{
    [TestSuite("--service-rules-roundtrip-only", Order = 3264, IncludeInDefaultRun = false,
        Description = "2024 service defines from an enabled package and its replacement manifest survive save/load.")]
    public static void Run()
    {
        const string modId = "service_roundtrip";
        var root = Path.Combine(Path.GetTempPath(), "dof-service-rules-" + Guid.NewGuid().ToString("N"));
        var mods = Path.Combine(root, "mods");
        var mod = Path.Combine(mods, modId);
        void Write(string relative, string text)
        {
            var path = Path.Combine(mod, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        try
        {
            Write("manifest.json", """{"id":"service_roundtrip","name":"Reserve laws"}""");
            Write("common/defines/10_service.json", """
                {"ServiceFitShare":0.29,"ServiceMajorCeiling":1.27,"ManpowerGrowthPerYear":0.002,
                 "ServiceLocalLevyWorkingLimit":0,"ServiceReferenceWorkingShare":0.65,"ServiceTotalCeiling":1.8,
                 "TotalWarMobilisation":0.00047,"MobilisationMultiplier":3.25}
                """);
            Write("scenarios/2024/scenario.json", """
                {"id":"2024","name":"Alternate 2024","player_country":"SRB",
                 "defines":{"ServicePoolEnabled":true,"ServiceFitShare":0.31,"ServiceMajorIntake":2.1}}
                """);
            var selection = new ContentSelection();
            selection.Mods[modId] = true;
            var loader = new ModLoader();
            loader.Discover(new[] { mods }, selection, includeDlc: false);
            var entry = ScenarioLibrary.Discover(new[] { mod }, null).Single(e => e.Id == "2024");
            if (loader.EnabledCount != 1 || entry.Name != "Alternate 2024")
                throw new InvalidOperationException("The selected mod did not provide the 2024 bookmark.");
            var c = ScenarioLibrary.Create(entry, 42);
            loader.ApplyCampaignData(c);
            if (loader.Packages.Any(p => p.Errors.Count > 0))
                throw new InvalidOperationException(string.Join("; ", loader.Packages.SelectMany(p => p.Errors)));
            if (!ScenarioWorldCheck.AttachMap(c, out var mapError)) throw new InvalidOperationException(mapError);
            var initial = c.Defines;
            if (!initial.ServicePoolEnabled || initial.ServiceFitShare != .31f || initial.ServiceMajorCeiling != 1.27f ||
                initial.ManpowerGrowthPerYear != .002f || initial.ServiceMajorIntake != 2.1f ||
                initial.ServiceLocalLevyWorkingLimit != 0f || initial.ServiceReferenceWorkingShare != .65f ||
                initial.ServiceTotalCeiling != 1.8f || initial.TotalWarMobilisation != .00047f ||
                initial.MobilisationMultiplier != 3.25f)
                throw new InvalidOperationException("Expected mod and scenario overrides were not both active.");
            var saves = Path.Combine(root, "saves");
            c.Defines.SaveTextFormat = false;
            RoundTrip(c, "mod", modId, true);
            c.Defines.ServicePoolEnabled = false;
            RoundTrip(c, "disabled", modId, true);

            // Stock saves have no new record. Both an enabled 2024 game and a
            // pre-service save with no marker retain their original admission rules.
            var vanilla = ScenarioLibrary.Create(ScenarioLibrary.Discover(Array.Empty<string>(), null)
                .Single(e => e.Id == "2024"), 42);
            if (!ScenarioWorldCheck.AttachMap(vanilla, out var error)) throw new InvalidOperationException(error);
            vanilla.Defines.SaveTextFormat = false;
            RoundTrip(vanilla, "stock", "", false);
            vanilla.Defines.ServicePoolEnabled = false;
            RoundTrip(vanilla, "legacy", "", false);

            void RoundTrip(Campaign world, string slot, string packages, bool changed)
            {
                var before = CampaignFingerprint.Of(world);
                SaveSystem.Save(saves, slot, world, packages);
                using (var stream = File.OpenRead(Path.Combine(saves, slot + SaveSystem.Extension)))
                {
                    var graph = SaveSystem.ReadBinary(stream);
                    if (graph.ScenarioRules is not null || graph.ServicePoolRules.HasValue != changed ||
                        (graph.ServicePoolActive == true) != world.Defines.ServicePoolEnabled)
                        throw new InvalidOperationException("Unexpected service record " + slot);
                }
                var loaded = SaveSystem.Load(saves, slot, packages, world.ProvinceMap.ProvinceCount);
                if (!loaded.Success || !ScenarioWorldCheck.AttachMap(loaded.Campaign, out _))
                    throw new InvalidOperationException("Could not reload 2024 " + loaded.Warning);
                var a = world.Defines;
                var b = loaded.Campaign.Defines;
                var after = CampaignFingerprint.Of(loaded.Campaign);
                if (a.ServicePoolEnabled != b.ServicePoolEnabled || a.ServiceFitShare != b.ServiceFitShare ||
                    a.ServiceReferenceWorkingShare != b.ServiceReferenceWorkingShare ||
                    a.ServiceLocalLevyWorkingLimit != b.ServiceLocalLevyWorkingLimit ||
                    a.ServiceMajorCeiling != b.ServiceMajorCeiling || a.ServiceTotalCeiling != b.ServiceTotalCeiling ||
                    a.ServiceMajorIntake != b.ServiceMajorIntake || a.ManpowerGrowthPerYear != b.ManpowerGrowthPerYear ||
                    a.TotalWarMobilisation != b.TotalWarMobilisation || a.MobilisationMultiplier != b.MobilisationMultiplier ||
                    after != before)
                    throw new InvalidOperationException($"Service rules {slot} changed {before:X16}->{after:X16}");
                Console.WriteLine($"PASS 2024 {slot} BDF3: all nine coefficients, pool={b.ServicePoolEnabled}, fp={after:X16}");
            }
        }
        finally
        {
            ModOverlayPolicy.SetScenarioLayer(null);
            ModOverlayPolicy.Reset();
            ScenarioHistory.UseBase();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
