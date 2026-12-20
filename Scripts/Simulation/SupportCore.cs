using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DealOrForce.Simulation;

/// <summary>
/// Long-range formations and foreign assistance: artillery, aircraft, drones, SAMs,
/// and the aid a country sends another country to keep it fighting.
///
/// ═══════════════════════════════════════════════════════════════════════════════
/// FOR MODDERS — the two halves of this file:
/// ═══════════════════════════════════════════════════════════════════════════════
///
/// 1. LONG-RANGE FORMATIONS → `game/common/support/*.json`
///    What a long-range formation is made of, the way common/units states a division.
///    These formations do not stand on the map - they sit at a base and reach out
///    over a radius instead. Each kind states:
///
///      range_km        how far it projects (real kilometres)
///      support_fire    contribution to friendly offence in battles inside the radius
///      air_superiority contest score: suppresses enemy long-range fire over them
///      interdiction    strips enemy protection in battles inside the radius
///      air_defence     the same suppression, but from the ground (a SAM brigade)
///      recon           what the formation can see — shown to the player, priced in
///      missions        which missions this kind may be given
///
///    Four kinds are built in: Ground (artillery), Air (aircraft), Drone, AirDefence.
///    A mod adds a kind by adding a file — nothing is compiled in, and nothing about
///    the effects is either. A formation with no support_fire is a pure air-defence
///    unit; one with no air stats is artillery.
///
/// 2. FOREIGN ASSISTANCE → `game/common/support/*.json` (the aid section)
///    What one country sends another: money, equipment, or the use of a corridor.
///    Each kind of aid states its cost to the sender, its benefit to the receiver,
///    and how visible it is to the world. A mod can add a kind of aid the same way
///    it adds a formation kind.
/// ═══════════════════════════════════════════════════════════════════════════════
/// </summary>
public enum SupportKind
{
    /// <summary>Towed guns and rocket launchers: short reach, heavy fire, no air presence.</summary>
    Ground,
    /// <summary>Crewed aircraft: long reach, contests the sky, needs the sky to survive it.</summary>
    Air,
    /// <summary>Unmanned: cheaper than aircraft, longer reach than guns, fragile over a front.</summary>
    Drone,
    /// <summary>Missiles and radar: never leaves home, and makes the enemy wish the same.</summary>
    AirDefence
}

/// <summary>One long-range formation a country owns: what it is, where it stands, what it is doing.</summary>
public sealed class SupportFormation
{
    public int Id;
    public int NationId;
    public string TypeId = "artillery_brigade";
    /// <summary>The region of the province the formation stands in - derived from <see cref="ProvinceId"/>,
    /// kept because the panel groups by it and old saves carry it.</summary>
    public int StateMapIndex;
    /// <summary>The province the range is measured from, and only while the formation is deployed
    /// there: -1 on the road, at sea, in the air, deploying or cut off. A formation that projects
    /// nothing has no point to project from.</summary>
    public int BaseProvinceId = -1;

    /// <summary>
    /// Where the formation stands now: the last province it reached. 0 in a save written before
    /// formations moved - LongRangeMovement.Settle reads the old base, or the government's seat
    /// for one that had been parked off the map, and fills it in on the first step.
    /// </summary>
    public int ProvinceId;
    /// <summary>The provinces still ahead, in order. Empty: standing.</summary>
    public List<int> Route = new();
    /// <summary>How each step of <see cref="Route"/> is made, as a <see cref="SupportMoveMode"/>, index for index.</summary>
    public List<int> RouteModes = new();
    /// <summary>0 to 1: how far along the first step of the route the formation has come.</summary>
    public float MoveProgress;
    /// <summary>
    /// The straits that were shut to its country when it put to sea on the passage it is making
    /// (SeaLanes.ShutMask), so the course it sails stays the course it set out on whatever
    /// opens or shuts behind it. 0 when it is not at sea - and in a save written before ships
    /// followed the water, which then sails the open course between the same two harbours.
    /// </summary>
    public long SeaCourseMask;
    /// <summary>Days still to go before an arrived formation works: dug in, radars up, links made.</summary>
    public int DeployDaysLeft;
    /// <summary>Standing on ground it may not stand on with no way out: visible, doing nothing, looking daily.</summary>
    public bool CutOff;
    /// <summary>Has paid the overrun loss for the ground it is standing on, so a second look at the
    /// same lost province does not charge it again. Cleared when it stands on its own side's ground.</summary>
    public bool Overrun;
    /// <summary>0 to 1: crews, airframes, barrels and readiness together. Recovers with the arms market.</summary>
    public float Strength = 1f;
    public float Experience;
    /// <summary>One of the type's missions - standby when the player has not said anything.</summary>
    public string Mission = "standby";

    /// <summary>
    /// What a formation on the "strike" mission aims at (LongRangeStrikes): "front" for the enemy's
    /// formations in the line, "logistics" for the depots and railheads that feed them, "industry"
    /// for the plants that make their shells, "energy" for the grid their cities run on. Empty
    /// leaves the choice to the formation's own staff, which picks by what it fires - glide bombs
    /// and rockets at the line, missiles at the depots, long-range drones at the grid. Empty in
    /// every save written before strikes existed, which is exactly the automatic choice.
    /// </summary>
    public string StrikeTarget = "";

    /// <summary>
    /// The region the player named as the target, or -1 to let the staff find the best one of
    /// the chosen kind inside the reach. A region that has fallen out of reach or out of enemy
    /// hands is not struck; the staff picks again and the report says why.
    /// </summary>
    public int TargetStateMapIndex = -1;
}

/// <summary>One order in training: what was asked for, where it will stand, how far along it is.</summary>
public sealed class SupportOrder
{
    public int Id;
    public int NationId;
    public int StateMapIndex;
    public string TypeId = "artillery_brigade";
    public float PaidCost;
    public int Personnel;
    public int DurationDays;
    public int TrainedDays;
    public int LastProcessedDay;
}

public sealed partial class Campaign
{
    /// <summary>The long-range forces of every country: guns, aircraft, drones and missile brigades.</summary>
    public readonly List<SupportFormation> SupportFormations = new();
    public readonly List<SupportOrder> SupportOrders = new();
    /// <summary>The same forces by nation, rebuilt each morning. A battle asks who reaches
    /// into it, and with a hundred and forty wars running the answer has to be a lookup
    /// rather than a walk of the world's whole establishment.</summary>
    public readonly Dictionary<int, List<SupportFormation>> SupportByNation = new();
    public int NextSupportId = 1;
    /// <summary>What each formation flew into today, by id: the worst sky over any battle it
    /// worked. Filled by the battles, spent by the day pass, which runs later in the same step -
    /// so it never has to survive a save.</summary>
    public readonly Dictionary<int, float> SupportExposure = new();
    /// <summary>What the long-range forces lost yesterday, for the page that shows them.</summary>
    public readonly Dictionary<int, float> SupportLossesToday = new();
}

/// <summary>One entry of common/support, in the shape its file states it in.</summary>
public sealed record SupportTypeDefinition(
    string Id,
    string Name,
    SupportKind Kind,
    string Icon,
    float RangeKm,
    float SupportFire,
    float AirSuperiority,
    float Interdiction,
    float AirDefence,
    float Recon,
    float RecruitmentCost,
    int BuildDays,
    int Personnel)
{
    public List<string> Missions { get; init; } = new();
    public string RequiredFeature { get; init; } = "";

    /// <summary>Deep-strike power of one weekly salvo at full strength (LongRangeStrikes). Zero: cannot strike.</summary>
    public float Strike { get; init; }

    /// <summary>
    /// The depot good one salvo is fired from - "Missiles", "Drones" or "Ammunition" - and how
    /// much of it a full-strength salvo takes. A formation whose depot is empty does not fire:
    /// the strike war is a war of factories as much as of launchers.
    /// </summary>
    public string Munition { get; init; } = "";
    public float MunitionPerSalvo { get; init; }

    /// <summary>
    /// 0 to 1: the share of the enemy's interception the weapon shrugs off. A ballistic missile
    /// is hard to stop, a cruise missile less so, a slow one-way drone is the easiest of all -
    /// which is why it is thrown in swarms, and why a swarm saturates a screen a few cannot.
    /// </summary>
    public float Evasion { get; init; }

    /// <summary>
    /// How the formation goes from one place to another (LongRangeMovement): "land" by road, rail
    /// and, where there is no road, by ship between ports; "air" in straight ferry legs. Guns,
    /// missile brigades and drone crews drive - a drone's launchers and ground station travel on
    /// trucks, the drone itself is not flown across half a country. Aircraft fly.
    /// </summary>
    public SupportMoveMode Movement { get; init; } = SupportMoveMode.Land;

    /// <summary>Pace against a division's march, 1 = the same column of trucks. Towed guns and radars are slower.</summary>
    public float Speed { get; init; } = 1f;

    /// <summary>Days between arriving and working: guns dug in, radars sited, links up.</summary>
    public int DeployDays { get; init; } = 1;

    /// <summary>The longest single ferry flight in km; 0 derives it from the reach (LongRangeFerryRangeFactor).</summary>
    public float FerryKm { get; init; }

    /// <summary>What the formation takes of a region's basing capacity: a battery wants a field, a wing a runway.</summary>
    public float Basing { get; init; } = 1f;
}

/// <summary>Paradox-style common/support catalogue, consumed by simulation and rendering.</summary>
public static class SupportTypeCatalog
{
    private static readonly Dictionary<string, SupportTypeDefinition> Definitions = new(StringComparer.Ordinal);
    private static volatile FrozenDictionary<string, SupportTypeDefinition> _frozen;

    private static FrozenDictionary<string, SupportTypeDefinition> Frozen =>
        _frozen ?? BuildFrozen();

    private static FrozenDictionary<string, SupportTypeDefinition> BuildFrozen()
    {
        lock (Definitions)
        {
            return _frozen ??= Definitions.ToFrozenDictionary(StringComparer.Ordinal);
        }
    }

    static SupportTypeCatalog() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        lock (Definitions)
        {
            _frozen = null;
            Definitions.Clear();
            foreach (var document in GameDataLoader.DataDocuments("common", "support"))
                using (document) Merge(document.RootElement, errors);
            _frozen = Definitions.ToFrozenDictionary(StringComparer.Ordinal);
        }
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        lock (Definitions)
        {
            _frozen = null;
            foreach (var property in root.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.Object) continue;
                if (GameDataLoader.IsRemoved(property.Value, $"common/support:{property.Name}"))
                {
                    Definitions.Remove(property.Name);
                    continue;
                }
                // Key by key, like every other catalogue: a mod that wants longer-legged rocket
                // artillery writes { "mlrs_battalion": { "range_km": 120 } } and keeps the rest.
                // Replacing the whole entry made that one line a rocket battery with no fire.
                Definitions.TryGetValue(property.Name, out var earlier);
                var next = Read(property.Name, property.Value, earlier);
                if (next is not null) Definitions[property.Name] = next;
            }
        }
    }

    public static SupportTypeDefinition Get(string id)
    {
        var map = Frozen;
        return id is not null && map.TryGetValue(id, out var definition)
            ? definition
            : map.TryGetValue("artillery_brigade", out var fallback) ? fallback : null;
    }

    public static bool TryGet(string id, out SupportTypeDefinition definition)
    {
        if (string.IsNullOrEmpty(id)) { definition = null; return false; }
        return Frozen.TryGetValue(id, out definition);
    }

    public static IEnumerable<SupportTypeDefinition> All => Definitions.Values;

    private static SupportTypeDefinition Read(string id, JsonElement value, SupportTypeDefinition earlier = null)
    {
        var name = value.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString() : earlier?.Name ?? id;
        var kind = value.TryGetProperty("kind", out var kindElement) && kindElement.ValueKind == JsonValueKind.String &&
                   Enum.TryParse<SupportKind>(kindElement.GetString().Replace("_", "").Replace("-", ""), true, out var parsed)
            ? parsed : earlier?.Kind ?? SupportKind.Ground;
        var icon = value.TryGetProperty("icon", out var iconElement) && iconElement.ValueKind == JsonValueKind.String
            ? iconElement.GetString() : earlier?.Icon ?? "artillery";
        float Number(string key, float fallback = 0f) =>
            value.TryGetProperty(key, out var element) && element.ValueKind == JsonValueKind.Number &&
            element.TryGetSingle(out var figure) ? figure : fallback;
        int Whole(string key, int fallback = 0) =>
            value.TryGetProperty(key, out var element) && element.ValueKind == JsonValueKind.Number &&
            element.TryGetInt32(out var figure) ? figure : fallback;
        var missions = earlier is not null ? new List<string>(earlier.Missions) : new List<string> { "standby" };
        if (value.TryGetProperty("missions", out var missionElement) && missionElement.ValueKind == JsonValueKind.Array)
        {
            missions = missionElement.EnumerateArray()
                .Where(entry => entry.ValueKind == JsonValueKind.String)
                .Select(entry => entry.GetString())
                .Where(entry => !string.IsNullOrWhiteSpace(entry))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (!missions.Contains("standby")) missions.Insert(0, "standby");
        }
        var definition = new SupportTypeDefinition(
            id, name, kind, icon,
            MathF.Max(1f, Number("range_km", earlier?.RangeKm ?? 45f)),
            MathF.Max(0f, Number("support_fire", earlier?.SupportFire ?? 0f)),
            MathF.Max(0f, Number("air_superiority", earlier?.AirSuperiority ?? 0f)),
            MathF.Max(0f, Number("interdiction", earlier?.Interdiction ?? 0f)),
            MathF.Max(0f, Number("air_defence", earlier?.AirDefence ?? 0f)),
            MathF.Max(0f, Number("recon", earlier?.Recon ?? 0f)),
            MathF.Max(0.05f, Number("recruitment_cost", earlier?.RecruitmentCost ?? 0.5f)),
            Math.Max(7, Whole("build_days", earlier?.BuildDays ?? 45)),
            Math.Max(100, Whole("personnel", earlier?.Personnel ?? 4500)))
        {
            Missions = missions,
            RequiredFeature = value.TryGetProperty("required_feature", out var feature) &&
                feature.ValueKind == JsonValueKind.String ? feature.GetString() : earlier?.RequiredFeature ?? "",
            Strike = MathF.Max(0f, Number("strike", earlier?.Strike ?? 0f)),
            Munition = value.TryGetProperty("munition", out var munition) && munition.ValueKind == JsonValueKind.String
                ? munition.GetString() ?? "" : earlier?.Munition ?? "",
            MunitionPerSalvo = MathF.Max(0f, Number("munition_per_salvo", earlier?.MunitionPerSalvo ?? 0f)),
            Evasion = M.Clamp01(Number("evasion", earlier?.Evasion ?? 0f)),
            // Movement defaults by kind, so a mod's new aircraft flies and its new gun drives
            // without either having to say so; a file that names it wins.
            Movement = value.TryGetProperty("movement", out var movement) && movement.ValueKind == JsonValueKind.String &&
                       Enum.TryParse<SupportMoveMode>(movement.GetString(), true, out var mode) && mode is SupportMoveMode.Land or SupportMoveMode.Air
                ? mode : earlier?.Movement ?? (kind == SupportKind.Air ? SupportMoveMode.Air : SupportMoveMode.Land),
            Speed = M.Clamp(Number("speed", earlier?.Speed ?? 1f), 0.1f, 5f),
            DeployDays = Math.Clamp(Whole("deploy_days", earlier?.DeployDays ?? (kind == SupportKind.AirDefence ? 2 : 1)), 0, 60),
            FerryKm = MathF.Max(0f, Number("ferry_km", earlier?.FerryKm ?? 0f)),
            Basing = M.Clamp(Number("basing", earlier?.Basing ?? (kind == SupportKind.Air ? 2f : 1f)), 0f, 20f)
        };
        return definition;
    }
}

/// <summary>
/// The long-range forces of the world: training, readiness, missions and the reach of
/// all of them into the land war.
///
/// Everything here runs off the campaign instance alone - no statics, no caches - so two
/// campaigns can tick side by side in one process without reading each other's notes,
/// which is the invariant the whole simulation is written under.
/// </summary>
public static class SupportCore
{
    public const string MissionStandby = "standby";
    public const string MissionCloseAirSupport = "close_air_support";
    public const string MissionAirSuperiority = "air_superiority";
    public const string MissionInterdiction = "interdiction";
    /// <summary>Deep strike: a weekly salvo at a chosen target behind the line (LongRangeStrikes).</summary>
    public const string MissionStrike = "strike";

    public static bool HasEnabledType(Campaign campaign)
    {
        if (campaign is null || !campaign.FeatureEnabled("long_range_forces")) return false;
        foreach (var type in SupportTypeCatalog.All)
            if (Enabled(campaign, type)) return true;
        return false;
    }

    public static bool Enabled(Campaign campaign, SupportTypeDefinition type) => type is not null &&
        campaign is not null && campaign.FeatureEnabled("long_range_forces") &&
        campaign.FeatureEnabled(MechanicFeatures.Of(type.Kind)) &&
        (string.IsNullOrEmpty(type.RequiredFeature) || campaign.FeatureEnabled(type.RequiredFeature));

    public static bool Enabled(Campaign campaign, string typeId)
    {
        // Inside PrepareStep the same few kinds are asked about once per formation, twice, every
        // hour: each answer is a catalogue lookup and four feature switches read by name, and
        // nothing in the step's preparation turns a switch. So the answer per kind is kept for
        // the length of that call (and only that call) - the same answer.
        if (campaign is not null && typeId is not null)
        {
            var memo = campaign.Caches.SupportEnabledMemo;
            if (memo.Active)
            {
                var entries = memo.Entries;
                for (var index = 0; index < entries.Count; index++)
                    if (string.Equals(entries[index].TypeId, typeId, StringComparison.Ordinal)) return entries[index].Enabled;
                var answer = SupportTypeCatalog.TryGet(typeId, out var known) && Enabled(campaign, known);
                entries.Add((typeId, answer));
                return answer;
            }
        }
        return SupportTypeCatalog.TryGet(typeId, out var type) && Enabled(campaign, type);
    }

    /// <summary>
    /// Rebuild the by-nation reach index, once at the top of every step.
    ///
    /// Battles resolve on the first step of a day, BEFORE the day pass that trains and
    /// reassigns the long-range forces - so an index built inside the day pass leaves a
    /// restored client fighting its first battles with an empty one while the host still
    /// holds yesterday's, which is a desync with nothing to say why. Built here instead,
    /// every step sees the same index on both sides of the wire, one step stale at most -
    /// and equally stale, which is the whole requirement.
    /// </summary>
    internal static void PrepareStep(Campaign campaign)
    {
        var stepCache = campaign.Caches.SupportStep;
        var protVer = DiplomaticRelation.ProtectorMutationVersion;
        if (stepCache.PreparedClean &&
            stepCache.PreparedDay == campaign.ElapsedDays &&
            stepCache.PreparedMapRevision == campaign.MapRevision &&
            stepCache.PreparedWarRevision == campaign.WarRevision &&
            stepCache.PreparedStrategicRevision == campaign.StrategicRevision &&
            stepCache.PreparedAllianceRevision == campaign.AllianceRevision &&
            stepCache.PreparedProtectorVersion == protVer &&
            stepCache.PreparedSupportCount == campaign.SupportFormations.Count &&
            stepCache.PreparedBattleCount == campaign.Battles.Count &&
            ReferenceEquals(stepCache.PreparedMap, campaign.ProvinceMap))
            return;

        var memo = campaign.Caches.SupportEnabledMemo;
        memo.Entries.Clear();
        memo.Active = true;
        try
        {
            var changed = SupportRepatriation.Reconcile(campaign);
            IndexReach(campaign);
            stepCache.PreparedClean = changed == 0;
            stepCache.PreparedDay = campaign.ElapsedDays;
            stepCache.PreparedMapRevision = campaign.MapRevision;
            stepCache.PreparedWarRevision = campaign.WarRevision;
            stepCache.PreparedStrategicRevision = campaign.StrategicRevision;
            stepCache.PreparedAllianceRevision = campaign.AllianceRevision;
            stepCache.PreparedProtectorVersion = DiplomaticRelation.ProtectorMutationVersion;
            stepCache.PreparedSupportCount = campaign.SupportFormations.Count;
            stepCache.PreparedBattleCount = campaign.Battles.Count;
            stepCache.PreparedMap = campaign.ProvinceMap;
        }
        finally
        {
            memo.Active = false;
            memo.Entries.Clear();
        }
    }

    public static void IndexReach(Campaign campaign)
    {
        foreach (var list in campaign.SupportByNation.Values) list.Clear();
        foreach (var formation in campaign.SupportFormations)
        {
            if (!Enabled(campaign, formation.TypeId)) continue;
            if (!campaign.SupportByNation.TryGetValue(formation.NationId, out var list))
                campaign.SupportByNation[formation.NationId] = list = new List<SupportFormation>(8);
            list.Add(formation);
        }
    }

    /// <summary>The daily pass: training completes, readiness recovers, the AI minds its missions.</summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The same support pass, yielded between its phases.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(SupportCore))) yield break;
        // Warfare can change control after the step's initial reach index.
        foreach (var _ in MeasureStage("  sup:reconcile", SupportRepatriation.ReconcileStages(campaign))) yield return 0;
        yield return 0;
        // The day's road, rail, sea and air before anything is trained or fires: a formation
        // that arrives today is deploying tonight, and one still on the road fires nothing.
        foreach (var _ in MeasureStage("  sup:advance", LongRangeMovement.AdvanceStages(campaign, skipSettle: true))) yield return 0;
        yield return 0;
        foreach (var _ in MeasureStage("  sup:train", TrainStages(campaign))) yield return 0;
        yield return 0;
        foreach (var _ in MeasureStage("  sup:expose", AirReconnaissance.ExposeStages(campaign))) yield return 0;
        yield return 0;
        // The salvos go before the day's losses are counted: an aircraft that flew into a
        // defended sky to launch is charged for it the same evening.
        foreach (var _ in MeasureStage("  sup:strikes", LongRangeStrikes.FireStages(campaign))) yield return 0;
        yield return 0;
        using (SimProfiler.Measure("  sup:attrition")) Attrition(campaign);
        yield return 0;
        foreach (var _ in MeasureStage("  sup:recover", RecoverStages(campaign))) yield return 0;
        yield return 0;
        foreach (var _ in MeasureStage("  sup:command", CommandByAirStages(campaign))) yield return 0;
        yield return 0;
        // Where the computer's formations stand, after it has decided what they fly: the same
        // relocation order a player gives, so neither side is moved by a better rule.
        foreach (var _ in MeasureStage("  sup:reposition", LongRangeMovement.RepositionStages(campaign))) yield return 0;
        yield return 0;
        foreach (var _ in MeasureStage("  sup:procure", LongRangeStrikes.ProcureStages(campaign))) yield return 0;
    }

    private static IEnumerable<int> MeasureStage(string name, IEnumerable<int> inner)
    {
        using var enumerator = inner.GetEnumerator();
        while (true)
        {
            bool more;
            using (SimProfiler.Measure(name)) more = enumerator.MoveNext();
            if (!more) break;
            yield return 0;
        }
    }

    // ------------------------------------------------------------------ the air war

    /// <summary>
    /// What a day over the front cost. Every formation that worked a battle has the worst sky
    /// it met there on its account - the enemy's fighters and missile brigades for anything
    /// that flies, their guns and strikes for the guns - and pays a share of its strength for
    /// it, saturating, so a wing thrown at a defended front melts over weeks and a wing the
    /// sky has been cleared for does not. It is what makes air superiority worth flying: the
    /// fighters overhead are what the attack aircraft are not losing.
    /// </summary>
    [ThreadStatic] private static List<SupportFormation> _attritionFormationsScratch;
    [ThreadStatic] private static float[] _attritionThreatScratch;
    [ThreadStatic] private static float[] _attritionModScratch;
    [ThreadStatic] private static float[] _attritionStrScratch;
    [ThreadStatic] private static float[] _attritionExpScratch;
    [ThreadStatic] private static float[] _attritionLossScratch;
    [ThreadStatic] private static Dictionary<int, float> _attritionModByNationScratch;

    private static void Attrition(Campaign campaign)
    {
        campaign.SupportLossesToday.Clear();
        if (campaign.SupportExposure.Count == 0) return;
        var defines = campaign.Defines;
        var memo = campaign.Caches.SupportEnabledMemo;
        memo.Entries.Clear();
        memo.Active = true;
        try
        {
            var exposed = _attritionFormationsScratch ??= new List<SupportFormation>(32);
            exposed.Clear();
            var modByNation = _attritionModByNationScratch ??= new Dictionary<int, float>(16);
            modByNation.Clear();

            var formations = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(campaign.SupportFormations);
            var nCount = formations.Length;
            for (var fi = 0; fi < nCount; fi++)
            {
                var formation = formations[fi];
                if (!campaign.SupportExposure.TryGetValue(formation.Id, out var threat) || threat <= 0f) continue;
                if (!Enabled(campaign, formation.TypeId)) continue;
                exposed.Add(formation);
            }

            var expCount = exposed.Count;
            if (expCount >= 8 &&
                Kernels.NativeKernelsLoader.EnableEconCombatDefault &&
                Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapEconCombat))
            {
                var tPackAttr = Kernels.KernelTelemetry.Begin();
                if (_attritionThreatScratch is null || _attritionThreatScratch.Length < expCount)
                {
                    var cap = Math.Max(expCount + 16, 32);
                    _attritionThreatScratch = new float[cap];
                    _attritionModScratch = new float[cap];
                    _attritionStrScratch = new float[cap];
                    _attritionExpScratch = new float[cap];
                    _attritionLossScratch = new float[cap];
                }
                for (var i = 0; i < expCount; i++)
                {
                    var f = exposed[i];
                    _attritionThreatScratch[i] = campaign.SupportExposure[f.Id];
                    if (!modByNation.TryGetValue(f.NationId, out var mf))
                        modByNation[f.NationId] = mf = NationalModifiers.Factor(campaign.NationById(f.NationId), "support_losses");
                    _attritionModScratch![i] = mf;
                    _attritionStrScratch![i] = f.Strength;
                    _attritionExpScratch![i] = f.Experience;
                }
                Kernels.KernelTelemetry.EndPack(Kernels.KernelId.SupportAttrition, tPackAttr);
                Kernels.NativeCombatSupportKernels.SupportAttritionBatch(
                    _attritionThreatScratch.AsSpan(0, expCount),
                    _attritionModScratch.AsSpan(0, expCount),
                    defines.SupportAttritionPerDay,
                    defines.SupportAttritionSaturation,
                    defines.SupportAttritionFloor,
                    _attritionStrScratch.AsSpan(0, expCount),
                    _attritionExpScratch.AsSpan(0, expCount),
                    _attritionLossScratch.AsSpan(0, expCount));
                var tApplyAttr = Kernels.KernelTelemetry.Begin();
                for (var i = 0; i < expCount; i++)
                {
                    var loss = _attritionLossScratch![i];
                    if (loss <= 0f) continue;
                    var f = exposed[i];
                    f.Strength = _attritionStrScratch![i];
                    f.Experience = _attritionExpScratch![i];
                    campaign.SupportLossesToday[f.Id] = loss;
                }
                Kernels.KernelTelemetry.EndApply(Kernels.KernelId.SupportAttrition, tApplyAttr);
            }
            else
            {
                var floor = defines.SupportAttritionFloor;
                var apd = defines.SupportAttritionPerDay;
                var sat = defines.SupportAttritionSaturation;
                for (var i = 0; i < expCount; i++)
                {
                    var formation = exposed[i];
                    var threat = campaign.SupportExposure[formation.Id];
                    if (!modByNation.TryGetValue(formation.NationId, out var mf))
                        modByNation[formation.NationId] = mf = NationalModifiers.Factor(campaign.NationById(formation.NationId), "support_losses");
                    var loss = apd * threat / (threat + sat) * mf;
                    loss = MathF.Min(loss, MathF.Max(0f, formation.Strength - floor));
                    if (loss <= 0f) continue;
                    formation.Strength -= loss;
                    campaign.SupportLossesToday[formation.Id] = loss;
                    formation.Experience = M.Clamp01(formation.Experience + loss * 0.08f);
                }
            }
            campaign.SupportExposure.Clear();
        }
        finally
        {
            memo.Active = false;
            memo.Entries.Clear();
        }
    }

    /// <summary>
    /// The sky one formation meets over a battle: for aircraft and drones the enemy's fighters and
    /// missile brigades, thinned by its own side's fighters; for guns the enemy's counter-battery
    /// fire and strikes; for a missile brigade, the strikes flown at it.
    /// </summary>
    internal static float ThreatTo(SupportTypeDefinition type, string mission, SideReach own, SideReach enemy)
    {
        switch (type.Kind)
        {
            case SupportKind.Air:
            case SupportKind.Drone:
                var sky = enemy.AirSuperiority + enemy.AirDefence * 1.3f;
                // A fighter on a sweep is the one doing the thinning; everyone else is covered by it.
                var cover = mission == MissionAirSuperiority ? 0f : own.AirSuperiority;
                var fragile = type.Kind == SupportKind.Drone ? 1.35f : 1f;
                return sky * fragile / (1f + 0.04f * cover);
            case SupportKind.AirDefence:
                return enemy.Interdiction * 0.6f;
            default:
                return enemy.Fire * 0.35f + enemy.Interdiction * 0.5f;
        }
    }

    // ------------------------------------------------------------------ training

    /// <summary>What raising one formation of this type costs this country.</summary>
    public static float CostOf(Nation nation, SupportTypeDefinition type) =>
        type.RecruitmentCost * NationalModifiers.Factor(nation, "recruitment_cost");

    /// <summary>How many days the formation takes to stand up, with the country's own speed.</summary>
    public static int BuildDaysOf(Nation nation, SupportTypeDefinition type) =>
        Math.Max(1, (int)MathF.Round(type.BuildDays / NationalModifiers.Factor(nation, "recruitment_speed")));

    /// <summary>
    /// What a region can base without crowding: a base allowance, more for every barracks, and
    /// more for every leading city its owner still holds - a city is the airfields, depots and
    /// rail yards a brigade moves into. Not a ceiling any more: going over it is allowed and
    /// paid for in readiness (<see cref="CrowdingOf"/>). One figure for everybody standing there,
    /// the owner and its allies alike.
    /// </summary>
    public static int CapacityOf(Campaign campaign, ScenarioState state)
    {
        if (state is null || campaign is null) return 0;
        var defines = campaign.Defines;
        return Math.Max(0, defines.LongRangeBasingBase +
            defines.LongRangeBasingPerBarracks * state.Buildings.GetValueOrDefault(BuildingKind.Barracks) +
            defines.LongRangeBasingPerCity * HeldCitiesOf(campaign, state));
    }

    private sealed class LeadingCityTable
    {
        public readonly int[] Under;
        public readonly int[][] ByState;
        public LeadingCityTable(int[] under, int[][] byState) { Under = under; ByState = byState; }
    }

    private static readonly ConditionalWeakTable<object, LeadingCityTable> LeadingCitiesTables = new();
    private static readonly ConditionalWeakTable<ProvinceTopology, float[][]> NeighborEdgeKmTables = new();

    private static int[][] LeadingCitiesByState(ProvinceTopology map)
    {
        var under = CityCatalog.ProvincesOf(map);
        // Cities stay on their provinces, but a peace deal can move a province
        // to a different region without replacing the topology or the city list.
        var membership = map.StateMembershipKey;
        if (LeadingCitiesTables.TryGetValue(membership, out var cached) && ReferenceEquals(cached.Under, under))
            return cached.ByState;
        var leading = Math.Min(under.Length, CityCatalog.LeadingCount);
        var provToState = map.ProvinceToState;
        var maxState = 0;
        for (var index = 0; index < leading; index++)
        {
            var province = under[index];
            if (province > 0 && province <= map.ProvinceCount && province < provToState.Length)
            {
                var s = provToState[province];
                if (s > maxState) maxState = s;
            }
        }
        var counts = new int[maxState + 1];
        for (var index = 0; index < leading; index++)
        {
            var province = under[index];
            if (province > 0 && province <= map.ProvinceCount && province < provToState.Length)
                counts[provToState[province]]++;
        }
        var byState = new int[maxState + 1][];
        for (var s = 0; s <= maxState; s++)
            if (counts[s] > 0) byState[s] = new int[counts[s]];
        Array.Clear(counts, 0, counts.Length);
        for (var index = 0; index < leading; index++)
        {
            var province = under[index];
            if (province <= 0 || province > map.ProvinceCount || province >= provToState.Length) continue;
            var s = provToState[province];
            var bucket = byState[s];
            if (bucket is not null) bucket[counts[s]++] = province;
        }
        LeadingCitiesTables.AddOrUpdate(membership, new LeadingCityTable(under, byState));
        return byState;
    }

    /// <summary>Leading cities of the region on ground its owner controls.</summary>
    public static int HeldCitiesOf(Campaign campaign, ScenarioState state)
    {
        var map = campaign?.ProvinceMap;
        if (map is null || state is null || state.NationMapIndex <= 0 || state.MapIndex <= 0) return 0;
        var byState = LeadingCitiesByState(map);
        if (state.MapIndex >= byState.Length) return 0;
        var cityProvinces = byState[state.MapIndex];
        if (cityProvinces is null || cityProvinces.Length == 0) return 0;
        var controllers = campaign.ProvinceController ?? map.ProvinceToNation;
        var owner = state.NationMapIndex;
        var held = 0;
        for (var i = 0; i < cityProvinces.Length; i++)
            if (controllers[cityProvinces[i]] == owner) held++;
        return held;
    }

    /// <summary>What one formation of this kind takes of a region's basing capacity.</summary>
    public static float BasingOf(string typeId) =>
        SupportTypeCatalog.TryGet(typeId, out var type) ? type.Basing : 1f;

    /// <summary>
    /// What is standing in a region against its capacity: every formation that has arrived there
    /// (deployed, deploying, or cut off - a column on the road through it is not based there) by
    /// its weight, and every order in training that will stand up there.
    /// </summary>
    public static float BasingUsed(Campaign campaign, int stateMapIndex, int exceptFormationId = -1)
    {
        var used = 0f;
        var formations = campaign.SupportFormations;
        for (var i = 0; i < formations.Count; i++)
        {
            var formation = formations[i];
            if (formation.Id == exceptFormationId || formation.Route.Count > 0 || !Enabled(campaign, formation.TypeId)) continue;
            if (formation.StateMapIndex != stateMapIndex) continue;
            used += BasingOf(formation.TypeId);
        }
        var orders = campaign.SupportOrders;
        for (var i = 0; i < orders.Count; i++)
        {
            var order = orders[i];
            if (order.StateMapIndex == stateMapIndex && Enabled(campaign, order.TypeId)) used += BasingOf(order.TypeId);
        }
        return used;
    }

    internal static void FillBasingUsed(Campaign campaign, Dictionary<int, float> usedByState)
    {
        usedByState.Clear();
        var formations = campaign.SupportFormations;
        for (var i = 0; i < formations.Count; i++)
        {
            var f = formations[i];
            if (f.Route.Count > 0 || !Enabled(campaign, f.TypeId)) continue;
            usedByState[f.StateMapIndex] = usedByState.GetValueOrDefault(f.StateMapIndex) + BasingOf(f.TypeId);
        }
        var orders = campaign.SupportOrders;
        for (var i = 0; i < orders.Count; i++)
        {
            var order = orders[i];
            if (Enabled(campaign, order.TypeId))
                usedByState[order.StateMapIndex] = usedByState.GetValueOrDefault(order.StateMapIndex) + BasingOf(order.TypeId);
        }
    }

    /// <summary>The readiness a crowded region still repairs: capacity / used, 1 when there is room.</summary>
    public static float CrowdingOf(float capacity, float used) =>
        used <= capacity || used <= 0f ? 1f : MathF.Max(0f, capacity) / used;

    [ThreadStatic] private static List<int> _baseCandidatesScratch;

    /// <summary>A controlled province of the region, which the range is measured from. -1 if there is none.</summary>
    public static int BaseProvinceOf(Campaign campaign, Nation nation, int stateMapIndex)
    {
        var map = campaign.ProvinceMap;
        if (nation is null || map is null) return -1;
        var controllers = campaign.ProvinceController ?? map.ProvinceToNation;
        var candidates = _baseCandidatesScratch ??= new List<int>();
        candidates.Clear();
        var held = CampaignIntel.ProvincesHeldBy(campaign, controllers, nation.MapIndex);
        var provToState = map.ProvinceToState;
        for (var i = 0; i < held.Length; i++)
        {
            var province = held[i];
            if (province > 0 && province < provToState.Length && provToState[province] == stateMapIndex)
                candidates.Add(province);
        }
        return ChooseBase(map, candidates);
    }

    /// <summary>
    /// Where a region's wings and batteries stand: on the region's main ground - the largest
    /// run of its held provinces that touch one another - at the leading city there, or at
    /// the middle of that ground when it has no city. The province nearest the centroid of
    /// all of them used to be chosen, and a region with islands off its coast has a centroid
    /// at sea: Gyeonggi's air wings stood on Yeonpyeong, a dot off the North Korean coast,
    /// and drew their reach from there.
    /// </summary>
    [ThreadStatic] private static HashSet<int> _chooseHeldScratch;
    [ThreadStatic] private static HashSet<int> _chooseSeenScratch;
    [ThreadStatic] private static Queue<int> _chooseQueueScratch;
    [ThreadStatic] private static (List<int> A, List<int> B) _choosePairScratch;
    [ThreadStatic] private static HashSet<int> _chooseOnGroundScratch;

    public static int ChooseBase(ProvinceTopology map, IReadOnlyList<int> candidates)
    {
        if (map is null || candidates is null || candidates.Count == 0) return -1;
        if (candidates.Count == 1) return candidates[0];
        var held = _chooseHeldScratch ??= new HashSet<int>();
        var seen = _chooseSeenScratch ??= new HashSet<int>();
        var queue = _chooseQueueScratch ??= new Queue<int>();
        if (_choosePairScratch.A is null)
            _choosePairScratch = (new List<int>(), new List<int>());
        var ground = _choosePairScratch.A;
        var run = _choosePairScratch.B;
        var onGround = _chooseOnGroundScratch ??= new HashSet<int>();

        held.Clear();
        for (var i = 0; i < candidates.Count; i++) held.Add(candidates[i]);
        seen.Clear();
        queue.Clear();
        ground.Clear();
        run.Clear();
        onGround.Clear();

        for (var i = 0; i < candidates.Count; i++)
        {
            var start = candidates[i];
            if (!seen.Add(start)) continue;
            run.Clear();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var province = queue.Dequeue();
                run.Add(province);
                var neighbors = map.Neighbors[province];
                for (var ni = 0; ni < neighbors.Length; ni++)
                {
                    var next = neighbors[ni];
                    if (held.Contains(next) && seen.Add(next)) queue.Enqueue(next);
                }
            }
            if (run.Count > ground.Count)
            {
                var tmp = ground;
                ground = run;
                run = tmp;
            }
        }
        // The first city written that stands on that ground, among the leading cities of the
        // list: a base is put in a city of some standing, not in the nearest hamlet.
        var under = CityCatalog.ProvincesOf(map);
        for (var i = 0; i < ground.Count; i++) onGround.Add(ground[i]);
        var leading = Math.Min(under.Length, CityCatalog.LeadingCount);
        for (var index = 0; index < leading; index++)
            if (onGround.Contains(under[index])) return under[index];
        var centre = Vector3.Zero;
        for (var i = 0; i < ground.Count; i++) centre += BaseDirection(map.CenterOf(ground[i]));
        var best = -1;
        var bestScore = float.NegativeInfinity;
        for (var i = 0; i < ground.Count; i++)
        {
            var province = ground[i];
            var score = Vector3.Dot(BaseDirection(map.CenterOf(province)), centre);
            if (score <= bestScore) continue;
            best = province;
            bestScore = score;
        }
        return best;
    }

    private static Vector3 BaseDirection((float Latitude, float Longitude) centre)
    {
        var lat = centre.Latitude * (MathF.PI / 180f);
        var lon = centre.Longitude * (MathF.PI / 180f);
        return new Vector3(MathF.Cos(lat) * MathF.Cos(lon), MathF.Sin(lat), MathF.Cos(lat) * MathF.Sin(lon));
    }

    private static IEnumerable<int> TrainStages(Campaign campaign)
    {
        if (campaign.SupportOrders.Count == 0) yield break;
        var orders = campaign.Caches.SupportPass.TrainOrders;
        orders.Clear();
        orders.AddRange(campaign.SupportOrders);
        try
        {
            for (var oi = 0; oi < orders.Count; oi++)
            {
                var order = orders[oi];
                if (!Enabled(campaign, order.TypeId)) { order.LastProcessedDay = campaign.ElapsedDays; continue; }
                if (order.LastProcessedDay >= campaign.ElapsedDays) continue;
                order.LastProcessedDay = campaign.ElapsedDays;
                var nation = campaign.NationById(order.NationId);
                if (nation is null || !SupportTypeCatalog.TryGet(order.TypeId, out var type)) { campaign.SupportOrders.Remove(order); continue; }
                // A base overrun mid-build pauses the order rather than refunding it: the
                // region is the point of the whole purchase, and the war can still turn.
                var baseProvince = BaseProvinceOf(campaign, nation, order.StateMapIndex);
                if (baseProvince <= 0) continue;
                order.TrainedDays++;
                if (order.TrainedDays < order.DurationDays) continue;
                campaign.SupportOrders.Remove(order);
                campaign.SupportFormations.Add(new SupportFormation
                {
                    Id = campaign.NextSupportId++,
                    NationId = nation.Id,
                    TypeId = order.TypeId,
                    StateMapIndex = order.StateMapIndex,
                    BaseProvinceId = baseProvince,
                    ProvinceId = baseProvince,
                    Strength = 1f,
                    Experience = 0.10f,
                    Mission = MissionStandby
                });
                campaign.MarkStrategicChange();
                DiagnosticLogs.Write("simulation",
                    $"SUPPORT_RAISED order={order.Id} nation={nation.Id} type={order.TypeId} state={order.StateMapIndex}");
                if ((oi & 15) == 15 && oi + 1 < orders.Count && Campaign.StageOverdue()) yield return 0;
            }
        }
        finally
        {
            orders.Clear();
        }
    }

    /// <summary>Readiness again, out of the arms on the national market: a wing without planes does not fly.</summary>
    private static IEnumerable<int> RecoverStages(Campaign campaign)
    {
        var formations = campaign.SupportFormations;
        if (formations.Count == 0) yield break;
        var pass = campaign.Caches.SupportPass;
        var crowding = pass.RecoverCrowding;
        var usedByState = pass.RecoverUsedByState;
        var builtCrowding = false;
        try
        {
            for (var fi = 0; fi < formations.Count; fi++)
            {
                var formation = formations[fi];
                var nation = campaign.NationById(formation.NationId);
                if (nation is null || !Enabled(campaign, formation.TypeId) || Displaced(campaign, formation)) continue;
                if (formation.Strength < 1f)
                {
                    if (!builtCrowding)
                    {
                        builtCrowding = true;
                        crowding.Clear();
                        FillBasingUsed(campaign, usedByState);
                    }
                    if (!crowding.TryGetValue(formation.StateMapIndex, out var crowded))
                    {
                        var state = campaign.StateByMapIndex(formation.StateMapIndex);
                        crowded = crowding[formation.StateMapIndex] = state is null ? 1f
                            : CrowdingOf(CapacityOf(campaign, state), usedByState.GetValueOrDefault(state.MapIndex));
                    }
                    var arms = nation.Market.TryGetValue(Commodity.Arms, out var quote) ? quote.Satisfaction : 1f;
                    var equipment = 0.50f + 0.50f * M.Clamp01(arms);
                    var resting = formation.Mission == MissionStandby ? 1.6f : 1f;
                    formation.Strength = M.Clamp01(formation.Strength +
                        campaign.Defines.SupportRegenPerDay * equipment * resting * crowded * NationalModifiers.Factor(nation, "support_recovery"));
                }
                else if (formation.Strength > 1f)
                {
                    formation.Strength = 1f;
                }
                // Experience drifts toward what the formation is doing, slowly, the way it does.
                var target = formation.Mission == MissionStandby ? 0.15f : 0.45f;
                formation.Experience = M.Lerp(formation.Experience, target, 0.002f);
                if ((fi & 31) == 31 && fi + 1 < formations.Count && Campaign.StageOverdue()) yield return 0;
            }
        }
        finally
        {
            if (builtCrowding)
            {
                crowding.Clear();
                usedByState.Clear();
            }
        }
    }

    /// <summary>The countries nobody plays get their missions minded: at war, everything that can
    /// work the front does; at peace, everything rests. Deliberately cheap and periodic - a
    /// full re-plan per day is a budget the war does not need spent on it.</summary>
    private static IEnumerable<int> CommandByAirStages(Campaign campaign)
    {
        if (campaign.ElapsedDays % 30 != 0) yield break;
        var formations = campaign.SupportFormations;
        if (formations.Count == 0) yield break;
        // Everybody on both sides, not only the two leaders: a country that joined a war kept
        // every formation it had on standby until the war ended, while still buying missiles
        // and air defence for it by the whole coalition (LongRangeStrikes.Procure).
        var pass = campaign.Caches.SupportPass;
        var wars = pass.CommandWars;
        wars.Clear();
        var openWars = Warfare.OpenWars(campaign);
        for (var wi = 0; wi < openWars.Count; wi++)
        {
            var war = openWars[wi];
            if (war.Ended) continue;
            foreach (var id in war.Side(true)) wars.Add(id);
            foreach (var id in war.Side(false)) wars.Add(id);
        }
        var enemyFlies = pass.CommandEnemyFlies;
        enemyFlies.Clear();
        try
        {
            for (var fi = 0; fi < formations.Count; fi++)
            {
                var formation = formations[fi];
                var nation = campaign.NationById(formation.NationId);
                if (!Delegation.ComputerRuns(nation, Delegation.Command)) continue;
                if (!SupportTypeCatalog.TryGet(formation.TypeId, out var type) || !Enabled(campaign, type)) continue;
                // Emergency evacuation is handled for ALL countries on every step, not
                // just for AI countries on this monthly mission-planning day.
                var atWar = wars.Contains(formation.NationId);
                // A wing worn down over the front is pulled out to recover, and goes back when it has
                // - with room between the two, so it does not flicker in and out every month.
                var resting = formation.Mission == MissionStandby;
                var fit = formation.Strength >= (resting ? 0.75f : 0.45f);
                // A formation on the road keeps the mission it will fly on arrival; only one cut off
                // with nowhere to go rests, because it has nothing to fly from.
                formation.Mission = !atWar || !fit || type.Kind == SupportKind.AirDefence || formation.CutOff
                    ? MissionStandby
                    : RoleOf(campaign, nation, type, ref enemyFlies);
                if ((fi & 31) == 31 && fi + 1 < formations.Count && Campaign.StageOverdue()) yield return 0;
            }
        }
        finally
        {
            wars.Clear();
            enemyFlies.Clear();
        }
    }

    internal static string RoleOf(Campaign campaign, Nation nation, SupportTypeDefinition type)
    {
        Dictionary<int, bool> scratch = null;
        return RoleOf(campaign, nation, type, ref scratch);
    }

    /// <summary>
    /// What a staff nobody plays does with a formation at war, by what the formation is FOR rather
    /// than by the first mission on its card - the old rule sent fighters to bomb trenches and the
    /// reconnaissance drones to shoot at them, and never fired a missile at anything.
    ///
    ///   - the eyes look: a formation built for reconnaissance flies it, because it is what makes
    ///     every strike behind it land;
    ///   - fighters sweep the sky when the enemy has anything in it, and support the battles when not;
    ///   - a weapon built to strike deep (its strike outweighs its fire) strikes, as long as the
    ///     depot holds two salvos of what it fires - an empty depot is a reason to wait, not to
    ///     fire nothing; the target is the staff's automatic choice (LongRangeStrikes.AutoTarget);
    ///   - everything else supports the battles in reach, or interdicts when it cannot.
    /// The same rule a player's "Auto" target follows, so neither side is given a better staff.
    /// </summary>
    private static string RoleOf(Campaign campaign, Nation nation, SupportTypeDefinition type, ref Dictionary<int, bool> enemyFliesCache)
    {
        if (type.Missions.Contains(AirReconnaissance.Mission) &&
            type.Recon >= campaign.Defines.ReconFullSight * 0.66f)
            return AirReconnaissance.Mission;
        if (type.Kind == SupportKind.Air && type.Missions.Contains(MissionAirSuperiority) &&
            type.AirSuperiority >= 2f * type.SupportFire)
        {
            enemyFliesCache ??= new Dictionary<int, bool>();
            if (!enemyFliesCache.TryGetValue(nation.Id, out var flies))
                enemyFliesCache[nation.Id] = flies = LongRangeStrikes.EnemyFlies(campaign, nation.Id);
            return flies ? MissionAirSuperiority
                : type.Missions.Contains(MissionCloseAirSupport) ? MissionCloseAirSupport : MissionAirSuperiority;
        }
        if (type.Missions.Contains(MissionStrike) && type.Strike > type.SupportFire)
            return LongRangeStrikes.DepotHolds(campaign, nation, type, 2f) ? MissionStrike : MissionStandby;
        return type.Missions.Contains(MissionCloseAirSupport) ? MissionCloseAirSupport
            : type.Missions.Contains(MissionInterdiction) ? MissionInterdiction
            : MissionStandby;
    }

    // ------------------------------------------------------------------ reach

    /// <summary>Great-circle kilometres between two provinces, from their centres.</summary>
    public static float DistanceKm(Campaign campaign, int fromProvince, int toProvince)
    {
        var map = campaign.ProvinceMap;
        return map is null ? float.MaxValue : DistanceKm(map, fromProvince, toProvince);
    }

    internal static float DistanceKm((float Latitude, float Longitude) from, (float Latitude, float Longitude) to)
    {
        const float Radians = MathF.PI / 180f;
        var dLat = (to.Latitude - from.Latitude) * Radians;
        var dLon = (to.Longitude - from.Longitude) * Radians;
        var sinLat = MathF.Sin(dLat * 0.5f);
        var sinLon = MathF.Sin(dLon * 0.5f);
        var haversine = sinLat * sinLat +
                        MathF.Cos(from.Latitude * Radians) * MathF.Cos(to.Latitude * Radians) * sinLon * sinLon;
        return 6371f * 2f * MathF.Asin(MathF.Min(1f, MathF.Sqrt(haversine)));
    }

    internal static bool InRangePrepared(ProvinceTopology map, SupportFormation formation, float reachKm, (float Latitude, float Longitude) targetCenter)
    {
        if (formation.BaseProvinceId <= 0 || formation.BaseProvinceId > map.ProvinceCount) return false;
        var from = map.CenterOf(formation.BaseProvinceId);
        if (MathF.Abs(from.Latitude - targetCenter.Latitude) * 111.0f > reachKm) return false;
        return DistanceKm(from, targetCenter) <= reachKm;
    }

    // 4096 entries (80 KiB of data) per calling thread, independent of world size.
    // The full key includes dimensions and both cells so a map edit or hash collision
    // cannot reuse the wrong distance. No map objects are kept alive by the cache.
    private const int DistanceCacheBits = 12;
    private readonly record struct DistanceEntry(int Width, int Height, int From, int To, float Km);
    [ThreadStatic] private static DistanceEntry[] _distanceCache;

    internal static float DistanceKm(ProvinceTopology map, int fromProvince, int toProvince)
    {
        var cells = map.ProvinceCenterCell;
        if (fromProvince <= 0 || toProvince <= 0 || fromProvince >= cells.Length || toProvince >= cells.Length)
            return DistanceKm(map.CenterOf(fromProvince), map.CenterOf(toProvince));
        var from = cells[fromProvince];
        var to = cells[toProvince];
        if (from == to) return 0f;
        var entries = _distanceCache ??= new DistanceEntry[1 << DistanceCacheBits];
        var hash = unchecked((uint)from * 2654435761u + (uint)to * 2246822519u);
        ref var entry = ref entries[hash >> (32 - DistanceCacheBits)];
        if (entry.From == from && entry.To == to && entry.Width == map.Width && entry.Height == map.Height)
            return entry.Km;
        var km = DistanceKm(map.CenterAt(fromProvince, from), map.CenterAt(toProvince, to));
        entry = new DistanceEntry(map.Width, map.Height, from, to, km);
        return km;
    }

    internal static float[][] NeighborEdgeKm(ProvinceTopology map) =>
        NeighborEdgeKmTables.GetValue(map, BuildNeighborEdgeKm);

    private static float[][] BuildNeighborEdgeKm(ProvinceTopology map)
    {
        var count = map.ProvinceCount;
        var edges = new float[count + 1][];
        edges[0] = Array.Empty<float>();
        for (var p = 1; p <= count; p++)
        {
            var neighbors = map.Neighbors[p];
            if (neighbors.Length == 0) { edges[p] = Array.Empty<float>(); continue; }
            var row = new float[neighbors.Length];
            for (var ni = 0; ni < neighbors.Length; ni++)
                row[ni] = DistanceKm(map, p, neighbors[ni]);
            edges[p] = row;
        }
        return edges;
    }

    /// <summary>
    /// Not working: on the road, at sea, in the air, deploying, cut off - or standing on ground
    /// that is neither the country's own nor a country's that lets its troops in. The formation
    /// still exists and is on the map; it projects nothing until it is deployed again. Which
    /// region the province belongs to no longer matters: a battery may stand in any province.
    /// </summary>
    public static bool Displaced(Campaign campaign, SupportFormation formation)
    {
        var map = campaign.ProvinceMap;
        if (map is null || formation.Route.Count > 0 || formation.DeployDaysLeft > 0 || formation.CutOff) return true;
        // A formation written before positions existed stands where its base was.
        var at = formation.ProvinceId > 0 ? formation.ProvinceId : formation.BaseProvinceId;
        if (at <= 0 || at > map.ProvinceCount || formation.BaseProvinceId != at || map.IsWater(at)) return true;
        var nation = campaign.NationById(formation.NationId);
        if (nation is null) return true;
        var controller = (campaign.ProvinceController ?? map.ProvinceToNation)[at];
        return controller != nation.MapIndex && !MilitaryAccess.CanEnter(campaign, nation.Id, controller);
    }

    /// <summary>
    /// How far a formation of this kind reaches: its range, plus half a province. Range is
    /// measured from the centre of the base to the centre of the target, and a province is about
    /// 65 km across - so a 45 km gun line measured that way did not reach the next province at
    /// all, while the real one fires to the edge of it.
    /// </summary>
    public static float ReachKm(Campaign campaign, SupportTypeDefinition type) =>
        type is null ? 0f : type.RangeKm + MathF.Max(0f, campaign?.Defines.LongRangeReachSlackKm ?? 0f);

    /// <summary>Whether the formation reaches a province at all: deployed, inside the reach.</summary>
    public static bool InRange(Campaign campaign, SupportFormation formation, SupportTypeDefinition type, int province)
    {
        var map = campaign.ProvinceMap;
        if (!Enabled(campaign, type) || Displaced(campaign, formation) || province <= 0 || province > map.ProvinceCount) return false;
        var reach = ReachKm(campaign, type);
        // 1 degree of latitude is ~111.19 km anywhere on Earth: reject out-of-band targets
        // before paying for spherical Sin/Cos/Asin/Sqrt in DistanceKm.
        var from = map.CenterOf(formation.BaseProvinceId);
        var to = map.CenterOf(province);
        if (MathF.Abs(from.Latitude - to.Latitude) * 111.0f > reach) return false;
        return DistanceKm(campaign, formation.BaseProvinceId, province) <= reach;
    }

    /// <summary>
    /// The province an order naming only a region goes to: the one the region's bases used to be
    /// put in (<see cref="ChooseBase"/>). Kept for the replays and network peers that still send
    /// region orders - they now travel there like any other relocation.
    /// </summary>
    public static int RegionOrderProvince(Campaign campaign, int issuer, int stateMapIndex)
    {
        var nation = campaign.NationById(issuer);
        var state = campaign.StateByMapIndex(stateMapIndex);
        if (nation is null || state is null || state.NationMapIndex != nation.MapIndex) return -1;
        return BaseProvinceOf(campaign, nation, stateMapIndex);
    }

    /// <summary>Send a formation to a region the country holds, to the province its bases used to take.</summary>
    public static string Rebase(Campaign campaign, SupportFormation formation, int stateMapIndex)
    {
        if (formation is null) return "No such formation.";
        var province = RegionOrderProvince(campaign, formation.NationId, stateMapIndex);
        if (province <= 0) return "Choose a region the country holds.";
        var order = new RelocateSupportCommand { IssuerId = formation.NationId, FormationIds = new[] { formation.Id }, ProvinceId = province };
        order.Apply(campaign);
        return order.Refusal;
    }

    // ------------------------------------------------------------------ the reach into a battle

    /// <summary>What the long-range forces of a set of nations do over one province.</summary>
    public sealed class SideReach
    {
        public float Fire;
        public float Interdiction;
        public float AirSuperiority;
        public float AirDefence;
    }

    [ThreadStatic] private static HashSet<int> _reachNationsScratch;

    /// <summary>Sum the formations of these nations that reach the province, by what they are doing.</summary>
    public static SideReach ReachOf(Campaign campaign, IEnumerable<int> nationIds, int province)
    {
        var reach = new SideReach();
        FillReachOf(campaign, nationIds, province, reach);
        return reach;
    }

    [ThreadStatic] private static List<(SupportFormation Formation, SupportTypeDefinition Type)> _reachCandidatesScratch;
    [ThreadStatic] private static float[] _reachBaseLatScratch;
    [ThreadStatic] private static float[] _reachBaseLonScratch;
    [ThreadStatic] private static float[] _reachKmScratch;
    [ThreadStatic] private static float[] _reachStrScratch;
    [ThreadStatic] private static float[] _reachExpScratch;
    [ThreadStatic] private static float[] _reachWeightOutScratch;

    internal static void FillReachOf(Campaign campaign, IEnumerable<int> nationIds, int province, SideReach reach)
    {
        reach.Fire = 0f;
        reach.Interdiction = 0f;
        reach.AirSuperiority = 0f;
        reach.AirDefence = 0f;
        var map = campaign.ProvinceMap;
        if (map is null || province <= 0 || province > map.ProvinceCount) return;
        HashSet<int> nations;
        if (nationIds is HashSet<int> existing)
        {
            nations = existing;
        }
        else
        {
            nations = _reachNationsScratch ??= new HashSet<int>();
            nations.Clear();
            foreach (var id in nationIds) nations.Add(id);
        }
        var provCenter = map.CenterOf(province);
        var slack = MathF.Max(0f, campaign.Defines.LongRangeReachSlackKm);
        var candidates = _reachCandidatesScratch ??= new List<(SupportFormation, SupportTypeDefinition)>(16);
        candidates.Clear();
        foreach (var nationId in nations)
        {
            if (!campaign.SupportByNation.TryGetValue(nationId, out var formations)) continue;
            for (var fi = 0; fi < formations.Count; fi++)
            {
                var formation = formations[fi];
                if (!SupportTypeCatalog.TryGet(formation.TypeId, out var type)) continue;
                var passive = type.Kind == SupportKind.AirDefence;
                if (!passive && formation.Mission == MissionStandby) continue;
                if (!Enabled(campaign, type) || Displaced(campaign, formation)) continue;
                candidates.Add((formation, type));
            }
        }
        var count = candidates.Count;
        if (count == 0) return;
        if (count >= 8 &&
            Kernels.NativeKernelsLoader.EnableEconCombatDefault &&
            Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapEconCombat))
        {
            var tPackReach = Kernels.KernelTelemetry.Begin();
            EnsureReachScratch(count);
            for (var i = 0; i < count; i++)
            {
                var (formation, type) = candidates[i];
                var center = map.CenterOf(formation.BaseProvinceId);
                _reachBaseLatScratch![i] = center.Latitude;
                _reachBaseLonScratch![i] = center.Longitude;
                _reachKmScratch![i] = type.RangeKm + slack;
                _reachStrScratch![i] = formation.Strength;
                _reachExpScratch![i] = formation.Experience;
            }
            Kernels.KernelTelemetry.EndPack(Kernels.KernelId.SupportReach, tPackReach);
            Kernels.NativeCombatSupportKernels.SupportReachBatch(
                provCenter.Latitude,
                provCenter.Longitude,
                _reachBaseLatScratch.AsSpan(0, count),
                _reachBaseLonScratch.AsSpan(0, count),
                _reachKmScratch.AsSpan(0, count),
                _reachStrScratch.AsSpan(0, count),
                _reachExpScratch.AsSpan(0, count),
                _reachWeightOutScratch.AsSpan(0, count));
            var tApplyReach = Kernels.KernelTelemetry.Begin();
            for (var i = 0; i < count; i++)
            {
                var weight = _reachWeightOutScratch![i];
                if (weight < 0f) continue;
                var (formation, type) = candidates[i];
                if (type.Kind == SupportKind.AirDefence)
                    reach.AirDefence += type.AirDefence * weight;
                else
                {
                    if (formation.Mission == MissionCloseAirSupport) reach.Fire += type.SupportFire * weight;
                    if (formation.Mission == MissionInterdiction) reach.Interdiction += type.Interdiction * weight;
                    if (formation.Mission == MissionAirSuperiority) reach.AirSuperiority += type.AirSuperiority * weight;
                }
            }
            Kernels.KernelTelemetry.EndApply(Kernels.KernelId.SupportReach, tApplyReach);
            return;
        }
        for (var i = 0; i < count; i++)
        {
            var (formation, type) = candidates[i];
            if (!InRangePrepared(map, formation, type.RangeKm + slack, provCenter)) continue;
            var weight = formation.Strength * (1f + formation.Experience * 0.35f);
            if (type.Kind == SupportKind.AirDefence)
                reach.AirDefence += type.AirDefence * weight;
            else
            {
                if (formation.Mission == MissionCloseAirSupport) reach.Fire += type.SupportFire * weight;
                if (formation.Mission == MissionInterdiction) reach.Interdiction += type.Interdiction * weight;
                if (formation.Mission == MissionAirSuperiority) reach.AirSuperiority += type.AirSuperiority * weight;
            }
        }
    }

    private static void EnsureReachScratch(int count)
    {
        if (_reachBaseLatScratch is not null && _reachBaseLatScratch.Length >= count) return;
        var cap = Math.Max(count + 16, 32);
        _reachBaseLatScratch = new float[cap];
        _reachBaseLonScratch = new float[cap];
        _reachKmScratch = new float[cap];
        _reachStrScratch = new float[cap];
        _reachExpScratch = new float[cap];
        _reachWeightOutScratch = new float[cap];
    }

    private static void AccumulateEngagement(
        Campaign campaign, int nationId, bool forAttacker, int province, SideReach side,
        List<(SupportFormation Formation, SupportTypeDefinition Type, bool Attacker)> present)
    {
        if (!campaign.SupportByNation.TryGetValue(nationId, out var formations)) return;
        var map = campaign.ProvinceMap;
        if (map is null || province <= 0 || province > map.ProvinceCount) return;
        var provCenter = map.CenterOf(province);
        var slack = MathF.Max(0f, campaign.Defines.LongRangeReachSlackKm);
        var candidates = _reachCandidatesScratch ??= new List<(SupportFormation, SupportTypeDefinition)>(16);
        candidates.Clear();
        for (var fi = 0; fi < formations.Count; fi++)
        {
            var formation = formations[fi];
            if (!SupportTypeCatalog.TryGet(formation.TypeId, out var type)) continue;
            var passive = type.Kind == SupportKind.AirDefence;
            if (!passive && (formation.Mission == MissionStandby || formation.Mission == MissionStrike)) continue;
            if (!Enabled(campaign, type) || Displaced(campaign, formation)) continue;
            candidates.Add((formation, type));
        }
        var count = candidates.Count;
        if (count == 0) return;
        if (count >= 8 &&
            Kernels.NativeKernelsLoader.EnableEconCombatDefault &&
            Kernels.NativeKernelsLoader.HasCapability(Kernels.NativeKernelsLoader.CapEconCombat))
        {
            var tPackReach2 = Kernels.KernelTelemetry.Begin();
            EnsureReachScratch(count);
            for (var i = 0; i < count; i++)
            {
                var (formation, type) = candidates[i];
                var center = map.CenterOf(formation.BaseProvinceId);
                _reachBaseLatScratch![i] = center.Latitude;
                _reachBaseLonScratch![i] = center.Longitude;
                _reachKmScratch![i] = type.RangeKm + slack;
                _reachStrScratch![i] = formation.Strength;
                _reachExpScratch![i] = formation.Experience;
            }
            Kernels.KernelTelemetry.EndPack(Kernels.KernelId.SupportReach, tPackReach2);
            Kernels.NativeCombatSupportKernels.SupportReachBatch(
                provCenter.Latitude,
                provCenter.Longitude,
                _reachBaseLatScratch.AsSpan(0, count),
                _reachBaseLonScratch.AsSpan(0, count),
                _reachKmScratch.AsSpan(0, count),
                _reachStrScratch.AsSpan(0, count),
                _reachExpScratch.AsSpan(0, count),
                _reachWeightOutScratch.AsSpan(0, count));
            var tApplyReach2 = Kernels.KernelTelemetry.Begin();
            for (var i = 0; i < count; i++)
            {
                var weight = _reachWeightOutScratch![i];
                if (weight < 0f) continue;
                var (formation, type) = candidates[i];
                present.Add((formation, type, forAttacker));
                if (type.Kind == SupportKind.AirDefence)
                    side.AirDefence += type.AirDefence * weight;
                else
                {
                    if (formation.Mission == MissionCloseAirSupport) side.Fire += type.SupportFire * weight;
                    if (formation.Mission == MissionInterdiction) side.Interdiction += type.Interdiction * weight;
                    if (formation.Mission == MissionAirSuperiority) side.AirSuperiority += type.AirSuperiority * weight;
                }
            }
            Kernels.KernelTelemetry.EndApply(Kernels.KernelId.SupportReach, tApplyReach2);
            return;
        }
        for (var i = 0; i < count; i++)
        {
            var (formation, type) = candidates[i];
            if (!InRangePrepared(map, formation, type.RangeKm + slack, provCenter)) continue;
            var weight = formation.Strength * (1f + formation.Experience * 0.35f);
            present.Add((formation, type, forAttacker));
            if (type.Kind == SupportKind.AirDefence)
                side.AirDefence += type.AirDefence * weight;
            else
            {
                if (formation.Mission == MissionCloseAirSupport) side.Fire += type.SupportFire * weight;
                if (formation.Mission == MissionInterdiction) side.Interdiction += type.Interdiction * weight;
                if (formation.Mission == MissionAirSuperiority) side.AirSuperiority += type.AirSuperiority * weight;
            }
        }
    }

    [ThreadStatic] private static SideReach _engAttackerScratch;
    [ThreadStatic] private static SideReach _engDefenderScratch;
    [ThreadStatic] private static List<(SupportFormation Formation, SupportTypeDefinition Type, bool Attacker)> _engPresentScratch;
    [ThreadStatic] private static HashSet<int> _engAttackerSetScratch;
    [ThreadStatic] private static HashSet<int> _engDefenderSetScratch;

    /// <summary>
    /// What the battle at a province is worth to each side's long-range forces, as the
    /// multipliers the combat resolution applies. The sums saturate - the first artillery
    /// brigade is a real help and the eleventh is a rumour - and the enemy's sky and
    /// missile brigades take their cut out of whatever the other side's aircraft managed
    /// to contribute in the first place.
    /// </summary>
    public static (float AttackerFire, float DefenderFire, float AttackerInterdict, float DefenderInterdict,
        float AttackerSupport, float DefenderSupport) Engagement(
        Campaign campaign, int province, IReadOnlyCollection<int> attackerNations, IReadOnlyCollection<int> defenderNations)
    {
        if (campaign.SupportByNation.Count == 0 || campaign.ProvinceMap is null)
            return (1f, 1f, 1f, 1f, 0f, 0f);

        // Walk ONLY the engaged nations on each side (typically 2-6 nations) instead of
        // scanning all 260 entries in SupportByNation, using ThreadStatic scratch objects.
        var attacker = _engAttackerScratch ??= new SideReach();
        var defender = _engDefenderScratch ??= new SideReach();
        attacker.Fire = attacker.Interdiction = attacker.AirSuperiority = attacker.AirDefence = 0f;
        defender.Fire = defender.Interdiction = defender.AirSuperiority = defender.AirDefence = 0f;
        var present = _engPresentScratch ??= new List<(SupportFormation, SupportTypeDefinition, bool)>(16);
        present.Clear();

        HashSet<int> attackerSet;
        if (attackerNations is HashSet<int> existingAtk) attackerSet = existingAtk;
        else
        {
            attackerSet = _engAttackerSetScratch ??= new HashSet<int>();
            attackerSet.Clear();
            foreach (var id in attackerNations) attackerSet.Add(id);
        }
        HashSet<int> defenderSet;
        if (defenderNations is HashSet<int> existingDef) defenderSet = existingDef;
        else
        {
            defenderSet = _engDefenderSetScratch ??= new HashSet<int>();
            defenderSet.Clear();
            foreach (var id in defenderNations) defenderSet.Add(id);
        }

        foreach (var nationId in attackerSet)
            AccumulateEngagement(campaign, nationId, true, province, attacker, present);
        foreach (var nationId in defenderSet)
            if (!attackerSet.Contains(nationId))
                AccumulateEngagement(campaign, nationId, false, province, defender, present);
        var defines = campaign.Defines;

        // The price of being there: each formation is charged the worst sky it met today.
        for (var pi = 0; pi < present.Count; pi++)
        {
            var (formation, type, onAttack) = present[pi];
            var threat = ThreatTo(type, formation.Mission, onAttack ? attacker : defender, onAttack ? defender : attacker);
            if (threat <= 0f) continue;
            if (!campaign.SupportExposure.TryGetValue(formation.Id, out var worst) || threat > worst)
                campaign.SupportExposure[formation.Id] = threat;
        }

        float FireBonus(SideReach side, SideReach enemy) =>
            1f + defines.MaxSupportFireBonus * side.Fire / (side.Fire + defines.SupportFireSaturation) *
                SuppressionOf(enemy);
        float SuppressionOf(SideReach enemy) =>
            1f / (1f + defines.AirSuppressionPerPoint * (enemy.AirSuperiority + enemy.AirDefence));
        float InterdictFactor(SideReach side) =>
            1f - defines.MaxSupportInterdiction * side.Interdiction / (side.Interdiction + defines.InterdictionSaturation);

        // The shown figures ride along: the battle report wants raw reach points, and a
        // second pass over the same formations for them is a price the front pays daily.
        return (
            FireBonus(attacker, defender),
            FireBonus(defender, attacker),
            InterdictFactor(defender),
            InterdictFactor(attacker),
            attacker.Fire + attacker.AirSuperiority,
            defender.Fire + defender.AirSuperiority);
    }



    // ------------------------------------------------------------------ the opening world

    /// <summary>
    /// What the world opens with. A modern country's long-range forces are not an
    /// achievement the simulation is asked to grow from nothing: the artillery exists,
    /// the air forces exist, and the campaign starts where the wars do. Scaled by the
    /// size of the economy, deterministic to the digit, spread across regions with
    /// free posts instead of silently overfilling the capital.
    /// </summary>
    private static readonly string[] InitialMajorTypes =
    {
        "fighter_wing", "fighter_wing", "attack_aircraft_wing", "strike_drone_group",
        "artillery_brigade", "artillery_brigade", "mlrs_battalion", "sam_brigade", "strike_missile_brigade"
    };
    private static readonly string[] InitialMidTypes =
    {
        "fighter_wing", "strike_drone_group", "artillery_brigade", "mlrs_battalion", "sam_brigade",
        "long_range_drone_group"
    };
    private static readonly string[] InitialSmallTypes = { "artillery_brigade", "recon_drone_group" };
    private static readonly string[] InitialTinyTypes = { "artillery_brigade" };

    public static void EnsureInitial(Campaign campaign)
    {
        if (campaign.SupportFormations.Count > 0) return;
        if (campaign.ProvinceMap is null) return;
        var map = campaign.ProvinceMap;
        var controllers = campaign.ProvinceController ?? map.ProvinceToNation;
        var held = new Dictionary<(int Nation, int State), List<int>>();
        for (var province = 1; province <= map.ProvinceCount; province++)
        {
            var key = ((int)controllers[province], (int)map.ProvinceToState[province]);
            if (key.Item1 <= 0 || key.Item2 <= 0) continue;
            if (!held.TryGetValue(key, out var list)) held[key] = list = new List<int>();
            list.Add(province);
        }
        var bases = new Dictionary<(int Nation, int State), int>(held.Count);
        foreach (var (key, list) in held)
            if (ChooseBase(map, list) is var chosen and > 0) bases[key] = chosen;
        var statesByNation = new Dictionary<int, List<ScenarioState>>(campaign.Nations.Count);
        for (var si = 0; si < campaign.States.Count; si++)
        {
            var st = campaign.States[si];
            if (!statesByNation.TryGetValue(st.NationMapIndex, out var list))
                statesByNation[st.NationMapIndex] = list = new List<ScenarioState>(4);
            list.Add(st);
        }
        foreach (var list in statesByNation.Values)
            list.Sort(static (a, b) =>
            {
                var cmp = b.Population.CompareTo(a.Population);
                return cmp != 0 ? cmp : a.MapIndex.CompareTo(b.MapIndex);
            });
        var usedByState = new Dictionary<int, float>();
        if (campaign.SupportOrders.Count > 0) FillBasingUsed(campaign, usedByState);

        var nations = campaign.Nations;
        for (var ni = 0; ni < nations.Count; ni++)
        {
            var nation = nations[ni];
            if (!statesByNation.TryGetValue(nation.MapIndex, out var states) || states.Count == 0) continue;
            // The deep-strike arm of 2024 is part of the opening world too: every large military
            // fielded cruise or ballistic missiles, and the middle powers one-way drones.
            var types = nation.Gdp >= 1000f ? InitialMajorTypes
                : nation.Gdp >= 200f ? InitialMidTypes
                : nation.Gdp >= 50f ? InitialSmallTypes
                : nation.Gdp >= 10f ? InitialTinyTypes
                : Array.Empty<string>();
            for (var ti = 0; ti < types.Length; ti++)
            {
                var typeId = types[ti];
                if (!SupportTypeCatalog.TryGet(typeId, out var type) || !Enabled(campaign, type)) continue;
                // Spread by weight within capacity, so the world opens uncrowded: a wing takes a
                // runway's worth of room, a battery a field's.
                ScenarioState state = null;
                for (var si = 0; si < states.Count; si++)
                {
                    var candidate = states[si];
                    if (usedByState.GetValueOrDefault(candidate.MapIndex) + type.Basing <= CapacityOf(campaign, candidate) &&
                        bases.ContainsKey((nation.MapIndex, candidate.MapIndex)))
                    {
                        state = candidate;
                        break;
                    }
                }
                if (state is null) break;
                var province = bases[(nation.MapIndex, state.MapIndex)];
                campaign.SupportFormations.Add(new SupportFormation
                {
                    Id = campaign.NextSupportId++,
                    NationId = nation.Id,
                    TypeId = typeId,
                    StateMapIndex = state.MapIndex,
                    BaseProvinceId = province,
                    ProvinceId = province,
                    Strength = 0.85f + 0.15f * M.Clamp01(nation.Gdp / 500f),
                    Experience = nation.Gdp >= 200f ? 0.35f : 0.20f,
                    Mission = MissionStandby
                });
                usedByState[state.MapIndex] = usedByState.GetValueOrDefault(state.MapIndex) + type.Basing;
            }
        }
    }

    /// <summary>Validate a raise order the way recruitment validates a division batch.</summary>
    public static string Validate(Campaign campaign, int issuer, int stateMapIndex, string typeId)
    {
        var nation = campaign.NationById(issuer);
        ScenarioState state = stateMapIndex > 0 ? campaign.StateByMapIndex(stateMapIndex) : null;
        if (state is null)
        {
            var states = campaign.States;
            for (var i = 0; i < states.Count; i++)
                if (states[i].MapIndex == stateMapIndex) { state = states[i]; break; }
        }
        if (nation is null || campaign.ProvinceMap is null) return "Campaign map is not ready.";
        if (state is null || state.NationMapIndex != nation.MapIndex) return "Choose an owned region to base in.";
        if (!SupportTypeCatalog.TryGet(typeId, out var type)) return "No such formation type.";
        if (!Enabled(campaign, type)) return "This mechanic is disabled in this scenario.";
        if (BaseProvinceOf(campaign, nation, stateMapIndex) <= 0) return "That region has no controlled province.";
        // The training queue is a define now, shown in the panel; a full region is not a refusal
        // any more - it is crowding, which the readiness pays for (CrowdingOf).
        var orders = campaign.SupportOrders;
        var activeOrders = 0;
        for (var i = 0; i < orders.Count; i++)
        {
            var order = orders[i];
            if (order.NationId == issuer && Enabled(campaign, order.TypeId)) activeOrders++;
        }
        if (activeOrders >= Math.Max(1, campaign.Defines.SupportTrainingSlots)) return "Training capacity reached.";
        if (nation.Treasury < CostOf(nation, type)) return "Insufficient treasury.";
        if (ServicePool.AvailableNow(campaign, nation) < type.Personnel) return "Insufficient manpower reserve.";
        return "";
    }
}

// ---------------------------------------------------------------------- the orders a player gives

public sealed class RaiseSupportCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int StateMapIndex { get; init; }
    public string TypeId { get; init; } = "artillery_brigade";
    public string Refusal { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        Refusal = SupportCore.Validate(campaign, IssuerId, StateMapIndex, TypeId);
        if (Refusal.Length > 0) return;
        var nation = campaign.NationById(IssuerId);
        var type = SupportTypeCatalog.Get(TypeId);
        var days = SupportCore.BuildDaysOf(nation, type);
        var cost = SupportCore.CostOf(nation, type);
        { var ledgerBefore = nation.Treasury; nation.Treasury -= cost; MoneyLedger.Book(nation, MoneyFlow.Military, nation.Treasury - ledgerBefore); }
        nation.ManpowerReserve -= type.Personnel;
        var id = 1;
        foreach (var order in campaign.SupportOrders) id = Math.Max(id, order.Id + 1);
        campaign.SupportOrders.Add(new SupportOrder
        {
            Id = id, NationId = IssuerId, StateMapIndex = StateMapIndex, TypeId = TypeId,
            PaidCost = cost, Personnel = type.Personnel, DurationDays = days,
            LastProcessedDay = campaign.ElapsedDays - 1
        });
        campaign.MarkStrategicChange();
    }
}

public sealed class CancelSupportOrderCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int OrderId { get; init; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var order = campaign.SupportOrders.Find(candidate =>
            candidate.Id == OrderId && candidate.NationId == IssuerId);
        if (order is null) return;
        var nation = campaign.NationById(IssuerId);
        if (nation is not null)
        {
            // The same refund a cancelled division batch gets: what is left of the money,
            // and the men whole - they have not been issued anything yet.
            { var ledgerBefore = nation.Treasury; nation.Treasury += order.PaidCost * 0.75f * (1f - order.TrainedDays / (float)order.DurationDays); MoneyLedger.Book(nation, MoneyFlow.Military, nation.Treasury - ledgerBefore); }
            nation.ManpowerReserve += order.Personnel;
        }
        campaign.SupportOrders.Remove(order);
        campaign.MarkStrategicChange();
    }
}

public sealed class SetSupportMissionCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int FormationId { get; init; }
    public string Mission { get; init; } = SupportCore.MissionStandby;
    public string Refusal { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var formation = campaign.SupportFormations.Find(candidate =>
            candidate.Id == FormationId && candidate.NationId == IssuerId);
        if (formation is null) { Refusal = "No such formation."; return; }
        if (!SupportTypeCatalog.TryGet(formation.TypeId, out var type)) return;
        if (!SupportCore.Enabled(campaign, type)) { Refusal = "This mechanic is disabled in this scenario."; return; }
        if (!type.Missions.Contains(Mission)) { Refusal = "That formation cannot fly that mission."; return; }
        formation.Mission = Mission;
        campaign.MarkStrategicChange();
    }
}

/// <summary>The old one-formation region order: now a relocation to the province its region's bases took.</summary>
public sealed class RebaseSupportCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int FormationId { get; init; }
    public int StateMapIndex { get; init; }
    public string Refusal { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var formation = campaign.SupportFormations.Find(candidate =>
            candidate.Id == FormationId && candidate.NationId == IssuerId);
        if (formation is null) { Refusal = "No such formation."; return; }
        Refusal = SupportCore.Rebase(campaign, formation, StateMapIndex);
    }
}

/// <summary>
/// The old group order by region, kept so replays and peers that send it still play: it becomes
/// one relocation of every member to the province <see cref="SupportCore.ChooseBase"/> would have
/// picked, each travelling its own way, each refusal named.
/// </summary>
public sealed class RebaseSupportGroupCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int[] FormationIds { get; init; } = Array.Empty<int>();
    public int StateMapIndex { get; init; }
    public string Refusal { get; private set; } = "";
    public int Moved { get; private set; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        Moved = 0;
        var province = SupportCore.RegionOrderProvince(campaign, IssuerId, StateMapIndex);
        if (province <= 0) { Refusal = "Choose a region the country holds."; return; }
        var order = new RelocateSupportCommand { IssuerId = IssuerId, FormationIds = FormationIds ?? Array.Empty<int>(), ProvinceId = province };
        order.Apply(campaign);
        Refusal = order.Refusal;
        Moved = order.Moved;
    }
}
