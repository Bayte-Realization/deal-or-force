using System;
using System.Linq;
using DealOrForce.Simulation;

internal static class EarlyBookmarkTests
{
    [TestSuite("--early-bookmarks-only", Order = 3184, IncludeInDefaultRun = false,
        Description = "Check populated historical starts, the era clock and campaign reloads.")]
    public static void Run()
    {
        foreach (var year in new[] { "1619", "1854" })
        {
            var entry = ScenarioLibrary.Find(year);
            var c = ScenarioLibrary.Create(entry, 42);
            var before = c.Nations.ToDictionary(n=>n.Id,n=>n.Population);
            Check(ScenarioCatalog.LastWorldErrors.Count == 0, year + " clean generation");
            Check(ScenarioWorldCheck.AttachMap(c, out _), year + " map attached");
            CheckOpeningTitles(c, year);
            Check(c.Nations.Where(n=>n.Movement is not null).All(n=>n.Movement.Id.EndsWith("_" + year)),
                year + " modern organisations excluded");
            var roster = c.Nations.Where(n=>before.ContainsKey(n.Id)).ToList();
            Check(roster.All(n=>c.HasOwnedLand(n) && c.StatesOf(n).Length > 0),
                year + " every country in roster is present on the standard map");
            Check(roster.All(n=>before[n.Id] == n.Population && c.StatesOf(n).Sum(s=>s.Population)==n.Population),
                year + " population distributed exactly on historical borders");
            Check(c.States.All(s=>s.NationMapIndex==0 || s.Population==0 || s.PopulationGroups.Sum(g=>g.Size)==s.Population),
                year + " population groups agree with region totals");
            Check(c.HistoricalEra is { Continuous: true } && c.EraNorms.Active, year + " evolving norms");
            Check(c.HistoricalEra.Id == (year == "1619" ? "confessional" : "industrial"),
                year + " starts on the correct step of the ladder");
            Check(c.NationByTag("KOR").SubjectSinceDay == 0, year + " no preloaded decade of annexation credit");
            Check(!Availability.Allowed(c,c.Player,TechnologyCatalog.Of("world_wide_web")), year + " distant knowledge gated");
            Check(BuildingRules.Refusal(c,c.Player,BuildingKind.ElectronicsPlant).Length > 0,
                year + " electronics factory requires progress");
            var ruler = c.Player;
            Check(ruler.Market[Commodity.Electronics].Demand == 0 &&
                ruler.Market[Commodity.Electronics].Production == 0 &&
                !ruler.Market[Commodity.Electronics].IsShortage, year + " no phantom electronics on opening");
            Check(ruler.Market[Commodity.Food].Demand > 0, year + " staples still in demand");
            var future = new[] { "Semiconductors", "MotorVehicles", "AdvancedChips", "NuclearFuel", "Drones" };
            foreach (var id in year == "1619" ? future.Append("Batteries") : future)
                Check(CommodityCatalog.TryParse(id, out var item) &&
                    c.Nations.Where(n => n.Population > 0).All(n => !n.Market.TryGetValue(item, out var quote) ||
                        quote.Demand == 0 && quote.Production == 0 && !quote.IsShortage),
                    year + " no premature market or shortage for " + id);
            if (year == "1619")
            {
                var fra = c.NationByTag("FRA");
                Check(Rulers.HeadOfState(c, fra).Title == "King" && Rulers.HeadOfGovernment(c, fra).Title != "Grand Vizier",
                    "French court uses its own titles");
            }
            if (year == "1619")
            {
                Check(!c.NationByTag("ESP").HasTechnology("railways"), "Spain does not inherit the 1854 layer in 1619");
                Check(!ruler.HasTechnology("railways") &&
                    BuildingRules.Refusal(c,ruler,BuildingKind.RailNetwork).Length > 0,
                    "railways cannot be built in 1619");
            }
            else
            {
                CheckStartingKnowledge(c);
                Check(ruler.Tag == "PRU" && ruler.HasTechnology("railways") &&
                    BuildingRules.Refusal(c,ruler,BuildingKind.RailNetwork).Length == 0,
                    "industrial Prussia opens rail construction");
                Check(c.HasOwnedLand(c.NationByTag("HEH")) && c.HasOwnedLand(c.NationByTag("HES")),
                    "both Hessian states survive a shared capital cell");
            }

            var failure = ScenarioWorldCheck.Run(c, 14);
            Check(failure is null, year + " two weeks without simulation fault: " + failure);
            Check(c.HasOwnedLand(c.NationByTag("KOR")), year + " Joseon survives the opening reviews");
            var original = CampaignFingerprint.Of(c);
            var save = SaveSystem.ExportNetworkSnapshot(c, "");
            var result = SaveSystem.ImportNetworkSnapshot(save, "");
            Check(result.Success, year + " reload succeeds: " + result.Warning);
            var restored = result.Campaign;
            Check(ScenarioWorldCheck.AttachMap(restored, out _), year + " reload map");
            Check(restored.HistoricalEra.Clock == c.HistoricalEra.Clock &&
                restored.NationByTag(ruler.Tag).Population == ruler.Population, year + " calendar and residents restored");
            Check(original == CampaignFingerprint.Of(restored), year + " loaded fingerprint " + original);
            Check(c.Defines.HistoricalStageCatchUpBonus == .1f &&
                restored.Defines.HistoricalStageCatchUpBonus == c.Defines.HistoricalStageCatchUpBonus &&
                LateModernEra.NationalStage(ruler) == LateModernEra.NationalStage(restored.NationByTag(ruler.Tag)),
                year + " national stage and catch-up rule survive reload");
            if (year == "1619") CheckHistoricalNames(restored);
            else CheckNationalStages(restored);

            var know = ruler.Technologies.ToArray();
            int nationalStage = LateModernEra.NationalStage(ruler);
            var step = c.HistoricalEra.NextId;
            c.Date = new GameDate(year == "1619" ? 1720 : 1905, 1, 1);
            typeof(Campaign).GetProperty(nameof(Campaign.ElapsedHours))!.SetValue(c, 24L * 21);
            LateModernEra.Tick(c);
            var clock = c.HistoricalEra.Clock;
            LateModernEra.Tick(c);
            Check(c.HistoricalEra.Id == step && c.HistoricalEra.Clock == clock && c.HistoricalEra.Transition == 0,
                year + " one smooth transition, no duplicate ticks");
            Check(know.SequenceEqual(ruler.Technologies), year + " no free technology at transition");
            Check(nationalStage == LateModernEra.NationalStage(ruler), year + " world transition does not promote a country");
        }
        var standard = ScenarioLibrary.Create(ScenarioLibrary.Find("2024"),42);
        Check(standard.HistoricalEra is null && !standard.EraNorms.Active, "normal game after a historical campaign");
    }

    private static void CheckStartingKnowledge(Campaign c)
    {
        foreach (var tag in new[] { "USA", "RUS", "ESP", "TSI", "CAN", "MEX", "PER", "CHL", "EIC" })
        {
            var nation = c.NationByTag(tag);
            Check(nation is not null && nation.HasTechnology("railways") && nation.HasTechnology("steam_power") &&
                nation.HasTechnology("state_manufactories") && LateModernEra.NationalStage(nation) == 3 &&
                nation.Technologies.Distinct(StringComparer.OrdinalIgnoreCase).Count() == nation.Technologies.Count,
                tag + " starts with railway knowledge and unique prerequisites");
        }
        foreach (var tag in new[] { "BRA", "EGY", "OTT" })
        {
            var nation = c.NationByTag(tag);
            Check(nation is not null && nation.HasTechnology("steam_power") && !nation.HasTechnology("railways") &&
                LateModernEra.NationalStage(nation) == 2, tag + " knows steam before railways");
        }
        var qing = c.NationByTag("QIN");
        Check(qing is not null && qing.HasTechnology("state_manufactories") && !qing.HasTechnology("steam_power") &&
            LateModernEra.NationalStage(qing) == 1, "Qing imperial workshops predate steam");

        var fixture = new Nation { Literacy = .9f };
        LateModernEra.SeedNationalKnowledge(fixture, 3, Array.Empty<string>());
        Check(fixture.HasTechnology("double_entry_ledgers") && !fixture.HasTechnology("steam_power"),
            "an explicit empty list skips the literacy shortcut but keeps common knowledge");
        LateModernEra.SeedNationalKnowledge(fixture, 3, new[] { "steam_power", "STEAM_POWER" });
        Check(!fixture.HasTechnology("railways") && fixture.Technologies.Count(id => id == "steam_power") == 1,
            "an authored list overrides high literacy and repeated discoveries are canonical");
    }

    private static void CheckNationalStages(Campaign c)
    {
        // Use the disposable reload to isolate adoption from GDP and the world clock.
        var buyer = c.Player;
        var others = c.Nations.Where(n => n != buyer && n.Movement is null && n.Population > 0 && c.HasOwnedLand(n))
            .Take(2).ToArray();
        Check(LateModernEra.NationalStage(buyer) == 3, "Prussian railways demonstrate the industrial stage");
        buyer.Technologies.Remove("railways");
        Check(LateModernEra.NationalStage(buyer) == 2, "steam alone leaves the earlier stage");
        var rail = TechnologyCatalog.Of("railways");
        var threshold = LateModernEra.MarkerProgress(buyer, rail);
        Check(threshold.Known == 0 && threshold.Required == rail.StageWeight, "the research panel shows the actual adoption threshold");
        var price = ResearchSystem.CostFor(c, buyer, rail);
        var survey = ResearchSystem.BuyerSurvey.Take(c, buyer);
        Check(price == ResearchSystem.CostFor(c, survey, rail), "direct and batched catch-up quotes agree");
        var fingerprint = CampaignFingerprint.Of(c);
        c.Defines.HistoricalStageCatchUpBonus = 0;
        Check(MathF.Abs(ResearchSystem.CostFor(c, buyer, rail) * .9f - price) < .001f &&
            fingerprint != CampaignFingerprint.Of(c), "switching off catch-up restores world pricing and changes the fingerprint");
        c.Defines.HistoricalStageCatchUpBonus = .1f;
        Check(c.HistoricalEra.ResearchFactor(TechnologyCatalog.Of("electrification"), c.Defines, buyer) ==
            c.Defines.HistoricalPioneerCost, "catch-up never subsidises a pioneer project");
        buyer.Technologies.Add("telegraph");
        Check(LateModernEra.NationalStage(buyer) == 2, "one minor marker cannot advance the country");
        buyer.Technologies.Add("public_education");
        Check(LateModernEra.NationalStage(buyer) == 3 && !buyer.HasTechnology("railways") &&
            c.HistoricalEra.ResearchFactor(rail, c.Defines, buyer) == 1f,
            "an alternative route ends catch-up without granting railways");

        foreach (var n in c.Nations) n.Gdp = 0;
        Check(EraTrace.Measure(c, null)["stage_p50"] == "-", "there is no GDP median without output");
        others[0].Technologies.Clear();
        others[0].Gdp = 15;
        others[1].Technologies.Clear();
        others[1].Technologies.Add("steam_power");
        others[1].Gdp = 20;
        buyer.Gdp = 65;
        fingerprint = CampaignFingerprint.Of(c);
        var row = EraTrace.Measure(c, null);
        Check(row["stage_p10"] == "confessional" && row["stage_p50"] == "industrial" &&
            row["stage_p90"] == "industrial" && fingerprint == CampaignFingerprint.Of(c),
            "stage percentiles use GDP shares and leave the world intact");
    }

    private static void CheckOpeningTitles(Campaign c, string year)
    {
        // The picker reads MapName for countries and DisplayName for movements.
        // A dated label must not acquire another government prefix.
        var tags = (year == "1619"
            ? "KBT KZY MCH HAB WAL MOL KTL KAK REM NLD EGY IRN ESP"
            : "WAL MOL RSG ABL ESP").Split(' ');
        var previous = Loc.Language;
        var before = CampaignFingerprint.Of(c);
        try
        {
            foreach (var language in new[] { "english", "russian", "french", "german", "italian", "portuguese",
                "spanish", "turkish", "hindi", "chinese_simplified", "chinese_traditional", "cantonese" })
            {
                Loc.Language = language;
                foreach (var tag in tags)
                {
                    var n = c.NationByTag(tag);
                    var key = $"country.{tag}.name.{year}";
                    var expected = Loc.Get(key);
                    if (n is null || expected == key || n.DisplayName != expected || n.MapName != expected ||
                        CountryNames.Compact(n) != expected)
                        throw new InvalidOperationException($"{language} {key} expected {expected}, got {n?.DisplayName ?? "missing"}");
                }
            }
        }
        finally { Loc.Language = previous; }
        Check(CampaignFingerprint.Of(c) == before, year + " dated country titles agree in twelve languages");
    }

    private static void CheckHistoricalNames(Campaign restored)
    {
        // Recreate the two monarchies seen in September 1621 on the disposable
        // reload, leaving the original campaign intact for the era transition.
        restored.Date = new GameDate(1621, 9, 1);
        var egypt = restored.NationByTag("EGY");
        var iran = restored.NationByTag("IRN");
        foreach (var nation in new[] { egypt, iran })
        {
            nation.StartGovernment = nation.Government = "absolute_monarchy";
            nation.StartIdeology = nation.Ideology;
        }
        var previous = Loc.Language;
        var snapshot = CampaignRenderSnapshot.Empty;
        void CheckNames(string egyptName, string iranName)
        {
            snapshot = CampaignRenderSnapshot.Capture(restored, snapshot,
                CountryRankings.Weights.Default, snapshot.Version + 1);
            foreach (var (nation, expected) in new[] { (egypt, egyptName), (iran, iranName) })
                Check(nation.DisplayName == expected && nation.MapName == expected &&
                    CountryNames.Compact(nation) == expected &&
                    snapshot.TryGetNation(nation.Id, out var row) &&
                    row.DisplayName == expected && row.MapName == expected,
                    $"1621 {nation.Tag} dossier, HUD and map agree on {expected} (got {nation.DisplayName})");
        }
        try
        {
            Loc.Language = "english";
            CheckNames("Ottoman Egypt", "Safavid Persia");
            Loc.Language = "russian";
            CheckNames("Османский Египет", "Сефевидская Персия");
            Loc.Language = "english";
            CheckNames("Ottoman Egypt", "Safavid Persia");
            egypt.Government = iran.Government = "parliamentary_republic";
            CheckNames("Republic of Egypt", "Republic of Iran");
            egypt.Government = iran.Government = "absolute_monarchy";
            iran.CustomName = "New Isfahan";
            CheckNames("Ottoman Egypt", "New Isfahan");
        }
        finally { Loc.Language = previous; }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS early start " + message);
    }
}
