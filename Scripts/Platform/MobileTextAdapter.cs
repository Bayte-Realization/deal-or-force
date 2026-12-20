using System;
using System.Text.RegularExpressions;

namespace DealOrForce.Platform;

/// <summary>
/// Pure-C# mobile copy adapter ("тексты под мобилы") that rewrites desktop-centric input copy
/// (Quit to desktop, [F7]/[Space]/[Esc] hotkey badges, Right-click/ПКМ, Left-click/ЛКМ, MMB/СКМ,
/// Shift/Ctrl/Alt combos, Esc/Space/WASD, mouse/мышь/клавиши) into touch-native wording when
/// running on primary-touch devices. Desktop (<c>isTouchPrimary == false</c>) returns unchanged.
/// </summary>
public static class MobileTextAdapter
{
    public const string OverrideKeyPrefix = "mobile.override.";

    private static readonly Regex BracketedHotkeyRx = new(
        @"\s*\[(?:(?:Ctrl|Shift|Maj|Alt)\+)*(?:Space|Esc|Escape|Tab|Enter|Shift|Ctrl|Alt|Del|Delete|Backspace|Пробел|Espace|Échap|Entrée|Suppr|Maj|F(?:1[0-2]|[1-9])|[A-Z])\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex DotHotkeySuffixRx = new(
        @"\s*[·•]\s*(?:Space|Esc|Escape|WASD|F(?:1[0-2]|[1-9])|Пробел|Espace|Échap)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ParenHotkeyRx = new(
        @"\s*\((?:(?i:(?:Ctrl|Shift|Maj|Alt)\+))*(?:(?i:Space|Esc|Escape|Del|Delete|F(?:1[0-2]|[1-9])|Пробел|Espace|Échap|Entrée|Suppr)|(?![se]\))[A-Z])\)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly (Regex Pattern, string Replacement)[] PhraseReplacements =
    {
        // Intro skip prompt & Quit to desktop (EN + RU)
        (Compile(@"Press Esc, Space, Enter or click to skip"), "Tap to skip"),
        (Compile(@"Нажмите Esc, пробел, Enter или кликните, чтобы пропустить"), "Коснитесь экрана, чтобы пропустить"),
        (Compile(@"\b(?:Quit|Exit) to desktop\b"), "Exit game"), (Compile(@"\b(?:quit|exit) to desktop\b"), "exit game"),
        (Compile(@"Выход на рабочий стол|Выйти на рабочий стол"), "Выйти из игры"),
        (Compile(@"выход на рабочий стол|выйти на рабочий стол"), "выйти из игры"),

        // Parenthetical PC analogies (even inside mobile tips)
        (CompileI(@"\s*\((?:like\s+)?(?:right|left)[- ]click\)"), ""),
        (CompileI(@"\s*\((?:как\s+)?(?:ПКМ|ЛКМ|правой кнопкой(?:\s+мыши)?|левой кнопкой(?:\s+мыши)?)\)"), ""),

        // Modifier + mouse/button & keyboard combo phrases (EN + RU)
        (CompileI(@"\b(?:Shift|Ctrl|Alt)\s*\+\s*(?:right[- ]click|left[- ]click|RMB|LMB|click|drag)\b"), "tap"),
        (CompileI(@"\b(?:Shift|Ctrl|Alt)/(?:RMB|LMB)\b"), "tap"), (CompileI(@"\b(?:Shift|Ctrl|Alt)-click\b"), "tap"),
        (CompileI(@"\bCtrl\+Alt\+[A-Z0-9]\b"), ""), (CompileI(@"\b(?:Ctrl|Shift|Alt)\+(?:[A-Z0-9]+(?:\.\.[0-9]+)?)\b"), ""),
        (CompileI(@"(?:Shift|Ctrl|Alt)\s*\+\s*(?:ПКМ|ЛКМ|клик|проводка)"), "касание"),
        (CompileI(@"(?:Shift|Ctrl|Alt)/(?:ПКМ|ЛКМ)"), "касание"),

        // Mouse button phrases (EN)
        (Compile(@"\bDouble-click\b"), "Double-tap"), (Compile(@"\bdouble-click\b"), "double-tap"),
        (Compile(@"\bRight-click\b"), "Order tap / Hold"), (Compile(@"\bright-click\b"), "order tap / hold"),
        (Compile(@"\bRight click\b"), "Order tap / Hold"), (Compile(@"\bright click\b"), "order tap / hold"),
        (Compile(@"\bLeft-click\b"), "Tap"), (Compile(@"\bleft-click\b"), "tap"),
        (Compile(@"\bLeft click\b"), "Tap"), (Compile(@"\bleft click\b"), "tap"),
        (Compile(@"\bClick to\b"), "Tap to"), (Compile(@"\bclick to\b"), "tap to"),
        (Compile(@"\bClick a\b"), "Tap a"), (Compile(@"\bclick a\b"), "tap a"),
        (Compile(@"\bRight-drag\b"), "Drag"), (Compile(@"\bright-drag\b"), "drag"),
        (Compile(@"\bRMB-drag\b"), "Order drag"), (Compile(@"\bRMB\b"), "Order tap"), (Compile(@"\bLMB\b"), "Tap"),
        (CompileI(@"\bMMB\s+pans\.?"), "Two fingers zoom."), (Compile(@"\bMMB\b"), "Two fingers"),
        (CompileI(@"\bmiddle\s+button\b"), "two fingers"),
        (CompileI(@"\b(?:hold\s+the\s+right\s+button\s+and\s+drag|drag\s+with\s+the\s+right\s+button)\b"), "drag on the map"),
        (CompileI(@"\bwith\s+the\s+right\s+button\b"), "with a finger"),
        (CompileI(@"\bright\s+button\b"), "Order tap"), (CompileI(@"\bleft\s+button\b"), "tap"),
        (Compile(@"\bHover over\b"), "Tap"), (Compile(@"\bhover over\b"), "tap"),
        (Compile(@"\bHover a\b"), "Tap a"), (Compile(@"\bhover a\b"), "tap a"),
        (Compile(@"\b(?:Mouse|Scroll) wheel\b"), "Pinch"), (Compile(@"\b(?:mouse|scroll) wheel\b"), "pinch"),
        (Compile(@"\b(?:Wheel|Scroll) to zoom\b"), "Pinch to zoom"), (Compile(@"\b(?:wheel|scroll) to zoom\b"), "pinch to zoom"),

        // Mouse button phrases (RU)
        (Compile(@"(?<![А-Яа-яЁёA-Za-z0-9_])ПКМ(?![А-Яа-яЁёA-Za-z0-9_])"), "Режим приказа / Удержание"),
        (Compile(@"(?<![А-Яа-яЁёA-Za-z0-9_])ЛКМ(?![А-Яа-яЁёA-Za-z0-9_])"), "Тап"),
        (Compile(@"(?<![А-Яа-яЁёA-Za-z0-9_])СКМ(?![А-Яа-яЁёA-Za-z0-9_])"), "Два пальца"),
        (Compile(@"Двойной клик"), "Двойное касание"), (Compile(@"двойной клик"), "двойное касание"),
        (Compile(@"Кликните|Щёлкните"), "Коснитесь"), (Compile(@"кликните|щёлкните"), "коснитесь"),
        (CompileI(@"(?:проведите|тяните)\s+правой\s+кнопкой(?:\s+мыши)?"), "проведите пальцем"),
        (Compile(@"правой кнопкой мыши|правой кнопкой"), "в режиме приказа или удержанием"),
        (Compile(@"левой кнопкой мыши|левой кнопкой"), "касанием"),
        (CompileI(@"средней кнопк(?:ой|и|у|е)(?:\s+мыши)?"), "двумя пальцами"),
        (Compile(@"Наведите курсор"), "Нажмите"), (Compile(@"наведите курсор"), "нажмите"),
        (Compile(@"Колёсико|Колесико"), "Щипок"), (Compile(@"колёсико|колесико"), "щипок"),

        // Escape / Space / WASD / keyboard / mouse leftovers (EN + RU)
        (CompileI(@"\bEsc\s+cancels?\.?"), "Tap Cancel to exit."),
        (CompileI(@"\bEsc\s*[—–-]\s*(?:отмена|закрыть)\.?|\bEsc\s+отменяет\.?"), "«Отмена» — выход."),
        (CompileI(@"(?<=[А-Яа-яЁё][^\n]*)\b(?:Esc|Escape)\b"), "Отмена"),
        (CompileI(@"\bEscape\b"), "Cancel"), (Compile(@"\bEsc\b"), "Cancel"),
        (Compile(@"\bWASD\b"), "drag"), (CompileI(@"\bmouse\s+cursor\b"), "finger"), (CompileI(@"\bmouse\b"), "touch"),
        (CompileI(@"мышк(?:ой|а|у|е|и)"), "пальцем"),
        (CompileI(@"(?<![А-Яа-яЁё])мыш(?:ью|и|ь)(?![А-Яа-яЁё])"), "касанием"),
        (CompileI(@"клавиш(?:ей|ами|а|у|и|е)?"), "кнопкой"),
        (Compile(@"(?<![А-Яа-яЁё])Пробел(?![А-Яа-яЁё])"), "Пауза"),
        (Compile(@"(?<![А-Яа-яЁё])пробел(?![А-Яа-яЁё])"), "пауза"),

        // Punctuation & separator cleanup
        (Compile(@"(?:\s*[·•]\s*){2,}"), " · "), (Compile(@"^\s*[·•]\s*|\s*[·•]\s*$"), ""),
        (Compile(@"\s+([.,:;!?])"), "$1"),
    };

    /// <summary>
    /// French on a phone. Its own words for the mouse and the keys (clic, Échap, Maj+…, molette),
    /// and none of the English rules: those would write the English "drag" or "Cancel" into a
    /// French sentence. Above all no `\s+([.,:;!?])` cleanup - French sets a (no-break) space
    /// before : ; ! ? and that rule deleted it on every phone ("Trésor: 12", "Es-tu sûr?").
    /// </summary>
    private static readonly (Regex Pattern, string Replacement)[] FrenchPreReplacements =
    {
        // Before the hotkey badges go: these sentences lose their sense when a key is cut out of them.
        (Compile(@"Appuie sur Échap, Espace, Entrée ou clique pour passer"), "Touche l'écran pour passer"),
        (Compile(@"\s*[·•]\s*WASD pour (?:se|te) déplacer"), ""),
        (Compile(@"\s*\(WASD par défaut\)"), ""),
        (Compile(@"\s*Appuie sur (?:Ctrl|Maj|Alt)\+[A-Z0-9]+ pour annuler\."), ""),

        // Sentences that lose their object or their sense when a key is cut out: said as a finger says them.
        (Compile(@"avant d'utiliser (?:Ctrl|Maj|Alt)\s*\+\s*clic droit pour la retracer"), "pour la retracer"),
        (Compile(@"\bClic droit marche(?:r)?\b"), "Appui long : marcher"),
        (Compile(@"\s*QE roulis[^\n]*"), ""),
        (Compile(@"Les touches 1 à [58], ou un clic sur un repère, règlent la vitesse et lancent le temps ; plus et moins l'ajustent d'un cran\."),
            "Touche un repère pour régler la vitesse et lancer le temps."),
        (Compile(@"Les touches 1 à [58] et les repères choisissent la vitesse sans (lancer|démarrer) le temps ; plus et moins accélèrent ou ralentissent d'un cran\."),
            "Touche un repère pour choisir la vitesse sans $1 le temps."),
        // "Clique sur A, ou sur B" is "Touche A, ou B": toucher takes its object without "sur" both times.
        (Compile(@"(\bCliqu(?:e|er) sur [^.;·\n]*?\b(?:ou|et)) sur\b"), "$1"),
        (Compile(@"\ben cliquant sur\b"), "en touchant"), (Compile(@"\bcliqué sur\b"), "touché"),

        // Whole sentences. A word-for-word swap of clic, molette or souris leaves "le appui long",
        // "la pincement" and "le bouton gauche de le doigt", so the phrases that need a different
        // sentence are written out whole, before the single words are touched.
        (Compile(@"Alt \+ molette pour zoomer[^.]*\."), "Pince pour zoomer, glisse pour déplacer la vue."),
        (Compile(@"Clique gauche sur un pion sur la carte, puis clique droit vers sa destination\."),
            "Touche un pion sur la carte, puis fais un appui long sur sa destination."),
        (Compile(@"Maintiens le bouton droit et fais glisser pour"), "Fais glisser pour"),
        (Compile(@"Molette pour la suite"), "Touche pour la suite"),
        (Compile(@"(\b[Ff]ais glisser) (?:le|l') ?(?:bouton (?:gauche|droit)|clic (?:gauche|droit))"), "$1 le doigt"),
        (Compile(@"\b(?:le )?bouton (?:gauche|droit) de la souris\b"), "le doigt"),
        (Compile(@"\s*\((?:ou )?(?:Ctrl|Maj|Alt)\s*\+[^)]*\)"), ""),
        // "Right click or Shift+click" is one PC gesture with two spellings: a finger has the first.
        (CompileI(@"\s+ou\s+(?:Ctrl|Maj|Alt)\s*\+\s*clic(?: (?:droit|gauche))?"), ""),
        (Compile(@"\s*\((?:clic gauche/droit|clic gauche ou droit)\)"), ""),
        (Compile(@"\s*\(cadre clic gauche\)"), ""), (Compile(@"\(glisser clic gauche\)"), "(glisser)"),
        (Compile(@"Déplacement direct : glisse avec le clic gauche ou droit[^\n]*"),
            "Déplacement direct : glisse avec un doigt pour déplacer la carte. Sélection au cadre : glisse pour encadrer des armées."),
        (Compile(@"\bGlisser gauche\b"), "Glisser"), (Compile(@"\bGlisser milieu\b"), "Glisser à deux doigts"),
        (Compile(@"\bModes de souris\b"), "Modes tactiles"),
        (Compile(@"Fais glisser le (?:bouton gauche|doigt|clic gauche) sur la carte pour revendiquer · le (?:bouton |clic )?droit pour restituer"),
            "Fais glisser le doigt sur la carte pour revendiquer · fais un appui long pour restituer"),
        (Compile(@"Le bouton gauche prend des terres, le droit les rend"), "Un appui prend des terres, un appui long les rend"),
        (Compile(@"\s*·\s*WASD et le bouton central déplacent la caméra"), ""),
        (Compile(@"\s*\((?:Ctrl|Maj|Alt) [^)]*\)"), ""),
        (Compile(@"\bOu maintiens le bouton droit et glisse pour\b"), "Ou fais un appui long glissé pour"),
        (Compile(@"\b([Cc])lique ou (?:appuie sur (?:[A-Z]|Entrée)|touche)\b"), "$1lique"),
        (Compile(@"\s+ou avec Espace\.\s*Entrée ne déclare jamais la guerre\."), "."),
        (Compile(@"Remboursable via (?:Ctrl|Maj|Alt)\+[A-Z] jusqu"), "Remboursable jusqu"),
        (Compile(@",? puis appuie sur F(?:1[0-2]|[1-9]) pour [^.]*"), ""),
        (Compile(@"Au combat : H quitte immédiatement la bataille\.\s*"), "Au combat : "),
        (Compile(@"\bGlisse avec le bouton gauche pour\b"), "Glisse avec un doigt pour"),
        (Compile(@"\ble bouton droit les restitue\b"), "un appui long les restitue"),
        // A modifier and a click is a PC gesture: the whole clause goes, up to its separator.
        (CompileI(@"\s*[,;/]?\s*\b(?:Ctrl|Maj|Alt)\s*\+\s*(?:clic droit|clic gauche|clic|glisser|molette)\b[^·;\n]*?(?=\s*[·;]|\.(?:\s|$)|\n|$)"), ""),
        (Compile(@"\s*[·•]\s*WASD\s*:\s*[^·.\n]*?(?=\s*[·.]|\n|$)"), ""),
        (CompileI(@"\s*[,;]?\s*\b(?:Ctrl|Maj|Alt)-clic\b[^·;\n]*?(?=\s*[·;]|\.(?:\s|$)|\n|$)"), ""),
        (Compile(@"\bdouble-clique pour\b"), "touche deux fois pour"),
        // Whole hints that name keys and mouse buttons: what is left for a finger is said as a finger does it.
        (Compile(@"Clic G : revendiquer · Clic D : restituer · Maj : cadre · WASD / Clic M : déplacer la carte"),
            "Appui : revendiquer · Appui long : restituer · Glisse : déplacer la carte"),
        (Compile(@"\s*[;,]?\s*(?:Ctrl|Maj) (?:bascule|inverse) ; Maj sélectionne une plage"), ""),
        (Compile(@"\s*;\s*ZQSD ou les touches configurées déplacent (?:la vue|la caméra)(?: \(WASD par défaut\))?"), ""),
        // Clauses that name a key a finger has not got, up to their separator. Both halves go: the key and what it did.
        (Compile(@"\s*Défendre \+\.|\s*Attaque \+\."), ""),
        (Compile(@"\s*[—,;·]?\s*(?:(?:Ctrl|Maj|Alt)\+)+(?:[A-Z0-9.]|F(?:1[0-2]|[1-9]))(?:\.\.[0-9])?(?:\s*/\s*(?:(?:Ctrl|Maj|Alt)\+)*[A-Z0-9.])*(?:\s*:)?(?:\s[^·;.\n]*?)?(?=\s*[·;]|\.(?:\s|$)|\n|$)"), ""),
        (Compile(@"(?:\s*[·;]\s*|(?<=^|[.!?]\s))(?:Ctrl|Maj|Alt|Échap)\s*:\s*[^·;.\n]*?(?=\s*[·;]|\.(?:\s|$)|\n|$)"), ""),
        (Compile(@"\s*[·;]\s*(?:Ctrl|Maj|Alt|Échap)\s+[^·;.:\n]+?(?=\s*[·;]|\.(?:\s|$)|\n|$)"), ""),
        (Compile(@"\s*[·;]\s*\.\s+[^·;.\n]*?(?=\s*[·;]|\.(?:\s|$)|\n|$)"), ""),
        (Compile(@"\s*[·;]\s*(?=\.(?:\s|$))"), ""),
        (Compile(@"(?:\s*[·;]\s*|(?<=^|[.!?]\s))\b(?:B|G|H|K)\b(?:\s*:)?\s+[^·;.\n]*?(?=\s*[·;]|\.(?:\s|$)|\n|$)"), ""),
        (Compile(@"\s*[·,;]\s*F(?:1[0-2]|[1-9])\b[^·;.\n]*?(?=\s*[·;]|\.(?:\s|$)|\n|$)|(?<=[.\-]\s)F(?:1[0-2]|[1-9])\b[^·;.\n]*?(?=\s*[·;]|\.(?:\s|$)|\n|$)\.?"), ""),
        (Compile(@"\.\s*;\s*"), ". "),
        (Compile(@"\s*[·;]\s*(?=\.(?:\s|$))"), ""),
        (Compile(@"\bClic G\b"), "Appui"), (Compile(@"\bClic D\b"), "Appui long"), (Compile(@"\bClic M\b"), "Glissement à deux doigts"),
    };

    private static readonly (Regex Pattern, string Replacement)[] FrenchReplacements =
    {
        (Compile(@"Quitter vers le bureau"), "Quitter le jeu"), (Compile(@"quitter vers le bureau"), "quitter le jeu"),

        // Parenthetical PC analogies
        (CompileI(@"\s*\((?:comme\s+(?:un\s+)?)?clic\s+(?:droit|gauche)\)"), ""),

        // Keyboard combos
        (CompileI(@"\bCtrl\+Alt\+[A-Z0-9]\b"), ""), (CompileI(@"\b(?:Ctrl|Maj|Alt)\+(?:[A-Z0-9]+(?:\.\.[0-9]+)?)\b"), ""),
        (Compile(@"\s*\(\s*\)"), ""),

        // Mouse buttons and wheel, with the article that goes with the new word:
        // le clic -> l'appui, du clic -> de l'appui, ce clic -> cet appui, la molette -> le pincement.
        (Compile(@"\bDouble-clic\b"), "Double appui"), (Compile(@"\bdouble-clic\b"), "double appui"),
        (Compile(@"\bDouble-clique\b"), "Touche deux fois"), (Compile(@"\bdouble-clique\b"), "touche deux fois"),
        (Compile(@"\bClic droit maintenu\b"), "Glisser"), (Compile(@"\bclic droit maintenu\b"), "glisser"),
        (Compile(@"\bClic droit\b"), "Appui long"), (Compile(@"\bclic droit\b"), "appui long"),
        (Compile(@"\bClic gauche\b"), "Appui"), (Compile(@"\bclic gauche\b"), "appui"),
        (Compile(@"\bClics\b"), "Appuis"), (Compile(@"\bclics\b"), "appuis"),
        (Compile(@"\bClic\b"), "Appui"), (Compile(@"\bclic\b"), "appui"),
        (Compile(@"\bLe appui\b"), "L'appui"), (Compile(@"\ble appui\b"), "l'appui"),
        (Compile(@"\bdu appui\b"), "de l'appui"), (Compile(@"\bau appui\b"), "à l'appui"), (Compile(@"\bce appui\b"), "cet appui"),
        (Compile(@"\b(?:le )?(?:clic|bouton) central de la souris\b"), "le glissement à deux doigts"),
        (Compile(@"\ble bouton central\b"), "le glissement à deux doigts"), (Compile(@"\b(?:clic|bouton) central\b"), "glissement à deux doigts"),
        (Compile(@"\bbouton souris (\d)\b"), "bouton latéral $1"),
        (Compile(@"\bde la molette de la souris\b"), "du pincement"), (Compile(@"\bde la molette\b"), "du pincement"),
        (Compile(@"\bLa molette( de la souris)?\b"), "Le pincement"), (Compile(@"\bla molette( de la souris)?\b"), "le pincement"),
        (Compile(@"\bmolette de la souris\b"), "pincement"), (Compile(@"\bMolette\b"), "Pincement"), (Compile(@"\bmolette\b"), "pincement"),
        (Compile(@"\bà la souris\b"), "au doigt"), (Compile(@"\bde la souris\b"), "du doigt"), (Compile(@"\bla souris\b"), "le doigt"), (Compile(@"\bsouris\b"), "doigt"),

        // Click as a verb. "Cliquer sur X" is "Toucher X": toucher takes its object without "sur".
        (Compile(@"\bClique((?: ensuite| encore| de nouveau)?) sur\b"), "Touche$1"), (Compile(@"\bclique((?: ensuite| encore| de nouveau)?) sur\b"), "touche$1"),
        (Compile(@"\bCliquer sur\b"), "Toucher"), (Compile(@"\bcliquer sur\b"), "toucher"),
        (Compile(@"\bClique\b"), "Touche"), (Compile(@"\bclique\b"), "touche"),
        (Compile(@"\bCliquer\b"), "Toucher"), (Compile(@"\bcliquer\b"), "toucher"),
        (Compile(@"\bcliquant\b"), "touchant"), (Compile(@"\bcliqué\b"), "touché"),

        // Hover. Only the imperative: "La reconnaissance survole le territoire ennemi" is a flight.
        (Compile(@"\bSurvole\b"), "Touche"), (Compile(@"(?<=[·;:.!?] )survole\b"), "touche"), (Compile(@"(?<=\b(?:ou|et) )survole\b"), "touche"),
        (Compile(@"\bSurvoler\b"), "Toucher"), (Compile(@"\bsurvoler\b"), "toucher"),
        (Compile(@"\bau survol\b"), "au toucher"),

        // Keys left in running text
        (Compile(@"\bÉchap\b"), "Retour"),

        // Separators; spaces before . and , only - never before : ; ! ?
        (Compile(@"(?:\s*[·•]\s*){2,}"), " · "), (Compile(@"^\s*[·•]\s*|\s*[·•]\s*$"), ""),
        (Compile(@"\s*[·•]\s*(?=\.(?:\s|$))"), ""),
        (Compile(@"\s+-\s*\.?\s*$"), ""),
        (Compile(@"(?<=\s)-\s+(?=-\s)"), ""),
        (Compile(@"[ \t]+([.,])(?!\p{L})"), "$1"),
        (Compile(@"\.(?:\s*\.)+(?!\p{L})"), "."),
        (Compile(@"^[\s,;.]+$"), ""),
        (Compile(@"^[\s.;:/]+(?=\p{L})"), ""),
    };

    private static readonly Regex MultiSpaceRx = new(@"[ \t]{2,}", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Adapt a player-visible string for touchscreens; desktop (<c>false</c>) returns unchanged.
    /// <paramref name="language"/> is the language the text is in (a `localization/` folder id);
    /// null means the language being read (<see cref="DealOrForce.Simulation.Loc.Language"/>).
    /// French text takes its own rules; every other language the English and Russian ones.
    /// </summary>
    public static string Adapt(string text, bool isTouchPrimary, string localizationKey = null, Func<string, string> overrideLookup = null,
        string language = null)
    {
        if (!isTouchPrimary || string.IsNullOrEmpty(text)) return text;
        if (!string.IsNullOrWhiteSpace(localizationKey) && overrideLookup is not null)
        {
            var overrideKey = localizationKey.StartsWith(OverrideKeyPrefix, StringComparison.Ordinal) ? localizationKey : OverrideKeyPrefix + localizationKey;
            var explicitOverride = overrideLookup(overrideKey);
            if (!string.IsNullOrWhiteSpace(explicitOverride)) return explicitOverride;
        }
        var french = IsFrench(language ?? DealOrForce.Simulation.Loc.Language);
        var result = text;
        // The loaded French table holds U+00A0/U+202F before : ; ! ? (FrenchTypography.ApplyToTable);
        // the whole-phrase rules below are written with ordinary spaces. Match on ordinary spaces and
        // set the no-break ones again at the end.
        if (french) result = result.Replace(' ', ' ').Replace(' ', ' ');
        if (french)
            for (var i = 0; i < FrenchPreReplacements.Length; i++)
                result = FrenchPreReplacements[i].Pattern.Replace(result, FrenchPreReplacements[i].Replacement);
        // Only a string with '[' can carry a keyboard badge. This rare expression
        // stays interpreted so the first [F5] doesn't JIT a matcher on a phone.
        if (result.Contains('[')) result = BracketedHotkeyRx.Replace(result, string.Empty);
        result = DotHotkeySuffixRx.Replace(result, string.Empty);
        result = ParenHotkeyRx.Replace(result, string.Empty);
        var rules = french ? FrenchReplacements : PhraseReplacements;
        for (var i = 0; i < rules.Length; i++)
            result = rules[i].Pattern.Replace(result, rules[i].Replacement);
        result = MultiSpaceRx.Replace(result, " ").Trim();
        return french ? DealOrForce.Simulation.FrenchTypography.Apply(result) : result;
    }

    /// <summary>Whether a language writes French: its culture's language is fr (fr-FR, fr-BE, fr-CA...).</summary>
    private static bool IsFrench(string language)
    {
        if (string.IsNullOrWhiteSpace(language)) return false;
        if (string.Equals(language, "french", StringComparison.OrdinalIgnoreCase)) return true;
        return string.Equals(DealOrForce.Simulation.Loc.CultureOf(language).TwoLetterISOLanguageName, "fr", StringComparison.Ordinal);
    }

    public static string AdaptForCurrent(string text, string localizationKey = null, Func<string, string> overrideLookup = null) =>
        Adapt(text, PlatformProfile.Current.IsTouchPrimary, localizationKey, overrideLookup);

    private static Regex Compile(string pattern) => new(pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static Regex CompileI(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
}
