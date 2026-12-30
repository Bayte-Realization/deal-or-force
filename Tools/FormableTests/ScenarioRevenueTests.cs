using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DealOrForce.Simulation;
using Draft = DealOrForce.Simulation.ScenarioHistoryDraft;

internal static class ScenarioRevenueTests
{
    private const string Merchant = "corporate_tax";
    private const string Id = "revenue_copy";
    private const string Sheet = "history/countries/" + Id + "/zz_workshop.json";

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("FAIL scenario revenue: " + message);
        Console.WriteLine("PASS scenario revenue: " + message);
    }

    [TestSuite("--scenario-revenue-only", IncludeInDefaultRun = false,
        Description = "Sparse country taxes, historical names, inherited values and real history loader precedence")]
    public static void Run()
    {
        var temp = Directory.CreateTempSubdirectory("dof-revenue-");
        var restore = ScenarioHistory.Capture();
        var language = Loc.Language;
        try
        {
            var installed = ScenarioLibrary.Discover([], null, includeUnlisted: true);
            var root = temp.CreateSubdirectory("overlay");
            Draft Open(string year) => Draft.Open(installed.Single(s => s.Id == year), root.FullName, Id);
            var early = Open("1619");
            Labels(early, Open("1854"), Open("2024"));
            RoundTrip(root, early);
            Handwritten(root);
            Native(installed.Single(s => s.Id == "1854"), temp.CreateSubdirectory("native"));
        }
        finally
        {
            Loc.Language = language;
            restore();
            temp.Delete(true);
        }
    }

    private static void Labels(Draft early, Draft industrial, Draft modern)
    {
        var lines = Draft.RevenueLines.ToArray();
        Check(lines.Length == 5, "five supplemental revenue lines");
        foreach (var language in new[] { "english", "russian" })
        {
            Loc.Language = language;
            foreach (var line in lines)
            {
                var old = Loc.Get(line.HistoricalName);
                Check(old != line.HistoricalName && early.RevenueName(line) == old && industrial.RevenueName(line) == old
                    && modern.RevenueName(line) == Loc.Get(line.Name), language + " / " + line.Id);
            }
        }
    }

    private static ScenarioEntry Find(DirectoryInfo root) =>
        ScenarioLibrary.Discover([root.FullName], null).Single(x => x.Id == Id);

    private static Draft Reopen(DirectoryInfo root) => Draft.Open(Find(root), root.FullName, "unused");

    private static Draft.Figures Rate(string id, float? value) =>
        new() { RevenueEdits = new Dictionary<string, float?> { [id] = value } };

    private static void RoundTrip(DirectoryInfo root, Draft first)
    {
        const string country = "HAB";
        first.Save();
        var draft = Reopen(root);
        var original = draft.CountryRevenue(country);
        Check(original.Count == 5 && original.Values.All(v => v.Local is null), "the opening sheet is inherited");
        draft.EditCountry(country, Rate(Merchant, 0));
        Check(ScenarioJsonFields.Object(draft.Text(Sheet))[country]["policy_rates"].AsObject().Count == 1,
            "explicit zero does not copy other rates");
        draft.EditCountry(country, Rate(Merchant, null));
        Check(!draft.Dirty && !draft.Paths.Contains(Sheet), "undo leaves no temporary country document");
        var edits = Draft.RevenueLines.ToDictionary(x => x.Id, x => (float?)x.Maximum);
        draft.EditCountry(country, new(99, .27f, null, null) { RevenueEdits = edits });
        draft.Save();
        var saved = Reopen(root);
        Check(!saved.Dirty && saved.CountryFigures(country).Treasury == 99 &&
            saved.CountryFigures(country).TaxRate == .27f, "tax, treasury and rates survive a joint edit");
        CheckLoader(root, saved);
        saved.EditCountry(country, Rate(Merchant, null));
        saved.Save();
        var restored = Reopen(root);
        Check(restored.CountryRevenue(country)[Merchant] == original[Merchant], "empty restores the opening rate");
        CheckLoader(root, restored);
    }

    private static void Native(ScenarioEntry source, DirectoryInfo root)
    {
        const string tag = "GBR";
        const string path = "history/countries/" + Id + "/12_revenue.json";
        var draft = Draft.Open(source, root.FullName, Id, nativeCopy: true);
        var sourceText = draft.Text(path);
        var original = draft.CountryRevenue(tag)[Merchant];
        draft.EditCountry(tag, Rate(Merchant, .175f));
        draft.Save();
        var copy = Draft.Open(Find(root), root.FullName, "ignored", nativeCopy: true);
        Check(copy.Text(path) == sourceText && copy.CountryRevenue(tag)[Merchant].Local == .175f,
            "native workshop copy keeps the original revenue source");
        CheckLoader(root, copy, tag);
        copy.EditCountry(tag, Rate(Merchant, null));
        copy.Save();
        var restored = Reopen(root);
        Check(restored.CountryRevenue(tag)[Merchant] == original &&
            ScenarioJsonFields.Object(restored.Text(Sheet)).Count == 0,
            "removing the last edit retains an empty saved file and restores the original rate");
        CheckLoader(root, restored, tag);
    }

    private static void CheckLoader(DirectoryInfo root, Draft draft, string tag = "HAB")
    {
        var entry = Find(root);
        ScenarioHistory.UseWorld(ScenarioWorld.From(entry.Manifest, entry.ManifestFile));
        var campaign = new Campaign(602, new Defines());
        var nation = new Nation { Tag = tag };
        campaign.Nations.Add(nation);
        foreach (var doc in ScenarioHistory.Documents("countries"))
            using (doc) HistoryDataLoader.ApplyCountries(campaign, doc.RootElement.GetRawText(), null);
        var rates = draft.CountryRevenue(nation.Tag);
        foreach (var line in Draft.RevenueLines)
        {
            var rate = rates.GetValueOrDefault(line.Id);
            Check(BudgetCore.RateOf(nation, line) == (rate.Local ?? rate.Inherited ?? line.Default),
                "history loader agrees for " + line.Id);
        }
    }

    private static void Handwritten(DirectoryInfo root)
    {
        var folder = Path.GetDirectoryName(Path.Combine(root.FullName, Sheet));
        File.WriteAllText(Path.Combine(folder, "01_local.json"), """{"HAB":{"corporate_tax":0.08}}""");
        File.WriteAllText(Path.Combine(folder, "02_local.json"),
            """{"hab":{"policy_rates":{"CORPORATE_TAX":0.19},"Corporate_Tax":0.23}}""");
        const string custom = """
            {"hab":{"private":1.2300, "policy_rates":{/* author */ "other":[3,4], "CORPORATE_TAX":0.16},
              "payroll_levy":0.05}, "BOH":{"treasury":111}}
            """;
        File.WriteAllText(Path.Combine(root.FullName, Sheet), custom);
        var draft = Reopen(root);
        var rates = draft.CountryRevenue("hab");
        Check(rates[Merchant] == new Draft.RevenueRate(.23f, .16f), "local additions and old flat fields win in order");
        foreach (var invalid in new[] { -.01f, 1f, float.NaN, float.PositiveInfinity })
            Reject(draft, Rate(Merchant, invalid));
        Reject(draft, Rate("debt_interest", .05f));
        Reject(draft, Rate("private", .05f));
        draft.EditCountry("HAB", Rate(Merchant, .09f));
        draft.EditCountry("HAB", Rate("payroll_levy", .02f));
        draft.Save();
        Check(File.ReadAllText(Path.Combine(root.FullName, Sheet)) == custom.Replace("0.16", "0.09").Replace("0.05", "0.02"),
            "case, sibling country, numeric lexeme, comments, unknown fields and legacy location are preserved");
        CheckLoader(root, Reopen(root));
        draft.EditCountry("HAB", Rate(Merchant, null));
        draft.Save();
        CheckLoader(root, Reopen(root));
        draft.EditCountry("HAB", Rate(Merchant, .11f));
        draft.Save();
        // OrdinalIgnoreCase sorts Z before the underscore, so zzz would come first.
        File.WriteAllText(Path.Combine(folder, "zz_z_last.json"), """{"hab":{"corporate_tax":0.91}}""");
        var later = Reopen(root);
        Check(later.CountryRevenue("HAB")[Merchant] == new Draft.RevenueRate(BudgetCore.Find(Merchant).Maximum, null),
            "later hand-authored file wins with the same clamp as the game");
        Reject(later, Rate(Merchant, .02f));
        CheckLoader(root, later);
    }

    private static void Reject(Draft draft, Draft.Figures changes)
    {
        var seat = draft.PlayerCountry;
        var before = draft.Text(Sheet);
        try { draft.EditCountry("HAB", changes with { Treasury = 17 }, true); }
        catch (InvalidDataException)
        {
            Check(!draft.Dirty && draft.Text(Sheet) == before && draft.PlayerCountry == seat,
                "invalid or shadowed edit leaves the sheet and player intact");
            return;
        }
        throw new InvalidOperationException("FAIL scenario revenue: edit should have been rejected");
    }
}
