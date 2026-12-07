using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Countries a mod adds to the world, not only renames. A tag in <c>common/countries</c> that the world
/// does not have becomes a country on the first morning of a new campaign, and its ground is what the
/// mod's political map (<c>history/provinces</c>) gives that tag, and the regions its own entry lists
/// (<c>"regions": ["bavaria", ...]</c>), taken from whoever held them. Every country a total conversion
/// needs - a Greater German Reich, a Siberian Black League - is one entry and the ground under it.
///
/// The country is declared when the mod is read, before the map is attached, so that the political
/// map, history and diplomacy can name it like any other; it is given its ground when the map is
/// attached, and its economy once its regions exist. A country left with no ground is reported and
/// stays a country without land, as a government in exile would.
/// </summary>
public static class NewCountries
{
    /// <summary>
    /// A new country of this campaign: its tag, the regions it was promised and the country it was
    /// carved mostly out of. Not saved: a campaign is new only once.
    /// </summary>
    private sealed class Pending
    {
        public string Tag = "";
        public List<string> Regions = new();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, List<Pending>> PendingByCampaign = new();

    /// <summary>Whether a tag can name a new country: 2-8 capital letters or digits, as the country editor writes them.</summary>
    public static bool IsTag(string tag) =>
        tag is { Length: >= 2 and <= 8 } && tag.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9');

    /// <summary>
    /// Declares the country an entry names, when the world does not have it yet, and returns it; null when the
    /// tag already exists, cannot be a tag, or the campaign is no longer on its first morning.
    /// </summary>
    public static Nation Declare(Campaign campaign, string tag, JsonElement entry, List<string> errors)
    {
        if (campaign is null || campaign.NationByTag(tag) is not null) return null;
        if (!IsTag(tag))
        {
            errors?.Add($"'{tag}' is not a country the world has, and cannot name a new one (2-8 capital letters or digits).");
            return null;
        }
        if (campaign.ElapsedDays != 0 || campaign.InitialDeploymentCompleted)
        {
            errors?.Add($"{tag}: a new country is founded on the first morning of a new campaign, not in a running one.");
            return null;
        }
        var mapIndex = SecessionEvents.FreeMapIndex(campaign);
        if (mapIndex <= 0)
        {
            errors?.Add($"{tag}: the map has no room for another country.");
            return null;
        }
        var nation = campaign.AddNation(new Nation
        {
            Tag = tag,
            Iso = tag,
            Name = Text(entry, "name", tag),
            Color = Text(entry, "color", Text(entry, "colour", ColourOf(tag))),
            MapIndex = mapIndex,
            Government = GovernmentCatalog.Default,
            Ideology = IdeologyCatalog.Default
        });
        var pending = new Pending { Tag = tag };
        if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("regions", out var regions) && regions.ValueKind == JsonValueKind.Array)
            foreach (var region in regions.EnumerateArray())
                if (region.ValueKind == JsonValueKind.String && region.GetString() is { Length: > 0 } id) pending.Regions.Add(id);
        PendingByCampaign.GetOrCreateValue(campaign).Add(pending);
        DiagnosticLogs.Write("simulation", $"NEW_COUNTRY_DECLARED {tag} map_index={mapIndex} regions={pending.Regions.Count}");
        return nation;
    }

    /// <summary>
    /// The regions each new country's entry lists, handed to it on the map. After the political map is laid
    /// (an entry's own list is the more particular word), before the region list is reconciled with the ground.
    /// </summary>
    public static int LayOnGround(Campaign campaign, ProvinceTopology topology, ushort[] controllers)
    {
        if (campaign is null || topology is null || !PendingByCampaign.TryGetValue(campaign, out var pending)) return 0;
        var laid = 0;
        foreach (var country in pending)
        {
            if (country.Regions.Count == 0 || campaign.NationByTag(country.Tag) is not { } nation) continue;
            var states = new HashSet<int>();
            foreach (var id in country.Regions)
                if (Movements.StateById(campaign, id) is { } state) states.Add(state.MapIndex);
            for (var province = 1; province <= topology.ProvinceCount; province++)
            {
                if (topology.IsWater(province) || !states.Contains(topology.ProvinceToState[province])) continue;
                topology.ProvinceToNation[province] = (ushort)nation.MapIndex;
                if (controllers is not null && province < controllers.Length) controllers[province] = (ushort)nation.MapIndex;
                laid++;
            }
            if (states.Count < country.Regions.Count)
                DiagnosticLogs.Write("simulation", $"NEW_COUNTRY_REGIONS {country.Tag} found {states.Count} of {country.Regions.Count} regions");
        }
        return laid;
    }

    /// <summary>
    /// What a new country has once its regions exist: its people, and an economy, treasury and reserves at the
    /// rate per head of the country most of its people came from. Then the declarations are spent.
    /// </summary>
    public static void Settle(Campaign campaign, ushort[] ownersBefore)
    {
        if (campaign is null || !PendingByCampaign.TryGetValue(campaign, out var pending)) return;
        var topology = campaign.ProvinceMap;
        foreach (var country in pending)
        {
            if (campaign.NationByTag(country.Tag) is not { } nation) continue;
            var regions = campaign.StatesOf(nation);
            if (regions.Length == 0)
            {
                DiagnosticLogs.Write("simulation", $"NEW_COUNTRY_LANDLESS {country.Tag}: neither the political map nor its regions gave it ground");
                continue;
            }
            var people = regions.Sum(region => Math.Max(0L, region.Population));
            nation.Population = people;
            // The donor: whoever held most of its provinces before the map was redrawn.
            var counts = new Dictionary<int, int>();
            if (topology is not null && ownersBefore is not null)
                for (var province = 1; province <= topology.ProvinceCount && province < ownersBefore.Length; province++)
                    if (topology.ProvinceToNation[province] == nation.MapIndex && ownersBefore[province] is var before && before > 0 && before != nation.MapIndex)
                        counts[before] = counts.GetValueOrDefault(before) + 1;
            var donorIndex = counts.Count == 0 ? -1 : counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).First().Key;
            var donor = donorIndex < 0 ? null : campaign.Nations.FirstOrDefault(other => other.MapIndex == donorIndex && other.Id != nation.Id);
            if (donor is not null)
            {
                var perHead = donor.Population > 0 ? donor.Gdp / donor.Population : 0f;
                nation.Gdp = MathF.Max(0.01f, perHead * people);
                nation.Treasury = nation.Gdp * campaign.Defines.BaseTreasuryGdpShare;
                nation.ManpowerReserve = donor.Population > 0 ? donor.ManpowerReserve * (people / (float)donor.Population) : 0f;
                nation.OutputScale = donor.OutputScale;
                nation.StandardOfLiving = donor.StandardOfLiving;
                nation.Literacy = donor.Literacy;
                nation.Productivity = donor.Productivity;
                nation.Urbanisation = regions.Average(region => region.Urbanization);
                nation.AgricultureShare = donor.AgricultureShare;
                nation.TaxRate = donor.TaxRate;
                nation.WelfareSpending = donor.WelfareSpending;
                nation.EducationSpending = donor.EducationSpending;
                if (nation.Continent is null or "") nation.Continent = donor.Continent;
                if (nation.Region is null or "") nation.Region = donor.Region;
                if (nation.FoundedCultures.Count == 0) nation.FoundedCultures.AddRange(donor.FoundedCultures);
            }
            else nation.Gdp = MathF.Max(nation.Gdp, 0.01f);
            // The economy moves with the ground: each country it was cut from gives up its share, by provinces,
            // so the world is no richer for having one more country in it.
            var total = counts.Values.Sum();
            if (total > 0)
                foreach (var (index, provinces) in counts.OrderBy(pair => pair.Key))
                    if (campaign.Nations.FirstOrDefault(other => other.MapIndex == index && other.Id != nation.Id) is { } giver)
                    {
                        var share = provinces / (float)total;
                        giver.Gdp = MathF.Max(giver.Gdp * 0.1f, giver.Gdp - nation.Gdp * share);
                        giver.Treasury = MathF.Max(0f, giver.Treasury - nation.Treasury * share);
                        giver.ManpowerReserve = MathF.Max(0f, giver.ManpowerReserve - nation.ManpowerReserve * share);
                    }
            campaign.Homelands[nation.Id] = regions.Select(region => region.MapIndex).ToList();
            DiagnosticLogs.Write("simulation", $"NEW_COUNTRY_FOUNDED {country.Tag} regions={regions.Length} people={people} donor={donor?.Tag ?? "-"}");
        }
        PendingByCampaign.Remove(campaign);
    }

    /// <summary>Whether a campaign has new countries still to be given ground.</summary>
    public static bool HasPending(Campaign campaign) => campaign is not null && PendingByCampaign.TryGetValue(campaign, out var list) && list.Count > 0;

    private static string Text(JsonElement entry, string key, string fallback) =>
        entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
        value.GetString() is { Length: > 0 } text ? text : fallback;

    /// <summary>A colour of its own for a country whose entry names none: the same for the same tag on every machine.</summary>
    internal static string ColourOf(string tag)
    {
        var hash = 2166136261u;
        foreach (var c in tag) hash = (hash ^ c) * 16777619u;
        var hue = hash % 360 / 360f;
        var colour = Godotless.FromHsv(hue, 0.45f, 0.62f);
        return colour;
    }

    private static class Godotless
    {
        public static string FromHsv(float h, float s, float v)
        {
            var i = (int)(h * 6f);
            var f = h * 6f - i;
            float p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
            var (r, g, b) = (i % 6) switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
            return $"#{(int)(r * 255):X2}{(int)(g * 255):X2}{(int)(b * 255):X2}";
        }
    }
}
