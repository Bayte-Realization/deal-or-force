using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class FlagCatalog
{
    // The opening resolver can select a restored or local identity with another tag.
    internal static string EvolvedPeriodFlag(Campaign c, Nation n, string stem, string period, bool national = true) =>
        new EvolvingBanner(c, n, stem, national).ForPeriod(period);

    // Advance the ranked list only after the country leaves its opening collection.
    private static void AdvanceFlags(Campaign c, Nation n, List<string> names)
    {
        var continuing = c?.IdentityFolder is "1619" or "1854";
        var style = StateEvolution.Style(n);
        if (!continuing && style.Length == 0) return;
        var national = OpeningBanners.OwnsTag(c, n);
        if (!national && style.Length == 0) return;
        if (CustomFlagForCurrentIdentity(c, n).Length > 0) return;
        var stem = national ? "flag_" + Slug(n.Tag) : OpeningBanners.OtherIdentity(c, n);
        if (stem.Length > 0)
            new EvolvingBanner(c, n, stem, national).Advance(names, style, continuing);
    }

    private readonly struct EvolvingBanner
    {
        private readonly Campaign _campaign;
        private readonly Nation _nation;
        private readonly string _stem;
        private readonly bool _national;

        public EvolvingBanner(Campaign campaign, Nation nation, string stem, bool national)
        {
            _campaign = campaign;
            _nation = nation;
            _stem = stem;
            _national = national;
        }

        public string ForPeriod(string period)
        {
            var dated = _stem + "_" + period;
            var political = DatedPolitics(dated);
            if (_national && political.Length > 0) political = CourtOnReform(dated, political);
            var style = StateEvolution.Style(_nation);
            if (style.Length == 0) return political;

            var standard = OpeningBanners.Pick(dated);
            var replacement = PeriodOverride(political, standard);
            if (replacement.Length > 0) return replacement;
            var artwork = EvolutionArtwork(style);
            if (artwork.Length > 0) return artwork;
            if (political.Length > 0 || !_national) return political;
            return NationalStandard(period, standard);
        }

        private string DatedPolitics(string dated)
        {
            if (!string.IsNullOrEmpty(_nation.Government) &&
                OpeningBanners.Pick(dated + "_" + _nation.Government) is { Length: > 0 } government) return government;
            return !string.IsNullOrEmpty(_nation.Ideology) ? OpeningBanners.Pick(dated + "_" + _nation.Ideology) : "";
        }

        // A charter may limit the same crown. Keep its authored standard in place
        // of a stock design, while preserving explicit bindings and mod designs.
        private string CourtOnReform(string dated, string political)
        {
            if (!SameCrownAfterReform()) return political;
            if (political != dated + "_" + _nation.Government) return political;
            if (!FlagDesignCatalog.IsShipped(political) || IsFlagOverride(political)) return political;
            var court = OpeningBanners.Pick(dated);
            return HasCourtArtwork(court) ? court : political;
        }

        private static bool HasCourtArtwork(string court)
        {
            if (court.Length == 0) return false;
            if (IsFlagOverride(court)) return true;
            return SpriteCatalog.ActiveDesign(court) is null && HasAutomaticVariantArt(court);
        }

        private bool SameCrownAfterReform()
        {
            var original = _nation.Banner?.Founding == (_nation.FormedNationId ?? "")
                ? _nation.Banner.OriginalGovernment : _nation.StartGovernment;
            return original != _nation.Government && StateEvolution.SameRegime(original, _nation.Government);
        }

        private string PeriodOverride(string political, string standard)
        {
            if (HasOverride(political)) return political;
            if (HasOverride(standard)) return standard;
            if (!_national && IsFlagOverride(_stem)) return _stem;
            return UndatedOverride(_nation.Government) ?? UndatedOverride(_nation.Ideology) ?? "";
        }

        private static bool HasOverride(string key) => key.Length > 0 && IsFlagOverride(key);

        private string UndatedOverride(string qualifier)
        {
            if (string.IsNullOrEmpty(qualifier)) return null;
            var key = _stem + "_" + qualifier;
            return IsFlagOverride(key) ? key : null;
        }

        private string EvolutionArtwork(string style, bool modern = false)
        {
            var styleId = Slug(style);
            var styled = _stem + "_style_" + styleId;
            if (IsFlagOverride(styled)) return styled;
            var flag = StateEvolution.Flag(_nation);
            if (BelongsToIdentity(flag) && SpriteCatalog.Has(flag)) return flag;
            var choice = OpeningBanners.Pick(styled);
            if (!modern || choice.Length > 0) return choice;
            return OpeningBanners.Pick(_stem + "_modern_style_" + styleId);
        }

        private bool BelongsToIdentity(string flag) =>
            !string.IsNullOrEmpty(flag) && (_national || flag == _stem ||
                flag.StartsWith(_stem + "_", StringComparison.OrdinalIgnoreCase));

        private bool SameInstitutions() =>
            StateEvolution.SameRegime(_nation.StartGovernment, _nation.Government) &&
            (_nation.Ideology == _nation.StartIdeology || _nation.Government is "absolute_monarchy" or "constitutional_monarchy");

        // A suitable period standard precedes undated art. A change of regime
        // may instead supply an authored government or ideology variant.
        private string NationalStandard(string period, string standard)
        {
            if (standard.Length > 0 && SameInstitutions()) return standard;
            var superseded = period == "1854" ? OpeningBanners.SupersededArt(_stem) : "";
            return RegimeArtwork(superseded)
                ?? OwnPoliticalArt(_nation.Government, superseded)
                ?? OwnPoliticalArt(_nation.Ideology, superseded)
                ?? NationalFallback(standard);
        }

        private string NationalFallback(string standard)
        {
            if (standard.Length > 0 && !standard.Contains("_court_", StringComparison.Ordinal)) return standard;
            return SpriteCatalog.Has(_stem) && Fits(_campaign, _nation, Slug(_nation.Tag)) ? _stem : standard;
        }

        // A missing candidate lets the next source in NationalStandard decide.
        private string RegimeArtwork(string superseded)
        {
            if (!RegimeFlags.ContainsKey(Slug(_nation.Tag))) return null;
            var variants = new List<string>();
            AddRegimeFlags(_campaign, _nation, variants);
            foreach (var variant in variants)
                if (variant != superseded && SpriteCatalog.Has(variant)) return variant;
            return null;
        }

        private string OwnPoliticalArt(string qualifier, string superseded)
        {
            if (string.IsNullOrEmpty(qualifier)) return null;
            var key = _stem + "_" + Slug(qualifier);
            return key != superseded && HasAutomaticVariantArt(key) ? key : null;
        }

        public void Advance(List<string> names, string style, bool continuing)
        {
            if (_national) RemoveSupersededArt(names);
            if (style.Length == 0) return;
            var modTag = _national ? _stem : "flag_" + Slug(_nation.Tag);
            var index = FirstOverride(names, modTag, out var hasLocalArt);
            if (index >= 0)
            {
                MoveToFront(names, index);
                return;
            }
            var artwork = EvolutionArtwork(style, modern: true);
            if (artwork.Length == 0 && !hasLocalArt) artwork = InheritedStandard(continuing);
            if (artwork.Length > 0) names.Insert(0, artwork);
        }

        private void RemoveSupersededArt(List<string> names)
        {
            var expired = OpeningBanners.SupersededArt(_stem);
            if (expired.Length > 0) names.RemoveAll(id => id.Equals(expired, StringComparison.OrdinalIgnoreCase));
        }

        // Move only the first matching mod choice. Every other candidate keeps its rank.
        private static void MoveToFront(List<string> names, int index)
        {
            if (index == 0) return;
            var key = names[index];
            names.RemoveAt(index);
            names.Insert(0, key);
        }

        private int FirstOverride(List<string> names, string modTag, out bool hasLocalArt)
        {
            hasLocalArt = false;
            var prefix = _stem + "_";
            for (var i = 0; i < names.Count; i++)
            {
                var key = names[i];
                var matches = MatchesStem(key, prefix);
                if (!matches && key != modTag) continue;
                if (IsFlagOverride(key)) return i;
                if (matches && !hasLocalArt) hasLocalArt = SpriteCatalog.Has(key);
            }
            return -1;
        }

        // Only a surviving national identity can inherit a flag from an earlier era.
        private string InheritedStandard(bool continuing)
        {
            if (!continuing || !_national) return "";
            var dated = _stem + "_1854";
            var inherited = DatedPolitics(dated);
            if (inherited.Length == 0) inherited = OpeningBanners.Pick(dated);
            if (inherited.Length == 0 && CanReturnToFirstCollection())
                inherited = OpeningBanners.Pick(_stem + "_1619");
            return IsDisplacedCourt(inherited) ? "" : inherited;
        }

        private bool CanReturnToFirstCollection() => _campaign.IdentityFolder == "1619" && SameInstitutions();

        private bool IsDisplacedCourt(string flag) =>
            flag.Contains("_court_", StringComparison.Ordinal) && !SameInstitutions();

        private bool MatchesStem(string key, string prefix) =>
            key == _stem || key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
