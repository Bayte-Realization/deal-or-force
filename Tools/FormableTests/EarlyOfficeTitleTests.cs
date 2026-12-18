using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;
using DealOrForce.Simulation.Eras;

internal static class EarlyOfficeTitleTests
{
    [TestSuite("--early-offices-only", Order = 3397, IncludeInDefaultRun = false,
        Description = "Opening offices, collective rulers, generated deputies and industrial succession of titles.")]
    public static void Run()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            var before = CampaignFingerprint.Of(c);
            var federations = c.Nations.Where(n => n.Government == "federation" &&
                CountryNames.HasOpeningIdentity(n)).ToArray();
            Check(federations.Length >= 53 && federations.All(n =>
                Rulers.HeadOfState(c, n).Title.StartsWith("ruler.early.office.", StringComparison.Ordinal) &&
                Rulers.HasDualExecutive(n) && Rulers.HeadOfGovernment(c, n).Title == "ruler.early.office.deputy"),
                "all founding federations keep two offices with early titles");
            foreach (var tag in new[] { "KZY", "MCH", "KBT" })
            {
                var country = c.NationByTag(tag);
                var ruler = Rulers.HeadOfState(c, country);
                Check(Loc.TextIn("russian", ruler.Title) == (tag == "KBT" ? "Мурза" : "Правящий совет") &&
                    Rulers.GeneratedOpeningDeputy(c, country), tag + " names a historical holder and marks the generated office");
            }
            Check(c.Nations.Where(n => n.Government is "theocracy" or "parliamentary_republic" or "constitutional_monarchy")
                .Where(CountryNames.HasOpeningIdentity).All(n =>
                    Rulers.HeadOfState(c, n).Title != "President" &&
                    Rulers.HeadOfGovernment(c, n).Title is not ("President" or "Prime Minister")),
                "period labels also cover the other early dual offices");
            Check(CampaignFingerprint.Of(c) == before, "reading titles preserves campaign state");

            var kabarda = c.NationByTag("KBT");
            var original = Rulers.HeadOfState(c, kabarda);
            var deputy = Rulers.HeadOfGovernment(c, kabarda);
            var opening = c.HistoricalEra;
            c.HistoricalEra = LateModernEra.Restore(c, new EraClock(3, 0, 0, 0, 0));
            Check(c.HistoricalEra.Id == "industrial" && !Rulers.GeneratedOpeningDeputy(c, kabarda),
                "industrial transition leaves the opening presentation");
            // Industrialisation also retires the early trait label. Compare each
            // whole record with both expected labels and the original trait id.
            Check(Rulers.HeadOfState(c, kabarda) == (original with
                { Title = "Federal President", TraitName = Rulers.TraitOf(original.TraitId).Name }),
                "industrial head of state keeps the same identity and trait");
            Check(Rulers.HeadOfGovernment(c, kabarda) == (deputy with
                { Title = "Chancellor", TraitName = Rulers.TraitOf(deputy.TraitId).Name }),
                "industrial head of government keeps the same identity and trait");
            c.HistoricalEra = opening;
            Check(Rulers.HeadOfState(c, kabarda) == original && Rulers.HeadOfGovernment(c, kabarda) == deputy,
                "restoring the early era restores both profiles exactly");
            kabarda.HeadOfGovernmentName = "Appointed adviser";
            Check(!Rulers.GeneratedOpeningDeputy(c, kabarda), "a named adviser remains visible");
            kabarda.HeadOfStateName = "Successor";
            Check(Rulers.HeadOfState(c, kabarda).Title == "ruler.early.office.federation", "no inherited personal title");
            kabarda.HeadOfStateName = original.Name;
            kabarda.FormedNationId = "test_union";
            Check(Rulers.HeadOfState(c, kabarda).Title == "Federal President", "proclamation releases opening titles");
            kabarda.FormedNationId = "";
            using var mod = JsonDocument.Parse("""
                {"offices":{"federation":{"dual":true,"head_of_state":"Speaker","head_of_government":"Steward"}}}
                """);
            Rulers.MergeCommon(mod.RootElement);
            Check(Rulers.HeadOfState(c, kabarda).Title == "Speaker" &&
                Rulers.HeadOfGovernment(c, kabarda).Title == "Steward", "mod titles take precedence");
        }
        finally { ScenarioHistory.UseBase(); Rulers.ResetCatalog(); }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Early offices: " + message);
        Console.WriteLine("PASS early offices: " + message);
    }
}
