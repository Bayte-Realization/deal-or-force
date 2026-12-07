using System;
using System.Globalization;
using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

/// <summary>
/// What changes besides the words when the player picks a language, applied in one place for
/// the main menu and the campaign alike.
///
/// - The interface thread's culture (<see cref="Loc.InterfaceCulture"/>): the language's numbers
///   and dates over invariant casing and comparison, so a Turkish player reads "1.234,5" while
///   "ita" and "ITA" stay the same tag.
/// - The engine's locale: Godot shapes text, breaks lines and picks a system font for a missing
///   letter by the locale of the text, and every label that names no language of its own takes
///   the project's. Chinese set under an English locale draws its characters in whichever face
///   the system offers first - Japanese forms of shared characters, as often as not.
/// - The layout direction, from the descriptor rather than the locale, so a right-to-left
///   language mod mirrors the interface and a player whose Windows is Arabic does not get a
///   mirrored English one.
/// - The typefaces: the language's own families go first among every interface face's
///   fallbacks (<see cref="PresentationFonts"/>).
/// </summary>
internal static class InterfaceLanguage
{
    private static bool _following;

    /// <summary>Apply the current language now and again every time it changes.</summary>
    public static void Follow()
    {
        if (!_following)
        {
            _following = true;
            Loc.LanguageChanged += Apply;
        }
        Apply();
    }

    public static void Apply()
    {
        var culture = Loc.InterfaceCulture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        var info = Loc.Describe(Loc.Language);
        try
        {
            if (info.TextLocale.Length > 0) TranslationServer.SetLocale(info.TextLocale);
            if (Engine.GetMainLoop() is SceneTree { Root: { } root })
                root.SetLayoutDirection(info.RightToLeft ? Window.LayoutDirection.Rtl : Window.LayoutDirection.Ltr);
            PresentationFonts.ApplyLanguageFallbacks();
        }
        catch (Exception exception)
        {
            GD.PushWarning($"[language] {info.Id}: {exception.Message}");
        }
    }
}
