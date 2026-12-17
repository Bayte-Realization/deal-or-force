using System;
using System.Linq;
using System.Text.Json;
using DealOrForce.Simulation;

internal static class EarlyPoliticsTests
{
    [TestSuite("--early-politics-only", Order = 3202, IncludeInDefaultRun = false,
        Description = "Historical ideologies, popular support, party platforms, crisis outcomes and old saves.")]
    public static void Run()
    {
        try
        {
            var c = ScenarioLibrary.Create(ScenarioLibrary.Find("1619"), 42);
            Check(ScenarioWorldCheck.AttachMap(c, out _), "1619 map attached");
            var rus = c.NationByTag("RUS");
            var eng = c.NationByTag("ENG");
            Check(rus is not null && eng is not null && HistoricalPolitics.Active(c), "Russia and England use the historical ladder");
            c.Date = new GameDate(1622, 1, 1);
            Check(EstateCouncil.Active(c) && !PartyPolitics.CareersAvailable(c) &&
                !ElectoralPolitics.Enabled(c) && !ParliamentaryPolitics.Enabled(c) &&
                !ForeignSway.SeamOn(c) && !c.FeatureEnabled("coups"), "estate courts do not run the modern electoral systems");
            PartyPolitics.Tick(c);
            PartyPolitics.PrepareForCareers(c, rus);
            ParliamentaryPolitics.Tick(c);
            ParliamentaryPolitics.Review(c, eng);
            var before = rus.RulerGeneration;
            rus.HeadOfStateName = "Test incumbent";
            rus.HeadOfStateBirthYear = c.Date.Year - c.Defines.RulerMaxAge;
            Rulers.Tick(c);
            Check(rus.RulerGeneration == before + 1 && Rulers.HeadOfState(c, rus).Name != "Test incumbent" &&
                Rulers.HeadOfState(c, rus).Age < c.Defines.RulerMaxAge, "succession still replaces an aged ruler without elections");
            Check(!c.Nations.Any(n => n.Parties is not null || n.Elections is not null || n.Parliament is not null) &&
                c.PartyIdeologyOrder is null, "no party names, calendar or chamber generated during court rule");
            Check(PoliticsCore.SetRegime(c, rus, "military_junta", null, RegimeCause.Reform).Length > 0,
                "manual military junta is unavailable");
            var lastCoup = rus.LastCoupDay;
            Coups.Seize(c, rus);
            Check(rus.LastCoupDay == lastCoup && CovertOperations.Refusal(c, eng, rus,
                new CovertOperationDefinition { Effect = "coup" }, null).Length > 0,
                "neither a direct coup nor a foreign order bypasses the court");
            PoliticsCore.SetRegime(c, rus, "military_junta", "nationalism", RegimeCause.Coup);
            Check(rus.Government != "military_junta" && rus.Ideology != "nationalism", "an automatic coup cannot install modern institutions");

            // A mod can move just the parties threshold. This also supplies a
            // real old-style roster to reload under the stock court rules.
            using (var mod = JsonDocument.Parse("{\"features\":{\"parties\":{\"from_era\":\"confessional\"}}}"))
                Availability.Merge(mod.RootElement);
            foreach (var n in new[] { rus, eng })
            {
                var region = c.StatesOf(n).First(s => s.Population > 0);
                bool Eligible(string id) => Availability.Allowed(c, n, Availability.Ideologies, id);
                var regional = PoliticalMood.RegionShares(c, region, n);
                Check(regional.Count > 0 && regional.All(s => Eligible(s.Ideology)) &&
                    MathF.Abs(regional.Sum(s => s.Share) - 1) < .00001f, n.Tag + " real regional shares");
                Check(PoliticalMood.Shares(c, n).All(s => Eligible(s.Ideology)), n.Tag + " founding opinions");
                PartyPolitics.PrepareForCareers(c, n);
                var slot = Array.IndexOf(c.PartyIdeologyOrder, "socialism");
                Check(slot >= 0 && !Eligible("socialism") && !Eligible("nationalism") &&
                    !Eligible("social_democracy") && !Eligible("technocratic_rule"), n.Tag + " later movements are gated");
                n.Parties.Shock[slot] = 1f;
                PartyPolitics.ReviewOnce(c, n);
                var views = PartyPolitics.PopularityOf(c, n, out var saved);
                Check(saved && views.All(s => Eligible(s.Ideology.Id)) && MathF.Abs(views.Sum(s => s.Share) - 1) < .00001f &&
                    n.Parties.Popularity[slot] == 0 && n.Parties.Shock[slot] == 0, n.Tag + " a floor or shock cannot invent a future ideology");
                Check(n.Parties.Parties.Count > 0 && n.Parties.Parties.All(p => Eligible(p.Ideology) &&
                    Availability.Allowed(c, n, Availability.Governments, p.Platform)), n.Tag + " actual parties and platforms");
                var exile = new Nation { Movement = new MovementState { Exile = true } };
                Check(PartyPolitics.PopularityOf(c, exile, out _).Count == 0, "an exile with no following has no synthetic electorate");
                exile.Movement.Support[region.MapIndex] = .45f;
                var opinions = PartyPolitics.MovementIdeologies(c, exile);
                Check(opinions.Count > 0 && opinions.All(s => Eligible(s.Ideology.Id)) &&
                    MathF.Abs(opinions.Sum(s => s.Share) - 1) < .00001f, n.Tag + " local support for exiles obeys historical rules");
            }
            Check(PoliticsCore.Refusal(c, eng, null, "nationalism").Length > 0 &&
                PoliticsCore.SetRegime(c, eng, null, "nationalism", RegimeCause.CourseChange).Length > 0 &&
                eng.Ideology != "nationalism", "the manual command refuses an unavailable ideology");
            PoliticsCore.SetRegime(c, rus, "provisional_government", "socialism", RegimeCause.StateFailure);
            Check(rus.Government != "provisional_government" && rus.Ideology != "socialism" &&
                Availability.Allowed(c, rus, Availability.Ideologies, rus.Ideology), "a crisis uses available institutions");
            var old = PartyPolitics.RulingOf(rus);
            var partyId = old.Id;
            var support = old.Support;
            rus.Government = old.Platform = "provisional_government";
            rus.Ideology = rus.Parties.GoverningIdeology = old.Ideology = "socialism";
            old.NameKey = "party_name.left_union";
            var socialism = Array.IndexOf(c.PartyIdeologyOrder, "socialism");
            rus.Parties.Popularity[socialism] = .4f;
            rus.NextElectionDay = 1;
            rus.Elections = new ElectionState { TransferOnDay = 1, Winner = "Former winner", WinnerPartyId = partyId, IncumbentTerms = 6 };
            rus.Parliament = new ParliamentState { PeaceMandateActive = true, MilitaryBudgetCutActive = true };
            Availability.ResetCatalog();
            var restored = SaveSystem.ImportNetworkSnapshot(SaveSystem.ExportNetworkSnapshot(c, ""), "");
            Check(restored.Success, "legacy career data reloads " + restored.Warning);
            var country = restored.Campaign.NationByTag("RUS");
            Check(country.Government != "provisional_government" && country.Ideology != "socialism" &&
                PartyPolitics.RulingOf(country) is null && PartyPolitics.PartiesOf(country).Count == 0 &&
                country.NextElectionDay < 0 && country.Elections.TransferOnDay < 0 &&
                !country.Parliament.PeaceMandateActive && !country.Parliament.MilitaryBudgetCutActive &&
                !ElectoralPolitics.MayAct(restored.Campaign, country, ElectionAction.AcceptResult, out _, out _),
                "a legacy court has no active party, handover command or parliamentary effects");
            Check(ScenarioWorldCheck.AttachMap(restored.Campaign, out _), "restored map");
            Advance(restored.Campaign, 7, 1720);
            Check(EstateCouncil.Active(restored.Campaign) && !ElectoralPolitics.Enabled(restored.Campaign) &&
                PartyPolitics.RulingOf(country) is null, "absolutism keeps the court");
            Advance(restored.Campaign, 14, 1815);
            Check(!EstateCouncil.Active(restored.Campaign) && ElectoralPolitics.Enabled(restored.Campaign) &&
                ParliamentaryPolitics.Enabled(restored.Campaign) && PartyPolitics.CareersAvailable(restored.Campaign),
                "the live revolution transition reopens political institutions");
            var ruling = PartyPolitics.RulingOf(country);
            Check(ruling.Id == partyId && ruling.Support == support && ruling.NameKey != "party_name.left_union" &&
                ruling.Ideology == country.Ideology && country.Ideology != "socialism" &&
                country.Government != "provisional_government" && country.Parties.Popularity[socialism] == 0,
                "legacy repair preserves identity and support without obsolete labels");
            var later = ScenarioLibrary.Create(ScenarioLibrary.Find("1854"), 42);
            PartyPolitics.PrepareForCareers(later, later.Player);
            Check(PartyPolitics.PartiesOf(later.Player).Count > 0 && ElectoralPolitics.Enabled(later),
                "industrial campaign can still create parties");
            Check(HistoricalPolitics.Allows(later, later.Player, "socialism") &&
                HistoricalPolitics.Allows(later, later.Player, "nationalism") &&
                !HistoricalPolitics.Allows(later, later.Player, "fascism"), "the industrial period opens new currents");
        }
        finally { ScenarioHistory.UseBase(); Availability.ResetCatalog(); }
        var modern = Campaign.CreateBootstrap(42);
        Check(!HistoricalPolitics.Active(modern) && HistoricalPolitics.Allows(modern, modern.Player, "socialism"),
            "modern scenarios retain the full catalogue");
    }

    private static void Advance(Campaign c, int day, int year)
    {
        typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * day);
        c.Date = new GameDate(year, 1, 1);
        LateModernEra.Tick(c);
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException("Early politics: " + message);
        Console.WriteLine("PASS early politics: " + message);
    }
}
