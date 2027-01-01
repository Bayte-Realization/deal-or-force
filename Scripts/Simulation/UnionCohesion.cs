using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>How much a quiet week adds to a union that is holding together.</summary>
    public float UnionCohesionRecoveryWeekly { get; set; } = 0.014f;

    /// <summary>What a week of war takes out of it: a war makes a country, and a lost one unmakes it.</summary>
    public float UnionCohesionWarWeekly { get; set; } = 0.022f;

    /// <summary>Weight of stability below the calm line, per week.</summary>
    public float UnionCohesionStabilityWeight { get; set; } = 0.07f;

    /// <summary>Where "calm enough to be one country" begins.</summary>
    public float UnionCalmStability { get; set; } = 0.6f;

    /// <summary>What a week of radicalism in its regions takes out of it, at radicalism 1.</summary>
    public float UnionCohesionRadicalismWeekly { get; set; } = 0.05f;

    /// <summary>What one people beyond the first costs a union at the moment it is proclaimed.</summary>
    public float UnionCohesionPerPeople { get; set; } = 0.12f;

    /// <summary>
    /// The share of that price a people of the founder's own family of peoples pays (cultures "group"):
    /// six South Slav peoples are not six strangers. 1 makes every people cost the same again.
    /// </summary>
    public float UnionCohesionKindredShare { get; set; } = 0.5f;

    /// <summary>Below this a proclaimed state starts coming apart, region by region.</summary>
    public float UnionCohesionFloor { get; set; } = 0.3f;

    /// <summary>How long a union breathes after losing a region before it may lose another.</summary>
    public int UnionSecessionCooldownDays { get; set; } = 210;

    /// <summary>How many days a proclaimed state is left alone before its hold is tested at all.</summary>
    public int UnionGraceDays { get; set; } = 90;
}

public sealed partial class Nation
{
    /// <summary>
    /// How well a state that was proclaimed holds together: 1 is a country that believes it is one.
    /// Also records the strain of an active federal crisis. Only proclaimed states gain modifiers.
    /// </summary>
    public float UnionCohesion = 1f;

    /// <summary>The last day this union lost a region, so it is not taken apart in one sitting.</summary>
    public int UnionLastSecessionDay = -9999;
}

/// <summary>
/// Whether a state that was proclaimed stays proclaimed.
///
/// Every union, restoration and reunification in the catalogue is born of a claim, and the game had
/// no answer to what happens to that claim afterwards: a country proclaimed in 2026 was exactly as
/// whole in 2056, which makes the map's history stop at the moment of the proclamation. A proclaimed
/// state is not a fact of nature; it is a thing a government does every week. A union of several
/// peoples is harder to do than a reunification of one, which is why Korea mends and a two-Congo
/// union has to be worked at.
///
/// So a proclaimed state carries a cohesion: decided when it is proclaimed (from how many peoples it
/// welded together) and moved every day by what is actually happening to it - war takes it out,
/// instability and radicalism take it out, a quiet year puts it back. Below the floor it comes apart
/// through the machinery that was already there (SecessionEvents, the same reports, the same new
/// states) rather than through a rule of its own. What it loses is ground, not the claim: the
/// history is kept (FormedNationHistory), and a country that puts the ground back together can
/// proclaim the same state again - history repeating is the point.
///
/// Trouble is expressed through the ordinary modifier sources, so it shows up in the numbers a
/// player already watches: a union that is coming apart costs stability and feeds radicalism in its
/// regions, and one that holds gives a little stability back.
/// </summary>
public static class UnionCohesion
{
    /// <summary>What a union's state of mind is called in the modifier breakdown.</summary>
    public static string Caption => Loc.Get("Union cohesion");

    /// <summary>
    /// The cohesion a state is proclaimed with. One people is one country and starts whole; every
    /// people after that is a promise to be kept - and a promise among kin is half as hard to keep.
    ///
    /// It used to count peoples (the largest of what the state declared, how many countries the claim
    /// named, and its own) and charge each the same, so a Yugoslavia of six South Slav peoples began at
    /// 0.40, under the line where a union's trouble starts, and pulled itself apart within a year in
    /// every measured run. Korea mends and a two-Congo union has to be worked at was the intention;
    /// kinship simply never reached the formula. Now each distinct people - what the state declared and
    /// the peoples of every country the claim requires - beyond the founder's own costs the full price,
    /// or UnionCohesionKindredShare of it when it is of the founder's family of peoples.
    /// </summary>
    public static float Start(Campaign campaign, Nation nation, FormableNation definition)
    {
        var d = campaign.Defines;
        var founder = DemographyCatalog.PrimaryCulture(nation.Tag);
        var founderGroup = DemographyCatalog.Culture(founder)?.Group ?? "";
        var peoples = new List<string>();
        void Add(string culture)
        {
            if (string.IsNullOrWhiteSpace(culture)) return;
            foreach (var known in peoples)
                if (string.Equals(known, culture, StringComparison.OrdinalIgnoreCase)) return;
            peoples.Add(culture);
        }
        Add(founder);
        foreach (var culture in nation.FoundedCultures) Add(culture);
        foreach (var tag in definition?.RequiredTags ?? Array.Empty<string>())
            foreach (var culture in DemographyCatalog.PrimaryCultures(tag)) Add(culture);
        var penalty = 0f;
        for (var index = 1; index < peoples.Count; index++)
        {
            var group = DemographyCatalog.Culture(peoples[index])?.Group ?? "";
            var kindred = founderGroup.Length > 0 && string.Equals(group, founderGroup, StringComparison.OrdinalIgnoreCase);
            penalty += d.UnionCohesionPerPeople * (kindred ? M.Clamp01(d.UnionCohesionKindredShare) : 1f);
        }
        // A state brought back is not a new state: the ground was one country within living memory,
        // and its own declaration says so (Restores). It pays half of the penalty and no more.
        if (definition is { Restores.Length: > 0 }) penalty *= 0.5f;
        return Math.Clamp(1f - penalty, 0.35f, 1f);
    }

    /// <summary>
    /// One day at a time. Proclamations and federal crises have separate entry conditions.
    /// </summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    [ThreadStatic] private static HashSet<int> _landlessHotspotsScratch;

    /// <summary>The same weekly review, yielded between unions so a fracturing world does not
    /// review every proclamation in one frame.</summary>
    public static System.Collections.Generic.IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(UnionCohesion)) ||
            !MechanicFeatures.OnUnlessOff(campaign, "union_cohesion")) yield break;
        var defines = campaign.Defines;
        // SecessionEvents.Force appends a new country. ActiveNations is a snapshot array,
        // so walking [0..active.Count) safely skips retired nations without mutating under iteration.
        var active = campaign.ActiveNations;
        var activeCount = active.Count;
        var liveWars = Warfare.LiveWars(campaign);
        HashSet<int> landlessHotspots = null;
        for (var index = 0; index < activeCount; index++)
        {
            if (index > 0 && Campaign.StageOverdue()) yield return 0;
            var nation = active[index];
            var isFormed = !string.IsNullOrEmpty(nation.FormedNationId);
            if (!ReviewDue(campaign, nation, isFormed)) continue;
            var atWar = false;
            for (var wi = 0; wi < liveWars.Count; wi++)
            {
                var war = liveWars[wi];
                if (!war.Ended && war.Involves(nation.Id)) { atWar = true; break; }
            }
            var weekly = defines.UnionCohesionRecoveryWeekly;
            if (atWar) weekly -= defines.UnionCohesionWarWeekly;
            weekly -= Radicalism(campaign, nation) * defines.UnionCohesionRadicalismWeekly;
            weekly -= Math.Max(0f, defines.UnionCalmStability - nation.Stability) *
                defines.UnionCohesionStabilityWeight;
            nation.UnionCohesion = Math.Clamp(nation.UnionCohesion + weekly / 7f, 0f, 1f);
            if (nation.UnionCohesion >= defines.UnionCohesionFloor) continue;
            if (campaign.ElapsedDays - nation.UnionLastSecessionDay < defines.UnionSecessionCooldownDays) continue;
            // A foreign war abroad rallies a country only while stability holds; a broken state collapses under fire.
            if (atWar && nation.Stability >= 0.25f && WarWeariness.NationalFatigue(campaign, nation) < 0.50f) continue;
            if (Campaign.StageOverdue()) yield return 0;
            var states = campaign.StatesOf(nation);
            if (states.Length < 2) continue;
            if (landlessHotspots is null && campaign.ProvinceMap is not null)
            {
                landlessHotspots = _landlessHotspotsScratch ??= new HashSet<int>();
                FillLandlessHotspots(campaign, landlessHotspots);
            }
            ScenarioState angriest = null;
            var highestScore = -1f;
            for (var si = 0; si < states.Length; si++)
            {
                if (si > 0 && si % 16 == 0 && Campaign.StageOverdue()) yield return 0;
                var state = states[si];
                if (ScoreCandidate(campaign, nation, state, landlessHotspots) is not { } score) continue;
                if (angriest is null || score > highestScore)
                {
                    angriest = state;
                    highestScore = score;
                }
            }
            if (angriest is null) continue;
            if (Campaign.StageOverdue()) yield return 0;
            SecessionReport forced = null;
            foreach (var _ in SecessionEvents.ForceStages(campaign, angriest, result => forced = result, null, SecessionCause.Federal))
                yield return 0;
            if (forced is null) continue;
            if (Campaign.StageOverdue()) yield return 0;
            if (landlessHotspots is not null) FillLandlessHotspots(campaign, landlessHotspots);
            nation.UnionLastSecessionDay = campaign.ElapsedDays;
            // The old quarter-point relief still applies. An unformed federation
            // starts rebuilding above the fracture floor even after reaching zero.
            float baseline = isFormed ? nation.UnionCohesion : Math.Max(defines.UnionCohesionFloor, nation.UnionCohesion);
            nation.UnionCohesion = Math.Min(1f, baseline + 0.25f);
            NationalModifiers.Invalidate(nation);
            if (Campaign.StageOverdue()) yield return 0;
        }
    }

    // Participation is structural. A locally targeted autonomy policy does not, by
    // itself, change the constitution of the rest of the country.
    private static bool NationalLaw(Nation nation, string id) =>
        PoliticalPolicyCatalog.Find(id) is { Scope: "nation" } law && PoliticalPolicies.Effective(nation, law)?.Id == id;

    private static bool FederalInstitutions(Campaign campaign, Nation nation)
    {
        if (nation.Government is "federation" or "confederation") return true;
        if (!nation.LawsActive || !campaign.FeatureEnabled("laws")) return false;
        return NationalLaw(nation, "administration_federal_compact") ||
               NationalLaw(nation, "nationalities_regional_federation");
    }

    private static bool FederalChannel(Campaign campaign) =>
        campaign.FeatureEnabled("federal_fracture") && campaign.FeatureEnabled("secession") &&
        campaign.Defines.FederalPressureScale > 0f && SecessionCore.Weights.MinimumRegions <= 1;

    private static bool PotentialFederation(Campaign campaign, Nation nation)
    {
        if (nation.Population < 20_000_000 || nation.Movement is not null) return false;
        if (!FederalChannel(campaign)) return false;
        if (campaign.StatesOf(nation).Length < 4) return false;
        return nation.Government == "presidential_republic" || FederalInstitutions(campaign, nation);
    }

    private static bool NationalCrisis(Campaign campaign, Nation nation) =>
        nation.Stability < .38f || nation.DebtCondition >= DebtCondition.Default ||
        nation.DomesticCrisis?.CoupPressure > .40f || WarWeariness.NationalFatigue(campaign, nation) >= .55f;

    private static bool Recovering(Campaign campaign, Nation nation)
    {
        // The weekly secession pass runs first. It writes LastSecessionDay for any
        // actual loss, including Force. Never consult the process-wide Recent list.
        int last = Math.Max(nation.UnionLastSecessionDay, nation.LastSecessionDay);
        if (last < 0) return false;
        int interval = campaign.Defines.UnionSecessionCooldownDays;
        if (last > nation.UnionLastSecessionDay) interval = Math.Max(interval, SecessionCore.Weights.CooldownDays);
        return (long)campaign.ElapsedDays - last < interval;
    }

    // Every route respects both existing protections, including split regions
    // whose negative pressure may have thawed before the recovery period ends.
    private static bool Protected(Campaign campaign, Nation nation, ScenarioState state) =>
        state.MapIndex == nation.CapitalStateMapIndex || state.SecessionPressure < 0f ||
        RevoltRecovery.DaysLeft(campaign, nation, state) > 0;

    private static bool LocalCrisis(Campaign campaign, Nation nation, ScenarioState state)
    {
        var weights = SecessionCore.Weights;
        if (state.Population < weights.MinimumPopulation || Protected(campaign, nation, state)) return false;
        // A lasting grievance or an acute local revolt still needs present discontent.
        // Old pressure in a settled region, or outside support alone, cannot trigger an exit.
        if (state.SecessionPressure < weights.JoinPressure && state.Radicalism < weights.JoinDiscontent) return false;
        if (SecessionCore.Discontent(campaign, nation, state) < weights.JoinDiscontent) return false;
        // A political or ethnic separation already accumulating under the regular rules
        // must reach its own threshold and pass its own review. Do not fast-track it.
        return state.SecessionPressure < 1f && SecessionCore.Pressure(campaign, nation, state) <= 0f;
    }

    private static bool SeveralAutonomies(ScenarioState[] states)
    {
        int first = -1;
        foreach (var state in states)
        {
            if (!RegionalAutonomy.Autonomous(state)) continue;
            int origin = TerritorialClaims.Origin(state);
            if (first >= 0 && first != origin) return true;
            first = origin;
        }
        return false;
    }

    private static bool Decentralized(Campaign campaign, Nation nation, ScenarioState[] states) =>
        FederalInstitutions(campaign, nation) || PoliticsCore.GovernmentOf(nation).Centralisation < .5f ||
        SeveralAutonomies(states);

    private static bool LocalChallenge(Campaign campaign, Nation nation)
    {
        var states = campaign.StatesOf(nation);
        int first = -1;
        foreach (var state in states)
        {
            if (!LocalCrisis(campaign, nation, state)) continue;
            int origin = TerritorialClaims.Origin(state);
            if (first >= 0 && first != origin) return true;
            first = origin;
        }
        if (first < 0) return false;
        // A single grievance requires a real federal or decentralized structure.
        return Decentralized(campaign, nation, states);
    }

    private static bool FederalRisk(Campaign campaign, Nation nation) =>
        !Recovering(campaign, nation) && NationalCrisis(campaign, nation) && LocalChallenge(campaign, nation);

    private static bool ReviewDue(Campaign campaign, Nation nation, bool formed)
    {
        if (formed) return campaign.ElapsedDays >= nation.FormedNationDay + campaign.Defines.UnionGraceDays;
        if (!PotentialFederation(campaign, nation)) return false;
        if (FederalRisk(campaign, nation)) return true;
        // A resolved crisis, quiet regions or the aftermath of a real loss give the
        // same measured recovery. A timer ending cannot by itself order another exit.
        if (nation.UnionCohesion < 1f)
            nation.UnionCohesion = Math.Min(1f, nation.UnionCohesion + Math.Max(0f, campaign.Defines.UnionCohesionRecoveryWeekly) / 7f);
        return false;
    }

    /// <summary>Average radicalism of the regions the union actually governs.</summary>
    private static float Radicalism(Campaign campaign, Nation nation)
    {
        var states = campaign.StatesOf(nation);
        if (states.Length == 0) return 0f;
        var total = 0f;
        foreach (var state in states) total += state.Radicalism;
        return total / states.Length;
    }

    private static void FillLandlessHotspots(Campaign campaign, HashSet<int> hotspots)
    {
        hotspots.Clear();
        if (campaign.ProvinceMap is null) return;
        foreach (var candidate in campaign.ActiveNations)
        {
            if (candidate.Movement is not { Landless: true }) continue;
            if (campaign.Homelands.TryGetValue(candidate.Id, out var h))
                for (var hi = 0; hi < h.Count; hi++) hotspots.Add(h[hi]);
            hotspots.Add(candidate.Movement.HeadquartersStateMapIndex);
        }
    }

    private static bool CanLeave(Campaign campaign, Nation nation, ScenarioState region) =>
        string.IsNullOrEmpty(nation.FormedNationId) ? LocalCrisis(campaign, nation, region) :
        !Protected(campaign, nation, region);

    private static float? ScoreCandidate(Campaign campaign, Nation nation, ScenarioState state, HashSet<int> landlessHotspots)
    {
        if (!CanLeave(campaign, nation, state)) return null;
        // A living neighbour's lost ground is not the seed of another republic.
        var people = EconomySystem.DominantCulture(state).Culture;
        if (!string.IsNullOrEmpty(people) && !DemographyCatalog.IsPrimary(nation.Tag, people) &&
            SecessionEvents.KinNear(campaign, nation, people, state)) return null;
        var score = state.Radicalism;
        if (landlessHotspots is not null && landlessHotspots.Contains(state.MapIndex))
            score += 0.25f;
        return score;
    }

    private static bool CanSelect(Campaign campaign, Nation nation) =>
        !string.IsNullOrEmpty(nation.FormedNationId) ||
        (PotentialFederation(campaign, nation) && FederalRisk(campaign, nation));

    /// <summary>
    /// The region that leaves: the angriest one the union holds, because that is the region whose
    /// people have been telling anyone who asks that they are not part of this. Public so that what
    /// the mechanic decides can be checked without a map: forcing an actual secession needs one
    /// (SecessionEvents.Force), and the test campaign does not carry a province map.
    /// </summary>
    public static ScenarioState AngriestRegion(Campaign campaign, Nation nation)
    {
        var states = campaign.StatesOf(nation);
        if (states.Length < 2) return null;      // a country of one region cannot lose a region
        if (!CanSelect(campaign, nation)) return null;
        HashSet<int> landlessHotspots = null;
        if (campaign.ProvinceMap is not null)
        {
            landlessHotspots = _landlessHotspotsScratch ??= new HashSet<int>();
            FillLandlessHotspots(campaign, landlessHotspots);
        }
        ScenarioState angriest = null;
        var highestScore = -1f;
        foreach (var state in states)
        {
            if (ScoreCandidate(campaign, nation, state, landlessHotspots) is not { } score) continue;
            if (angriest is null || score > highestScore)
            {
                angriest = state;
                highestScore = score;
            }
        }
        return angriest;
    }

    /// <summary>
    /// What a union's state of mind does to the country, through the ordinary modifier sources: a
    /// union in trouble costs stability and pays radicalism, one that holds gives a little back.
    /// </summary>
    public static void AddTo(Dictionary<string, float> totals, Nation nation)
    {
        if (nation is null || string.IsNullOrEmpty(nation.FormedNationId)) return;
        var cohesion = nation.UnionCohesion;
        if (cohesion >= 0.6f)
        {
            totals["stability_weekly"] = totals.GetValueOrDefault("stability_weekly") + 0.0025f + cohesion * 0.0025f;
            return;
        }
        var trouble = 0.6f - cohesion;
        totals["stability_weekly"] = totals.GetValueOrDefault("stability_weekly") - trouble * 0.03f;
        totals["radicalism_weekly"] = totals.GetValueOrDefault("radicalism_weekly") + trouble * 0.035f;
    }

    public static IEnumerable<(string Source, IReadOnlyDictionary<string, float> Modifiers)> Sources(Nation nation)
    {
        if (nation is null || string.IsNullOrEmpty(nation.FormedNationId)) yield break;
        var cohesion = nation.UnionCohesion;
        // The dictionary is the country's own, kept and refilled: this is asked once a day
        // for every formed country, and a fresh dictionary a day was the collector's budget.
        var modifiers = nation.UnionCohesionModifiers ??= new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        modifiers.Clear();
        if (cohesion >= 0.6f)
        {
            // A country that believes it is one is easier to govern than the same country arguing.
            modifiers["stability_weekly"] = 0.0025f + cohesion * 0.0025f;
            yield return (Caption, modifiers);
            yield break;
        }
        var trouble = 0.6f - cohesion;
        modifiers["stability_weekly"] = -trouble * 0.03f;
        modifiers["radicalism_weekly"] = trouble * 0.035f;
        yield return (Caption, modifiers);
    }
}

public sealed partial class Nation
{
    /// <summary>What the union's cohesion adds, kept between asks. Not saved; refilled from scratch.</summary>
    internal Dictionary<string, float> UnionCohesionModifiers;
}
