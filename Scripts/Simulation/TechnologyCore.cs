using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>What every country researches a week whatever it is: the floor under a failed state's laboratories.</summary>
    public float ResearchBasePerWeek { get; set; } = 0.5f;

    /// <summary>
    /// What its economy adds, per square root of a billion of GDP, times its literacy. The square
    /// root because research does not scale with the size of an economy: the United States
    /// out-researches Mongolia by an order of magnitude, not by three.
    /// </summary>
    public float ResearchGdpWeight { get; set; } = 0.05f;

    /// <summary>The share of GDP spent on education at which the spending neither helps research nor holds it back.</summary>
    public float ResearchEducationBaseline { get; set; } = 0.045f;

    /// <summary>How strongly spending above or below that bends research: a power of the ratio.</summary>
    public float ResearchEducationExponent { get; set; } = 0.5f;

    /// <summary>
    /// How much cheaper a technology is once the whole world has it, weighed by GDP. The second
    /// country to build something has the first one's to look at.
    /// </summary>
    public float ResearchDiffusion { get; set; } = 0.5f;
    /// <summary>Extra discount when countries across a land border already know the technology.</summary>
    public float ResearchNeighbourDiffusion { get; set; } = 0.10f;
    /// <summary>Extra discount from allies and active trade/non-aggression partners who know it.</summary>
    public float ResearchPartnerDiffusion { get; set; } = 0.12f;
    /// <summary>Floor on effective research cost, including every diffusion source.</summary>
    public float ResearchMaximumDiscount { get; set; } = 0.70f;
    /// <summary>Bonus per university per million residents; laboratories count separately.</summary>
    public float ResearchUniversityBonus { get; set; } = 0.035f;
    public float ResearchLaboratoryBonus { get; set; } = 0.075f;
    public float ResearchInstitutionBonusCap { get; set; } = 0.35f;
    /// <summary>Fraction of research pace lost when national stability reaches zero.</summary>
    public float ResearchInstabilityPenalty { get; set; } = 0.20f;

    /// <summary>How much of an unfinished project a seceding research ministry can carry away.</summary>
    public float ResearchSecessionProgressShare { get; set; } = 0.55f;
    /// <summary>Extra difficulty of retaining advanced parent technologies after secession.</summary>
    public float ResearchSecessionComplexity { get; set; } = 0.45f;

    /// <summary>
    /// Share of a week's research points spent on technologies the country is actually using.
    /// The rest still goes to the open project. Zero turns field use off.
    /// </summary>
    public const float DefaultResearchUseShare = 0.08f;

    /// <summary>
    /// Field familiarity on one known technology stops at this share of its listed cost.
    /// Zero turns field use off.
    /// </summary>
    public const float DefaultResearchUseCeiling = 0.20f;

    public float ResearchUseShare { get; set; } = DefaultResearchUseShare;
    public float ResearchUseCeiling { get; set; } = DefaultResearchUseCeiling;
}

/// <summary>One technology: what it costs, what it needs first and what it does.</summary>
public sealed class TechnologyDefinition
{
    public string Id { get; init; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "industry";
    public string Era { get; set; } = "";
    public int StageWeight { get; set; }
    public float Cost { get; set; } = 100f;
    public string Icon { get; set; } = "icon_research";
    public int? TreeColumn { get; set; }
    public int? TreeRow { get; set; }
    /// <summary>The technology's own <c>"available"</c> block (era window, dates, trigger), read by <see cref="Availability"/>; null for none.</summary>
    public AvailabilityRule Gate { get; set; }
    public List<string> Requires { get; } = new();
    public Dictionary<string, float> Effects { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The technologies a country can research (item 62), loaded from `common/technologies` the
/// layered way all content is: base game, then each enabled mod, later wins, a key at a time.
/// </summary>
public static class TechnologyCatalog
{
    /// <summary>
    /// What a technology can do, by the name its `effects` give it. Each is a share added to
    /// something the simulation already computes, summed over what a country has researched.
    /// </summary>
    public static readonly IReadOnlyList<string> EffectNames = NationalModifiers.Keys.Select(key => key.Id).ToArray();

    public static readonly IReadOnlyList<string> Categories = new[] { "industry", "society", "military", "logistics" };

    private static readonly Dictionary<string, TechnologyDefinition> ById = new(StringComparer.OrdinalIgnoreCase);
    private static List<TechnologyDefinition> _ordered = new();

    static TechnologyCatalog() => ResetCatalog();

    public static IReadOnlyList<TechnologyDefinition> All => _ordered;
    public static int Revision { get; private set; }

    public static TechnologyDefinition Of(string id) =>
        id is not null && ById.TryGetValue(id, out var definition) ? definition : null;

    public static void ResetCatalog(List<string> errors = null)
    {
        ById.Clear();
        foreach (var document in GameDataLoader.DataDocuments("common", "technologies"))
            using (document)
                Merge(document.RootElement, errors);
        Settle();
    }

    public static void Merge(JsonElement root, List<string> errors = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        foreach (var entry in root.EnumerateObject())
        {
            if (entry.Name.StartsWith("//", StringComparison.Ordinal) || entry.Value.ValueKind != JsonValueKind.Object) continue;
            if (GameDataLoader.IsRemoved(entry.Value, $"common/technologies:{entry.Name}"))
            {
                ById.Remove(entry.Name);
                continue;
            }
            if (!ById.TryGetValue(entry.Name, out var technology))
                ById[entry.Name] = technology = new TechnologyDefinition { Id = entry.Name, Name = entry.Name };
            var value = entry.Value;
            if (value.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String) technology.Name = name.GetString() ?? technology.Name;
            if (value.TryGetProperty("description", out var about) && about.ValueKind == JsonValueKind.String)
                technology.Description = about.GetString() ?? "";
            if (value.TryGetProperty("era", out var era) && era.ValueKind == JsonValueKind.String)
                technology.Era = (era.GetString() ?? "").Trim().ToLowerInvariant();
            if (value.TryGetProperty("stage_weight", out var marker))
            {
                if (marker.ValueKind == JsonValueKind.Number && marker.TryGetInt32(out int weight) && weight >= 0)
                    technology.StageWeight = weight;
                else errors?.Add($"technologies/{entry.Name}: stage_weight must be a non-negative integer.");
            }
            if (value.TryGetProperty("category", out var category) && category.ValueKind == JsonValueKind.String)
                technology.Category = (category.GetString() ?? technology.Category).Trim().ToLowerInvariant();
            if (value.TryGetProperty("cost", out var cost))
            {
                if (cost.ValueKind == JsonValueKind.Number && cost.TryGetSingle(out var points) && float.IsFinite(points) && points >= 1)
                    technology.Cost = points;
                else errors?.Add($"technologies/{entry.Name}: cost must be a finite number >= 1.");
            }
            if (value.TryGetProperty("icon", out var icon) && icon.ValueKind == JsonValueKind.String)
                technology.Icon = icon.GetString() ?? "icon_research";
            technology.TreeColumn = ReadCoordinate(value, "tree_column", technology.TreeColumn, entry.Name, errors);
            technology.TreeRow = ReadCoordinate(value, "tree_row", technology.TreeRow, entry.Name, errors);
            if (value.TryGetProperty("available", out var gate))
            {
                if (gate.ValueKind == JsonValueKind.Null) technology.Gate = null;
                else
                {
                    var rule = technology.Gate?.Clone() ?? new AvailabilityRule();
                    var gateErrors = new List<string>();
                    rule.Apply(gate, $"technologies/{entry.Name}/available", gateErrors);
                    if (gateErrors.Count == 0) technology.Gate = rule.IsEmpty ? null : rule;
                    else errors?.AddRange(gateErrors);
                }
            }
            if (value.TryGetProperty("requires", out var requires) && requires.ValueKind == JsonValueKind.Array)
            {
                technology.Requires.Clear();
                foreach (var item in requires.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        technology.Requires.Add(item.GetString().Trim());
            }
            if (value.TryGetProperty("effects", out var effects) && effects.ValueKind == JsonValueKind.Object)
            {
                technology.Effects.Clear();
                foreach (var effect in effects.EnumerateObject())
                {
                    if (effect.Value.ValueKind != JsonValueKind.Number || !effect.Value.TryGetSingle(out var share) || !float.IsFinite(share))
                    {
                        errors?.Add($"technologies/{entry.Name}: effect '{effect.Name}' must be a number.");
                        continue;
                    }
                    technology.Effects[effect.Name] = share;
                }
            }
        }
        Settle();
    }

    /// <summary>In the order a screen lists them: category, then cost, then id.</summary>
    private static int? ReadCoordinate(JsonElement value, string key, int? previous, string id, List<string> errors)
    {
        if (!value.TryGetProperty(key, out var coordinate)) return previous;
        if (coordinate.ValueKind == JsonValueKind.Null) return null;
        if (coordinate.ValueKind == JsonValueKind.Number && coordinate.TryGetInt32(out var number) && number >= 0 && number <= 128) return number;
        errors?.Add($"technologies/{id}: {key} must be null or an integer from 0 to 128.");
        return previous;
    }

    private static void Settle()
    {
        Revision++;
        _ordered = ById.Values
            .OrderBy(technology => CategoryOrder(technology.Category))
            .ThenBy(technology => technology.Cost)
            .ThenBy(technology => technology.Id, StringComparer.Ordinal)
            .ToList();
    }

    private static int CategoryOrder(string category)
    {
        for (var index = 0; index < Categories.Count; index++)
            if (string.Equals(Categories[index], category, StringComparison.OrdinalIgnoreCase)) return index;
        return Categories.Count;
    }

    /// <summary>What is wrong with the catalogue: a prerequisite that does not exist, a loop, an effect nothing reads.</summary>
    public static IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        foreach (var technology in ById.Values)
        {
            foreach (var needed in technology.Requires)
                if (!ById.ContainsKey(needed))
                    problems.Add($"{technology.Id} requires '{needed}', which is not a technology");
            foreach (var effect in technology.Effects.Keys)
                if (!EffectNames.Contains(effect, StringComparer.OrdinalIgnoreCase))
                    problems.Add($"{technology.Id}: '{effect}' is not an effect ({string.Join(", ", EffectNames)})");
            if (string.IsNullOrWhiteSpace(technology.Category))
                problems.Add($"{technology.Id}: category must not be empty");
        }
        // A loop is a technology nobody can ever research.
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool Loops(string id)
        {
            if (state.TryGetValue(id, out var seen)) return seen == 1;
            state[id] = 1;
            if (ById.TryGetValue(id, out var technology))
                foreach (var needed in technology.Requires)
                    if (Loops(needed)) return true;
            state[id] = 2;
            return false;
        }
        foreach (var id in ById.Keys)
        {
            state.Clear();
            if (Loops(id)) problems.Add($"{id} needs itself, through its prerequisites");
        }
        return problems;
    }
}

public sealed partial class Nation
{
    /// <summary>The technologies this country has, by id, in the order it got them.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(TechnologyListConverter))]
    public List<string> Technologies = new();

    /// <summary>What it is researching now; empty for nothing chosen.</summary>
    public string CurrentResearch = "";

    /// <summary>Points put into each technology so far. Switching keeps them: nothing researched is lost.</summary>
    public readonly Dictionary<string, float> ResearchProgress = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Research points gained by using a technology this country already has.
    /// Absent on an old save, and absent while the technology sits idle.
    /// </summary>
    public readonly Dictionary<string, float> TechnologyFamiliarity = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What it researched last week, for the interface.</summary>
    [JsonIgnore] public float ResearchPerWeek;

    [JsonIgnore] internal ResearchSystem.BonusCache TechnologyBonuses;

    // The list stays a list because a save keeps technologies in the order they were learned.
    // What is asked of it is membership, and that is asked a great deal: pricing one technology
    // for one country asks it of every other country, and choosing what to research next prices
    // every technology on offer - a walk of a hundred-odd names, case-folded, several million
    // times a week. The set is rebuilt whenever the list has changed underneath it.
    [JsonIgnore] private HashSet<string> _knownTechnologies;
    [JsonIgnore] private int _knownTechnologiesCount = -1;
    [JsonIgnore] private string _knownTechnologiesLast;

    public bool HasTechnology(string id)
    {
        var count = Technologies.Count;
        if (count == 0 || id is null) return false;
        var last = Technologies[count - 1];
        if (_knownTechnologies is null || _knownTechnologiesCount != count ||
            !ReferenceEquals(_knownTechnologiesLast, last))
        {
            _knownTechnologies ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _knownTechnologies.Clear();
            foreach (var known in Technologies) _knownTechnologies.Add(known);
            _knownTechnologiesCount = count;
            _knownTechnologiesLast = last;
        }
        return _knownTechnologies.Contains(id);
    }
}

/// <summary>
/// Research (item 62): points a week from a country's economy, literacy and schools, spent on
/// one technology at a time, and technologies that each add a share to something the
/// simulation already works out - output, research itself, attack, defence, marching and supply.
///
/// A country nobody plays chooses for itself; so does a player's ministry when the player has
/// not, so a week's research is never thrown away. Diffusion keeps the world connected:
/// global adoption, neighbours and formal partners each lower a discovery's remaining cost.
/// </summary>
public static partial class ResearchSystem
{
    public readonly record struct DiffusionBreakdown(float World, float Neighbours, float Partners, float Total, float EffectiveCost);

    // Keep a private, immutable set of totals for readers asking about
    // deterrence during another country's choice. Only unregistered script
    // effects need a separate dictionary. Names and insertion order of grants
    // have the same meaning as in the direct, case-insensitive sum.
    internal sealed class BonusCache
    {
        private readonly float[] _totals = new float[NationalModifiers.Keys.Count];
        private readonly Dictionary<string, float> _other;
        private readonly int _learned, _revision;

        internal BonusCache(Nation nation)
        {
            _learned = nation.Technologies.Count;
            _revision = TechnologyCatalog.Revision;
            foreach (var id in nation.Technologies)
                if (TechnologyCatalog.Of(id) is { } technology)
                    foreach (var (name, share) in technology.Effects)
                    {
                        var slot = NationalModifiers.SlotIndex(name);
                        if (slot >= 0) _totals[slot] += share;
                        else
                        {
                            _other ??= new(StringComparer.OrdinalIgnoreCase);
                            _other[name] = _other.GetValueOrDefault(name) + share;
                        }
                    }
        }

        internal bool Current(Nation nation) =>
            _learned == nation.Technologies.Count && _revision == TechnologyCatalog.Revision;

        internal float Get(string effect)
        {
            var slot = NationalModifiers.SlotIndex(effect);
            return slot >= 0 ? _totals[slot] : _other?.GetValueOrDefault(effect) ?? 0f;
        }
    }

    /// <summary>What a country's technologies add to one effect, summed. Cached until it learns another.</summary>
    public static float Bonus(Nation nation, string effect)
    {
        if (nation is null || nation.Technologies.Count == 0) return 0f;
        var bonuses = System.Threading.Volatile.Read(ref nation.TechnologyBonuses);
        if (bonuses is null || !bonuses.Current(nation))
        {
            bonuses = new BonusCache(nation);
            System.Threading.Volatile.Write(ref nation.TechnologyBonuses, bonuses);
        }
        return bonuses.Get(effect);
    }

    /// <summary>Whether a country may start this one: it exists, it is not had yet, and what it needs is.</summary>
    public static bool Available(Nation nation, TechnologyDefinition technology)
    {
        if (nation is null || technology is null || nation.HasTechnology(technology.Id)) return false;
        var requires = technology.Requires;
        for (var i = 0; i < requires.Count; i++)
            if (!nation.HasTechnology(requires[i])) return false;
        return true;
    }

    /// <summary>
    /// Whether a country may start this one in this world: its prerequisites are had (<see cref="Available(Nation, TechnologyDefinition)"/>)
    /// and <see cref="Availability"/> lets it have it. The one question the player's command, the research screen,
    /// the computer's choice and the alerts all ask. With no campaign the world's era is not known and only the
    /// prerequisites count.
    /// </summary>
    public static bool Available(Campaign campaign, Nation nation, TechnologyDefinition technology) =>
        Available(nation, technology) && (campaign is null || Availability.Allowed(campaign, nation, technology));

    /// <summary>Why a country may not start this one, in words; "" when it may.</summary>
    public static string Refusal(Campaign campaign, Nation nation, TechnologyDefinition technology)
    {
        if (nation is null || technology is null) return Loc.Get("Unknown technology.");
        if (nation.HasTechnology(technology.Id)) return Loc.Get("Already researched.");
        foreach (var needed in technology.Requires)
            if (!nation.HasTechnology(needed))
                return Loc.Format("Requires technology: {0}.", Loc.Get(TechnologyCatalog.Of(needed)?.Name ?? needed));
        return campaign is null ? "" : Availability.Refusal(campaign, nation, technology);
    }

    [ThreadStatic] private static List<TechnologyDefinition> _availableTechScratch;

    public static IEnumerable<TechnologyDefinition> AvailableTo(Nation nation)
    {
        var all = TechnologyCatalog.All;
        var list = new List<TechnologyDefinition>();
        for (var i = 0; i < all.Count; i++)
            if (Available(nation, all[i])) list.Add(all[i]);
        return list;
    }

    /// <summary>What a country may start in this world, <see cref="Availability"/> included.</summary>
    public static IEnumerable<TechnologyDefinition> AvailableTo(Campaign campaign, Nation nation)
    {
        var list = new List<TechnologyDefinition>();
        FillAvailableTo(campaign, nation, list);
        return list;
    }

    private static void FillAvailableTo(Campaign campaign, Nation nation, List<TechnologyDefinition> into)
    {
        into.Clear();
        var all = TechnologyCatalog.All;
        for (var i = 0; i < all.Count; i++)
            if (Available(campaign, nation, all[i])) into.Add(all[i]);
    }

    /// <summary>
    /// What a country's universities and laboratories multiply its research by: one, plus each
    /// one's bonus per million residents, to a cap. <paramref name="plusOne"/> counts one more of
    /// that building, so the build list can say what the next campus is worth - which, past the
    /// cap, is nothing.
    /// </summary>
    public static float InstitutionFactor(Campaign campaign, Nation nation, BuildingKind? plusOne)
    {
        var defines = campaign.Defines;
        var residents = MathF.Max(0.1f, nation.Population / 1_000_000f);
        var institutions = 0f;
        foreach (var state in campaign.StatesOf(nation))
            institutions += state.Buildings.GetValueOrDefault(BuildingKind.University) * MathF.Max(0f, defines.ResearchUniversityBonus)
                + state.Buildings.GetValueOrDefault(BuildingKind.ResearchLab) * MathF.Max(0f, defines.ResearchLaboratoryBonus);
        if (plusOne == BuildingKind.University) institutions += MathF.Max(0f, defines.ResearchUniversityBonus);
        if (plusOne == BuildingKind.ResearchLab) institutions += MathF.Max(0f, defines.ResearchLaboratoryBonus);
        return 1f + MathF.Min(MathF.Max(0f, defines.ResearchInstitutionBonusCap), institutions / residents);
    }

    /// <summary>A week of research for this country, in points.</summary>
    public static float WeeklyPoints(Campaign campaign, Nation nation)
    {
        var defines = campaign.Defines;
        var economy = defines.ResearchGdpWeight * MathF.Sqrt(MathF.Max(0f, nation.Gdp)) * M.Clamp01(nation.HumanCapital);
        var schools = MathF.Pow(M.Clamp(nation.EducationSpending / MathF.Max(0.0001f, defines.ResearchEducationBaseline),
            0.1f, 4f), defines.ResearchEducationExponent);
        var institutionFactor = InstitutionFactor(campaign, nation, null);
        var stabilityFactor = 1f - M.Clamp01(defines.ResearchInstabilityPenalty) * (1f - M.Clamp01(nation.Stability));
        return (defines.ResearchBasePerWeek + economy * schools) * institutionFactor * stabilityFactor *
            NationalModifiers.Factor(nation, "research_speed");
    }

    /// <summary>Weeks left at this week's pace, or -1 for never.</summary>
    public static int WeeksLeft(Campaign campaign, Nation nation, TechnologyDefinition technology)
    {
        // Facilities, stability and spending can change between weekly ticks. Forecast
        // from today's conditions rather than last week's cached display number.
        var pace = WeeklyPoints(campaign, nation);
        if (pace <= 0f || technology is null) return -1;
        var left = CostFor(campaign, nation, technology) - nation.ResearchProgress.GetValueOrDefault(technology.Id);
        return (int)MathF.Ceiling(MathF.Max(0f, left) / pace);
    }

    /// <summary>
    /// What a country chooses when it chooses for itself: the cheapest thing it can start, and
    /// between two that cost the same, its army's shelf while it is at war and its economy's
    /// otherwise.
    /// In peace an old barrier to supplying power can take precedence over a cheap modern
    /// project once the historical clock has advanced beyond that barrier.
    ///
    /// Cheapest first, not army first. Military first at war was the obvious rule and it was a
    /// thumb on the scale of every war already running: the larger side of a war researches
    /// faster, so it took the attack bonuses first and the smaller side never caught up - over two
    /// years the Russo-Ukrainian front went from Ukraine's divisions at 44 % strength to 24 %.
    /// </summary>
    public static TechnologyDefinition Choose(Campaign campaign, Nation nation) => Choose(campaign, nation, null);

    private static TechnologyDefinition Choose(Campaign campaign, Nation nation, Survey survey)
    {
        var available = _availableTechScratch ??= new List<TechnologyDefinition>(32);
        FillAvailableTo(campaign, nation, available);
        if (available.Count == 0) return null;

        // Only a technology the country could actually select can interrupt
        // the normal price ranking. Peek also sees dormant rivals without
        // waking them. Neutral countries never need a deterrence calculation.
        TechnologyDefinition deterrent = null;
        for (var i = 0; i < available.Count; i++)
            if (available[i].Effects.ContainsKey("deterrence")) { deterrent = available[i]; break; }
        if (deterrent is not null && Deterrence.TierOf(campaign, nation) < 1)
        {
            var nations = campaign.Nations;
            for (var i = 0; i < nations.Count; i++)
            {
                var other = nations[i];
                if (other is null || other == nation) continue;
                var relation = CampaignDiplomacy.Peek(campaign, nation.Id, other.Id);
                if (relation is { Stance: DiplomaticStance.Rival or DiplomaticStance.AtWar } &&
                    Deterrence.TierOf(campaign, other) >= 1) return deterrent;
            }
        }
        var atWar = false;
        var liveWars = Warfare.LiveWars(campaign);
        for (var wi = 0; wi < liveWars.Count; wi++)
        {
            var war = liveWars[wi];
            if (!war.Ended && war.Involves(nation.Id)) { atWar = true; break; }
        }
        TechnologyDefinition best = null;
        var bestCost = float.PositiveInfinity;
        var bestBucket = 2;
        for (var i = 0; i < available.Count; i++)
        {
            var technology = available[i];
            var cost = survey is null ? CostFor(campaign, nation, technology) : CostFor(campaign, survey, nation, technology);
            var bucket = (technology.Category is "military" or "logistics") == atWar ? 0 : 1;
            var cmp = cost.CompareTo(bestCost);
            if (best is null || cmp < 0 ||
                (cmp == 0 && (bucket < bestBucket ||
                    (bucket == bestBucket && string.CompareOrdinal(technology.Id, best.Id) < 0))))
            {
                best = technology;
                bestCost = cost;
                bestBucket = bucket;
            }
        }
        return HistoricalIndustryResearch.Choose(campaign, nation, best, atWar);
    }

    /// <summary>Day-of-week slot (ElapsedDays % 7) on which weekly research advances (day 2).</summary>
    internal const int WeeklySlot = 2;

    /// <summary>Once a week, offset off market day 0: every country puts its week into what it is researching.</summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    private static bool WeeklySession(Campaign campaign) => campaign is { ElapsedDays: > 0 } &&
        campaign.ElapsedDays % 7 == WeeklySlot && TechnologyCatalog.All.Count > 0;

    /// <summary>The same weekly research, yielded between countries.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(ResearchSystem))) yield break;
        if (!WeeklySession(campaign)) yield break;
        var survey = Survey.Take(campaign);
        var tick = 0;
        foreach (var nation in campaign.Nations)
        {
            if (++tick % 4 == 0 || Campaign.StageOverdue()) yield return 0;
            using (SimProfiler.Measure("research"))
                ApplyWeek(campaign, nation, survey, tick - 1);
        }
    }

    private static TechnologyDefinition WeeklyProject(Campaign c, Nation n, Survey survey)
    {
        var current = TechnologyCatalog.Of(n.CurrentResearch);
        if (current != null && Available(c, n, current)) return current;
        bool manual = n.IsHuman && !Delegation.Holds(n, Delegation.Research);
        current = manual ? null : Choose(c, n, survey);
        n.CurrentResearch = current?.Id ?? "";
        return current;
    }

    private static void ApplyWeek(Campaign campaign, Nation nation, Survey survey, int index)
    {
        if (nation.Population <= 0) return;
        var current = WeeklyProject(campaign, nation, survey);
        nation.ResearchPerWeek = WeeklyPoints(campaign, nation);
        // Practice consumes the same weekly allowance even without an open project.
        if (!survey.Week.TryPractice(campaign, nation, index, nation.ResearchPerWeek, out var spent))
            spent = ApplyFieldUse(campaign, nation, nation.ResearchPerWeek);
        if (current is null)
        {
            ResearchBureaus.ChangeTopic(campaign, nation, "");
            return;
        }
        var previous = nation.ResearchProgress.GetValueOrDefault(current.Id);
        var progress = previous + MathF.Max(0f, nation.ResearchPerWeek - spent);
        nation.ResearchProgress[current.Id] = progress;
        if (nation.ResearchBureau != null)
            ResearchBureaus.Credit(campaign, nation, new(current.Id, previous, progress));
        if (progress < CostFor(campaign, survey, nation, current)) return;

        nation.Technologies.Add(current.Id);
        // Readers in the live campaign must see the same bonuses as a save restored today.
        NationalModifiers.Invalidate(nation);
        survey.Learned(campaign, index, current.Id);
        ResearchBureaus.ChangeTopic(campaign, nation, "");
        nation.ResearchProgress.Remove(current.Id);
        nation.CurrentResearch = "";
        if (nation.IsHuman) campaign.MarkStrategicChange();
    }
}

/// <summary>Choose what to research next. What was put into the last choice stays with it.</summary>
public sealed class SetResearchCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public string TechnologyId { get; init; } = "";

    /// <summary>Why this country may not start this technology; "" when it may. The button and the command ask the same thing.</summary>
    public static string Refusal(Campaign campaign, Nation nation, TechnologyDefinition technology) =>
        ResearchSystem.Refusal(campaign, nation, technology);

    public bool Set { get; private set; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var nation = campaign.NationById(IssuerId);
        var technology = TechnologyCatalog.Of(TechnologyId);
        if (nation is null || !ResearchSystem.Available(campaign, nation, technology)) return;
        if (nation.ResearchBureau != null) ResearchBureaus.ChangeTopic(campaign, nation, technology.Id);
        nation.CurrentResearch = technology.Id;
        Set = true;
        campaign.MarkStrategicChange();
    }
}
