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
            Crutches();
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
        // Whole phrases, not word swaps: the French a phone reads has to be French.
        foreach (var (from, to) in new[]
        {
            ("Clic droit pour marcher ou attaquer · Maj+clic droit ajoute une étape", "Appui long pour marcher ou attaquer"),
            ("La molette zoome ; ZQSD ou les touches configurées déplacent la vue.", "Le pincement zoome."),
            ("Clic G : revendiquer · Clic D : restituer · Maj : cadre · WASD / Clic M : déplacer la carte", "Appui : revendiquer · Appui long : restituer · Glisse : déplacer la carte"),
            ("Un clic en sélectionne une. Ctrl inverse ; Maj sélectionne une plage. Utilise la barre.", "Un appui en sélectionne une. Utilise la barre."),
            ("Exporte par .json, .yaml ou .yml", "Exporte par .json, .yaml ou .yml"),
            ("Il reste {0} semaine(s) et la région(s) est sélectionnée(s).", "Il reste {0} semaine(s) et la région(s) est sélectionnée(s)."),
            ("Tu dessines le traité sur la carte avec le bouton gauche de la souris : les provinces", "Tu dessines le traité sur la carte avec le doigt : les provinces"),
            ("Le clic droit sur la province arrête une marche.", "L'appui long sur la province arrête une marche."),
            ("Clique sur une région du pays sur la carte.", "Touche une région du pays sur la carte."),
            ("Clique de nouveau sur le bouton en surbrillance pour confirmer.", "Touche de nouveau le bouton en surbrillance pour confirmer."),
            ("La reconnaissance survole le territoire ennemi, en temps de guerre.", "La reconnaissance survole le territoire ennemi, en temps de guerre."),
            ("Clic G : revendiquer · Clic D : restituer · Maj : cadre · WASD / Clic M : déplacer la carte", "Appui : revendiquer · Appui long : restituer · Glisse : déplacer la carte"),
            ("Clic gauche : sélectionner · Ctrl : basculer · Maj : plage · glisser : groupe · clic droit : changer de base", "Appui : sélectionner · glisser : groupe · appui long : changer de base"),
            ("Un clic bascule une. Ctrl bascule ; Maj sélectionne une plage. Utilise la barre.", "Un appui bascule une. Utilise la barre."),
            ("Mode observateur (lecture seule) : inspection de {0}. Clique sur un autre pays pour basculer aussitôt · F4 revient à la vue Monde · F7 quitte le mode observateur ou prend le contrôle.", "Mode observateur (lecture seule) : inspection de {0}. Touche un autre pays pour basculer aussitôt."),
            ("Observation de {0} · F4 retour au monde · F7 prendre le contrôle · Ctrl+F9 masque l'interface", "Observation de {0}"),
            ("Le bouton gauche prend des terres, le droit les rend · le pinceau procède province par province · clique sur une région ci-dessous pour tout prendre ou tout rendre · WASD et le bouton central déplacent la caméra", "Un appui prend des terres, un appui long les rend · le pinceau procède province par province · touche une région ci-dessous pour tout prendre ou tout rendre"),
            ("Après le combat : {0} étape(s). Alt+H annule la file ; H quitte le combat.", "Après le combat : {0} étape(s)."),
            ("Enregistré avec le scénario. Ctrl+Z annule une modification ici comme sur la carte.", "Enregistré avec le scénario."),
            ("Appliquer à {0} région(s) : {1} au total. Remboursable via Ctrl+Z jusqu'à ton ordre suivant.", "Appliquer à {0} région(s) : {1} au total. Remboursable jusqu'à ton ordre suivant."),
            ("Sauvegardes compressées par défaut · F5 sauvegarde rapide · F9 chargement rapide", "Sauvegardes compressées par défaut"),
            ("Clic gauche : réduire les dépenses. Clic droit ou Maj+clic : relever les impôts.", "Appui : réduire les dépenses. Appui long : relever les impôts."),
            ("Front : clic gauche toute la frontière / clic droit un secteur. Attaque : clic droit destination / Alt+clic droit retracer.", "Front : appui toute la frontière / appui long un secteur. Attaque : appui long destination."),
            ("Sélectionne des divisions d'une même ligne défensive avant d'utiliser Alt+clic droit pour la retracer.", "Sélectionne des divisions d'une même ligne défensive pour la retracer."),
            ("Clic droit marche · Maj+clic droit étape · G fusionner · Ctrl+6..0 lier groupe.", "Appui long : marcher."),
            ("Clique sur une région de la carte, ou sur une ligne de ses partisans, pour y diriger son action.", "Touche une région de la carte, ou une ligne de ses partisans, pour y diriger son action."),
            ("Clique sur la ligne de dette à côté du Trésor ou sur le bouton Dette publique pour ouvrir.", "Touche la ligne de dette à côté du Trésor ou le bouton Dette publique pour ouvrir."),
            ("Affecte de la capacité en cliquant sur ses cases d'usine.", "Affecte de la capacité en touchant ses cases d'usine."),
            ("Les touches 1 à 5, ou un clic sur un repère, règlent la vitesse et lancent le temps ; plus et moins l'ajustent d'un cran.", "Touche un repère pour régler la vitesse et lancer le temps."),
            ("Lecture d'un nom composé. .adj utilise l'adjectif du peuple.", "Lecture d'un nom composé. .adj utilise l'adjectif du peuple."),
            ("{0} $ · {0} M · 12 M · 5 k", "{0}" + Nbsp + "$ · {0}" + Nbsp + "M · 12" + Nbsp + "M · 5" + Nbsp + "k"),
            ("Alt + molette pour zoomer ; Ctrl + molette pour déplacer la vue, avec Maj de haut en bas.", "Pince pour zoomer, glisse pour déplacer la vue."),
        })
        {
            // The text goes through the table's own typography first, as a loaded row does: no-break spaces before : ;
            var loaded = FrenchTypography.Apply(from);
            var got = MobileTextAdapter.Adapt(loaded, true, language: "french");
            var wanted = FrenchTypography.Apply(to);
            Check(got == wanted, $"phone French '{loaded}' reads '{got}' (wanted '{wanted}')");
        }
        Check(MobileTextAdapter.Adapt("Annule (S) la sélection (Ctrl+S) · {0} unité(s) (e)", true, language: "english") == "Annule la sélection · {0} unité(s) (e)",
            "a phone drops the (S) and (Ctrl+S) hotkey badges and keeps the (s) and (e) plural markers");
        var dump = Environment.GetEnvironmentVariable("DOF_DUMP_PHONE_FRENCH");
        if (!string.IsNullOrEmpty(dump))
        {
            var lines = new System.Collections.Generic.List<string>();
            foreach (var key in Loc.Keys("french"))
            {
                var text = Loc.TextIn("french", key);
                if (string.IsNullOrEmpty(text)) continue;
                var adapted = MobileTextAdapter.Adapt(text, true, language: "french");
                if (adapted != text) lines.Add(text.Replace('\n', ' ') + " => " + adapted.Replace('\n', ' '));
            }
            System.IO.File.WriteAllLines(dump, lines);
        }
        Check(MobileTextAdapter.Adapt("Treasury : 12", true, language: "english") == "Treasury: 12",
            "English keeps its own cleanup");
    }

    static void Crutches()
    {
        Check(FrenchTypography.ResolvePlurals("0 unité(s) civile(s) → 3 militaire(s)") == "0 unité civile → 3 militaires",
            "nought is singular and three is plural, each (s) by the number before it");
        Check(FrenchTypography.ResolvePlurals("12 critique(s) · 1 guerre(s) affichée(s) · 2 semaine(s)") == "12 critiques · 1 guerre affichée · 2 semaines",
            "critique(s), guerre(s) affichée(s) and semaine(s) lose the crutch");
        Check(FrenchTypography.ResolvePlurals("1" + Nbsp + "234 jour(s)") == "1" + Nbsp + "234 jours", "a number with a thousands space counts as the large number it is");
        Loc.Language = "french";
        Check(Loc.Colon == Nbsp + ": ", "French writes its colon after a no-break space");
        Check(Loc.Format("{0} day(s)", 1) == "1 jour" && Loc.Format("{0} day(s)", 3) == "3 jours", "Loc.Format resolves the crutch in French");
        Loc.Language = "english";
        Check(Loc.Colon == ": ", "English writes its colon as it always did");
        Check(Loc.Format("{0} day(s)", 3) == "3 day(s)", "and keeps the text it was given");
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
