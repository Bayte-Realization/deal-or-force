using System;
using DealOrForce.Platform;
using DealOrForce.Simulation;

/// <summary>
/// French as the integration of 7 December 2026 set it: no-break spaces where French typography
/// wants them, "d'" before a name that starts with a vowel, masculine adjectives after an émirat
/// or a sultanat, nought counted as singular, and a phone adapter that keeps all of it.
/// </summary>
public static class FrenchTypographyTests
{
    static int _passed;
    const string Nbsp = " ";

    static void Check(bool ok, string text)
    {
        if (!ok) throw new Exception("FAIL french typography: " + text);
        _passed++;
        Console.WriteLine("PASS french typography: " + text);
    }

    [TestSuite("--french-typography-only", Order = 2925, IncludeInDefaultRun = true,
        Description = "French no-break spaces, elision at names, masculine state adjectives, zero-one plurals, the phone adapter in French")]
    public static void Run()
    {
        _passed = 0;
        var language = Loc.Language;
        try
        {
            Spaces();
            Elision();
            Masculine();
            Plurals();
            Phone();
            Table();
        }
        finally
        {
            Loc.Language = language;
        }
        Console.WriteLine("french typography: " + _passed + " checks");
    }

    static void Spaces()
    {
        Check(FrenchTypography.Apply("Trésor : 12") == "Trésor" + Nbsp + ": 12", "a space before a colon cannot break");
        Check(FrenchTypography.Apply("Es-tu sûr ? Oui ! Non ; peut-être") ==
              "Es-tu sûr" + Nbsp + "? Oui" + Nbsp + "! Non" + Nbsp + "; peut-être", "nor before ? ! ;");
        Check(FrenchTypography.Apply("« Nouvelle organisation »") == "«" + Nbsp + "Nouvelle organisation" + Nbsp + "»", "nor inside guillemets");
        Check(FrenchTypography.Apply("1 000 jours, n° 3, 12 %, {0} Md$") == "1" + Nbsp + "000 jours, n°" + Nbsp + "3, 12" + Nbsp + "%, {0}" + Nbsp + "Md$",
            "nor in 1 000, n° 3, 12 % and {0} Md$");
        Check(FrenchTypography.Apply("{0}:{1} et http://exemple.fr") == "{0}:{1} et http://exemple.fr", "an address and an IP stay as they are");
        var once = FrenchTypography.Apply("Trésor : 12");
        Check(FrenchTypography.Apply(once) == once, "running it twice changes nothing more");
    }

    static void Elision()
    {
        Check(FrenchTypography.Elide("République de {0}", new object[] { "Irak" }) == "République d'{0}", "de Irak becomes d'Irak");
        Check(FrenchTypography.Elide("République de {0}", new object[] { "France" }) == "République de {0}", "de France stays");
        Check(FrenchTypography.Elide("la reine de {0}", new object[] { "Hongrie" }) == "la reine de {0}", "no elision before an h");
        Check(FrenchTypography.Elide("De {0} et que {1}", new object[] { "Ouganda", "Israël" }) == "D'{0} et qu'{1}", "De and que elide too");
        Check(FrenchTypography.Elide("coût de {0:N0}", new object[] { 1200 }) == "coût de {0:N0}", "a number never elides");
        Check(FrenchTypography.Elide("garnisons de {2}", new object[] { "a", "b", "[color=#fff]Alsace[/color]" }) == "garnisons d'{2}",
            "a name in a colour tag elides by its first letter");
        Check(FrenchTypography.Elide("monde {0}", new object[] { "Asie" }) == "monde {0}", "a word merely ending in -de is no preposition");
    }

    static void Masculine()
    {
        foreach (var (feminine, masculine) in new[]
                 {
                     ("géorgienne", "géorgien"), ("malaise", "malais"), ("turque", "turc"), ("basque", "basque"),
                     ("kurde", "kurde"), ("tchèque", "tchèque"), ("hutue", "hutu"), ("mandchoue", "mandchou"),
                     ("américaine", "américain"), ("bretonne", "breton"), ("sud-coréenne", "sud-coréen"),
                     ("tatare de Crimée", "tatar de Crimée"), ("du Kivu", "du Kivu"), ("sahraouie", "sahraoui"),
                     ("arabe syrienne", "arabe syrien"), ("touarègue", "touareg"), ("argentine", "argentin")
                 })
            Check(NationNaming.FrenchMasculine(feminine) == masculine, $"Sultanat {feminine} reads Sultanat {masculine}");
    }

    static void Plurals()
    {
        Check(Plural.Of(0, "zero-one") == Plural.Form.One && Plural.Of(1, "zero-one") == Plural.Form.One &&
              Plural.Of(2, "zero-one") == Plural.Form.Many, "zero-one: 0 and 1 singular, 2 plural");
        Check(Plural.Of(0, "one-other") == Plural.Form.Many, "English still says 0 divisions");
        Check(Loc.PluralRuleOf("french") == "zero-one", "French counts by zero-one");
    }

    static void Phone()
    {
        var colon = MobileTextAdapter.Adapt("Trésor" + Nbsp + ": 12  [Espace]", isTouchPrimary: true, language: "french");
        Check(colon == "Trésor" + Nbsp + ": 12", $"on a phone French keeps its space before a colon and loses [Espace] ('{colon}')");
        var globe = MobileTextAdapter.Adapt("Clic droit maintenu pour pivoter le globe · molette pour zoomer · WASD pour se déplacer.",
            isTouchPrimary: true, language: "french");
        Check(!globe.Contains("drag") && !globe.Contains("WASD") && !globe.Contains("molette") && !globe.Contains("Clic"),
            $"no English word and no mouse in a French phone hint ('{globe}')");
        Check(MobileTextAdapter.Adapt("Clique pour redéployer tout le groupe. Échap annule.", true, language: "french") ==
              "Touche pour redéployer tout le groupe. Retour annule.", "clique and Échap become touche and Retour");
        Check(MobileTextAdapter.Adapt("Treasury : 12", true, language: "english") == "Treasury: 12",
            "English keeps its own cleanup");
    }

    static void Table()
    {
        Loc.Language = "french";
        var population = Loc.Get("Population: {0:N0}\nGDP: ${1:0.00}B\nTreasury: ${2:0.00}B\n\n");
        Check(population.StartsWith("Population" + Nbsp + ":", StringComparison.Ordinal), "the French table loads with its no-break spaces");
        Check(Loc.Format("République de {0}", "Irak") == "République d'Irak", "Loc.Format elides in French");
        Loc.Language = "english";
        Check(Loc.Format("République de {0}", "Irak") == "République de Irak", "and never in English");
    }
}
