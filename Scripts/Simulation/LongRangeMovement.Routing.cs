using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

public static partial class LongRangeMovement
{
    // ------------------------------------------------------------------ the water a ship sails

    /// <summary>
    /// One sea passage as it is sailed: from the centre of the province left, to its harbour,
    /// along the water the navy's own charts give (SeaLanes) - round the coasts, through the
    /// straits that are open - to the far harbour and the centre of the province reached; and
    /// the kilometres to each point. The owner, 17 November: "through the air". A port-to-port
    /// passage drawn and paced on the great circle crossed Ukraine and Poland on its way from
    /// Crimea to Kaliningrad, through a Bosporus shut to belligerents, in a fifth of the
    /// voyage's real distance.
    /// </summary>
    public sealed class SeaCourse
    {
        internal readonly List<(float Latitude, float Longitude)> PointList = new();
        internal readonly List<float> KmList = new();
        public IReadOnlyList<(float Latitude, float Longitude)> Points => PointList;
        /// <summary>Kilometres from the start to each point; the first is 0.</summary>
        public IReadOnlyList<float> Km => KmList;
        public float Total => KmList.Count == 0 ? 0f : KmList[^1];

        /// <summary>The point a share of the way along, by kilometres sailed.</summary>
        public (float Latitude, float Longitude) At(float share)
        {
            if (PointList.Count == 0) return (0f, 0f);
            var target = Math.Clamp(share, 0f, 1f) * Total;
            for (var index = 1; index < PointList.Count; index++)
            {
                if (KmList[index] < target) continue;
                var leg = KmList[index] - KmList[index - 1];
                if (leg <= 0f) return PointList[index];
                // Straight in latitude and longitude between two bends, which is the line the
                // sea lanes checked for land (SeaLanes.Clear) - a great circle between the same
                // two points can cut the corner of a cape the course was plotted round.
                var t = (target - KmList[index - 1]) / leg;
                var (fromLatitude, fromLongitude) = PointList[index - 1];
                var (toLatitude, toLongitude) = PointList[index];
                var deltaLongitude = toLongitude - fromLongitude;
                if (deltaLongitude > 180f) deltaLongitude -= 360f;
                else if (deltaLongitude < -180f) deltaLongitude += 360f;
                var longitude = fromLongitude + deltaLongitude * t;
                if (longitude > 180f) longitude -= 360f;
                else if (longitude < -180f) longitude += 360f;
                return (fromLatitude + (toLatitude - fromLatitude) * t, longitude);
            }
            return PointList[^1];
        }

        /// <summary>
        /// The next bend, with the straight run to it cut every hundred kilometres or so. A run
        /// straight in latitude and longitude is longer than the great circle between its ends,
        /// by a tenth on a long northern leg; measured in short pieces the kilometres are the
        /// kilometres the card covers, and a day's share of the voyage is a day's sailing.
        /// </summary>
        internal void AddAlong((float Latitude, float Longitude) point)
        {
            if (PointList.Count > 0)
            {
                var (fromLatitude, fromLongitude) = PointList[^1];
                var deltaLongitude = point.Longitude - fromLongitude;
                if (deltaLongitude > 180f) deltaLongitude -= 360f;
                else if (deltaLongitude < -180f) deltaLongitude += 360f;
                var pieces = Math.Clamp((int)MathF.Ceiling(KmBetween(PointList[^1], point) / 100f), 1, 200);
                for (var piece = 1; piece < pieces; piece++)
                {
                    var t = piece / (float)pieces;
                    var longitude = fromLongitude + deltaLongitude * t;
                    if (longitude > 180f) longitude -= 360f;
                    else if (longitude < -180f) longitude += 360f;
                    Add((fromLatitude + (point.Latitude - fromLatitude) * t, longitude));
                }
            }
            Add(point);
        }

        internal void Add((float Latitude, float Longitude) point)
        {
            KmList.Add(PointList.Count == 0 ? 0f : KmList[^1] + KmBetween(PointList[^1], point));
            PointList.Add(point);
        }
    }

    private static readonly SeaCourse NoCourse = new();
    private static readonly object CourseGate = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ProvinceTopology, Dictionary<(int, int, long), SeaCourse>> Courses = new();
    private static int _courseRevision = int.MinValue;
    private static readonly List<float> CourseWaypoints = new();

    /// <summary>
    /// The course between two provinces' harbours with these straits shut, or null when the water
    /// does not join them. Always plotted from the lower province id to the higher and read
    /// backwards the other way, so a ship turned about at sea sails home exactly the way it
    /// came - a share of the way out is the same point as one minus that share of the way back.
    /// A pure function of the map, the two provinces and the straits, kept once worked out: the
    /// map draws it every frame and the daily pass paces by it.
    /// </summary>
    public static SeaCourse CourseOf(Campaign c, int from, int to, long shut)
    {
        var map = c?.ProvinceMap;
        if (map is null || from == to || from <= 0 || to <= 0 || from > map.ProvinceCount || to > map.ProvinceCount) return null;
        lock (CourseGate)
        {
            if (_courseRevision != SeaPassageCatalog.Revision)
            {
                // A mod that moves a strait moves every course through it.
                Courses.Clear();
                _courseRevision = SeaPassageCatalog.Revision;
            }
            var known = Courses.GetOrCreateValue(map);
            if (known.TryGetValue((from, to, shut), out var kept)) return ReferenceEquals(kept, NoCourse) ? null : kept;
            if (known.Count > 8192) known.Clear();
            var low = Math.Min(from, to); var high = Math.Max(from, to);
            var forward = NoCourse;
            if (SeaLanes.TryHarbourPoint(map, low, out var quayLatitude, out var quayLongitude) &&
                SeaLanes.TryHarbourPoint(map, high, out var landingLatitude, out var landingLongitude) &&
                SeaLanes.PlanUnder(c, shut, quayLatitude, quayLongitude, landingLatitude, landingLongitude, CourseWaypoints, out _))
            {
                forward = new SeaCourse();
                forward.Add(map.CenterOf(low));
                forward.Add((quayLatitude, quayLongitude));
                for (var i = 0; i + 1 < CourseWaypoints.Count; i += 2) forward.AddAlong((CourseWaypoints[i], CourseWaypoints[i + 1]));
                forward.Add(map.CenterOf(high));
            }
            var backward = NoCourse;
            if (!ReferenceEquals(forward, NoCourse))
            {
                backward = new SeaCourse();
                for (var i = forward.PointList.Count - 1; i >= 0; i--) backward.Add(forward.PointList[i]);
            }
            known[(low, high, shut)] = forward;
            known[(high, low, shut)] = backward;
            var result = from == low ? forward : backward;
            return ReferenceEquals(result, NoCourse) ? null : result;
        }
    }

    /// <summary>Kilometres of a sea passage: the course sailed, or, with no course, the straight line.</summary>
    internal static float SeaKm(Campaign c, int from, int to, long shut) =>
        CourseOf(c, from, to, shut)?.Total ?? SupportCore.DistanceKm(c, from, to);

    private static float KmBetween((float Latitude, float Longitude) from, (float Latitude, float Longitude) to)
    {
        // SupportCore.DistanceKm's haversine, on two points rather than two province centres.
        var radians = MathF.PI / 180f;
        var sinLat = MathF.Sin((to.Latitude - from.Latitude) * radians * 0.5f);
        var sinLon = MathF.Sin((to.Longitude - from.Longitude) * radians * 0.5f);
        var haversine = sinLat * sinLat + MathF.Cos(from.Latitude * radians) * MathF.Cos(to.Latitude * radians) * sinLon * sinLon;
        return 6371f * 2f * MathF.Asin(MathF.Min(1f, MathF.Sqrt(haversine)));
    }

    /// <summary>
    /// The point a share of the way from one place to another along the great circle, so that a
    /// day's share of a flight is a day's share of its kilometres - a straight line in latitude
    /// and longitude is longer than the flight. The map draws the route the same way.
    /// </summary>
    public static (float Latitude, float Longitude) Between((float Latitude, float Longitude) from, (float Latitude, float Longitude) to, float t)
    {
        var a = Unit(from); var b = Unit(to);
        var cos = Math.Clamp(a.X * b.X + a.Y * b.Y + a.Z * b.Z, -1f, 1f);
        var angle = MathF.Acos(cos);
        if (angle < 1e-6f) return from;
        var sin = MathF.Sin(angle);
        var wa = MathF.Sin((1f - t) * angle) / sin; var wb = MathF.Sin(t * angle) / sin;
        var x = wa * a.X + wb * b.X; var y = wa * a.Y + wb * b.Y; var z = wa * a.Z + wb * b.Z;
        return (MathF.Asin(Math.Clamp(y, -1f, 1f)) * 180f / MathF.PI, MathF.Atan2(z, x) * 180f / MathF.PI);
    }

    private static (float X, float Y, float Z) Unit((float Latitude, float Longitude) point)
    {
        var lat = point.Latitude * MathF.PI / 180f; var lon = point.Longitude * MathF.PI / 180f;
        return (MathF.Cos(lat) * MathF.Cos(lon), MathF.Sin(lat), MathF.Cos(lat) * MathF.Sin(lon));
    }

    /// <summary>The longest single flight this kind may make.</summary>
    public static float FerryKm(Campaign c, SupportTypeDefinition type)
    {
        if (type is null) return 0f;
        if (type.FerryKm > 0f) return type.FerryKm;
        var d = c.Defines;
        return Math.Clamp(type.RangeKm * d.LongRangeFerryRangeFactor, d.LongRangeFerryMinKm, MathF.Max(d.LongRangeFerryMinKm, d.LongRangeFerryMaxKm));
    }

    // ------------------------------------------------------------------ pace

    /// <summary>
    /// What one day adds to the share of a step made. A road step is a division's march - the same
    /// define, the same terrain, the same roads - times the kind's own speed; inland, where neither
    /// end touches enemy ground, the trains run at the railways' speed. A sea passage takes its
    /// distance at the transports' pace plus the days in port at both ends; a flight its distance
    /// at the relocation pace.
    /// </summary>
    internal static float PaceOf(Ground g, SupportTypeDefinition type, int from, int to, SupportMoveMode planned, out SupportMoveMode mode,
        long? sailing = null)
    {
        var c = g.Campaign;
        var d = c.Defines;
        mode = planned;
        switch (planned)
        {
            case SupportMoveMode.Sea:
            {
                // The kilometres of the water sailed, not of the line between the two ports: round
                // Europe from the Black Sea to the Baltic is seven thousand, not sixteen hundred.
                var km = SeaKm(c, from, to, sailing ?? g.Shut);
                var days = km / MathF.Max(1f, d.LongRangeSeaKmPerDay) + 2f * Math.Max(0, d.LongRangePortDays);
                return 1f / MathF.Max(1f, days);
            }
            case SupportMoveMode.Air:
            {
                var km = MathF.Max(1f, SupportCore.DistanceKm(c, from, to));
                return MathF.Max(1f, d.LongRangeAirKmPerDay) / km;
            }
            default:
            {
                var rail = !g.HostileHeld(from) && !g.BordersEnemy(from) && !g.BordersEnemy(to);
                mode = rail ? SupportMoveMode.Rail : SupportMoveMode.Land;
                var pace = d.MarchProgressPerDay * g.Map.TerrainAt(to).MovementSpeed * MovementPace.Roads(c, to) *
                           LandCrossings.MarchMultiplier(c, from, to) * type.Speed * (rail ? d.RailRedeploymentSpeed : 1f);
                return MathF.Max(0.01f, pace);
            }
        }
    }

    /// <summary>
    /// The days the route takes from where the formation is, made the way the daily pass makes
    /// them - the same pace, the same one step a day, the same carry - so the figure on the
    /// tooltip is the day the card arrives if the front holds still. Arrival plus deployment.
    /// </summary>
    internal static int DaysFor(Ground g, SupportTypeDefinition type, int from, float progress, IReadOnlyList<int> route, IReadOnlyList<int> modes,
        long? sailing = null)
    {
        var days = 0;
        var at = from;
        for (var step = 0; step < route.Count; step++)
        {
            var next = route[step];
            var planned = (SupportMoveMode)modes[step];
            // A passage already under way is sailed on the course it set out on.
            var pace = PaceOf(g, type, at, next, planned, out _, step == 0 && progress > 0f ? sailing : null);
            var guard = 0;
            do { progress += pace; days++; } while (progress < Arrived && ++guard < 10000);
            progress = planned is SupportMoveMode.Land or SupportMoveMode.Rail && step + 1 < route.Count &&
                       (SupportMoveMode)modes[step + 1] is SupportMoveMode.Land or SupportMoveMode.Rail
                ? Math.Clamp(progress - 1f, 0f, MaxCarry) : 0f;
            at = next;
        }
        return days + (route.Count > 0 ? Math.Max(0, type.DeployDays) : 0);
    }

    /// <summary>Days until a moving formation works again - the rest of the road and the deployment - for the card and the panel.</summary>
    public static int DaysLeft(Campaign c, SupportFormation f)
    {
        if (c?.ProvinceMap is null) return 0;
        if (f.Route.Count == 0) return Math.Max(0, f.DeployDaysLeft);
        if (!SupportTypeCatalog.TryGet(f.TypeId, out var type)) return 0;
        var g = GroundOf(c, f.NationId);
        if (g is null || !g.Valid(At(f))) return 0;
        if (f.RouteModes.Count != f.Route.Count) return f.Route.Count;
        return DaysFor(g, type, At(f), f.MoveProgress, f.Route, f.RouteModes, f.SeaCourseMask);
    }

    // ------------------------------------------------------------------ searches

    /// <summary>One breadth-first search over the provinces a country may drive through.</summary>
    private sealed class Search
    {
        private int[] _previous = Array.Empty<int>();
        private int[] _steps = Array.Empty<int>();
        private int[] _stamp = Array.Empty<int>();
        private int _generation;
        private readonly Queue<int> _queue = new();
        public readonly List<int> Reached = new();

        public bool Seen(int province) => province > 0 && province < _stamp.Length && _stamp[province] == _generation;
        public int Steps(int province) => Seen(province) ? _steps[province] : int.MaxValue;

        /// <summary>From <paramref name="start"/> (which may itself be lost ground: a formation
        /// leaving it) over enterable land; stops at <paramref name="target"/> when one is given.</summary>
        public void Run(Ground g, int start, int target = -1, bool corridor = false, bool stopOnFirstOwnQuiet = false)
        {
            var size = g.Map.ProvinceCount + 1;
            if (_stamp.Length < size)
            {
                _previous = new int[size]; _steps = new int[size]; _stamp = new int[size]; _generation = 0;
            }
            _generation++;
            _queue.Clear();
            Reached.Clear();
            if (!g.Valid(start)) return;
            _stamp[start] = _generation; _previous[start] = start; _steps[start] = 0;
            _queue.Enqueue(start);
            Reached.Add(start);
            while (_queue.Count > 0)
            {
                var current = _queue.Dequeue();
                if (current == target) return;
                foreach (var next in g.Map.Neighbors[current])
                {
                    if (_stamp[next] == _generation || !(g.Enterable(next) || corridor && g.Crossable(next))) continue;
                    _stamp[next] = _generation; _previous[next] = current; _steps[next] = _steps[current] + 1;
                    _queue.Enqueue(next);
                    Reached.Add(next);
                    if (stopOnFirstOwnQuiet && next != start && !g.Battles.Contains(next) &&
                        g.Enterable(next) && g.Own(next) && !g.BordersEnemy(next))
                        return;
                }
            }
        }

        /// <summary>The provinces from the start to this one, the start left out, in order.</summary>
        public void PathTo(int province, List<int> into)
        {
            var from = into.Count;
            for (var cursor = province; Seen(cursor) && _previous[cursor] != cursor; cursor = _previous[cursor]) into.Add(cursor);
            into.Reverse(from, into.Count - from);
        }

        /// <summary>The provinces from this one back toward the start, this one left out, the start included.</summary>
        public void PathBack(int province, List<int> into)
        {
            for (var cursor = province; Seen(cursor) && _previous[cursor] != cursor;)
            {
                cursor = _previous[cursor];
                into.Add(cursor);
            }
        }
    }

    [ThreadStatic] private static Search _outbound;
    [ThreadStatic] private static Search _inbound;
    [ThreadStatic] private static bool[] _coastal;
    [ThreadStatic] private static object _coastalMap;
    [ThreadStatic] private static List<(int Province, int Water)> _portsDepScratch;
    [ThreadStatic] private static List<(int Province, int Water)> _portsArrScratch;
    [ThreadStatic] private static Dictionary<int, int> _portsPerWaterScratch;
    [ThreadStatic] private static List<(float Floor, int From, int To, float Land)> _seaPairsScratch;
    [ThreadStatic] private static HashSet<int> _seaBasinsScratch;

    private static bool[] CoastalOf(ProvinceTopology map)
    {
        if (_coastal is not null && ReferenceEquals(_coastalMap, map.CacheIdentity)) return _coastal;
        var coastal = new bool[map.ProvinceCount + 1];
        foreach (var province in SeaLanes.CoastalProvinces(map))
            if (province > 0 && province <= map.ProvinceCount) coastal[province] = true;
        _coastalMap = map.CacheIdentity;
        return _coastal = coastal;
    }

    /// <summary>How many of the nearest ports on each side a sea passage is chosen from.</summary>
    private const int PortsConsidered = 24;
    /// <summary>And how many more on each other water the road reaches, past those.</summary>
    private const int PortsPerOtherWater = 6;
    /// <summary>The most courses one order plots: each is a search over the sea, and the floor
    /// that orders them is close enough that the best is almost always among the first few.</summary>
    private const int CoursesPlotted = 12;

    /// <summary>
    /// Plan the way from one province to another for this kind of formation. Fills the provinces
    /// after <paramref name="from"/> and the way each step is made; returns an English refusal
    /// template, empty when there is a way.
    /// </summary>
    internal static string Plan(Ground g, SupportTypeDefinition type, int from, int to, List<int> route, List<int> modes, out object[] args,
        bool corridor = false, bool wantArgs = true)
    {
        args = Array.Empty<object>();
        if (from == to) return "";
        var c = g.Campaign;
        if (type.Movement == SupportMoveMode.Air)
        {
            var km = SupportCore.DistanceKm(c, from, to);
            var ferry = FerryKm(c, type);
            if (km > ferry)
            {
                args = wantArgs ? new object[] { MathF.Round(km), MathF.Round(ferry) } : Array.Empty<object>();
                return RefuseFerry;
            }
            route.Add(to); modes.Add((int)SupportMoveMode.Air);
            return "";
        }

        var outbound = _outbound ??= new Search();
        outbound.Run(g, from, to, corridor);
        if (outbound.Seen(to))
        {
            var start = route.Count;
            outbound.PathTo(to, route);
            AddLandModes(g, type, from, route, start, modes);
            return "";
        }

        return PlanSeaFromExistingOutbound(g, type, from, to, outbound, route, modes, corridor);
    }

    private static string PlanSeaFromExistingOutbound(Ground g, SupportTypeDefinition type, int from, int to,
        Search outbound, List<int> route, List<int> modes, bool corridor) =>
        PlanSeaFromExistingOutbound(g, type, from, to, outbound, route, modes, corridor, out _);

    private static string PlanSeaFromExistingOutbound(Ground g, SupportTypeDefinition type, int from, int to,
        Search outbound, List<int> route, List<int> modes, bool corridor, out bool hadDepartures)
    {
        var c = g.Campaign;
        var coastal = CoastalOf(g.Map);
        var shut = g.Shut;
        var departures = Ports(c, shut, outbound, coastal, _portsDepScratch ??= new List<(int, int)>(PortsConsidered));
        hadDepartures = departures.Count > 0;
        if (!hadDepartures) return RefuseNoRoute;
        var inbound = _inbound ??= new Search();
        inbound.Run(g, to, corridor: corridor);
        var arrivals = Ports(c, shut, inbound, coastal, _portsArrScratch ??= new List<(int, int)>(PortsConsidered));
        var d = c.Defines;
        // Every pair on one water, with the days it would take if the sea were a straight line -
        // a floor under the real voyage, which is never shorter. The courses are plotted cheapest
        // floor first, and the search stops when no unplotted pair can beat the best real voyage.
        var pairs = _seaPairsScratch ??= new List<(float Floor, int From, int To, float Land)>();
        pairs.Clear();
        var seaInv = 1f / MathF.Max(1f, d.LongRangeSeaKmPerDay);
        var marchInv = 1f / MathF.Max(0.05f, d.MarchProgressPerDay);
        for (var di = 0; di < departures.Count; di++)
        {
            var (departure, water) = departures[di];
            var outSteps = outbound.Steps(departure);
            for (var ai = 0; ai < arrivals.Count; ai++)
            {
                var (arrival, arrivalWater) = arrivals[ai];
                if (arrival == departure || arrivalWater != water) continue;
                var land = (outSteps + inbound.Steps(arrival)) * marchInv;
                pairs.Add((land + SupportCore.DistanceKm(c, departure, arrival) * seaInv, departure, arrival, land));
            }
        }
        pairs.Sort(static (a, b) => a.Floor != b.Floor ? a.Floor.CompareTo(b.Floor) : a.From != b.From ? a.From.CompareTo(b.From) : a.To.CompareTo(b.To));
        var best = float.MaxValue;
        int bestFrom = -1, bestTo = -1, plotted = 0;
        for (var pi = 0; pi < pairs.Count; pi++)
        {
            var pair = pairs[pi];
            if (pair.Floor >= best || plotted >= CoursesPlotted) break;
            plotted++;
            if (CourseOf(c, pair.From, pair.To, shut) is not { } course) continue;
            var days = pair.Land + course.Total * seaInv;
            if (days >= best) continue;
            best = days; bestFrom = pair.From; bestTo = pair.To;
        }
        if (bestFrom < 0) return pairs.Count == 0 && shut != 0 && SameSea(g.Map, departures, arrivals) ? RefuseStrait : RefuseNoRoute;
        var first = route.Count;
        outbound.PathTo(bestFrom, route);
        AddLandModes(g, type, from, route, first, modes);
        route.Add(bestTo); modes.Add((int)SupportMoveMode.Sea);
        if (bestTo != to)
        {
            var landing = route.Count;
            inbound.PathBack(bestTo, route);
            AddLandModes(g, type, bestTo, route, landing, modes);
        }
        return "";
    }

    /// <summary>
    /// The harbours a passage may start or end at, nearest by road first, with the water each opens
    /// on: the nearest <see cref="PortsConsidered"/> of all, and the nearest few on every other water
    /// the road reaches. Only the nearest two dozen, and a brigade in Crimea with the Bosporus shut
    /// saw nothing but the Black Sea - its own country's Baltic ports, a long drive away, were
    /// never asked.
    /// </summary>
    private static List<(int Province, int Water)> Ports(Campaign c, long shut, Search search, bool[] coastal,
        List<(int Province, int Water)> ports)
    {
        ports.Clear();
        var perWater = _portsPerWaterScratch ??= new Dictionary<int, int>();
        perWater.Clear();
        var reached = search.Reached;
        for (var i = 0; i < reached.Count; i++)
        {
            var province = reached[i];
            if (province >= coastal.Length || !coastal[province]) continue;
            var water = SeaLanes.WaterOf(c, shut, province);
            if (water < 0) continue;
            var onThisWater = perWater.GetValueOrDefault(water);
            if (ports.Count >= PortsConsidered && onThisWater >= PortsPerOtherWater) continue;
            perWater[water] = onThisWater + 1;
            ports.Add((province, water));
        }
        return ports;
    }

    /// <summary>Whether any departure and arrival share a sea once the straits are open: the refusal then names the strait.</summary>
    private static bool SameSea(ProvinceTopology map, List<(int Province, int Water)> departures, List<(int Province, int Water)> arrivals)
    {
        var basins = _seaBasinsScratch ??= new HashSet<int>();
        basins.Clear();
        for (var i = 0; i < departures.Count; i++)
        {
            var basin = SeaLanes.HarbourBasin(map, departures[i].Province);
            if (basin >= 0) basins.Add(basin);
        }
        for (var i = 0; i < arrivals.Count; i++)
            if (basins.Contains(SeaLanes.HarbourBasin(map, arrivals[i].Province))) return true;
        return false;
    }

    private static void AddLandModes(Ground g, SupportTypeDefinition type, int from, List<int> route, int start, List<int> modes)
    {
        var at = start > 0 ? route[start - 1] : from;
        for (var index = start; index < route.Count; index++)
        {
            PaceOf(g, type, at, route[index], SupportMoveMode.Land, out var mode);
            modes.Add((int)mode);
            at = route[index];
        }
    }

    // ------------------------------------------------------------------ where it may stand

    public const string RefuseSea = "This is sea.";
    public const string RefuseDestroyed = "The province is destroyed.";
    public const string RefuseEnemy = "This ground is held by the enemy.";
    public const string RefuseAccess = "No military access: that country does not let our troops in.";
    public const string RefuseBattle = "A battle is being fought here.";
    public const string RefuseNoRoute = "No route: neither over our own ground nor through ports.";
    public const string RefuseStrait = "No route: the only way by sea runs through a strait shut to us.";
    public const string RefuseFerry = "Too far for one ferry flight: {0} km, ferry range {1} km. Shift+right-click adds a waypoint.";
    public const string RefuseForeign = "Not our formation.";
    public const string RefuseDisabled = "This mechanic is disabled in this scenario.";

    /// <summary>Why a formation of this country may not be sent to stand here; empty when it may.</summary>
    internal static string StandRefusal(Ground g, int province)
    {
        // Destroyed ground reads as water to the map (ProvinceTopology.IsWater), so it is named first.
        if (g.Valid(province) && g.Destroyed(province)) return RefuseDestroyed;
        if (!g.Valid(province) || g.Map.IsWater(province)) return RefuseSea;
        if (g.Hostile.Contains(g.Controls[province])) return RefuseEnemy;
        if (!g.Passable.Contains(g.Controls[province])) return RefuseAccess;
        if (g.Battles.Contains(province)) return RefuseBattle;
        return "";
    }

    // ------------------------------------------------------------------ the order

    /// <summary>One formation's answer to "go there": the way, how long, and what it will find.</summary>
    public sealed class RelocatePreview
    {
        public int FormationId;
        public int Destination;
        public int StateMapIndex = -1;
        /// <summary>The full route the formation will follow, from the next province on.</summary>
        public readonly List<int> Route = new();
        public readonly List<int> Modes = new();
        /// <summary>Whether the step it is making now is kept: it finishes the step before turning.</summary>
        public bool KeepsStep;
        /// <summary>Arrival plus deployment, if the front holds still.</summary>
        public int Days;
        public float BasingUsed;
        public float BasingCapacity;
        /// <summary>An English template; empty when the order is accepted.</summary>
        public string Refusal = "";
        public object[] RefusalArgs = Array.Empty<object>();
        public bool Accepted => Refusal.Length == 0;
        public string RefusalText => RefusalArgs.Length == 0 ? Refusal : string.Format(CultureInfo.InvariantCulture, Refusal, RefusalArgs);
        public bool Uses(SupportMoveMode mode) => Modes.Contains((int)mode);
    }

    /// <summary>
    /// What sending each of these formations to that province would do. Read-only: the map's
    /// right-click tooltip and the command ask the same question and get the same answer.
    /// </summary>
    public static List<RelocatePreview> PreviewRelocate(Campaign c, int issuer, IEnumerable<int> formationIds, int province, bool append = false)
    {
        var result = new List<RelocatePreview>();
        if (c?.ProvinceMap is null || formationIds is null) return result;
        var grounds = new Dictionary<int, Ground>();
        var battles = BattleProvinces(c);
        foreach (var id in formationIds.Distinct().OrderBy(id => id).Take(4096))
            result.Add(PreviewOne(c, issuer, id, province, append, grounds, battles));
        return result;
    }

    internal sealed class CachedGroundPlan
    {
        public string Refusal = "";
        public object[] Args = Array.Empty<object>();
        public readonly List<int> Route = new();
        public readonly List<int> Modes = new();
    }

    internal static RelocatePreview PreviewOne(Campaign c, int issuer, int formationId, int province, bool append,
        Dictionary<int, Ground> grounds = null, BattleSet battles = null,
        Dictionary<int, SupportFormation> byId = null, bool includeBasing = true,
        Dictionary<(int, int), CachedGroundPlan> planMemo = null) =>
        PreviewOneInto(c, new RelocatePreview(), issuer, formationId, province, append, grounds, battles, byId, includeBasing, planMemo);

    internal static RelocatePreview PreviewOneInto(Campaign c, RelocatePreview preview, int issuer, int formationId, int province, bool append,
        Dictionary<int, Ground> grounds = null, BattleSet battles = null,
        Dictionary<int, SupportFormation> byId = null, bool includeBasing = true,
        Dictionary<(int, int), CachedGroundPlan> planMemo = null,
        Stack<CachedGroundPlan> planPool = null, bool wantArgs = true)
    {
        preview.FormationId = formationId;
        preview.Destination = province;
        preview.StateMapIndex = -1;
        preview.Route.Clear();
        preview.Modes.Clear();
        preview.KeepsStep = false;
        preview.Days = 0;
        preview.BasingUsed = 0;
        preview.BasingCapacity = 0;
        preview.Refusal = "";
        preview.RefusalArgs = Array.Empty<object>();
        SupportFormation formation;
        if (byId is not null)
        {
            if (!byId.TryGetValue(formationId, out formation) || formation.NationId != issuer) formation = null;
        }
        else
        {
            formation = c.SupportFormations.Find(f => f.Id == formationId && f.NationId == issuer);
        }
        if (formation is null) { preview.Refusal = RefuseForeign; return preview; }
        if (!SupportTypeCatalog.TryGet(formation.TypeId, out var type) || !SupportCore.Enabled(c, type))
        { preview.Refusal = RefuseDisabled; return preview; }
        var g = GroundOf(c, issuer, grounds, battles);
        if (g is null) { preview.Refusal = RefuseForeign; return preview; }
        var refusal = StandRefusal(g, province);
        if (refusal.Length > 0) { preview.Refusal = refusal; return preview; }

        int origin;
        var progress = 0f;
        if (append && formation.Route.Count > 0)
        {
            // A waypoint: the new leg starts where the route now ends, and the route so far stands.
            preview.Route.AddRange(formation.Route);
            preview.Modes.AddRange(formation.RouteModes);
            preview.KeepsStep = true;
            progress = formation.MoveProgress;
            origin = formation.Route[^1];
        }
        else if (formation.Route.Count > 0 && formation.MoveProgress > 0f)
        {
            // Half-way along a road, a crossing or a flight, the column finishes the step it is on
            // and turns there: nothing jumps back to where it set out.
            preview.Route.Add(formation.Route[0]);
            preview.Modes.Add(formation.RouteModes.Count > 0 ? formation.RouteModes[0] : (int)SupportMoveMode.Land);
            preview.KeepsStep = true;
            progress = formation.MoveProgress;
            origin = formation.Route[0];
        }
        else origin = At(formation);
        if (!g.Valid(origin)) { preview.Refusal = RefuseNoRoute; return preview; }

        if (planMemo is not null && type.Movement != SupportMoveMode.Air && !preview.KeepsStep)
        {
            var key = (origin, province);
            if (planMemo.TryGetValue(key, out var cached))
            {
                if (cached.Refusal.Length > 0)
                {
                    preview.Refusal = cached.Refusal;
                    preview.RefusalArgs = cached.Args;
                    return preview;
                }
                preview.Route.AddRange(cached.Route);
                preview.Modes.AddRange(cached.Modes);
            }
            else
            {
                var planned = Plan(g, type, origin, province, preview.Route, preview.Modes, out var args, wantArgs: wantArgs);
                if (planned.Length > 0)
                {
                    var cachedPlan = planPool is { Count: > 0 } ? planPool.Pop() : new CachedGroundPlan();
                    cachedPlan.Refusal = planned;
                    cachedPlan.Args = args;
                    cachedPlan.Route.Clear();
                    cachedPlan.Modes.Clear();
                    planMemo[key] = cachedPlan;
                    preview.Refusal = planned;
                    preview.RefusalArgs = args;
                    preview.Route.Clear();
                    preview.Modes.Clear();
                    return preview;
                }
                var okPlan = planPool is { Count: > 0 } ? planPool.Pop() : new CachedGroundPlan();
                okPlan.Refusal = "";
                okPlan.Args = Array.Empty<object>();
                okPlan.Route.Clear();
                okPlan.Route.AddRange(preview.Route);
                okPlan.Modes.Clear();
                okPlan.Modes.AddRange(preview.Modes);
                planMemo[key] = okPlan;
            }
        }
        else
        {
            var planned = Plan(g, type, origin, province, preview.Route, preview.Modes, out var args, wantArgs: wantArgs);
            if (planned.Length > 0) { preview.Refusal = planned; preview.RefusalArgs = args; preview.Route.Clear(); preview.Modes.Clear(); return preview; }
        }

        preview.Days = preview.Route.Count == 0 ? (formation.DeployDaysLeft > 0 ? formation.DeployDaysLeft : 0)
            : DaysFor(g, type, At(formation), progress, preview.Route, preview.Modes, formation.SeaCourseMask);
        preview.StateMapIndex = c.ProvinceMap.ProvinceToState[province];
        if (includeBasing)
        {
            var state = c.StateByMapIndex(preview.StateMapIndex);
            preview.BasingCapacity = SupportCore.CapacityOf(c, state);
            preview.BasingUsed = SupportCore.BasingUsed(c, preview.StateMapIndex, formation.Id) + type.Basing;
        }
        return preview;
    }

    /// <summary>
    /// What "stop" means for one formation. Part-way along a step - a road, a passage, a ferry
    /// leg - it finishes that step and deploys at its end: the province, the harbour or the
    /// airfield ahead. An order to the province it last reached, which is what the button used
    /// to send, planned the way back from there, so a ship six days out turned round at the far
    /// port and sailed ten days home. Only when the province ahead may not be stood in (a battle
    /// there, the enemy's now) does it go back to the one it left. Not moving, it deploys where
    /// it stands. Read-only, like every preview.
    /// </summary>
    internal static RelocatePreview PreviewHalt(Campaign c, int issuer, int formationId,
        Dictionary<int, Ground> grounds = null, BattleSet battles = null)
    {
        var formation = c?.SupportFormations.Find(f => f.Id == formationId && f.NationId == issuer);
        if (c?.ProvinceMap is null || formation is null) return new RelocatePreview { FormationId = formationId, Refusal = RefuseForeign };
        if (formation.Route.Count > 0 && formation.MoveProgress > 0f)
        {
            var ahead = PreviewOne(c, issuer, formationId, formation.Route[0], false, grounds, battles);
            if (ahead.Accepted) return ahead;
        }
        return PreviewOne(c, issuer, formationId, At(formation), false, grounds, battles);
    }

    /// <summary>
    /// Let go of every selected id that is not one of this country's formations any more: one
    /// disbanded or destroyed, or the selection of the seat before in a hot-seat game. The map
    /// asks before it acts on a selection, so a stale one neither swallows a right-click nor
    /// moves somebody else's formations.
    /// </summary>
    public static void KeepCommandable(Campaign c, int issuer, ICollection<int> selection)
    {
        if (selection is null || selection.Count == 0) return;
        if (c is null) { selection.Clear(); return; }
        var own = new HashSet<int>();
        foreach (var f in c.SupportFormations) if (f.NationId == issuer) own.Add(f.Id);
        foreach (var id in selection.Where(id => !own.Contains(id)).ToList()) selection.Remove(id);
    }

    /// <summary>Put an accepted plan on the formation. True when anything changed.</summary>
    internal static bool Commit(Campaign c, SupportFormation formation, SupportTypeDefinition type, RelocatePreview plan)
    {
        if (!plan.Accepted) return false;
        if (plan.Route.Count == 0)
        {
            // Sent where it already stands. Deployed or deploying there: nothing to do. Stopped on
            // the road in that province, or found standing there cut off: it deploys where it is.
            if (formation.Route.Count == 0 && !formation.CutOff) return false;
            formation.Route.Clear(); formation.RouteModes.Clear(); formation.MoveProgress = 0f; formation.SeaCourseMask = 0;
            formation.CutOff = false;
            formation.BaseProvinceId = -1;
            formation.DeployDaysLeft = Math.Max(0, type.DeployDays);
            if (formation.DeployDaysLeft == 0) formation.BaseProvinceId = At(formation);
            return true;
        }
        if (!plan.KeepsStep) { formation.MoveProgress = 0f; formation.SeaCourseMask = 0; }
        formation.Route.Clear(); formation.Route.AddRange(plan.Route);
        formation.RouteModes.Clear(); formation.RouteModes.AddRange(plan.Modes);
        // Packing up is the first thing an order does: a battery limbering its guns fires nothing.
        formation.BaseProvinceId = -1;
        formation.DeployDaysLeft = 0;
        formation.CutOff = false;
        if (DiagnosticLogs.VerboseSimulation)
            DiagnosticLogs.Write("orders", $"SUPPORT_RELOCATE formation={formation.Id} nation={formation.NationId} " +
                $"from={At(formation)} to={plan.Destination} steps={plan.Route.Count} days={plan.Days}");
        return true;
    }

    // ------------------------------------------------------------------ the daily pass

    [ThreadStatic] private static List<SupportFormation> _ordered;

    private static List<SupportFormation> InIdOrder(Campaign c)
    {
        var list = _ordered ??= new List<SupportFormation>();
        InIdOrderInto(c, list);
        return list;
    }

    private static void InIdOrderInto(Campaign c, List<SupportFormation> list)
    {
        list.Clear();
        list.AddRange(c.SupportFormations);
        var sorted = true;
        for (var i = 1; i < list.Count && sorted; i++) sorted = list[i - 1].Id <= list[i].Id;
        if (!sorted) list.Sort(static (a, b) => a.Id.CompareTo(b.Id));
    }

}
