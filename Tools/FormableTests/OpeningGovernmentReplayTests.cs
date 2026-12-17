using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class OpeningGovernmentReplayTests
{
    [TestSuite("--opening-government-replay-only", Order = 3298, IncludeInDefaultRun = false,
        Description = "1619 governments and historical names survive reload, including old blocked opening forms.")]
    public static void Run()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "1619 map attached");
            var tags = new[] { "TUN", "DZA", "TRP", "SGH" };
            foreach (var tag in tags)
            {
                var n = c.NationByTag(tag);
                Check(n is not null && n.Government != "military_junta" &&
                    Availability.Allowed(c, n, Availability.Governments, n.Government),
                    tag + " starts with an available government");
            }

            CountryNames.Remember(c);
            var titles = tags.ToDictionary(tag => tag, tag => c.NationByTag(tag).DisplayName);
            var forms = tags.ToDictionary(tag => tag, tag => c.NationByTag(tag).Government);
            CheckOpening(Reload(c), "current");

            // Same shape as the affected day-365 save. The invalid opening and active forms agree.
            foreach (var tag in tags)
            {
                var n = c.NationByTag(tag);
                n.Government = n.StartGovernment = "military_junta";
            }
            // An unrelated genuine change of regime must keep its original point of comparison.
            var eng = c.NationByTag("ENG");
            var original = eng.StartGovernment;
            var successor = original == "absolute_monarchy" ? "federation" : "absolute_monarchy";
            eng.Government = successor;
            var repaired = Reload(c);
            CheckOpening(repaired, "legacy");
            var changed = repaired.NationByTag("ENG");
            Check(changed.StartGovernment == original && changed.Government == successor,
                "a real government change retains its baseline");
            CheckOpening(Reload(repaired), "repeat");

            // The same old records are valid when a mod explicitly opens that institution.
            using var mod = JsonDocument.Parse("{\"governments\":{\"military_junta\":{\"from_era\":\"confessional\"}}}");
            Availability.Merge(mod.RootElement);
            PartyPolitics.AfterLoad(c, c.PartyIdeologyOrder);
            Check(tags.All(tag => c.NationByTag(tag).Government == "military_junta"),
                "the campaign respects a mod's earlier availability");

            void CheckOpening(Campaign world, string kind)
            {
                foreach (var tag in tags)
                {
                    var n = world.NationByTag(tag);
                    Check(n.Government == forms[tag] && n.StartGovernment == forms[tag] &&
                        CountryNames.HasOpeningIdentity(n) && n.DisplayName == titles[tag],
                        $"{kind} {tag} keeps its opening government and title");
                }
            }
        }
        finally
        {
            ScenarioHistory.UseBase();
            Availability.ResetCatalog();
        }
    }

    private static Campaign Reload(Campaign c)
    {
        using var file = new MemoryStream();
        SaveSystem.WriteBinary(file, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        file.Position = 0;
        return SaveSystem.ReadBinary(file).Restore();
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("Opening government: " + label);
        Console.WriteLine("PASS opening government: " + label);
    }
}
