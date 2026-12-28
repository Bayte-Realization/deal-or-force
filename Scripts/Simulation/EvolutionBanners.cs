using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class FlagCatalog
{
    // The stem is selected by the opening resolver before considering any
    // political artwork. A restored or local identity need not match n.Tag.
    internal static string EvolvedPeriodFlag(Campaign c, Nation n, string stem, string period, bool national = true)
    {
        var dated = stem + "_" + period;
        var political = DatedPolitics(n, dated);
        if (national && political.Length > 0) political = CourtOnReform(n, dated, political);
        var style = StateEvolution.Style(n);
        if (style.Length == 0) return political;

        var standard = OpeningBanners.Pick(dated);
        if (political.Length > 0 && IsFlagOverride(political)) return political;
        if (standard.Length > 0 && IsFlagOverride(standard)) return standard;
        if (!national && IsFlagOverride(stem)) return stem;
        if (!string.IsNullOrEmpty(n.Government) && IsFlagOverride(stem + "_" + n.Government))
            return stem + "_" + n.Government;
        if (!string.IsNullOrEmpty(n.Ideology) && IsFlagOverride(stem + "_" + n.Ideology))
            return stem + "_" + n.Ideology;
        var rule = EvolutionArtwork(n, stem, style, national);
        if (rule.Length > 0) return rule;
        if (political.Length > 0 || !national) return political;

        // A constitutional change alone need not replace a suitable royal flag.
        // A dated national standard is safer than an undated modern flag in the
        // same slot. Try other authored art only for a genuine change of regime.
        if (standard.Length > 0 && SameInstitutions(n)) return standard;
        var superseded = period == "1854" ? OpeningBanners.SupersededArt(stem) : "";
        if (RegimeFlags.ContainsKey(Slug(n.Tag)))
        {
            var variants = new List<string>();
            AddRegimeFlags(c, n, variants);
            foreach (var variant in variants)
                if (variant != superseded && SpriteCatalog.Has(variant)) return variant;
        }

        if (OwnPoliticalArt(stem, n.Government, superseded) is { Length: > 0 } government) return government;
        if (OwnPoliticalArt(stem, n.Ideology, superseded) is { Length: > 0 } ideology) return ideology;
        if (standard.Length > 0 && !standard.Contains("_court_", StringComparison.Ordinal)) return standard;
        return SpriteCatalog.Has(stem) && Fits(c, n, Slug(n.Tag)) ? stem : standard;
    }

    // A charter can limit the existing crown without replacing its standard.
    // Keep an authored period flag ahead of a stock constitutional design.
    // Explicit bindings, mod designs and the player's own choice still win.
    private static string CourtOnReform(Nation n, string dated, string political)
    {
        var original = n.Banner?.Founding == (n.FormedNationId ?? "") ? n.Banner.OriginalGovernment : n.StartGovernment;
        if (original == n.Government || !StateEvolution.SameRegime(original, n.Government) ||
            political != dated + "_" + n.Government ||
            !FlagDesignCatalog.IsShipped(political) || IsFlagOverride(political)) return political;
        var court = OpeningBanners.Pick(dated);
        if (court.Length == 0) return political;
        return IsFlagOverride(court) || SpriteCatalog.ActiveDesign(court) is null && HasAutomaticVariantArt(court)
            ? court : political;
    }

    private static bool SameInstitutions(Nation n)
    {
        return StateEvolution.SameRegime(n.StartGovernment, n.Government) &&
               (n.Ideology == n.StartIdeology || n.Government is "absolute_monarchy" or "constitutional_monarchy");
    }

    private static string OwnPoliticalArt(string stem, string qualifier, string superseded)
    {
        if (string.IsNullOrEmpty(qualifier)) return "";
        var key = stem + "_" + Slug(qualifier);
        return key != superseded && HasAutomaticVariantArt(key) ? key : "";
    }

    private static string DatedPolitics(Nation n, string dated)
    {
        if (!string.IsNullOrEmpty(n.Government) &&
            OpeningBanners.Pick(dated + "_" + n.Government) is { Length: > 0 } government) return government;
        return !string.IsNullOrEmpty(n.Ideology) ? OpeningBanners.Pick(dated + "_" + n.Ideology) : "";
    }

    private static string EvolutionArtwork(Nation n, string stem, string style, bool national)
    {
        var styled = stem + "_style_" + Slug(style);
        if (IsFlagOverride(styled)) return styled;
        var flag = StateEvolution.Flag(n);
        if (!string.IsNullOrEmpty(flag) && (national || flag == stem ||
            flag.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase)) && SpriteCatalog.Has(flag)) return flag;
        return OpeningBanners.Pick(styled);
    }

    // Keep the modern resolver's existing order for exact political variants,
    // the national flag, aliases and regional fallbacks. Only a deliberate change
    // of identity should get ahead of that list. Previews take this same path.
    private static void AdvanceFlags(Campaign c, Nation n, List<string> names)
    {
        var continuing = c?.IdentityFolder is "1619" or "1854";
        var style = StateEvolution.Style(n);
        if (!continuing && style.Length == 0) return;
        var national = OpeningBanners.OwnsTag(c, n);
        if (style.Length == 0 && !national) return;
        if (CustomFlagForCurrentIdentity(c, n).Length > 0) return;
        var stem = national ? "flag_" + Slug(n.Tag) : OpeningBanners.OtherIdentity(c, n);
        if (stem.Length == 0) return;
        if (national)
        {
            var expired = OpeningBanners.SupersededArt(stem);
            if (expired.Length > 0) names.RemoveAll(id => id.Equals(expired, StringComparison.OrdinalIgnoreCase));
        }
        if (style.Length == 0) return;

        var home = false;
        var prefix = stem + "_";
        var modTag = national ? stem : "flag_" + Slug(n.Tag);
        for (var i = 0; i < names.Count; i++)
        {
            var key = names[i];
            var matches = key == stem || key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            if (!matches && key != modTag) continue;
            if (IsFlagOverride(key))
            {
                if (i > 0) { names.RemoveAt(i); names.Insert(0, key); }
                return;
            }
            if (matches && !home) home = SpriteCatalog.Has(key);
        }
        var artwork = EvolutionArtwork(n, stem, style, national);
        if (artwork.Length == 0) artwork = OpeningBanners.Pick(stem + "_modern_style_" + Slug(style));
        if (artwork.Length > 0) { names.Insert(0, artwork); return; }

        // A state that survived into a later century may have no modern asset
        // under its own name. Prefer its last known period identity over a common
        // ideology emblem. Never apply this to another bookmark's reused tag.
        if (home || !continuing || !national) return;
        var dated = stem + "_1854";
        var inherited = DatedPolitics(n, dated);
        if (inherited.Length == 0) inherited = OpeningBanners.Pick(dated);
        if (inherited.Length == 0 && c.IdentityFolder == "1619" && SameInstitutions(n))
            inherited = OpeningBanners.Pick(stem + "_1619");
        if (inherited.Contains("_court_", StringComparison.Ordinal) && !SameInstitutions(n)) return;
        if (inherited.Length > 0) names.Insert(0, inherited);
    }
}
