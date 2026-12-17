using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class EarlyRulerTraitsTests
{
    [TestSuite("--early-ruler-traits-only", Order = 3282, IncludeInDefaultRun = false,
        Description = "Preindustrial leader labels and explanations, unchanged modifiers, modern titles and mod overrides.")]
    public static void Run()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            var n = c.NationByTag("RUS");
            n.HeadOfStateName = "Michael I Romanov";
            n.HeadOfStateTrait = "industrialist";
            n.HeadOfGovernmentName = "Patriarch Filaret";
            n.HeadOfGovernmentTrait = "technocrat";
            var before = CampaignFingerprint.Of(c);
            var ruler = Rulers.HeadOfState(c, n);
            var minister = Rulers.HeadOfGovernment(c, n);
            var shift = Rulers.TemperamentShift(c, n);
            var source = Rulers.Sources(n, c).First();
            var trait = Rulers.TraitOf(ruler.TraitId);
            Check(ruler.TraitId == "industrialist" && Loc.TextIn("russian", ruler.TraitName) == "Покровитель ремёсел" &&
                Loc.TextIn("english", ruler.TraitName) == "Patron of Crafts" && minister.TraitName == "ruler.early.technocrat",
                "1619 picker and government profiles use their own labels");
            Check(source.Source == ruler.TraitName && ReferenceEquals(source.Modifiers, trait.Modifiers) &&
                trait.Modifiers["construction_speed"] == .07f && trait.Modifiers["output"] == .03f &&
                trait.DescriptionFor(c) == "ruler.early.industrialist.help", "the explanation matches the active modifier source");
            Check(Rulers.CandidatePool(c, n).All(x => x.TraitName == Rulers.TraitOf(x.TraitId).NameFor(c)) &&
                before == CampaignFingerprint.Of(c), "reading the pool and leaders does not mutate the country");
            foreach (var language in new[] { "english", "russian", "french", "german", "italian", "spanish",
                "portuguese", "turkish", "hindi", "chinese_simplified", "chinese_traditional", "cantonese" })
                Check(Rulers.AllTraits.All(x => !string.IsNullOrWhiteSpace(Loc.TextIn(language, x.NameFor(c))) &&
                    !string.IsNullOrWhiteSpace(Loc.TextIn(language, x.DescriptionFor(c)))) &&
                    !string.IsNullOrWhiteSpace(Loc.TextIn(language, "ruler.trait.deputy")), language + " has its own trait texts");
            var totals = new Dictionary<string, float>();
            Rulers.AddTo(totals, n);
            int week = 0;
            foreach (var year in new[] { 1720, 1815, 1875 })
            {
                typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * 7 * ++week);
                c.Date = new GameDate(year, 1, 1);
                LateModernEra.Tick(c);
            }
            var industrial = Rulers.HeadOfState(c, n);
            var after = new Dictionary<string, float>();
            Rulers.AddTo(after, n);
            Check(c.HistoricalEra.Id == "industrial" && industrial.TraitName == "Industrial Planner" &&
                industrial.TraitId == ruler.TraitId && trait.DescriptionFor(c) == trait.Description &&
                Rulers.TemperamentShift(c, n) == shift && totals.SequenceEqual(after),
                "industrial transition changes presentation without changing temperament or modifiers");
            var early = new Campaign(42)
            {
                ScenarioMeta = new ScenarioMetadata { EraSet = EraSets.DefaultSetId, Era = "confessional" },
                ScenarioFlags = new HashSet<string> { ScenarioWorld.AuthoritativeProvinces }
            };
            LateModernEra.Start(early);
            using var mod = JsonDocument.Parse("{\"traits\":{\"industrialist\":{\"name\":\"Custom guild\",\"description\":\"Custom description\"}}}");
            Rulers.MergeCommon(mod.RootElement);
            Check(trait.NameFor(early) == "Custom guild" && trait.DescriptionFor(early) == "Custom description",
                "a mod replacing ordinary labels retains its own wording");
        }
        finally { ScenarioHistory.UseBase(); Rulers.ResetCatalog(); }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Early ruler traits: " + message);
        Console.WriteLine("PASS early ruler traits: " + message);
    }
}
