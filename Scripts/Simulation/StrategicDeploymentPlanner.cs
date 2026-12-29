using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// Data-driven 2024 deployment pass. It derives politically sensible posts from the
/// live province graph instead of baking presentation coordinates: active belligerents
/// mass on their actual fronts, peaceful states cover foreign borders, and every army
/// keeps a capital/heartland reserve. Map mods therefore get correct deployments for
/// free as long as their control raster and capitals are valid.
/// </summary>
public static partial class StrategicDeploymentPlanner
{
    public static void Deploy(Campaign campaign) => Deploy(campaign, freshWorld: false);

    internal static void Deploy(Campaign campaign, bool freshWorld)
    {
        var topology = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController;
        if (topology is null || controllers is null) return;

        var openingPosts = new OpeningPosts(campaign, freshWorld);
        var owned = new Dictionary<ushort, List<int>>();
        var borders = new Dictionary<ushort, List<int>>();
        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            var owner = controllers[province];
            if (owner == 0) continue;
            Add(owned, owner, province);
            if (topology.Neighbors[province].Any(neighbor =>
                    controllers[neighbor] != 0 && controllers[neighbor] != owner))
                Add(borders, owner, province);
        }

        foreach (var nation in campaign.Nations)
        {
            var armies = campaign.Armies.Where(army => army.NationId == nation.Id)
                .OrderByDescending(army => army.Power).ThenBy(army => army.Id).ToArray();
            if (armies.Length == 0 || !owned.TryGetValue((ushort)nation.MapIndex, out var homeland) ||
                homeland.Count == 0)
                continue;

            homeland.Sort();
            var capital = Nearest(homeland, topology, nation.CapitalLatitude, nation.CapitalLongitude);
            var activeWar = Warfare.OpenWars(campaign).FirstOrDefault(war => !war.Ended && war.Involves(nation.Id));
            var front = activeWar?.FriendlyFront(nation.Id).OrderBy(value => value).ToList() ?? new List<int>();
            var border = borders.GetValueOrDefault((ushort)nation.MapIndex) ?? new List<int>();
            border.Sort();

            // An opening war the scenario wrote a front for (the dense front of 2024's Ukraine) posts that share.
            var wartimeShare = (activeWar is not null ? WarBootstrap.FrontShare(campaign, nation, activeWar) : null) ??
                campaign.Defines.WartimeFrontDeploymentShare;
            var operationalCount = activeWar is not null && front.Count > 0
                ? Math.Clamp((int)MathF.Round(armies.Length * wartimeShare), 1, armies.Length)
                : border.Count > 0
                    ? Math.Clamp((int)MathF.Round(armies.Length * campaign.Defines.PeacetimeBorderDeploymentShare), 1, armies.Length)
                    : 0;
            var operationalPosts = activeWar is not null && front.Count > 0 ? front : border;
            var exclavePosts = StrategicExclaves.EntryPosts(campaign, nation);
            var exclaveReserves = Math.Min(exclavePosts.Count, Math.Min(
                Math.Max(0, campaign.Defines.ExclaveInitialGarrisons), Math.Max(0, armies.Length - operationalCount - 1)));

            for (var index = 0; index < armies.Length; index++)
            {
                int province;
                if (index < operationalCount && operationalPosts.Count > 0)
                    province = EvenlySpaced(operationalPosts, index, operationalCount, nation.MapIndex);
                else if (index == armies.Length - 1 || homeland.Count == 1)
                    province = capital;
                else if (index - operationalCount < exclaveReserves &&
                    controllers[exclavePosts[index - operationalCount]] == nation.MapIndex)
                    province = exclavePosts[index - operationalCount];
                else
                    province = EvenlySpaced(homeland, index - operationalCount,
                        Math.Max(1, armies.Length - operationalCount), nation.MapIndex + 31);

                Place(armies[index], province, topology);

                // A campaign that opens in the third year of a war does not open with
                // everyone standing in the open. Divisions posted to a live front start
                // dug in; the rest have a peacetime spadeful.
                armies[index].Entrenchment = activeWar is not null && index < operationalCount
                    ? campaign.Defines.EntrenchmentAtScenarioStart
                    : 0.20f;
            }
            openingPosts.Review(nation, armies, operationalCount, activeWar);
        }
    }

    private static void Place(Army army, int province, ProvinceTopology topology)
    {
        if (province <= 0 || province > topology.ProvinceCount) return;
        var center = topology.CenterOf(province);
        army.ProvinceId = province;
        army.StateMapIndex = topology.ProvinceToState[province];
        army.Latitude = center.Latitude;
        army.Longitude = center.Longitude;
        army.Route.Clear();
        army.PlannedRoute.Clear();
        army.MoveProgress = 0f;
        army.OrderProvinceId = -1;
        army.OrderStateMapIndex = -1;
    }

    private static int EvenlySpaced(IReadOnlyList<int> values, int index, int count, int salt)
    {
        if (values.Count == 1) return values[0];
        var normalized = (index + 0.5f) / Math.Max(1, count);
        var offset = Math.Abs(salt * 37) % values.Count;
        return values[(offset + Math.Min(values.Count - 1,
            (int)MathF.Floor(normalized * values.Count))) % values.Count];
    }

    private static int Nearest(IReadOnlyList<int> provinces, ProvinceTopology topology,
        float latitude, float longitude)
    {
        var best = provinces[0];
        var bestDistance = float.MaxValue;
        var longitudeScale = MathF.Max(0.12f, MathF.Cos(latitude * M.Pi / 180f));
        foreach (var province in provinces)
        {
            var center = topology.CenterOf(province);
            var dx = MathF.Abs(center.Longitude - longitude);
            dx = MathF.Min(dx, 360f - dx) * longitudeScale;
            var dy = center.Latitude - latitude;
            var distance = dx * dx + dy * dy;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            best = province;
        }
        return best;
    }

    private static void Add(Dictionary<ushort, List<int>> target, ushort nation, int province)
    {
        if (!target.TryGetValue(nation, out var list))
        {
            list = new List<int>();
            target[nation] = list;
        }
        list.Add(province);
    }
}
