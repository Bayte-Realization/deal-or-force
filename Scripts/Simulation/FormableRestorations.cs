using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// Countries that were on the map in January 2024 and are not any more, as states that can be
/// proclaimed again.
///
/// The formable catalogue is written by hand, and nobody writes "Montenegro, again" before
/// Montenegro has gone. So these are made from the campaign itself: every country of the
/// starting world that has lost all its ground is offered back - under its own name, its own
/// colour and its own flag - to whoever its people now are. A state of its people, a rising on
/// its old ground, a government in exile that has come home: the same three that bring a
/// vanished country back in history. What it costs is what any proclamation costs, and the
/// ground must be held first; a restoration grants nothing, it names what has been won.
///
/// Ids are "restore_" and the old tag, in lower case. They are made fresh for each question
/// rather than stored, because whether a country has vanished is a fact about today.
/// </summary>
public static class FormableRestorations
{
    public const string Prefix = "restore_";

    /// <summary>
    /// A country of the starting world that still stands but has broken apart - a rump holding
    /// less than half of its own people - may be put back together by one of its pieces: Texas
    /// or California proclaiming the United States again while a rump in Washington still
    /// flies the flag. Ids are "reunite_" and the old tag.
    /// </summary>
    public const string ReunionPrefix = "reunite_";

    /// <summary>The tag a restoration brings back, or null when the id is not one.</summary>
    public static string RestoredTag(string formableId)
    {
        if (string.IsNullOrEmpty(formableId)) return null;
        if (FormableNations.Find(formableId) is { Restores.Length: > 0 } authored)
            return authored.Restores.ToUpperInvariant();
        if (formableId.StartsWith(ReunionPrefix, StringComparison.OrdinalIgnoreCase) && formableId.Length > ReunionPrefix.Length)
            return formableId[ReunionPrefix.Length..].ToUpperInvariant();
        return formableId.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && formableId.Length > Prefix.Length
            ? formableId[Prefix.Length..].ToUpperInvariant()
            : null;
    }

    [ThreadStatic] private static HashSet<int> _brokenRegionsScratch;

    /// <summary>Every restoration open in this campaign today.</summary>
    public static IReadOnlyList<FormableNation> In(Campaign campaign)
    {
        if (campaign is null) return Array.Empty<FormableNation>();
        var cache = campaign.Caches.FormableRestorations;
        lock (cache.Gate)
        {
            Refresh(campaign, cache);
            if (cache.Building.Count != 0)
            {
                // Script callers can retain or edit the arrays on a definition.
                // Once exposed, none of these records can become tomorrow's drafts.
                cache.Published = cache.Building.ToArray();
                cache.Building.Clear();
            }
            return cache.Published;
        }
    }

    /// <summary>Only the internal daily review may borrow the unpublished
    /// definitions. Always copy the list itself while holding the campaign gate.</summary>
    internal static void AppendForReview(Campaign campaign, List<FormableNation> destination,
        Predicate<FormableNation> accepts = null)
    {
        var cache = campaign.Caches.FormableRestorations;
        lock (cache.Gate)
        {
            Refresh(campaign, cache);
            IReadOnlyList<FormableNation> source = cache.Building.Count != 0 ? cache.Building : cache.Published;
            for (var i = 0; i < source.Count; i++)
            {
                var definition = source[i];
                if (definition.AiFoundation && (accepts is null || accepts(definition)))
                    destination.Add(definition);
            }
        }
    }

    private static bool Current(Campaign campaign, CampaignCaches.FormableRestorationCache cache, int locale) =>
        cache.Day == campaign.ElapsedDays && cache.LocaleRevision == locale &&
        cache.OwnershipRevision == campaign.OwnershipRevision &&
        cache.MovementRevision == campaign.MovementRevision &&
        cache.NationCount == campaign.Nations.Count &&
        cache.FallenCount == campaign.Fallen.Count;

    private static void Refresh(Campaign campaign, CampaignCaches.FormableRestorationCache cache)
    {
        int locale = Loc.Revision;
        if (Current(campaign, cache, locale)) return;
        if (cache.LocaleRevision != locale) cache.Building.Clear();
        cache.Published = Array.Empty<FormableNation>();
        CollectLivingIdentities(campaign, cache);
        int count = 0;
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var gone = nations[i];
            if (string.IsNullOrEmpty(gone.Tag) || cache.LivingTags.Contains(gone.Tag) ||
                Authored(campaign, gone.Tag).Length == 0) continue;
            AddRestoration(campaign, cache.Building, count++, gone, reunion: false);
        }

        if (campaign.ProvinceMap is not null) count = AddReunions(campaign, cache, count);
        if (cache.Building.Count > count) cache.Building.RemoveRange(count, cache.Building.Count - count);
        cache.Day = campaign.ElapsedDays;
        cache.LocaleRevision = locale;
        cache.OwnershipRevision = campaign.OwnershipRevision;
        cache.MovementRevision = campaign.MovementRevision;
        cache.NationCount = campaign.Nations.Count;
        cache.FallenCount = campaign.Fallen.Count;
    }

    private static int AddReunions(Campaign campaign, CampaignCaches.FormableRestorationCache cache, int count)
    {
        PrepareRegionIndex(campaign, cache);
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var broken = nations[i];
            if (broken.Movement is not null || string.IsNullOrEmpty(broken.Tag)) continue;
            if (!campaign.HasOwnedLand(broken) || cache.ReunitedTags.Contains(broken.Tag)) continue;
            var authored = Authored(campaign, broken.Tag);
            if (authored.Length == 0) continue;
            var regions = RegionsOnAuthoredGround(campaign, cache, broken.Tag, authored);
            if (IsRump(cache, regions, broken.MapIndex, campaign.Defines.ReunionRumpShare))
                AddRestoration(campaign, cache.Building, count++, broken, reunion: true);
        }
        return count;
    }

    private static void CollectLivingIdentities(Campaign campaign, CampaignCaches.FormableRestorationCache cache)
    {
        cache.LivingTags.Clear();
        cache.ReunitedTags.Clear();
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var other = nations[i];
            var formedId = other.FormedNationId;
            if (!string.IsNullOrEmpty(formedId) && formedId.StartsWith(ReunionPrefix, StringComparison.OrdinalIgnoreCase))
                cache.ReunitedTags.Add(formedId[ReunionPrefix.Length..]);
            if (!campaign.HasOwnedLand(other) && other.Movement is not { Exile: true, Dissolved: false }) continue;
            if (!string.IsNullOrEmpty(other.Tag)) cache.LivingTags.Add(other.Tag);
            if (RestoredTag(formedId) is { } restored) cache.LivingTags.Add(restored);
        }
    }

    private static bool IsRump(CampaignCaches.FormableRestorationCache cache, int[] regions, int owner, double share)
    {
        cache.SeenStates.Clear();
        long all = 0, own = 0;
        foreach (var regionId in regions)
        {
            if (!cache.StatesByRegion.TryGetValue(regionId, out var matched)) continue;
            for (var si = 0; si < matched.Count; si++)
            {
                var state = matched[si];
                if (!cache.SeenStates.Add(state.MapIndex)) continue;
                long population = Math.Max(0L, state.Population);
                all += population;
                if (state.NationMapIndex == owner) own += population;
            }
        }
        return all > 0 && own < all * share;
    }
    private static void PrepareRegionIndex(Campaign campaign, CampaignCaches.FormableRestorationCache cache)
    {
        var states = campaign.States;
        if (cache.RegionIndexMap == campaign.ProvinceMap &&
            cache.RegionIndexOwnershipRevision == campaign.OwnershipRevision &&
            cache.RegionIndexStateCount == states.Count) return;

        // A transfer also invalidates the state index. Keep the projections if every
        // province is still in the same region, and rebuild them on an actual carve or merge.
        var toState = campaign.ProvinceMap.ProvinceToState.AsSpan();
        if (!toState.SequenceEqual(cache.RegionOfProvince))
        {
            if (cache.RegionOfProvince.Length != toState.Length)
                cache.RegionOfProvince = new ushort[toState.Length];
            toState.CopyTo(cache.RegionOfProvince);
            cache.AuthoredRegions.Clear();
        }
        cache.RegionIndexMap = campaign.ProvinceMap;
        cache.RegionIndexOwnershipRevision = campaign.OwnershipRevision;
        cache.RegionIndexStateCount = states.Count;
        foreach (var list in cache.StatesByRegion.Values)
        {
            list.Clear();
            cache.StateListPool.Push(list);
        }
        cache.StatesByRegion.Clear();
        for (var i = 0; i < states.Count; i++)
        {
            var state = states[i];
            AddRegionIndexEntry(cache, state.MapIndex, state);
            if (state.ParentMapIndex > 0 && state.ParentMapIndex != state.MapIndex)
                AddRegionIndexEntry(cache, state.ParentMapIndex, state);
        }
    }

    private static void AddRegionIndexEntry(CampaignCaches.FormableRestorationCache cache, int index, ScenarioState state)
    {
        if (!cache.StatesByRegion.TryGetValue(index, out var states))
            cache.StatesByRegion[index] = states = cache.StateListPool.Count > 0 ? cache.StateListPool.Pop() : new List<ScenarioState>();
        states.Add(state);
    }

    private static int[] RegionsOnAuthoredGround(Campaign campaign, CampaignCaches.FormableRestorationCache cache, string tag, int[] authored)
    {
        if (cache.AuthoredRegions.TryGetValue(tag, out var entry) && ReferenceEquals(entry.Authored, authored))
            return entry.Regions;

        var toState = campaign.ProvinceMap.ProvinceToState;
        var regions = cache.BrokenRegions;
        regions.Clear();
        for (var i = 0; i < authored.Length; i++)
        {
            var province = authored[i];
            if (province > 0 && province < toState.Length) regions.Add(toState[province]);
        }
        var result = regions.ToArray();
        cache.AuthoredRegions[tag] = (authored, result);
        return result;
    }

    /// <summary>One restoration by id, if that country has vanished.</summary>
    public static FormableNation Find(Campaign campaign, string formableId)
    {
        var tag = RestoredTag(formableId);
        if (tag is null || campaign is null) return null;
        var gone = campaign.NationByTag(tag);
        if (gone is null) return null;
        if (formableId.StartsWith(ReunionPrefix, StringComparison.OrdinalIgnoreCase))
            return BrokenApart(campaign, gone) ? Restoration(campaign, gone, reunion: true) : null;
        return Vanished(campaign, gone) ? Restoration(campaign, gone) : null;
    }

    /// <summary>
    /// Whether a starting-world identity has gone: it has authored ground but no land,
    /// no surviving government in exile and no living successor bearing that identity.
    /// A historical proclamation or a dissolved exile is not an eternal lock.
    /// </summary>
    public static bool Vanished(Campaign campaign, Nation nation)
    {
        if (campaign is null || nation is null || string.IsNullOrEmpty(nation.Tag)) return false;
        // A surviving exile is still this country's government. Once that government has
        // actually dissolved, however, its abandoned rolls must not veto every later return.
        if (nation.Movement is { } movement && (!movement.Exile || !movement.Dissolved)) return false;
        if (campaign.HasOwnedLand(nation)) return false;
        if (Authored(campaign, nation.Tag).Length == 0) return false;
        return !HasLivingIdentity(campaign, nation.Tag);
    }

    /// <summary>Historical proclamations stay in the ledger, not as an eternal veto.
    /// Land or a surviving government in exile keeps the identity alive. Check the restored
    /// tag too, so authored restoration ids cannot create a duplicate of a dynamic one.</summary>
    public static bool HasLivingIdentity(Campaign campaign, string tag)
    {
        if (campaign is null || string.IsNullOrEmpty(tag)) return false;
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var other = nations[i];
            if ((string.Equals(other.Tag, tag, StringComparison.OrdinalIgnoreCase) ||
                 MatchesRestoredTag(other.FormedNationId, tag)) &&
                (campaign.HasOwnedLand(other) || other.Movement is { Exile: true, Dissolved: false }))
                return true;
        }
        return false;
    }

    private static bool MatchesRestoredTag(string formableId, string tag)
    {
        if (string.IsNullOrEmpty(formableId)) return false;
        if (FormableNations.Find(formableId) is { Restores.Length: > 0 } authored)
            return string.Equals(authored.Restores, tag, StringComparison.OrdinalIgnoreCase);
        if (formableId.StartsWith(ReunionPrefix, StringComparison.OrdinalIgnoreCase))
            return formableId.AsSpan(ReunionPrefix.Length).Equals(tag.AsSpan(), StringComparison.OrdinalIgnoreCase);
        if (formableId.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            return formableId.AsSpan(Prefix.Length).Equals(tag.AsSpan(), StringComparison.OrdinalIgnoreCase);
        return false;
    }

    internal static void Invalidate(Campaign campaign)
    {
        if (campaign is null) return;
        var cache = campaign.Caches.FormableRestorations;
        lock (cache.Gate) { cache.Day = int.MinValue; }
    }

    /// <summary>
    /// Whether a country of the starting world still stands but has lost most of itself: of the
    /// people living today on the ground the bookmark gave it, the share still under its own flag
    /// is below ReunionRumpShare, and nobody has reunited it already.
    /// </summary>
    public static bool BrokenApart(Campaign campaign, Nation nation)
    {
        if (campaign?.ProvinceMap is null || nation is null || nation.Movement is not null || string.IsNullOrEmpty(nation.Tag)) return false;
        if (!campaign.HasOwnedLand(nation)) return false;
        var nations = campaign.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var formedId = nations[i].FormedNationId;
            if (!string.IsNullOrEmpty(formedId) &&
                formedId.Length == ReunionPrefix.Length + nation.Tag.Length &&
                formedId.StartsWith(ReunionPrefix, StringComparison.OrdinalIgnoreCase) &&
                formedId.AsSpan(ReunionPrefix.Length).Equals(nation.Tag.AsSpan(), StringComparison.OrdinalIgnoreCase))
                return false;
        }
        var authored = Authored(campaign, nation.Tag);
        if (authored.Length == 0) return false;
        var toState = campaign.ProvinceMap.ProvinceToState;
        var regions = _brokenRegionsScratch ??= new HashSet<int>();
        regions.Clear();
        for (var i = 0; i < authored.Length; i++)
        {
            var province = authored[i];
            if (province > 0 && province < toState.Length) regions.Add(toState[province]);
        }
        long all = 0, own = 0;
        var states = campaign.States;
        for (var i = 0; i < states.Count; i++)
        {
            var state = states[i];
            if (!regions.Contains(state.MapIndex) && !regions.Contains(state.ParentMapIndex)) continue;
            all += Math.Max(0L, state.Population);
            if (state.NationMapIndex == nation.MapIndex) own += Math.Max(0L, state.Population);
        }
        return all > 0 && own < all * (double)campaign.Defines.ReunionRumpShare;
    }

    /// <summary>The ground the bookmark wrote for a tag.</summary>
    public static int[] Authored(Campaign campaign, string tag) => ScenarioWorld.BookmarkProvinces(campaign, tag);

    /// <summary>
    /// Repair the old first-proclamation bug, once on the disk-loading host after its
    /// saved borders have been attached. Sharing a primary culture used to let an intact
    /// large country call itself a tiny annexed country. Do not apply this to network
    /// snapshots, legitimate local/rump successors, or countries with a prior union whose
    /// previous identity cannot be recovered unambiguously. No borders, cash, rulers,
    /// historical events, or random state are rewritten by this identity-only repair.
    /// </summary>
    internal static int RepairDiminishedIdentities(Campaign campaign)
    {
        if (campaign?.ProvinceMap is null || campaign.ProvinceController is null) return 0;
        var repaired = 0;
        foreach (var nation in campaign.Nations)
        {
            var id = nation.FormedNationId;
            var restored = RestoredTag(id);
            if (restored is null || string.Equals(nation.Tag, restored, StringComparison.OrdinalIgnoreCase) ||
                nation.FormedNationHistory.Any(old => !string.Equals(old, id, StringComparison.OrdinalIgnoreCase)) ||
                !FormableNations.SmallerThanCountry(campaign, nation, Authored(campaign, restored), id)) continue;

            // Only use an authored, language-independent identity; never invent a name for
            // a mod's unknown tag or turn its custom user-facing name into translated state.
            string name = null, colour = null;
            foreach (var document in GameDataLoader.DataDocuments("common", "countries"))
                using (document)
                    foreach (var entry in document.RootElement.EnumerateObject())
                    {
                        if (!string.Equals(entry.Name, nation.Tag, StringComparison.OrdinalIgnoreCase) ||
                            entry.Value.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                        if (entry.Value.TryGetProperty("name", out var text) && text.ValueKind == System.Text.Json.JsonValueKind.String)
                            name = text.GetString();
                        if (entry.Value.TryGetProperty("color", out text) && text.ValueKind == System.Text.Json.JsonValueKind.String)
                            colour = text.GetString();
                    }
            if (string.IsNullOrWhiteSpace(name)) continue;
            var oldCountry = campaign.NationByTag(restored);
            // An intervening player repaint is not the old proclamation's colour to undo.
            if (!string.IsNullOrWhiteSpace(colour) && oldCountry is not null &&
                string.Equals(nation.Color, oldCountry.Color, StringComparison.OrdinalIgnoreCase)) nation.Color = colour;
            nation.FormedNationId = "";
            nation.FormedNationDay = -1;
            Invalidate(campaign);
            nation.FormedNationHistory.Remove(id);
            nation.Name = name;
            nation.NameProclaimed = false;
            if (string.Equals(nation.ConsolidationProject, id, StringComparison.OrdinalIgnoreCase))
            {
                nation.ConsolidationProject = "";
                nation.ConsolidationFocusId = -1;
                nation.ConsolidationAmbition = 0f;
            }
            campaign.MarkStrategicChange();
            repaired++;
        }
        return repaired;
    }

    /// <summary>
    /// The ground the bookmark wrote for the tag is home whether or not it was taken back.
    /// At a restoration the lost parts go into the country's homelands, so the claims
    /// machinery - disputes, recovery goals, the staff's preference for lost ground - sees
    /// a country with an unfinished sentence at its border, not a stranger's line. Without
    /// this a restored country sat quietly inside whatever it first retook: it had no
    /// homeland titles beyond the ground in hand, and nothing in the world told it the rest
    /// was still its own.
    /// </summary>
    public static void SeedLostHomelands(Campaign campaign, Nation nation, string restoredTag)
    {
        var topology = campaign?.ProvinceMap;
        if (topology is null || nation is null || string.IsNullOrEmpty(restoredTag)) return;
        var toState = topology.ProvinceToState;
        var held = new HashSet<int>(campaign.StatesOf(nation).Select(state => state.MapIndex));
        if (!campaign.Homelands.TryGetValue(nation.Id, out var home))
            campaign.Homelands[nation.Id] = home = new List<int>();
        var grew = false;
        foreach (var province in Authored(campaign, restoredTag))
        {
            if (province <= 0 || province >= toState.Length) continue;
            var state = toState[province];
            if (held.Contains(state) || home.Contains(state)) continue;
            home.Add(state);
            grew = true;
        }
        if (grew) campaign.MarkStrategicChange();
    }

    private static void AddRestoration(Campaign campaign, List<FormableNation> drafts, int index, Nation nation, bool reunion)
    {
        if (index == drafts.Count) drafts.Add(Restoration(campaign, nation, reunion));
        else drafts[index] = Restoration(campaign, nation, reunion, drafts[index]);
    }

    private static bool SameCultureList(string[] previous, IReadOnlyList<string> current)
    {
        if (previous.Length != current.Count) return false;
        for (int i = 0; i < previous.Length; i++)
            if (previous[i] != current[i]) return false;
        return true;
    }

    private static bool SameRules(Defines rules, FormableNation draft) =>
        Same(draft.MinimumStability, rules.RestorationMinimumStability) &&
        Same(draft.CostShare, rules.RestorationCostShare) &&
        Same(draft.GovernanceGain, rules.RestorationGovernanceGain) &&
        Same(draft.ProductivityGain, rules.RestorationProductivityGain);

    private static bool Same(float a, float b) =>
        BitConverter.SingleToUInt32Bits(a) == BitConverter.SingleToUInt32Bits(b);

    private static FormableNation Restoration(Campaign campaign, Nation gone, bool reunion = false, FormableNation draft = null)
    {
        var name = CountryNames.Of(gone.Tag);
        if (string.IsNullOrEmpty(name) || name == gone.Tag) name = Loc.Get(gone.Name);
        var cultures = DemographyCatalog.PrimaryCultures(gone.Tag);
        var prefix = reunion ? ReunionPrefix : Prefix;
        if (draft is not null && draft.Restores == gone.Tag && draft.Id.StartsWith(prefix, StringComparison.Ordinal) &&
            draft.Name == name && draft.Colour == (gone.Color ?? "") && SameRules(campaign.Defines, draft) &&
            SameCultureList(draft.EligibleCultures, cultures))
            return draft;
        return new FormableNation(prefix + gone.Tag.ToLowerInvariant(), name,
            reunion
                ? Loc.Format("{0} put back together by one of its pieces: the successor that holds most of the old ground takes the name and the flag, and the rump that still calls itself {0} becomes a rival government to be brought in by treaty or by force.", name)
                : Loc.Format("{0} again, on the ground it held when the world began - proclaimed by its own people, by a rising on its old soil, or by its government come home from exile.", name),
            Array.Empty<string>(), new[] { gone.Tag }, Array.Empty<int>(),
            campaign.Defines.RestorationMinimumStability, campaign.Defines.RestorationCostShare,
            campaign.Defines.RestorationGovernanceGain, campaign.Defines.RestorationProductivityGain,
            Array.Empty<string>(), Array.Empty<string>(), gone.Color ?? "")
        {
            EligibleCultures = cultures.ToArray(),
            Restores = gone.Tag,
            AiFoundation = true
        };
    }

    /// <summary>
    /// Whether a country may bring this one back: its own people are this country's people;
    /// or it rose on this country's old ground (a rebel state, a breakaway); or it is the
    /// government in exile of it. Never the country that swallowed it, unless that country
    /// is - by culture - the same nation, which is the one case a restoration is a reunion.
    ///
    /// Reunion is not a licence to take the smaller name. A holder that is already a larger
    /// state, or is pursuing one, is refused by <see cref="FormableNations.SmallerThanCountry"/>.
    /// </summary>
    [ThreadStatic] private static HashSet<int> _restoreGroundScratch;

    public static bool MayRestore(Campaign campaign, Nation founder, string tag)
    {
        if (founder is null || string.IsNullOrEmpty(tag) || string.Equals(founder.Tag, tag, StringComparison.OrdinalIgnoreCase)) return false;
        var cultures = DemographyCatalog.PrimaryCultures(tag);
        var founded = founder.FoundedCultures;
        for (var ci = 0; ci < cultures.Count; ci++)
        {
            var culture = cultures[ci];
            if (DemographyCatalog.IsPrimary(founder.Tag, culture)) return true;
            for (var fi = 0; fi < founded.Count; fi++)
                if (string.Equals(founded[fi], culture, StringComparison.OrdinalIgnoreCase)) return true;
        }
        if (campaign is null || campaign.ProvinceMap is null) return false;
        // Founded on its ground: a revolt or successor state whose regions stand inside the old borders.
        if (!string.IsNullOrEmpty(founder.FoundedInRevolt) || founder.Movement is { Landless: false } || founder.SecededFromId >= 0)
        {
            // And the old ground has to be a real part of it: a breakaway of a hundred and sixty
            // million Indians holding one valley of Bhutan proclaimed itself Bhutan. A share of its
            // people (RestorationGroundShare) must live on the ground the country held.
            var toState = campaign.ProvinceMap.ProvinceToState;
            var held = campaign.StatesOf(founder);
            var oldGround = _restoreGroundScratch ??= new HashSet<int>();
            oldGround.Clear();
            var authored = Authored(campaign, tag);
            for (var i = 0; i < authored.Length; i++)
            {
                var province = authored[i];
                if (province > 0 && province < toState.Length) oldGround.Add(toState[province]);
            }
            long onIt = 0, all = 0;
            foreach (var state in held)
            {
                all += Math.Max(0L, state.Population);
                if (oldGround.Contains(state.MapIndex) || oldGround.Contains(state.ParentMapIndex)) onIt += Math.Max(0L, state.Population);
            }
            if (onIt > 0 && onIt >= all * (double)campaign.Defines.RestorationGroundShare) return true;
        }
        return false;
    }
}

public sealed partial class Defines
{
    /// <summary>The share of its own people below which a country of the starting world counts as broken apart (FormableRestorations.BrokenApart).</summary>
    public float ReunionRumpShare { get; set; } = 0.5f;
    /// <summary>How settled a country must be to proclaim a vanished one again.</summary>
    public float RestorationMinimumStability { get; set; } = 0.40f;
    /// <summary>What it costs, as a share of the founder's output.</summary>
    public float RestorationCostShare { get; set; } = 0.015f;
    /// <summary>The least share of a breakaway's people living on a vanished country's old ground for it to restore that country.</summary>
    public float RestorationGroundShare { get; set; } = 0.30f;
    /// <summary>
    /// How far a people's own state's capital may be from its ground in another country for that
    /// ground to count as the state's lost land; beyond it the people may secede as a new nation.
    /// </summary>
    public float DiasporaReachKm { get; set; } = 2500f;
    /// <summary>The administrative dividend of being a recognised state again.</summary>
    public float RestorationGovernanceGain { get; set; } = 0.04f;
    public float RestorationProductivityGain { get; set; } = 0.01f;
}
