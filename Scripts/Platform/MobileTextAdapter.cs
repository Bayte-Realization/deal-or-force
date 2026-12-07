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
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DotHotkeySuffixRx = new(
        @"\s*[·•]\s*(?:Space|Esc|Escape|WASD|F(?:1[0-2]|[1-9])|Пробел|Espace|Échap)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ParenHotkeyRx = new(
        @"\s*\((?:(?:Ctrl|Shift|Maj|Alt)\+)*(?:Space|Esc|Escape|Del|Delete|F(?:1[0-2]|[1-9])|Пробел|Espace|Échap|Entrée|Suppr|[A-Z])\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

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
    };

    private static readonly (Regex Pattern, string Replacement)[] FrenchReplacements =
    {
        (Compile(@"Quitter vers le bureau"), "Quitter le jeu"), (Compile(@"quitter vers le bureau"), "quitter le jeu"),

        // Parenthetical PC analogies
        (CompileI(@"\s*\((?:comme\s+(?:un\s+)?)?clic\s+(?:droit|gauche)\)"), ""),

        // Modifier + mouse/button & keyboard combos
        (CompileI(@"\b(?:Ctrl|Maj|Alt)\s*\+\s*(?:clic\s+droit|clic\s+gauche|clic|glisser)\b"), "appui"),
        (CompileI(@"\b(?:Ctrl|Maj|Alt)-clic\b"), "appui"),
        (CompileI(@"\bCtrl\+Alt\+[A-Z0-9]\b"), ""), (CompileI(@"\b(?:Ctrl|Maj|Alt)\+(?:[A-Z0-9]+(?:\.\.[0-9]+)?)\b"), ""),

        // Mouse buttons and wheel
        (Compile(@"\bDouble-clic\b"), "Double appui"), (Compile(@"\bdouble-clic\b"), "double appui"),
        (Compile(@"\bDouble-clique\b"), "Touche deux fois"), (Compile(@"\bdouble-clique\b"), "touche deux fois"),
        (Compile(@"\bClic droit maintenu\b"), "Glisser"), (Compile(@"\bclic droit maintenu\b"), "glisser"),
        (Compile(@"\bClic droit\b"), "Appui long"), (Compile(@"\bclic droit\b"), "appui long"),
        (Compile(@"\bClic gauche\b"), "Appui"), (Compile(@"\bclic gauche\b"), "appui"),
        (Compile(@"\bClique\b"), "Touche"), (Compile(@"\bclique\b"), "touche"),
        (Compile(@"\bCliquer\b"), "Toucher"), (Compile(@"\bcliquer\b"), "toucher"),
        (Compile(@"\bcliquant\b"), "touchant"), (Compile(@"\bcliqué\b"), "touché"),
        (Compile(@"\bClics\b"), "Appuis"), (Compile(@"\bclics\b"), "appuis"),
        (Compile(@"\bClic\b"), "Appui"), (Compile(@"\bclic\b"), "appui"),
        (Compile(@"\bmolette de la souris\b"), "pincement"), (Compile(@"\bMolette\b"), "Pincement"), (Compile(@"\bmolette\b"), "pincement"),
        (Compile(@"\bbouton central de la souris\b"), "deux doigts"),
        (Compile(@"\bà la souris\b"), "au doigt"), (Compile(@"\bla souris\b"), "le doigt"), (Compile(@"\bsouris\b"), "doigt"),
        (Compile(@"\bSurvole\b"), "Touche"), (Compile(@"\bsurvole\b"), "touche"),
        (Compile(@"\bSurvoler\b"), "Toucher"), (Compile(@"\bsurvoler\b"), "toucher"),
        (Compile(@"\bau survol\b"), "au toucher"),

        // Keys left in running text
        (Compile(@"\bÉchap\b"), "Retour"),

        // Separators; spaces before . and , only - never before : ; ! ?
        (Compile(@"(?:\s*[·•]\s*){2,}"), " · "), (Compile(@"^\s*[·•]\s*|\s*[·•]\s*$"), ""),
        (Compile(@"[ \t]+([.,])"), "$1"),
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
        if (french)
            for (var i = 0; i < FrenchPreReplacements.Length; i++)
                result = FrenchPreReplacements[i].Pattern.Replace(result, FrenchPreReplacements[i].Replacement);
        result = BracketedHotkeyRx.Replace(result, string.Empty);
        result = DotHotkeySuffixRx.Replace(result, string.Empty);
        result = ParenHotkeyRx.Replace(result, string.Empty);
        var rules = french ? FrenchReplacements : PhraseReplacements;
        for (var i = 0; i < rules.Length; i++)
            result = rules[i].Pattern.Replace(result, rules[i].Replacement);
        return MultiSpaceRx.Replace(result, " ").Trim();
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
