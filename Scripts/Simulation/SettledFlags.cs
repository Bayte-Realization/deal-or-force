// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public static partial class FlagCatalog
{
    // A provisional tag and its rising recipe can survive the civil war.
    // Keep the political history intact. Only the source of the flag changes.
    internal static bool UsesSettledRegionalBanner(Campaign campaign, Nation nation)
    {
        if (!HasRegionalIdentity(nation) || !MayAdoptBanner(campaign, nation)) return false;
        foreach (var war in WarsForFlags(campaign))
            if (war.CivilConflict && AgainstFounder(war, nation)) return false;
        return true;
    }

    private static bool HasRegionalIdentity(Nation nation) =>
        nation is { MapIndex: >= SecessionEvents.FirstDynamicMapIndex, NameSettledDay: >= 0,
            Movement: null, IsSubject: false, ExplicitCampaignName: false, Government: not "provisional_government",
            FactionId: null or "", FormedNationId: null or "", CustomName: null or "",
            CustomFlag: null or "", CustomFlagDesignJson: null or "", FoundNameId.Length: > 0,
            FoundNameKind: "culture_adj" or "culture" or "region" or "land" or "direction" }
        && nation.Name?.StartsWith("rising:", StringComparison.Ordinal) == true;

    private static bool MayAdoptBanner(Campaign campaign, Nation nation)
    {
        if (campaign is not { IdentityFolder: not ("1619" or "1854"), ScenarioMeta: not { TotalConversion: true } })
            return false;
        if (nation is { SecededFromId: < 0, RevoltParentId: < 0, ReleasedFromId: < 0 }) return false;
        return !OpeningBanners.OwnsTag(campaign, nation) && FoundingFlagTag(nation).Length == 0;
    }

    private static bool AgainstFounder(StrategicWar war, Nation nation)
    {
        if (!war.Involves(nation.Id)) return false;
        bool Opposes(int parent) => parent >= 0 && war.Opposes(nation.Id, parent);
        return Opposes(nation.RevoltParentId) || Opposes(nation.SecededFromId) || Opposes(nation.ReleasedFromId);
    }

    internal static bool HasTemporaryFlagTag(Campaign campaign, Nation nation) =>
        UsesAllocatedFlagTag(nation) || UsesSettledRegionalBanner(campaign, nation);

    private static void KeepSettledFlags(Campaign campaign, Nation nation, List<string> names, int selected)
    {
        if (!UsesSettledRegionalBanner(campaign, nation)) return;
        // Keep explicit regime rules and mod art. Coverage aliases might come from an unrelated country.
        for (int i = names.Count - 1; i >= selected; --i)
            if (!IsFlagOverride(names[i])) names.RemoveAt(i);
        var local = LocalBannerKey(nation);
        if (HasLocalArt(local)) names.Add(local);
    }

    private static string LocalBannerKey(Nation nation)
    {
        var kind = nation.FoundNameKind == "culture_adj" ? "culture" : nation.FoundNameKind;
        return $"flag_{kind}_{Slug(nation.FoundNameId)}";
    }

    private static bool HasLocalArt(string key)
    {
        if (IsFlagOverride(key) || SpriteCatalog.ActiveDesign(key) is not null) return true;
        if (!SpriteCatalog.Has(key) || IsLegacyCulturalTemplate(key)) return false;
        return SpriteCatalog.TextureOf(key).EndsWith("/" + key + ".png", StringComparison.OrdinalIgnoreCase);
    }
}
