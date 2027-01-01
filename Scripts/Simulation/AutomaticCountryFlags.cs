using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class FlagCatalog
{
    /// <summary>Exile is a location/status, not a replacement for the country's identity.</summary>
    internal static bool KeepsNationalIdentity(Nation nation) =>
        nation is not null && (nation.Movement is null || nation.Movement.Exile);

    /// <summary>Use the same bespoke regional banner in diplomacy and headquarters,
    /// including after a defeated regional country becomes an exiled movement.</summary>
    public static bool NeedsRegionalBanner(Campaign campaign, Nation nation, string sprite)
    {
        if (nation is not null && OpeningBanners.PeriodFor(campaign, nation).Length > 0)
            return string.IsNullOrEmpty(sprite);
        if (!MayDrawRegional(nation)) return false;
        if (string.IsNullOrEmpty(sprite)) return true;
        if (UsesSettledRegionalBanner(campaign, nation) || !IsGenericBanner(sprite)) return false;
        if (nation.FoundNameKind is "land" or "region" or "direction") return true;
        var parentId = nation.SecededFromId >= 0 ? nation.SecededFromId : nation.ReleasedFromId;
        if (parentId < 0 || campaign?.NationById(parentId) is not { } parent) return false;
        var primary = DemographyCatalog.PrimaryCulture(nation.Tag);
        return !string.IsNullOrEmpty(primary) && DemographyCatalog.IsPrimary(parent.Tag, primary);
    }

    private static bool MayDrawRegional(Nation nation) =>
        KeepsNationalIdentity(nation) && string.IsNullOrWhiteSpace(nation.CustomFlag) &&
        string.IsNullOrWhiteSpace(nation.FormedNationId) &&
        nation is not { MapIndex: < SecessionEvents.FirstDynamicMapIndex, SecededFromId: < 0, ReleasedFromId: < 0 };

    private static bool IsGenericBanner(string sprite) =>
        sprite.StartsWith("flag_culture_", StringComparison.OrdinalIgnoreCase) ||
        sprite.StartsWith("flag_ideology_", StringComparison.OrdinalIgnoreCase) ||
        sprite.StartsWith("flag_government_", StringComparison.OrdinalIgnoreCase) ||
        sprite.StartsWith("flag_revolt_", StringComparison.OrdinalIgnoreCase);

    [ThreadStatic] private static HashSet<int> _visualWarNations;

    /// <summary>Cheap presentation invalidation, never a network fingerprint. A static
    /// army can change its banner without changing its unit ID, position or template.</summary>
    public static int VisualStateHash(Campaign campaign)
    {
        var qualifiers = All;
        HashSet<int> atWar = null;
        for (var qi = 0; qi < qualifiers.Count; qi++)
        {
            if (qualifiers[qi].Source != "war") continue;
            atWar = _visualWarNations ??= new HashSet<int>();
            atWar.Clear();
            var active = WarsForFlags(campaign);
            for (var i = 0; i < active.Count; i++)
            {
                var war = active[i];
                atWar.Add(war.AttackerId);
                atWar.Add(war.DefenderId);
                foreach (var ally in war.AttackerAllies) atWar.Add(ally);
                foreach (var ally in war.DefenderAllies) atWar.Add(ally);
            }
            break;
        }
        var hash = new HashCode();
        hash.Add(OpeningBanners.CollectionStamp(campaign));
        var nations = campaign.Nations;
        for (var ni = 0; ni < nations.Count; ni++)
        {
            var nation = nations[ni];
            HashFlagIdentity(campaign, nation, ref hash);
            for (var qi = 0; qi < qualifiers.Count; qi++)
            {
                var qualifier = qualifiers[qi];
                hash.Add(qualifier.Source == "war"
                    ? (atWar.Contains(nation.Id) ? "at_war" : "at_peace")
                    : ValueOf(qualifier.Source, campaign, nation));
            }
        }
        return hash.ToHashCode();
    }

    private static void HashFlagIdentity(Campaign campaign, Nation nation, ref HashCode hash)
    {
        hash.Add(nation.Id); hash.Add(nation.Tag); hash.Add(nation.CustomFlag); hash.Add(nation.Color);
        hash.Add(nation.CustomFlagDesignJson); hash.Add(StateEvolution.Key(nation));
        hash.Add(nation.FoundNameKind); hash.Add(nation.FoundNameId); hash.Add(nation.FoundedInRevolt);
        hash.Add(nation.SecededFromId); hash.Add(nation.ReleasedFromId);
        if (UsesSettledRegionalBanner(campaign, nation)) hash.Add("settled-regional");
        var period = OpeningBanners.PeriodFor(campaign, nation);
        hash.Add(period);
        if (period.Length != 0)
        {
            hash.Add(nation.RevoltParentId); hash.Add(nation.FactionId);
            hash.Add(nation.FoundNameBase); hash.Add(nation.Movement?.Id);
        }
    }
    private static readonly Dictionary<string, bool> AutomaticVariantArt = new(StringComparer.OrdinalIgnoreCase);
    private static HashSet<string> _creditedFlagFiles;
    private static readonly string[] LegacyTemplateSuffixes =
        { "_communism", "_fascism", "_theocracy", "_absolute_monarchy" };

    internal static void ResetAutomaticVariantArtCache()
    {
        AutomaticVariantArt.Clear();
        _creditedFlagFiles = null;
    }

    private static HashSet<string> CreditedFlagFiles()
    {
        if (_creditedFlagFiles is not null) return _creditedFlagFiles;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var creditsPath = GameDataLoader.FindDataFile("gfx", "CREDITS.md");
            if (!string.IsNullOrWhiteSpace(creditsPath) && File.Exists(creditsPath))
            {
                foreach (var line in File.ReadLines(creditsPath))
                {
                    var at = 0;
                    while ((at = line.IndexOf("`flag_", at, StringComparison.OrdinalIgnoreCase)) >= 0)
                    {
                        var end = line.IndexOf('`', at + 1);
                        if (end <= at + 1) break;
                        var name = line[(at + 1)..end];
                        if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                            set.Add(Path.GetFileNameWithoutExtension(name));
                        at = end + 1;
                    }
                }
            }
        }
        catch (IOException) { }
        return _creditedFlagFiles = set;
    }

    private static bool IsRegimeVariantId(string file)
    {
        if (string.IsNullOrEmpty(file) || !file.StartsWith("flag_", StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (var suffix in LegacyTemplateSuffixes)
        {
            if (!file.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            var stem = file[..^suffix.Length];
            // flag_<3-char> or flag_formable_<id>
            return (stem.Length == 8 && stem.IndexOf('_', 5) < 0) ||
                   (stem.Length > "flag_formable_".Length && stem.StartsWith("flag_formable_", StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }

    private static bool IsUncreditedLegacyTemplate(string file)
    {
        if (!IsRegimeVariantId(file)) return false;
        var credited = CreditedFlagFiles();
        return credited.Count > 0 && !credited.Contains(file);
    }

    /// <summary>A national identity does not freeze its artwork forever. Matching authored
    /// variants outrank the base flag; legacy workshop placeholders do not. Previews and
    /// live countries use this same list. No assets are removed from mods or saves.</summary>
    private static List<string> AutomaticCountryVariants(Campaign c, Nation n, List<string> names)
    {
        if (!KeepsNationalIdentity(n)) return names;
        var custom = string.IsNullOrWhiteSpace(n.CustomFlag) ? "" : Slug(n.CustomFlag);
        if (custom.Length > 0 && !custom.StartsWith("flag_", StringComparison.Ordinal)) custom = "flag_" + custom;
        var explicitSprites = new List<string>(); AddRegimeFlags(c, n, explicitSprites);
        if (!string.IsNullOrEmpty(n.FormedNationId))
        {
            var formableStem = "flag_formable_" + Slug(n.FormedNationId) + "_";
            names.RemoveAll(name => name.StartsWith(formableStem, StringComparison.OrdinalIgnoreCase) &&
                name != custom && !explicitSprites.Contains(name) &&
                SpriteCatalog.Has(name) && !HasAutomaticVariantArt(name));
            return names;
        }
        var stem = "flag_" + Slug(n.Tag);
        bool OwnVariant(string name) => name.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase);
        names.RemoveAll(name => OwnVariant(name) && name != custom && !explicitSprites.Contains(name) &&
            SpriteCatalog.Has(name) && !HasAutomaticVariantArt(name));
        return names;
    }

    internal static bool HasAutomaticVariantArt(string sprite)
    {
        if (!SpriteCatalog.Has(sprite)) return false;
        var path = SpriteCatalog.TextureOf(sprite);
        // Consult explicit file decisions before the path cache. A mod can change
        // the decision without changing that path, or replace the sprite outright.
        if (LegacyTemplatePolicy(sprite, path) is bool retired) return !retired;
        if (AutomaticVariantArt.TryGetValue(path, out var allowed)) return allowed;
        if (path.StartsWith(FlagDesignCatalog.TexturePrefix, StringComparison.Ordinal)) return true;
        var file = Path.GetFileNameWithoutExtension(path);
        if (file.StartsWith("flag_ideology_", StringComparison.OrdinalIgnoreCase) || file.StartsWith("flag_government_", StringComparison.OrdinalIgnoreCase))
            return AutomaticVariantArt[path] = false;
        // Keep the conservative national-variant check for the other unsourced
        // series. It cannot classify a civil-war or movement flag by filename.
        const string basePrefix = "res://game/";
        if (!path.StartsWith(basePrefix, StringComparison.Ordinal) || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return true;
        if (IsUncreditedLegacyTemplate(file)) return AutomaticVariantArt[path] = false;
        try
        {
            using var input = File.OpenRead(Path.Combine(GameDataLoader.DataFolder(), path[basePrefix.Length..]));
            Span<byte> header = stackalloc byte[24];
            allowed = input.Read(header) != 24 || header[0] != 137 || header[1] != 80 || header[2] != 78 || header[3] != 71 ||
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..20]) != 192 ||
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..24]) != 120;
        }
        catch (IOException) { allowed = false; }
        return AutomaticVariantArt[path] = allowed;
    }
}
