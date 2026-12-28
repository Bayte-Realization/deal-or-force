using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DealOrForce.Simulation;

public sealed partial class Army
{
    // Only the training queue establishes this provenance. Old field formations have
    // no reliable receipt, and renamed companies must keep the rules they were saved with.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecruitedMilitia;
}

public sealed partial class Defines
{
    /// <summary>The share of a militia formation's establishment its home region sends it
    /// each day as new volunteers, while the formation holds ground the nation controls.
    /// Without it a militia drained by the line it held stays a muster roll of zeroes, and
    /// the bench counts the zeroes as nobody at home. Its wounded are not these: they walk
    /// back by the rule every formation has (MilitaryOperations.ReturnWounded).</summary>
    public float MilitiaVolunteerSharePerDay { get; set; } = 0.02f;
}

/// <summary>
/// People who take up arms without being told to.
///
/// Every formation in the game until now existed because a government paid for it and
/// waited sixty days. That is most of how armies are made and none of how countries are
/// actually defended: the militia, the home guard, the territorial battalion and the men
/// who simply did not leave are a real and decisive part of why an invasion of a country
/// costs more than an invasion of a map.
///
/// What makes it worth simulating rather than granting is that it is not free and it is not
/// universal. A region raises militia in proportion to how far it thinks the state is
/// *theirs*: a region of the country's own people that lives decently and still believes in
/// the war fills a formation in weeks, and a region held down by a state it does not
/// recognise fills none at all however many people live in it. The same number that makes
/// a region rise for its government is the one that will make it rise against it.
///
/// Everything about it is in `common/militia`.
/// </summary>
public sealed class MilitiaWeights
{
    public float Base = 0.020f;
    public float PopulationPerPoint = 4_000_000f;
    public float Nationality = 1.60f;

    public float WarSupportFloor = 0.25f;
    public float WarSupport = 0.75f;

    public float StabilityFloor = 0.45f;
    public float Stability = 0.55f;

    public float ThreatFloor = 0.35f;
    public float Threat = 0.65f;

    public int PerRegion = 3;
    public int PerCountry = 40;

    public float Formation = 9_000f;
    public float PopulationPerFormation = 250_000f;
    public int StandDownDays = 30;
}

public static class MilitiaCore
{
    public const string TemplateId = "militia";

    internal static string ServiceLabel(bool recruited) =>
        Loc.Get(recruited ? "militia.standing" : "militia.local");

    internal static string ServiceName(UnitTypeDefinition type, bool recruited) =>
        type.Id == TemplateId ? Loc.Get(type.Name) + " · " + ServiceLabel(recruited) : Loc.Get(type.Name);

    internal static string ServiceTerms(bool recruited) =>
        recruited ? Loc.Get("militia.standing_terms") : Loc.Format("militia.local_terms", Weights.StandDownDays);

    public static MilitiaWeights Weights { get; private set; } = new();

    static MilitiaCore() => ResetCatalog();

    public static void ResetCatalog(List<string> errors = null)
    {
        Weights = new MilitiaWeights();
        foreach (var document in GameDataLoader.DataDocuments("common", "militia"))
            using (document)
                Merge(document.RootElement, errors);
    }

    public static void Merge(string json, List<string> errors = null)
    {
        using var document = JsonDocument.Parse(json, GameDataLoader.ForgivingJson);
        Merge(document.RootElement, errors);
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Number) continue;
            var value = entry.Value.GetSingle();
            switch (entry.Name.ToLowerInvariant())
            {
                case "base": Weights.Base = value; break;
                case "population_per_point": Weights.PopulationPerPoint = MathF.Max(1f, value); break;
                case "nationality": Weights.Nationality = value; break;
                case "war_support_floor": Weights.WarSupportFloor = value; break;
                case "war_support": Weights.WarSupport = value; break;
                case "stability_floor": Weights.StabilityFloor = value; break;
                case "stability": Weights.Stability = value; break;
                case "threat_floor": Weights.ThreatFloor = value; break;
                case "threat": Weights.Threat = value; break;
                case "per_region": Weights.PerRegion = (int)MathF.Round(value); break;
                case "per_country": Weights.PerCountry = (int)MathF.Round(value); break;
                case "formation": Weights.Formation = MathF.Max(1f, value); break;
                case "population_per_formation":
                    Weights.PopulationPerFormation = MathF.Max(1f, value);
                    break;
                case "stand_down_days": Weights.StandDownDays = (int)MathF.Round(value); break;
                default: errors?.Add($"common/militia: '{entry.Name}' is not something this game reads."); break;
            }
        }
    }

    /// <summary>The same, against a tally already taken. Used inside the day.</summary>
    private static float Threat(RegionControl control)
    {
        if (control.Provinces == 0) return 0f;
        var weights = Weights;
        // A border is not a fraction. A region with one province facing an enemy army knows
        // the enemy is there; counting the share of its provinces that do made a front-line
        // oblast read as a tenth threatened and nobody rose in two hundred days.
        var near = control.Bordered > 0 ? weights.ThreatFloor : 0f;
        return M.Clamp01(control.OccupiedShare * (weights.ThreatFloor + weights.Threat) + near);
    }

    // The stand-down and readiness passes both ask if anyone else was called
    // up. Preserve the day's roster by war id, including a co-belligerent on
    // the same side and the usual last entry for a duplicate legacy war id.
    private sealed class Roster
    {
        internal readonly Dictionary<int, List<int>> Members = new();
        internal readonly Dictionary<int, int> Standing = new();
        internal readonly Dictionary<long, int> Here = new();
        private readonly Stack<List<int>> _pool = new();
        private bool[] _active = Array.Empty<bool>();

        internal void Start(Campaign campaign)
        {
            foreach (var existing in Members.Values)
            {
                existing.Clear();
                _pool.Push(existing);
            }
            Members.Clear();
            var live = Warfare.LiveWars(campaign);
            for (var i = 0; i < live.Count; i++)
            {
                var war = live[i];
                if (war.Ended) continue;
                if (!Members.TryGetValue(war.Id, out var members))
                    Members[war.Id] = members = _pool.Count > 0 ? _pool.Pop() : new List<int>(war.BelligerentCount);
                else members.Clear();
                foreach (var id in war.Side(true)) members.Add(id);
                foreach (var id in war.Side(false)) members.Add(id);
            }
        }

        // Re-read membership on each resume. Commands between slices can add
        // allies or end a conflict without changing the map. This short-lived
        // filter only rules out absent countries. Sparse ids take the full test.
        internal void Resume(Campaign campaign)
        {
            if (_active.Length < campaign.Nations.Count) _active = new bool[campaign.Nations.Count + 64];
            else Array.Clear(_active);
            var active = _active;
            var live = Warfare.LiveWars(campaign);
            for (int i = 0; i < live.Count; i++)
            {
                var war = live[i];
                if (war.Ended) continue;
                if ((uint)war.AttackerId < (uint)active.Length) active[war.AttackerId] = true;
                if ((uint)war.DefenderId < (uint)active.Length) active[war.DefenderId] = true;
                foreach (int id in war.AttackerAllies) if ((uint)id < (uint)active.Length) active[id] = true;
                foreach (int id in war.DefenderAllies) if ((uint)id < (uint)active.Length) active[id] = true;
            }
        }

        internal bool Participating(int id) => (uint)id >= (uint)_active.Length || _active[id];
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, Roster> Rosters = new();

    private static bool HasCompanion(Campaign campaign, Nation nation, Dictionary<int, List<int>> warMembers)
    {
        var live = Warfare.LiveWars(campaign);
        for (var wi = 0; wi < live.Count; wi++)
        {
            var war = live[wi];
            if (war.Ended || !war.Involves(nation.Id)) continue;
            if (!warMembers.TryGetValue(war.Id, out var members)) continue;
            for (var mi = 0; mi < members.Count; mi++)
            {
                var otherId = members[mi];
                if (otherId != nation.Id && campaign.NationById(otherId) is not null) return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A day of it: who is rising, who has had enough, and who is going home.
    ///
    /// Loops and scratch rather than LINQ and fresh collections. This runs once a day for
    /// 261 countries against every army in the world, and a campaign day is held to 300 kB
    /// of garbage - the first draft of this spent 15 of them on counting.
    /// </summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The same day of it, yielded between armies and countries.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(MilitiaCore))) yield break;
        if (campaign?.ProvinceMap is null) yield break;

        var fighting = false;
        var liveWars = Warfare.LiveWars(campaign);
        for (var i = 0; i < liveWars.Count; i++)
            if (!liveWars[i].Ended) { fighting = true; break; }

        // Who each war is between, once for the whole day: skip allocating/populating when at peace.
        var roster = fighting ? Rosters.GetValue(campaign, static _ => new Roster()) : null;
        roster?.Start(campaign);
        var warMembers = roster?.Members;

        foreach (var _ in StandDownStages(campaign, fighting, warMembers)) yield return 0;
        if (!fighting) yield break;

        var weights = Weights;
        var standing = roster.Standing;
        var here = roster.Here;
        standing.Clear();
        here.Clear();
        var scanned = 0;
        foreach (var army in campaign.Armies)
        {
            if (++scanned % 512 == 0) yield return 0;
            if (army.TemplateId != TemplateId) continue;
            standing[army.NationId] = standing.GetValueOrDefault(army.NationId) + 1;
            var key = ((long)army.NationId << 32) | (uint)army.StateMapIndex;
            here[key] = here.GetValueOrDefault(key) + 1;
            // The militia's men are the region's own, so its losses come home: the wounded
            // walk back, and the village keeps volunteering while its ground is held. A
            // formation drained holding a line does not stay a muster roll of zeroes - it
            // fills again from home, a little each day, when there is a home to fill from.
            // Who holds the ground is written on the map in the country's map number, not its
            // place in the nation list. Comparing it with NationId compared two numberings that
            // agree for hardly any real country (France is nation 20 and map number 22), so a
            // drained militia on its own ground never filled - and one standing where a
            // coincidence of numbers made a neighbour's map number its own list number did.
            // A commissioned company fills losses from the ordinary reserve.
            if (!army.RecruitedMilitia && army.Personnel < army.MaxPersonnel && army.Personnel >= 0 &&
                campaign.NationById(army.NationId) is { } home)
            {
                // "Its ground is held" is the province's controller against the country's flag
                // on the map. It was compared with the country's place in the list of nations -
                // a different number, counted from nought where flags count from one - so the
                // two never met and no militia anywhere was ever refilled (found 16 November
                // 2026, reading for the partisan rules).
                var controls = campaign.ProvinceController;
                if (controls is not null && army.ProvinceId > 0 && army.ProvinceId < controls.Length &&
                    controls[army.ProvinceId] == (ushort)home.MapIndex)
                {
                    // A volunteer is a new man with a rifle: he is on the roll and he is fighting
                    // strength, both, the way a returning wounded man is (ReturnWounded). This took
                    // its men out of the wounded and left strength where it was, so a beaten
                    // militia read full on the roll and fought at half - and was paid back at
                    // half when stood down, and deserted against a roll it did not have. The
                    // wounded keep their places: they are coming back by their own road.
                    var establishment = (float)army.MaxPersonnel;
                    var room = army.ReplacementRoom;
                    var gain = (int)MathF.Min(room, MathF.Max(1f, establishment * campaign.Defines.MilitiaVolunteerSharePerDay));
                    if (gain > 0)
                    {
                        army.Personnel += gain;
                        army.Strength = M.Clamp01(army.Strength + gain / establishment);
                    }
                }
            }
        }

        yield return 0;
        var tick = 0;
        bool resumed = true;
        foreach (var nation in campaign.Nations)
        {
            if (++tick % 8 == 0 || Campaign.StageOverdue()) { yield return 0; resumed = true; }
            if (resumed) { roster.Resume(campaign); resumed = false; }
            if (!roster.Participating(nation.Id) || !HasCompanion(campaign, nation, warMembers))
            {
                if (nation.MilitiaReadiness.Count > 0) nation.MilitiaReadiness.Clear();
                continue;
            }

            var raised = standing.GetValueOrDefault(nation.Id);
            if (raised >= weights.PerCountry) continue;
            // What the government and its beliefs are worth, and what it has prepared: a country
            // that registered and armed its volunteers before the war raises them in days.
            var politics = PoliticsMultiplier(nation) * NationalModifiers.Factor(nation, "militia_readiness");
            if (politics <= 0f) continue;
            foreach (var state in campaign.StatesOf(nation.MapIndex))
            {
                // A village does not field a division, however frightened it is.
                if (state.Population < weights.PopulationPerFormation) continue;
                var threat = Threat(ControlTally.World(campaign, nation.MapIndex, state.MapIndex));
                if (threat <= 0.0001f) { nation.MilitiaReadiness.Remove(state.MapIndex); continue; }
                var key = ((long)nation.Id << 32) | (uint)state.MapIndex;
                if (here.GetValueOrDefault(key) >= weights.PerRegion) continue;

                var own = 1f - EconomySystem.ForeignShare(state, nation.Tag);
                var willing = MathF.Pow(M.Clamp01(own), MathF.Max(0.01f, weights.Nationality));
                var gained = weights.Base
                             * willing
                             * (weights.WarSupportFloor + weights.WarSupport * M.Clamp01(nation.WarSupport))
                             * (weights.StabilityFloor + weights.Stability * M.Clamp01(state.Stability))
                             * threat
                             * (state.Population / weights.PopulationPerPoint)
                             * politics;
                if (gained <= 0f) continue;

                var readiness = nation.MilitiaReadiness.GetValueOrDefault(state.MapIndex) + gained;
                if (readiness < 1f) { nation.MilitiaReadiness[state.MapIndex] = readiness; continue; }
                if (!Raise(campaign, nation, state))
                {
                    nation.MilitiaReadiness[state.MapIndex] = 1f;
                    continue;
                }
                nation.MilitiaReadiness[state.MapIndex] = readiness - 1f;
                here[key] = here.GetValueOrDefault(key) + 1;
                if (++raised >= weights.PerCountry) break;
            }
        }
    }

    /// <summary>
    /// What the government and what it believes are worth to a population deciding whether
    /// to fetch a rifle. Both are data; a catalogue that says nothing is worth exactly one.
    /// </summary>
    private static float PoliticsMultiplier(Nation nation) =>
        MathF.Max(0f, PoliticsCore.GovernmentOf(nation).Militia * PoliticsCore.IdeologyOf(nation).Militia);

    /// <summary>
    /// Stand a formation up outside the daily pass, for a country that has just declared
    /// itself. <see cref="SecessionCore"/> is the only caller: a state born this morning has
    /// exactly the condition the daily rules read, and the weeks they would take to answer
    /// are the weeks it may not be given.
    /// </summary>
    public static bool Found(Campaign campaign, Nation nation, ScenarioState state) =>
        campaign?.ProvinceMap is not null && campaign.FeatureEnabled("militia") && nation is not null && state is not null &&
        Raise(campaign, nation, state);

    /// <summary>
    /// Stand one formation up on ground the country still holds.
    ///
    /// It costs no manpower. That is the point of it: these are not reservists the ministry
    /// called up, they are the people who live there, and taking them out of the pool the
    /// regular army reinforces from produced the exact opposite of the intended effect -
    /// a country that raised militia and then could not replace its line divisions.
    /// </summary>
    private static bool Raise(Campaign campaign, Nation nation, ScenarioState state)
    {
        var topology = campaign.ProvinceMap;
        var control = campaign.ProvinceController;
        var flag = (ushort)nation.MapIndex;

        var (province, town) = Seat(topology, control, flag, (ushort)state.MapIndex);
        // A region entirely under the enemy raises nobody: the people are there, the ground
        // to form up on is not. That is what the partisan rule is for (Partisans), and it is
        // not this one.
        if (province <= 0) return false;

        var men = (int)Weights.Formation;
        var place = town?.Name ?? state.Name;
        if (FoundAt(campaign, nation, state, province, men, 0.45f, town) is not { } company) return false;
        LevyHarvest.Consider(campaign, nation, company);
        if (DiagnosticLogs.Enabled)
            DiagnosticLogs.Write("simulation",
                $"MILITIA_RAISED nation={nation.Tag} region={state.Name} town={place} province={province} men={men}");
        // In the country's own chronicle: a town taking up arms is news to the people whose
        // town it is, and forty of them across a world war are noise to everybody else.
        campaign.Chronicle.Record(campaign, "militia_raised", nation.Id,
            place: town is null ? state.Name : $"city.{town.Id}.name", isPublic: false);
        campaign.MarkStrategicChange();
        return true;
    }

    /// <summary>
    /// Put one militia formation on the map in a given province, with so many men and so much
    /// organisation. The daily rules stand a full one up where the region's town is; fighters
    /// coming out of hiding stand a thin one up wherever no enemy is looking (Partisans). It
    /// says nothing to anybody: who announces it, and how, is the caller's business.
    /// </summary>
    internal static Army FoundAt(Campaign campaign, Nation nation, ScenarioState state, int province, int men,
        float organisation, CityDefinition town = null)
    {
        var topology = campaign?.ProvinceMap;
        if (topology is null || nation is null || state is null || province <= 0 || province > topology.ProvinceCount ||
            men <= 0) return null;
        var establishment = (int)Weights.Formation;
        men = Math.Min(men, establishment);
        var position = topology.CenterOf(province);
        // Named for the town it stood up in - "1. Kharkiv Militia" - because that is what it
        // is; a region without a town on the map lends its own name.
        var place = town?.Name ?? state.Name;
        var suffix = " " + place + " Militia";
        var id = 0;
        var serial = 0;
        foreach (var army in campaign.Armies)
        {
            if (army.Id > id) id = army.Id;
            if (army.NationId == nation.Id && army.TemplateId == TemplateId &&
                army.Name.EndsWith(suffix, StringComparison.Ordinal)) serial++;
        }

        var raised = new Army
        {
            Id = id + 1,
            NationId = nation.Id,
            StateMapIndex = state.MapIndex,
            ProvinceId = province,
            Name = $"{serial + 1}.{suffix}",
            TemplateId = TemplateId,
            Divisions = 1,
            Personnel = men,
            MaxPersonnel = establishment,
            // It is not a trained formation and does not pretend to be. What it has is that
            // it is already where it is needed and it is not going anywhere.
            Organisation = M.Clamp01(organisation),
            Strength = M.Clamp01(men / (float)establishment),
            Equipment = 0.40f,
            Experience = 0f,
            Cohesion = 0.55f,
            SupplyLevel = 0.80f,
            Entrenchment = 0.25f,
            OrderKind = ArmyOrder.Manual,
            PlanActive = false,
            Latitude = position.Latitude,
            Longitude = position.Longitude
        };
        campaign.Armies.Add(raised);
        return raised;
    }

    /// <summary>
    /// Where a region's militia forms up: its first town the country still holds - the first
    /// as the cities are written, which is from the most prominent place down.
    ///
    /// It used to be whichever of the region's provinces the map compiler happened to number
    /// first, which put militia on offshore islands, in marshes and in the corner of the region
    /// furthest from the war. People take up arms where they live, and where they live is the
    /// towns: Kharkiv's militia is in Kharkiv. A region with no town on the map, or whose towns
    /// have all fallen, forms up in the middle of the ground it still holds.
    /// </summary>
    public static (int Province, CityDefinition Town) Seat(ProvinceTopology topology, ushort[] control,
        ushort flag, ushort region)
    {
        if (topology is null || control is null) return (-1, null);
        // The province under each city is worked out once per map (CityCatalog), so this is a
        // walk down a list of numbers rather than seven thousand look-ups on the raster.
        var cities = CityCatalog.All;
        var under = CityCatalog.ProvincesOf(topology);
        for (var index = 0; index < under.Length; index++)
        {
            var province = under[index];
            if (province <= 0 || province >= control.Length) continue;
            if (topology.ProvinceToState[province] != region || control[province] != flag) continue;
            return (province, cities[index]);
        }

        // The middle of what is still held, as a direction from the centre of the Earth, so a
        // region across the date line does not average to the far side of the planet.
        var regionProvinces = topology.ProvincesOfState(region);
        var seat = -1;
        double x = 0, y = 0, z = 0;
        for (var i = 0; i < regionProvinces.Length; i++)
        {
            var province = regionProvinces[i];
            if (province <= 0 || province >= control.Length || control[province] != flag || topology.IsWater(province))
                continue;
            var (latitude, longitude) = topology.CenterOf(province);
            var (px, py, pz) = Direction(latitude, longitude);
            x += px; y += py; z += pz;
        }
        var best = double.MinValue;
        for (var i = 0; i < regionProvinces.Length; i++)
        {
            var province = regionProvinces[i];
            if (province <= 0 || province >= control.Length || control[province] != flag || topology.IsWater(province))
                continue;
            var (latitude, longitude) = topology.CenterOf(province);
            var (px, py, pz) = Direction(latitude, longitude);
            var toward = px * x + py * y + pz * z;
            if (toward <= best) continue;
            best = toward;
            seat = province;
        }
        return (seat, null);
    }

    private static (double X, double Y, double Z) Direction(float latitude, float longitude)
    {
        var phi = latitude * Math.PI / 180.0;
        var lambda = longitude * Math.PI / 180.0;
        return (Math.Cos(phi) * Math.Cos(lambda), Math.Cos(phi) * Math.Sin(lambda), Math.Sin(phi));
    }

    /// <summary>
    /// Militia goes home. Once nothing has threatened the ground it stood up on for long
    /// enough, it dissolves - otherwise a war fought in 2026 leaves a country carrying forty
    /// free divisions in 2040. The men are not returned to any pool because they never came
    /// out of one; they go back to the region they were always in.
    /// </summary>
    private static IEnumerable<int> StandDownStages(Campaign campaign, bool fighting,
        Dictionary<int, List<int>> warMembers)
    {
        var weights = Weights;
        List<Army> going = null;
        var lastNation = -1;
        bool mobilised = false;
        var scanned = 0;
        foreach (var army in campaign.Armies)
        {
            if (++scanned % 512 == 0) yield return 0;
            if (army.TemplateId != TemplateId) continue;
            var nation = campaign.NationById(army.NationId);
            if (nation is null) continue;
            if (army.RecruitedMilitia)
            {
                nation.MilitiaQuietSince.Remove(army.Id);
                continue;
            }

            // Mobilisation is shared by a country’s units. Militia comes in runs
            // of the same country because that is the order they were raised in.
            if (army.NationId != lastNation)
            {
                mobilised = fighting && HasCompanion(campaign, nation, warMembers);
                lastNation = army.NationId;
            }

            var state = campaign.StateByMapIndex(army.StateMapIndex);

            var threatened = state is not null && nation is not null &&
                             Threat(ControlTally.World(campaign, nation.MapIndex, state.MapIndex)) > 0.0001f;
            // A new war cancels the quiet-period clock even before the enemy reaches
            // this region. Otherwise a reserve could disappear on the declaration day.
            if (mobilised || threatened || army.InBattle)
            { nation.MilitiaQuietSince.Remove(army.Id); continue; }

            if (!nation.MilitiaQuietSince.TryGetValue(army.Id, out var since))
            {
                nation.MilitiaQuietSince[army.Id] = campaign.ElapsedDays;
                continue;
            }
            if (campaign.ElapsedDays - since < weights.StandDownDays) continue;
            (going ??= new List<Army>()).Add(army);
        }
        if (going is null) yield break;

        for (var i = 0; i < going.Count; i++)
        {
            var army = going[i];
            campaign.NationById(army.NationId)?.MilitiaQuietSince.Remove(army.Id);
            campaign.Armies.Remove(army);
            if (DiagnosticLogs.Enabled) DiagnosticLogs.Write("simulation", $"MILITIA_STOOD_DOWN army={army.Id}");
            campaign.Chronicle.Record(campaign, "militia_stood_down", army.NationId, subject: army.Name, isPublic: false);
        }
        campaign.MarkStrategicChange();
    }
}
