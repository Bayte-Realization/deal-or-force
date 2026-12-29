using System;
using System.Collections.Generic;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>Year-specific art without changing a campaign or its saved custom flags.
/// Keys like flag_mig_1619 are normal workshop designs. The optional alias table
/// reuses a full-colour painting or recognises an old roster's borrowed sprite.</summary>
internal static class OpeningBanners
{
    private static readonly Dictionary<string, (string Art, string Legacy)> Bindings = new(StringComparer.OrdinalIgnoreCase);
    public static void Clear() => Bindings.Clear();

    public static void Merge(JsonElement root, List<string> errors)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("opening_banners", out var body)) return;
        if (body.ValueKind != JsonValueKind.Object) { errors?.Add("opening_banners: expected an object."); return; }
        foreach (var binding in body.EnumerateObject())
        {
            var value = binding.Value;
            string Read(string key) => value.ValueKind == JsonValueKind.Object &&
                value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : "";
            string art = Read("art"), legacy = Read("legacy");
            if (value.ValueKind != JsonValueKind.Object || !FlagDesignCatalog.IsValidId(binding.Name) ||
                art.Length > 0 && !FlagDesignCatalog.IsValidId(art) ||
                legacy.Length > 0 && !FlagDesignCatalog.IsValidId(legacy))
                errors?.Add($"Invalid historical flag binding: {binding.Name}");
            else Bindings[binding.Name] = (art, legacy);
        }
    }

    // The calendar supplies art for new institutions, never a global order to
    // replace every standard. The empty collection uses the modern resolver.
    private static string Collection(string era, string fallback) => era switch
    {
        "confessional" or "absolutism" or "revolutions" => "1619",
        "industrial" or "imperialism" => "1854",
        null or "" => fallback,
        _ => ""
    };

    internal static string RegionalPeriod(Campaign campaign) =>
        campaign?.IdentityFolder is "1619" or "1854"
            ? Collection(campaign.HistoricalEra?.Id, campaign.IdentityFolder) : "";

    internal static string PeriodFor(Campaign campaign, Nation nation)
    {
        if (campaign?.IdentityFolder is not ("1619" or "1854") || nation is null) return "";
        var current = RegionalPeriod(campaign);
        var founding = nation.FormedNationId ?? "";
        // A formation preview can be a shallow copy of the founder.
        var banner = nation.Banner?.Founding == founding ? nation.Banner : null;
        var memory = nation.Evolution?.Founding == founding ? nation.Evolution : null;
        if (!FlagCatalog.KeepsNationalIdentity(nation))
            return Collection(banner?.OriginEra, campaign.IdentityFolder);
        var origin = OwnsTag(campaign, nation) ? campaign.IdentityFolder :
            Collection(banner?.OriginEra, Collection(memory?.OpeningEra, current));
        var policy = StateEvolution.Current(nation)?.BannerPeriod;
        if (policy == "current") return current;
        var original = banner?.OriginalGovernment ?? nation.StartGovernment;
        if (policy == "founding" || string.IsNullOrEmpty(original) ||
            StateEvolution.SameRegime(original, nation.Government)) return origin;

        // Previews have a different government but share immutable history.
        // Old saves only know the period of the last political assessment.
        if (banner != null)
            return StateEvolution.SameRegime(banner.Government, nation.Government)
                ? Collection(banner.AdoptionEra, current) : current;
        return memory != null && StateEvolution.SameRegime(memory.Government, nation.Government)
            ? Collection(memory.Era, current) : current;
    }

    // A mod can replace a picture or design without changing its sprite ID.
    // Listen only when a presenter first requests a stamp, after catalogue setup.
    private static class ArtRevision
    {
        internal static int Value;
        static ArtRevision()
        {
            SpriteCatalog.Changed += Changed;
            FlagDesignCatalog.Changed += Changed;
        }
        private static void Changed() => System.Threading.Interlocked.Increment(ref Value);
    }

    internal static int CollectionStamp(Campaign campaign) =>
        HashCode.Combine(RegionalPeriod(campaign), System.Threading.Volatile.Read(ref ArtRevision.Value),
            EvolutionCatalog.Revision);

    // True with an empty sprite requests a drawn regional standard. Never pass
    // that answer to the modern qualifier, movement-insignia or culture lists.
    internal static bool TryResolve(Campaign campaign, Nation nation, out string sprite)
    {
        sprite = "";
        if (campaign?.IdentityFolder is not ("1619" or "1854") || nation is null ||
            string.IsNullOrWhiteSpace(nation.Tag)) return false;
        var branch = IsBranch(nation);
        if ((!branch || IsRestoredRoster(campaign, nation)) && (sprite = Find(campaign, nation)).Length > 0)
            return true;
        var period = PeriodFor(campaign, nation);
        if (period.Length == 0) return false;
        var custom = FlagCatalog.CustomFlagForCurrentIdentity(campaign, nation);
        if (custom.Length > 0)
        {
            if (!custom.StartsWith("flag_", StringComparison.OrdinalIgnoreCase)) custom = "flag_" + custom;
            if (SpriteCatalog.Has(custom)) { sprite = custom; return true; }
        }

        var stem = "flag_" + FlagCatalog.Slug(nation.Tag);
        if (string.IsNullOrEmpty(nation.FormedNationId) && FlagCatalog.IsFlagOverride(stem))
        { sprite = stem; return true; }
        string Artwork(string key)
        {
            var dated = key + "_" + period;
            if (FlagCatalog.EvolvedPeriodFlag(campaign, nation, key, period, national: false) is { Length: > 0 } choice)
                return choice;
            return Pick(dated) is { Length: > 0 } art ? art : FlagCatalog.IsFlagOverride(key) ? key : "";
        }

        // A newly allocated code can coincide with a different state's code.
        // Bind art to the actual land, faction or founder before reading a tag.
        if (!string.IsNullOrEmpty(nation.FormedNationId))
        {
            var identity = OtherIdentity(campaign, nation);
            sprite = Artwork(identity);
            // Try only artwork for the new identity; if none exists, keep the regional standard.
            if (sprite.Length == 0)
            {
                var formable = FlagCatalog.Slug(nation.FormedNationId);
                var founderVariant = "flag_" + FlagCatalog.Slug(nation.Tag) + "_" + formable;
                foreach (var candidate in FlagCatalog.Candidates(campaign, nation))
                {
                    if (candidate != identity && !candidate.StartsWith(identity + "_", StringComparison.OrdinalIgnoreCase) &&
                        candidate != founderVariant && !candidate.StartsWith(founderVariant + "_", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (SpriteCatalog.Has(candidate)) { sprite = candidate; break; }
                }
            }
            return true;
        }
        if (!string.IsNullOrEmpty(nation.FactionId) &&
            (sprite = Artwork("flag_faction_" + FlagCatalog.Slug(nation.FactionId))).Length > 0) return true;
        if (nation.FoundNameKind is "land" or "region" or "culture" or "direction" &&
            !string.IsNullOrEmpty(nation.FoundNameId) &&
            (sprite = Artwork($"flag_{nation.FoundNameKind}_{FlagCatalog.Slug(nation.FoundNameId)}")).Length > 0) return true;
        if (!branch) sprite = Artwork(stem);
        else if (FlagCatalog.IsFlagOverride(stem + "_" + period)) sprite = stem + "_" + period;
        else if (FlagCatalog.FoundingFlagTag(nation) is { Length: > 0 } founder &&
            !founder.Equals(ParentTag(campaign, nation), StringComparison.OrdinalIgnoreCase))
            sprite = Artwork("flag_" + FlagCatalog.Slug(founder));
        return true;
    }

    private static string ParentTag(Campaign campaign, Nation nation)
    {
        var parentId = nation.SecededFromId >= 0 ? nation.SecededFromId :
            nation.ReleasedFromId >= 0 ? nation.ReleasedFromId : nation.RevoltParentId;
        if (parentId >= 0 && campaign?.NationById(parentId) is { } parent)
        {
            // A second secession must not borrow the arms of a foreign nation
            // merely because its parent's temporary three-letter tag was free.
            if (FlagCatalog.UsesAllocatedFlagTag(parent)) return FlagCatalog.FoundingFlagTag(parent) ?? "";
            return parent.Tag;
        }
        if (FlagCatalog.CivilWarParentTag(nation) is { Length: > 0 } rising) return rising;
        if (!string.IsNullOrEmpty(nation.FactionId) && Factions.Of(nation) is { Parent.Length: > 0 } faction)
            return faction.Parent;
        return "";
    }

    // These are fictional cadet banners, not claims about a historical polity.
    // Use stable founding data, never translated names, game RNG or a moving HQ.
    internal readonly record struct RegionalStandard(string Period, string Family, string Key)
    {
        internal FlagDesign Draw()
        {
            uint seed = 2166136261;
            foreach (var ch in Key) seed = unchecked((seed ^ ch) * 16777619u);
            if (RegionalHeraldry.Draw(Family, Period, seed) is { } designForHouse) return designForHouse;

            // Preserve the original bits for the other three combinations in existing campaigns.
            var arms = ChooseArms(seed);
            var vertical = (seed & 16) != 0;
            var round = (seed & 128) == 0;
            var design = new FlagDesign { Ratio = Period == "1619" ? 1.32f : 1.5f };
            if (!vertical && round) RegionalHeraldry.DrawDividedField(design, arms, BranchMark, seed);
            else DrawFramed(design, arms, vertical, round);
            return design;
        }

        private string BranchMark => Family == "rus" ? "cross" : Period == "1619" ? "eight_point_star" : "star";

        private void DrawFramed(FlagDesign design, RegionalHeraldry.BranchArms arms, bool vertical, bool round)
        {
            var (field, metal, device, _) = arms;
            design.Pattern = vertical ? "vertical" : "horizontal";
            design.Colours = new() { field, metal, field, metal, field };
            design.Weights = new() { 1, 1, 21, 1, 1 };
            RegionalHeraldry.Put(design, round ? "disc" : "diamond", metal, .79f);
            RegionalHeraldry.Put(design, device, field, .47f);
            if (Family == "rus")
            {
                RegionalHeraldry.Put(design, "cross", metal, .21f, .12f);
                RegionalHeraldry.Put(design, "cross", metal, .21f, .88f);
            }
        }

        private const string Ruby = "#a3202b", Wine = "#751630";
        private static readonly string[] Fields = { Ruby, "#135441", "#193b73", Wine, "#24212a" };

        private RegionalHeraldry.BranchArms ChooseArms(uint key)
        {
            var field = Fields[key % (uint)Fields.Length];
            if (Family == "rus") field = (key & 1) == 0 ? Wine : Ruby;
            var metal = (key & 8) == 0 ? "#fff2ce" : "#f4c252";
            return new(field, metal, BranchDevice(key), field is Ruby or Wine);
        }

        private string BranchDevice(uint key)
        {
            var source = FlagDesignCatalog.Find($"flag_{Family}_{Period}");
            if (source?.Emblems.Find(e => e.Sprite.StartsWith("stamp_", StringComparison.Ordinal)) is { } crest)
                return crest.Sprite;
            return ((key >> 5) % 4) switch
            {
                0 => "stamp_gate", 1 => "stamp_horse", 2 => "stamp_lion", _ => "stamp_peaks"
            };
        }
    }

    internal static RegionalStandard Standard(Campaign campaign, Nation nation, string period)
    {
        var family = ParentTag(campaign, nation);
        if (nation.FormedNationId == "british_isles") family = "british_isles";
        else if (family.Length == 0 && !FlagCatalog.UsesAllocatedFlagTag(nation))
            family = nation.Tag;
        family = FlagCatalog.Slug(family);
        var origin = string.IsNullOrEmpty(nation.FoundNameId) ? nation.FoundNameBase : nation.FoundNameId;
        var key = $"period|{period}|{family}|{nation.FoundNameKind}|{origin}|{nation.FactionId}|{nation.Movement?.Id}|{nation.FormedNationId}|{nation.Tag}";
        return new RegionalStandard(period, family, key);
    }

    private static bool IsBranch(Nation nation) =>
        !string.IsNullOrEmpty(nation.FoundNameKind) || nation.SecededFromId >= 0 ||
        nation.ReleasedFromId >= 0 || nation.RevoltParentId >= 0 ||
        nation.Name?.StartsWith("rising:", StringComparison.Ordinal) == true;

    internal static bool OwnsTag(Campaign campaign, Nation nation) =>
        string.IsNullOrEmpty(nation.FormedNationId) && (!IsBranch(nation) || IsRestoredRoster(campaign, nation));

    // The title of the founder is not the title of a newly formed state.
    // A free three-letter tag also does not identify a secession's homeland.
    internal static string OtherIdentity(Campaign campaign, Nation nation)
    {
        if (!string.IsNullOrEmpty(nation.FormedNationId))
            return FormableRestorations.RestoredTag(nation.FormedNationId) is { } restored
                ? "flag_" + FlagCatalog.Slug(restored) : "flag_formable_" + FlagCatalog.Slug(nation.FormedNationId);
        if (!string.IsNullOrEmpty(nation.FactionId)) return "flag_faction_" + FlagCatalog.Slug(nation.FactionId);
        if (nation.FoundNameKind is "land" or "region" or "culture" or "direction" &&
            !string.IsNullOrEmpty(nation.FoundNameId))
            return $"flag_{nation.FoundNameKind}_{FlagCatalog.Slug(nation.FoundNameId)}";
        if (FlagCatalog.FoundingFlagTag(nation) is { Length: > 0 } founder &&
            !founder.Equals(ParentTag(campaign, nation), StringComparison.OrdinalIgnoreCase))
            return "flag_" + FlagCatalog.Slug(founder);
        return "";
    }

    // CountryRelease reuses the vanished nation, then NationNaming.ApplyTo fills in
    // a new name even for that original row. Match its bookmark territory and live
    // identity, also for political previews. A generated namesake has no such claim.
    private static bool IsRestoredRoster(Campaign campaign, Nation nation) =>
        campaign is not null && nation.ReleasedFromId >= 0 &&
        campaign.ScenarioTerritories.TryGetValue(nation.Tag, out var home) && home is { Length: > 0 } &&
        campaign.NationByTag(nation.Tag) is { } original && original.Id == nation.Id &&
        original.MapIndex == nation.MapIndex;

    public static string Find(Campaign campaign, Nation nation)
    {
        if (campaign?.IdentityFolder is not ("1619" or "1854") || nation is null ||
            string.IsNullOrEmpty(nation.Tag) || !OwnsTag(campaign, nation)) return "";
        var period = PeriodFor(campaign, nation);
        if (period.Length == 0) return "";
        var stem = "flag_" + nation.Tag.ToLowerInvariant();
        var dated = stem + "_" + period;
        if (FlagCatalog.CustomFlagForCurrentIdentity(campaign, nation).Length != 0) return "";
        // A workshop override belongs to the player. Stock historical artwork
        // is chosen only within the right identity and date, never by tag alone.
        if (FlagCatalog.IsFlagOverride(stem)) return stem;
        if (FlagCatalog.KeepsNationalIdentity(nation) && FlagCatalog.EvolvedPeriodFlag(campaign, nation, stem, period) is { Length: > 0 } choice)
            return choice;
        return Pick(dated);
    }

    internal static string Legacy(string stem, string period) =>
        Bindings.GetValueOrDefault(stem + "_" + period).Legacy ?? "";

    // A former political sprite can also have been the collection's national artwork.
    // Its ideology suffix must not quietly bring that superseded identity back.
    internal static string SupersededArt(string stem)
    {
        var old = Bindings.GetValueOrDefault(stem + "_1619").Art;
        if (string.IsNullOrEmpty(old) || !old.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase) ||
            FlagCatalog.IsFlagOverride(old)) return "";
        var next = Pick(stem + "_1854");
        return next.Length > 0 && !old.Equals(next, StringComparison.OrdinalIgnoreCase) ? old : "";
    }

    internal static string Pick(string key)
    {
        if (Bindings.TryGetValue(key, out var binding) && !string.IsNullOrEmpty(binding.Art))
        {
            // Reviewed bindings point at a specific period or a recognised
            // traditional motif. Keep the drawn version as a recoverable fallback.
            if (FlagCatalog.IsFlagOverride(key)) return key;
            if (SpriteCatalog.Has(binding.Art)) return binding.Art;
        }
        return SpriteCatalog.Has(key) ? key : "";
    }
}
