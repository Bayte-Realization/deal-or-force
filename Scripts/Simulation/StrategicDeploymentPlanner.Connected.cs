using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public static partial class StrategicDeploymentPlanner
{
    // The map opts fresh worlds into these rules independently. The caller
    // distinguishes a new world from a restored first morning.
    private sealed class OpeningPosts
    {
        private readonly Campaign _campaign;
        private readonly MapPackEntry _pack;

        public OpeningPosts(Campaign campaign, bool freshWorld)
        {
            _campaign = campaign;
            if (freshWorld && MapCatalog.ActiveMapId == campaign.MapId)
                _pack = MapCatalog.ActiveEntry;
        }

        public void Review(Nation nation, Army[] armies, int deployed, StrategicWar war)
        {
            if (war is null)
            {
                if (_pack?.PreferConnectedDeployment == true)
                    RelieveDetachedPosts(_campaign, nation, armies);
                return;
            }
            if (_pack?.CoverOpeningFronts == true && deployed > 1)
                CoverFronts(_campaign, nation, armies.Take(deployed));
        }
    }

    // A ferry or a lone border pixel can be the nation's only foreign contact.
    // Keep its local militia or one regular garrison. A separated district
    // with several exits has a front of its own and keeps all its formations.
    private static void RelieveDetachedPosts(Campaign campaign, Nation nation, IEnumerable<Army> armies)
    {
        var seat = CapitalCore.EffectiveProvinceId(campaign, nation);
        bool Home(int p) => campaign.ProvinceController[p] == nation.MapIndex && !campaign.ProvinceMap.IsWater(p);
        if (seat <= 0 || !Home(seat)) return;
        var map = campaign.ProvinceMap;
        var spare = armies.Where(CanPost).GroupBy(a => a.ProvinceId)
            .Where(post => post.Key != seat && Home(post.Key))
            .Where(post => map.Neighbors[post.Key].Length <= 1)
            .Where(post => !map.Neighbors[post.Key].Any(Home))
            .SelectMany(SpareRegulars).ToArray();
        if (spare.Length == 0) return;

        var core = SeatComponent(map, seat, Home);
        var targets = ConnectedTargets(campaign, nation, core);
        for (var i = 0; i < spare.Length; i++)
            Place(spare[i], EvenlySpaced(targets, i, spare.Length, nation.MapIndex), map);
    }

    private static int[] ConnectedTargets(Campaign campaign, Nation nation, int[] core)
    {
        bool Foreign(int p) => campaign.ProvinceController[p] != 0 &&
            campaign.ProvinceController[p] != nation.MapIndex && !campaign.ProvinceMap.IsWater(p);
        var border = core.Where(p => campaign.ProvinceMap.Neighbors[p].Any(Foreign)).ToArray();
        return border.Length == 0 ? core : border;
    }

    private static bool CanPost(Army army) =>
        army is { ProvinceId: > 0, Personnel: > 0, EmbarkedFleetId: < 0, DirectOrder: false };

    private static IEnumerable<Army> SpareRegulars(IGrouping<int, Army> post)
    {
        var keep = post.Any(a => a.TemplateId == MilitiaCore.TemplateId) ? 0 : 1;
        return post.Where(a => a.TemplateId != MilitiaCore.TemplateId).OrderBy(a => a.Id).Skip(keep);
    }

    private static int[] SeatComponent(ProvinceTopology map, int seat, Func<int, bool> home)
    {
        var seen = new HashSet<int> { seat };
        var pending = new Queue<int>();
        pending.Enqueue(seat);
        while (pending.TryDequeue(out var p))
            foreach (var q in map.Neighbors[p])
                if (home(q) && seen.Add(q)) pending.Enqueue(q);
        return seen.OrderBy(p => p).ToArray();
    }

    private static int[][] OpeningFronts(Campaign campaign, Nation nation, IEnumerable<StrategicWar> wars) =>
        wars.Select(w => w.FriendlyFront(nation.Id)
                .Where(p => campaign.ProvinceController[p] == nation.MapIndex).OrderBy(p => p).ToArray())
            .Where(line => line.Length > 0).ToArray();

    // Before allies join, the existing planner has allocated a deployment share
    // to the first war. Use those same field units and retain its reserve.
    private static void CoverFronts(Campaign campaign, Nation nation, IEnumerable<Army> posted)
    {
        var wars = Warfare.OpenWars(campaign).Where(w => !w.Ended && w.Involves(nation.Id));
        var fronts = OpeningFronts(campaign, nation, wars);
        if (fronts.Length < 2) return;

        var seat = CapitalCore.EffectiveProvinceId(campaign, nation);
        var field = posted.Where(CanPost)
            .Where(a => a.TemplateId != MilitiaCore.TemplateId && a.ProvinceId != seat).ToArray();
        if (field.Length < fronts.Length) return;
        SharePosts(campaign.ProvinceMap, nation, field, fronts);
    }

    private static void SharePosts(ProvinceTopology map, Nation nation, Army[] field, int[][] fronts)
    {
        for (var i = 0; i < field.Length; i++)
        {
            var lane = i % fronts.Length;
            var share = 1 + (field.Length - 1 - lane) / fronts.Length;
            var post = EvenlySpaced(fronts[lane], i / fronts.Length, share, nation.MapIndex);
            Place(field[i], post, map);
        }
    }
}
