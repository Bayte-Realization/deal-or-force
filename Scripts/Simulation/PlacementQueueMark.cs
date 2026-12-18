using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>One template or catalogue building. IDs remain the mod's original IDs.</summary>
public sealed record PlacementQueueType(string TypeId, int Active, int Waiting, float Progress)
{
    public int Total => Active + Waiting;
}

/// <summary>One physical region. Progress is a fraction of all ordered units,
/// including waiting work. The snapshot holds no live campaign objects.</summary>
public sealed record PlacementQueueMark(int StateMapIndex, int Active, int Waiting, float Progress,
    IReadOnlyList<PlacementQueueType> Types)
{
    public int Total => Active + Waiting;
    public int ProvinceId { get; init; }
    public float Latitude { get; init; }
    public float Longitude { get; init; }

    /// <summary>Call under the campaign read gate, then release it before projecting the map.
    /// The country being watched is not necessarily a seat the viewer can command.</summary>
    public static PlacementQueueMark[] Snapshot(Campaign world, bool recruitment)
    {
        if (world?.ProvinceMap is not { } map || world.Player is not { IsPlayer: true } owner ||
            !world.IsHumanControlled(owner) || !world.HumanSeats.Contains(owner.Id) ||
            (recruitment ? world.Recruitment.Count : world.Construction.Count) == 0)
            return Array.Empty<PlacementQueueMark>();

        var regions = new Dictionary<int, Region>();
        if (recruitment)
        {
            // TickStages trains every admitted batch in parallel. Losing access to
            // the training ground pauses a batch. There is no second FIFO.
            bool enabled = MechanicFeatures.SystemEnabled(world, nameof(RecruitmentSystem));
            foreach (var order in world.Recruitment)
            {
                if (order.NationId != owner.Id || order.Count <= 0) continue;
                if (!regions.TryGetValue(order.StateMapIndex, out var region))
                {
                    int deployment = RecruitmentSystem.DeploymentProvince(world, owner.Id, order.StateMapIndex);
                    regions[order.StateMapIndex] = region = new Region(deployment);
                }
                region.Add(order.TemplateId ?? "", order.Count, enabled && region.Deployment > 0,
                    order.TrainedDays / (float)Math.Max(1, order.DurationDays));
            }
        }
        else
        {
            // As in the construction window, the oldest N open sites have slots
            // immediately, even before the first payment. An explicit financial
            // stop from the last pass takes precedence over that estimate.
            var sites = ConstructionQueue.Sites(world, owner);
            int slots = ConstructionCost.WorkingSites(world, owner);
            bool stopped = !MechanicFeatures.SystemEnabled(world, nameof(ConstructionSystem)) ||
                ConstructionQueue.FrozenForMoney(world, owner);
            for (int i = 0; i < sites.Count; i++)
            {
                var site = sites[i];
                if (site.Waiting is ConstructionQueue.Treasury or ConstructionQueue.Invalid) stopped = true;
                bool active = !stopped && i < slots && site.Waiting != ConstructionQueue.Budget;
                if (!regions.TryGetValue(site.StateMapIndex, out var region))
                    regions[site.StateMapIndex] = region = new Region(-1);
                region.Add(BuildingCatalog.IdOf(site.Building), 1, active, site.Progress);
            }
        }

        if (regions.Count == 0) return Array.Empty<PlacementQueueMark>();
        var marks = new PlacementQueueMark[regions.Count];
        int used = 0;
        foreach (var (index, region) in regions)
        {
            var state = world.StateByMapIndex(index);
            if (state is null || LakeRegions.IsWaterState(state)) continue;
            int province = Anchor(map, index, region.Deployment);
            if (province <= 0) continue; // Lost, flooded or absent geometry: never draw at 0,0.
            var point = map.CenterOf(province);
            marks[used++] = region.Finish(index, province, point.Latitude, point.Longitude);
        }
        if (used != marks.Length) Array.Resize(ref marks, used);
        Array.Sort(marks, static (a, b) => a.StateMapIndex.CompareTo(b.StateMapIndex));
        return marks;
    }

    private struct Counts
    {
        public int Active, Waiting;
        private double _progress;
        public readonly float Progress => (float)(_progress / (Active + Waiting));

        public void Add(int count, bool active, float fraction)
        {
            if (active) Active += count;
            else Waiting += count;
            if (float.IsFinite(fraction)) _progress += (double)count * Math.Clamp(fraction, 0f, 1f);
        }
    }

    private sealed class Region
    {
        public readonly int Deployment;
        private Counts _all;
        private readonly Dictionary<string, Counts> _types = new(StringComparer.Ordinal);

        public Region(int deployment) => Deployment = deployment;

        public void Add(string id, int count, bool active, float fraction)
        {
            _all.Add(count, active, fraction);
            _types.TryGetValue(id, out var type);
            type.Add(count, active, fraction);
            _types[id] = type;
        }

        public PlacementQueueMark Finish(int state, int province, float latitude, float longitude)
        {
            var types = new PlacementQueueType[_types.Count];
            int i = 0;
            foreach (var (id, type) in _types)
                types[i++] = new PlacementQueueType(id, type.Active, type.Waiting, type.Progress);
            Array.Sort(types, static (a, b) => StringComparer.Ordinal.Compare(a.TypeId, b.TypeId));
            return new PlacementQueueMark(state, _all.Active, _all.Waiting, _all.Progress, types)
                { ProvinceId = province, Latitude = latitude, Longitude = longitude };
        }
    }

    // Recruit at the same province as deployment. Construction is regional:
    // snap the mean of its land centres to a real province, including islands
    // and regions crossing the date line. Never sweep the global raster.
    private static int Anchor(ProvinceTopology map, int state, int deployment)
    {
        bool Valid(int p)
        {
            if (p <= 0 || p > map.ProvinceCount || map.ProvinceToState[p] != state || map.IsWater(p)) return false;
            int cell = map.ProvinceCenterCell[p];
            return (uint)cell < (uint)map.CellToProvince.Length && map.CellToProvince[cell] == p;
        }

        if (Valid(deployment)) return deployment;
        var provinces = map.ProvincesOfState(state);
        double x = 0, y = 0, origin = 0;
        int count = 0, first = -1;
        foreach (int p in provinces)
        {
            if (!Valid(p)) continue;
            var centre = map.CenterOf(p);
            if (count++ == 0) { first = p; origin = centre.Longitude; }
            x += Math.IEEERemainder(centre.Longitude - origin, 360d);
            y += centre.Latitude;
        }
        if (count <= 1) return first;
        x = origin + x / count;
        y /= count;
        var scale = Math.Cos(y * Math.PI / 180d);
        var best = double.PositiveInfinity;
        foreach (int p in provinces)
        {
            if (!Valid(p)) continue;
            var centre = map.CenterOf(p);
            var dx = Math.IEEERemainder(centre.Longitude - x, 360d) * scale;
            var dy = centre.Latitude - y;
            var distance = dx * dx + dy * dy;
            if (distance < best) { best = distance; first = p; }
        }
        return first;
    }
}
