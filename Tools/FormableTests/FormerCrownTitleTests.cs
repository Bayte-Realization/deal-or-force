// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DealOrForce.Simulation;

internal static class FormerCrownTitleTests
{
    private static readonly (string Language, string Modern, string Early)[] Titles =
    {
        ("cantonese", "阿拉伯共和國", "內志共和國"),
        ("chinese_simplified", "阿拉伯共和国", "内志共和国"),
        ("chinese_traditional", "阿拉伯共和國", "內志共和國"),
        ("english", "Republic of Arabia", "Republic of Nejd"),
        ("french", "République d’Arabie", "République du Nedjd"),
        ("german", "Republik Arabien", "Republik Nadschd"),
        ("hindi", "अरब गणराज्य", "नज्द गणराज्य"),
        ("italian", "Repubblica d’Arabia", "Repubblica del Najd"),
        ("portuguese", "República da Arábia", "República de Négede"),
        ("russian", "Республика Аравия", "Республика Неджд"),
        ("spanish", "República de Arabia", "República de Néyed"),
        ("turkish", "Arabistan Cumhuriyeti", "Necid Cumhuriyeti")
    };

    [TestSuite("--former-crowns-only", IncludeInDefaultRun = false,
        Description = "Dynastic names after reform, inherited recipes, news and old saves in twelve languages")]
    public static void Run()
    {
        using var catalogs = new ScenarioCatalogScope();
        var language = Loc.Language;
        try
        {
            foreach (var (locale, current, early) in Titles)
            {
                Loc.Language = locale;
                Roster((1986, current));
                Roster((2024, current));
                Roster((1854, early));
            }
            Loc.Language = "english";
            ScenarioHistory.UseBase();
            Governments();
            ManualName();
            Overrides();
            History();
            Save();
            Mod();
            Console.WriteLine("PASS former crowns in twelve languages");
        }
        finally { Loc.Language = language; }
    }

    private static Nation Republic() => new()
    {
        Tag = "SAU", Name = "Saudi Arabia", Population = 1_000_000, StartGovernment = "absolute_monarchy",
        Government = "presidential_republic", StartIdeology = "traditionalism", Ideology = "liberalism",
        LastRevolutionDay = 30, PoliticsChangedDay = 30, DeclaredReligion = "sunni"
    };

    private static void Roster((int Year, string Expected) example)
    {
        var year = example.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var expected = example.Expected;
        ScenarioHistory.Use(year);
        var n = Republic();
        if (year == "1854") n.Name = "Emirate of Nejd";
        var key = "country.SAU.after_crown.republic.name." + year;
        Equal(Loc.TextIn(Loc.Language, key), expected, year + " own translation");
        var cache = new CountryNames.DisplayNameCache();
        cache.Prepare(1);
        foreach (var government in new[] { "presidential_republic", "parliamentary_republic", "direct_democracy" })
        {
            n.Government = government;
            n.Evolution = null;
            Captions(n, cache, expected);
            n.Evolution = new EvolutionMemory { Rule = "republic", Government = n.Government, Ideology = n.Ideology };
            Captions(n, cache, expected);
        }
        n.Evolution = null;
        n.Government = n.StartGovernment;
        n.Ideology = n.StartIdeology;
        var opening = year == "1854" ? "country.SAU.name.1854" : "country.SAU.name";
        Equal(cache.Get(n, 0), Loc.Get(opening), "restored crown");
        n.Government = "constitutional_monarchy";
        Check(FormerCrownTitles.Display(n, null) is null, "charter keeps the dynasty");
        if (example.Year == 2024) Successors(example);
    }

    private static void Captions(Nation n, CountryNames.DisplayNameCache cache, string expected)
    {
        Equal(n.DisplayName, expected, "display");
        Equal(n.MapName, expected, "map");
        Equal(CountryNames.Compact(n), expected, "HUD");
        Equal(cache.Get(n, 0, out var shortName), expected, "snapshot");
        Equal(shortName ?? expected, expected, "atlas");
    }

    private static void Inherit(Nation n)
    {
        n.Tag = "R08";
        n.Name = "Saudi Arabia";
        n.CustomName = "Republic of Saudi Arabia";
        n.FoundNameKind = "tag";
        n.FoundNameId = "SAU";
        n.NameConvention = "auto";
        n.NameProclaimed = true;
        n.NameSettledDay = 30;
        n.ReleasedFromId = 1;
        n.RevoltParentId = 1;
    }

    private static void Successors((int Year, string Expected) example)
    {
        var expected = example.Expected;
        ScenarioHistory.UseBase();
        var n = Republic();
        var cache = new CountryNames.DisplayNameCache();
        cache.Prepare(1);
        Inherit(n);
        Captions(n, cache, expected);
        n.ExplicitCampaignName = true;
        Equal(cache.Get(n, 0), n.CustomName, "player intentionally used the old title");
        n.ExplicitCampaignName = false;
        n.CustomName = "The Orchard";
        Equal(n.MapName, "The Orchard", "unmarked manual label");
        n.CustomName = "";
        n.FoundNameForm = "republic";
        n.FoundNameBase = "Saudi Arabia";
        n.Name = "Republic of Saudi Arabia";
        Captions(n, cache, expected);
        n.FoundNameForm = "";
        Captions(n, cache, expected);
    }

    private static void Governments()
    {
        var n = Republic();
        foreach (var (government, expected) in new[]
        {
            ("presidential_republic", "Republic of Arabia"), ("one_party_state", "Republic of Arabia"),
            ("military_junta", "Arabian Revolutionary Council"), ("theocracy", "Islamic Republic of Arabia"),
            ("technocracy", "Technate of Arabia"), ("federation", "Federation of Arabia"),
            ("provisional_government", "Provisional Government of Arabia")
        })
        {
            n.Government = government;
            Equal(n.DisplayName, expected, government);
        }
        n.Government = "one_party_state";
        n.Ideology = "communism";
        Equal(n.DisplayName, "Arabian People's Republic", "existing communist title");
    }

    private static void ManualName()
    {
        var c = new Campaign(42);
        var n = c.AddNation(Republic(), true);
        var command = new SetNationalCosmeticsCommand { IssuerId = n.Id, CustomName = "Republic of Saudi Arabia" };
        command.Apply(c);
        Check(command.Refusal.Length == 0 && n.ExplicitCampaignName, "manual naming command");
        Equal(n.DisplayName, command.CustomName, "manual spelling");
        new SetNationalCosmeticsCommand { IssuerId = n.Id, CustomName = "" }.Apply(c);
        Equal(n.DisplayName, "Republic of Arabia", "reset to automatic title");
    }

    private static void Overrides()
    {
        var n = Republic();
        n.StartGovernment = "";
        Equal(n.MapName, "Republic of Arabia", "old save without opening government");
        n.Evolution = new EvolutionMemory { Rule = "republic", Government = n.Government, Ideology = n.Ideology };
        Equal(n.DisplayName, "Republic of Arabia", "assessed older save");
        n.Evolution = null;
        n.CustomName = "Republic of Saudi Arabia";
        Equal(n.DisplayName, n.CustomName, "no takeover evidence");
        n.CustomName = "";
        n.Movement = new MovementState { Id = "missing", Landless = true };
        Check(FormerCrownTitles.Display(n, null) is null, "movement keeps its own name");
        n.Movement = null;
        n.FormedNationId = "arabian_unification";
        Check(FormerCrownTitles.Display(n, null) is null, "formed country");
        n.FormedNationId = "";
        n.Name = "Eastern Shore";
        Check(FormerCrownTitles.Display(n, null) is null, "different authored roster");
        n.Name = "Saudi Arabia";
        ScenarioHistory.Use("1619");
        Check(FormerCrownTitles.Display(n, null) is null, "no 1619 opt-in");
        ScenarioHistory.Use("alternate", "", new Dictionary<string, string> { ["identities"] = "1986" });
        Equal(n.DisplayName, "Republic of Arabia", "inherited identities");
        ScenarioHistory.UseBase();
    }

    private static void History()
    {
        var c = new Campaign(42);
        var n = c.AddNation(Republic(), true);
        var peer = c.AddNation(new Nation { Tag = "FRA", Name = "France", Population = 1_000_000 });
        var before = new ChronicleEntry(1, 29, c.Date, "peace_signed", n.Id, peer.Id, n.Name, peer.Name, "", "", true);
        var after = before with { Sequence = 2, Day = 30 };
        Equal(NewsFeed.TextFor(c, before), Loc.Format("chronicle.peace_signed", n.Name, peer.Name), "earlier entry");
        Equal(NewsFeed.TextFor(c, after), Loc.Format("chronicle.peace_signed", n.DisplayName, peer.Name), "new entry");
        var reversed = after with { ActorId = peer.Id, ActorName = peer.Name, TargetId = n.Id, TargetName = n.Name };
        Equal(NewsFeed.TextFor(c, reversed), Loc.Format("chronicle.peace_signed", peer.Name, n.DisplayName), "new target");
        Equal(after.ActorName, "Saudi Arabia", "record immutable");
        Equal(CountryNames.Recorded(n.Name), n.Name, "recorded spelling");
        using var stored = new Loc.StoredNameScope();
        Equal(CountryNames.Resolve(n, false), "Republic of Saudi Arabia", "unchanged simulation identity");
        Equal(n.DisplayName, "Republic of Saudi Arabia", "stored-name scope");
    }

    private static void Save()
    {
        var c = WarEmergencyTests.Fixture(out var n, out var parent, 3, 5);
        parent.Tag = "SAU";
        parent.Name = "Saudi Arabia";
        Inherit(n);
        n.NameSettledDay = c.ElapsedDays;
        n.Government = "presidential_republic";
        n.Banner = new("", "cold_war", "absolute_monarchy", n.Government, "globalisation");
        using var file = new MemoryStream();
        SaveSystem.WriteBinary(file, SaveSystem.CampaignSave.Capture(c, ""), null, SaveContainer.BrotliCodec, 1);
        file.Position = 0;
        var copy = SaveSystem.ReadBinary(file).Restore();
        copy.AttachProvinceTopology(c.ProvinceMap);
        var loaded = copy.Nations[0];
        var hash = CampaignFingerprint.Of(copy);
        var banner = loaded.Banner;
        Check(banner == n.Banner, "flag history restored");
        var cache = new CountryNames.DisplayNameCache();
        foreach (var (locale, expected, _) in Titles)
        {
            Loc.Language = locale;
            cache.Prepare(1);
            Captions(loaded, cache, expected);
        }
        Loc.Language = "english";
        Equal(loaded.CustomName, "Republic of Saudi Arabia", "no rewrite on load");
        Check(loaded.Banner == banner && CampaignFingerprint.Of(copy) == hash, "display leaves the campaign and flag alone");
    }

    private static void Mod()
    {
        var errors = new List<string>();
        var n = Republic();
        try
        {
            Loc.Merge("english", """{"country.SAU.government.presidential_republic.name":"Council of the Coast"}""", errors);
            Equal(n.DisplayName, "Council of the Coast", "government overlay");
            Loc.Merge("english", """{"country.SAU.name":"Riverland"}""", errors);
            Check(FormerCrownTitles.Display(n, null) is null, "renamed country");
            Check(errors.Count == 0, "valid mod rows");
        }
        finally { Loc.ResetCatalog(); }
    }

    private static void Equal<T>(T actual, T expected, string context) =>
        Check(EqualityComparer<T>.Default.Equals(actual, expected), $"{context} expected '{expected}', got '{actual}'");

    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException($"Former crowns ({Loc.Language}, {ScenarioHistory.IdentityFolder}) {label}");
    }
}
