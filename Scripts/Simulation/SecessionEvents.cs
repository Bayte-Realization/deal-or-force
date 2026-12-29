using System;
using System.Collections.Generic;
using System.Linq;
using DealOrForce.Simulation.Kernels;

namespace DealOrForce.Simulation;

#if DOF_KERNEL_TELEMETRY
public sealed partial class Campaign
{
    // The headless check also needs forced transfers delivered directly to
    // their caller. Keep the optional observation local to its own world.
    internal List<SecessionReport> SecessionAuditSink;
}
#endif

// The path which initiated a transfer is independent of each region's motives.
internal enum SecessionRoute { Weekly, Forced, CollapseNational, StateFailureUprising, CivilWar }

/// <summary>Why one region ended up in the new country.</summary>
public enum SecessionCause
{
    /// <summary>It is their country. The people whose grievance this whole thing is.</summary>
    Nationality,

    /// <summary>
    /// It is the same people, and it has stopped being the same politics. A federal region
    /// leaving a centre it no longer accepts.
    /// </summary>
    Federal,

    /// <summary>It went with them. Angry, ungoverned, and on the wrong side of the new line.</summary>
    Discontent
}

/// <summary>What left, and why it left.</summary>
public sealed class SecessionPiece
{
    public int MapIndex;
    public string Name = "";
    public SecessionCause Cause;
    public long Population;
}

/// <summary>
/// The week in which a country loses part of itself.
///
/// <see cref="SecessionCore"/> says how close a region is; this is what happens when it
/// arrives. What leaves is rarely one tidy nation-shaped piece: there is a core, which is a
/// people with a grievance, and then there is whatever was next to the core and had nothing
/// left to lose. The second kind need not share the first kind's nationality, or anybody's -
/// a province that was merely angry and ungoverned, finding itself on the far side of a new
/// border, frequently just stays there. That is what a secession has actually looked like
/// every time one has happened, and a mechanic that drew the line strictly along a language
/// would produce a map no real century has ever had.
///
/// What is made is a real country: a tag nothing else uses, a name, a colour, a capital, a
/// government it chose rather than inherited, and enough militia to make taking it back a
/// decision rather than a formality. Whether the state it left accepts that is
/// <see cref="SecessionCore.Response"/>, and it is not a coin flip.
/// </summary>
public static class SecessionEvents
{
    /// <summary>
    /// What left today, for whoever draws the interface. Emptied every day, including the
    /// six days in seven on which nothing is worked out - a list that says "this day" on one
    /// day and "some day last week" on the others is a list every reader gets wrong once.
    /// </summary>
    public static readonly List<SecessionReport> Recent = new();

#if DOF_KERNEL_TELEMETRY
    // SimBench keeps reports past the end of the day. Weak keys keep the diagnostic
    // snapshot tied to its report without retaining worlds or changing save data.
    internal sealed record TransferAudit(SecessionRoute Route, long CandidatePeople, int CandidateRegions,
        long MinimumPopulation, float MaximumShare);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SecessionReport, TransferAudit> Audits = new();
    internal static TransferAudit AuditOf(SecessionReport report) =>
        report is not null && Audits.TryGetValue(report, out var audit) ? audit : null;
#endif

    /// <summary>
    /// Runs every day and does its work weekly, rather than being called weekly: the
    /// clearing has to happen on the days the working does not.
    /// </summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The same weekly secession pass, yielded between batches of nations.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(SecessionEvents))) yield break;
        if (campaign?.ProvinceMap is null) yield break;
        Recent.Clear();

        // The pressure below is authored per week, so it is added once a week whatever the
        // step length - which is the same rule the rest of the day pass follows and the
        // reason a six-hour campaign and a three-day campaign lose the same regions.
        if (campaign.ElapsedDays % 7 != 0) yield break;
        var weights = SecessionCore.Weights;

        // ActiveNations is already an immutable Nation[] snapshot that excludes retired nations.
        var nations = campaign.ActiveNations;
        int nextReview = 0;
        for (var ni = 0; ni < nations.Count; ni++)
        {
            if ((ni + 1) % 32 == 0 && Campaign.StageOverdue()) yield return 0;
            List<ScenarioState> ripe = null;
            if (ni == nextReview)
            {
                // Stop before the next stage check. A transfer ends the batch
                // early, so the rest will see any changes it makes to the world.
                nextReview = Math.Min(nations.Count, ni + 32 - (ni + 1) % 32);
                if (NativeSecession.TryAdvance(campaign, nations, ni, nextReview, out int last, out ripe))
                {
                    ni = last;
                    nextReview = ni + 1;
                    if (ripe is null) continue;
                }
            }
            var nation = nations[ni];
            ripe ??= AdvancePressure(campaign, nation, weights);

            // The pressure is still kept while the country is cooling off - what it has not
            // got is anywhere to go. A region that spent the cooling-off period getting
            // angrier leaves the moment the period is over, which is the right behaviour and
            // the reason this check is here rather than at the top of the loop.
            if (ripe is null) continue;
            if (campaign.ElapsedDays - nation.LastSecessionDay < weights.CooldownDays) continue;

            SecessionReport report = null;
            foreach (var _ in ConsiderStages(campaign, nation, ripe, r => report = r)) yield return 0;
            if (report is not null) Recent.Add(report);
            yield return 0;
        }
    }

    private static List<ScenarioState> AdvancePressure(Campaign campaign, Nation nation, SecessionWeights weights)
    {
        if (nation.Population <= 0 || nation.Movement is not null) return null;
        List<ScenarioState> ripe = null;
        foreach (var state in campaign.StatesOf(nation.MapIndex))
        {
            var gained = SecessionCore.Pressure(campaign, nation, state);
            if (gained <= 0f)
            {
                if (state.SecessionPressure > 0f)
                    state.SecessionPressure = MathF.Max(0f, state.SecessionPressure - weights.Base);
                continue;
            }
            state.SecessionPressure += gained;
            if (state.SecessionPressure >= 1f) (ripe ??= new List<ScenarioState>()).Add(state);
        }
        return ripe;
    }

    /// <summary>Work out what would leave, and if it is a country, let it.</summary>
    private static SecessionReport Consider(Campaign campaign, Nation parent, List<ScenarioState> ripe)
    {
        SecessionReport report = null;
        foreach (var _ in ConsiderStages(campaign, parent, ripe, r => report = r)) { }
        return report;
    }

    private static IEnumerable<int> ConsiderStages(Campaign campaign, Nation parent, List<ScenarioState> ripe,
        Action<SecessionReport> onDone)
    {
        var weights = SecessionCore.Weights;
        var owned = campaign.StatesOf(parent.MapIndex);
        if (owned.Length < 2) yield break;
        foreach (var _ in BuildAdjacencyStages(campaign, owned)) yield return 0;

        var core = Core(campaign, parent, ripe, out var culture);
        core = Cap(campaign, parent, core);
        if (core.Count >= owned.Length)
        {
            var keep = core.FirstOrDefault(s => s.MapIndex == parent.CapitalStateMapIndex)
                ?? core.OrderByDescending(s => s.Population).First();
            core.Remove(keep);
        }
        if (core.Count < weights.MinimumRegions) yield break;

        var leaving = new List<SecessionPiece>();
        var taken = new HashSet<int>();
        long people = 0;
        foreach (var state in core)
        {
            taken.Add(state.MapIndex);
            people += state.Population;
            leaving.Add(new SecessionPiece
            {
                MapIndex = state.MapIndex,
                Name = state.Name,
                Cause = SecessionCore.IsFederalBreak(campaign, parent, state)
                    ? SecessionCause.Federal
                    : SecessionCause.Nationality,
                Population = state.Population
            });
        }
        if (people < weights.MinimumPopulation) yield break;

        Accrete(campaign, parent, owned, taken, leaving, culture, ref people);
        Trim(parent, leaving, ref people);
        while (leaving.Count >= owned.Length && leaving.Count > 0)
        {
            var drop = leaving.FirstOrDefault(p => p.MapIndex == parent.CapitalStateMapIndex)
                ?? leaving.Last();
            leaving.Remove(drop);
            people -= drop.Population;
        }
        if (leaving.Count == 0 || people < weights.MinimumPopulation) yield break;
        yield return 0;

        foreach (var _ in SecedeStages(campaign, parent, leaving, culture, people, onDone, SecessionRoute.Weekly)) yield return 0;
    }

    /// <summary>
    /// Which regions touch which, once, for this country.
    ///
    /// Walking the province graph per region pair is what the first draft did, and against
    /// a country with ninety regions it was the whole week. One pass over the country's
    /// provinces gives the same answer.
    /// </summary>
    private static IEnumerable<int> BuildAdjacencyStages(Campaign campaign, ScenarioState[] owned)
    {
        var topology = campaign.ProvinceMap;
        var cache = campaign.Caches.Secession;
        if (!ReferenceEquals(cache.Map, topology) ||
            cache.OwnershipRevision != campaign.OwnershipRevision || cache.StateCount != campaign.States.Count)
        {
            foreach (var list in cache.GlobalAdjacent.Values) list.Clear();
            for (var province = 1; province <= topology.ProvinceCount; province++)
            {
                if (province % 4096 == 0) yield return 0;
                var here = topology.ProvinceToState[province];
                if (here <= 0) continue;
                if (!cache.GlobalAdjacent.TryGetValue(here, out var list))
                    cache.GlobalAdjacent[here] = list = new List<int>();
                // Drawn borders: a breakaway takes regions that touch on the map, not ones a ferry
                // runs between (ProvinceTopology.LandNeighbors).
                foreach (var next in topology.LandNeighbors[province])
                {
                    var there = topology.ProvinceToState[next];
                    if (there == here || there <= 0) continue;
                    if (!list.Contains(there)) list.Add(there);
                }
            }
            cache.Map = topology;
            cache.OwnershipRevision = campaign.OwnershipRevision;
            cache.StateCount = campaign.States.Count;
            yield return 0;
        }

        cache.ByRegion.Clear();
        cache.Adjacent.Clear();
        foreach (var state in owned)
        {
            cache.ByRegion[state.MapIndex] = state;
            cache.Adjacent[state.MapIndex] = new List<int>();
        }
        foreach (var state in owned)
        {
            if (!cache.GlobalAdjacent.TryGetValue(state.MapIndex, out var all)) continue;
            var neighbours = cache.Adjacent[state.MapIndex];
            for (var i = 0; i < all.Count; i++)
            {
                var there = all[i];
                if (cache.ByRegion.ContainsKey(there)) neighbours.Add(there);
            }
        }
    }

    /// <summary>
    /// The grievance the whole thing is about: a contiguous minority homeland, or a bloc
    /// whose own people meet every condition of the separate federal road.
    /// </summary>
    private static List<ScenarioState> Core(Campaign campaign, Nation owner,
        List<ScenarioState> ripe, out string culture)
    {
        culture = "";
        var best = new List<ScenarioState>();
        long bestPeople = 0;

        var byCulture = new Dictionary<string, List<ScenarioState>>(StringComparer.OrdinalIgnoreCase);
        var federal = new List<ScenarioState>();
        foreach (var state in ripe)
        {
            // The parent's national capital cannot secede away from the rest of the nation.
            if (state.MapIndex == owner.CapitalStateMapIndex) continue;
            // A political break does not need a fabricated foreign population. Recheck
            // the current conditions: old pressure alone cannot make a healthy or
            // unreviewed region leave, nor bypass either mechanic's switch.
            if (SecessionCore.IsFederalBreak(campaign, owner, state))
            {
                federal.Add(state);
                continue;
            }
            var largest = EconomySystem.DominantCulture(state);
            if (largest.Culture is null || largest.Size <= 0) continue;
            // The existing ethnic road still needs a people the state is not for.
            if (DemographyCatalog.IsPrimary(owner.Tag, largest.Culture)) continue;
            if (!byCulture.TryGetValue(largest.Culture, out var list))
                byCulture[largest.Culture] = list = new List<ScenarioState>();
            list.Add(state);
        }

        foreach (var (people, states) in byCulture)
        {
            foreach (var bloc in Contiguous(campaign, states))
            {
                // A people whose own state is next door normally looks to it while the border is fresh;
                // over prolonged crises/decades or when kin cannot/will not intervene, local secession still proceeds.
                if (KinNear(campaign, owner, people, bloc))
                {
                    var avgPressure = 0f;
                    for (var bi = 0; bi < bloc.Count; bi++) avgPressure += bloc[bi].SecessionPressure;
                    avgPressure /= Math.Max(1, bloc.Count);
                    var kin = KinState(campaign, owner, people);
                    var alliedWithKin = kin is not null &&
                        CampaignDiplomacy.Peek(campaign, owner.Id, kin.Id) is { Stance: DiplomaticStance.Allied };
                    var prolongedBypass = campaign.ElapsedDays >= 1095 &&
                        (owner.Stability < 0.38f || avgPressure >= 1.15f || alliedWithKin ||
                         (kin is not null && (kin.Stability < 0.40f || AiStatecraft.CachedStrength(campaign, kin) < AiStatecraft.CachedStrength(campaign, owner) * 0.5f)));
                    if (!prolongedBypass) continue;
                }
                long here = 0;
                foreach (var state in bloc) here += state.Population;
                if (best.Count > 0 && here <= bestPeople) continue;
                best = bloc;
                bestPeople = here;
                culture = people;
            }
        }
        // Federal regions share their political rejection, not necessarily one language.
        // Keep them separate from an ethnic bloc and apply the same connectivity and
        // subsequent population cap as every other secession.
        foreach (var bloc in Contiguous(campaign, federal))
        {
            var here = bloc.Sum(state => state.Population);
            if (best.Count > 0 && here <= bestPeople) continue;
            best = bloc;
            bestPeople = here;
            var seat = bloc.OrderByDescending(state => state.Population).First();
            culture = EconomySystem.DominantCulture(seat).Culture
                ?? DemographyCatalog.PrimaryCulture(owner.Tag);
        }
        return best;
    }

    /// <summary>
    /// Keep the core a secession rather than a partition.
    ///
    /// Some countries are mostly not their own titular people - Indonesia is thirty peoples
    /// and Afghanistan is six - and for those, "every ripe region that shares a people" can
    /// be most of the country. Losing two thirds of itself in one afternoon is not a
    /// secession; it is a dissolution, and it should be the outcome of a decade of them
    /// rather than of one Tuesday.
    ///
    /// So the core is regrown rather than truncated: start from the region that has gone
    /// furthest, take neighbours in the order they are ready to go, and stop at the cap.
    /// What is left is contiguous, is the angriest part of what wanted to leave, and can
    /// come back for the rest after the cooling-off period - which is how a country that is
    /// genuinely coming apart comes apart, in pieces and over years.
    /// </summary>
    private static List<ScenarioState> Cap(Campaign campaign, Nation parent, List<ScenarioState> core)
    {
        var cap = SecessionCore.Weights.MaximumShare;
        if (core.Count == 0 || parent.Population <= 0 || cap <= 0f) return core;

        long people = 0;
        foreach (var state in core) people += state.Population;
        var ceiling = (long)(parent.Population * cap);
        if (people <= ceiling) return core;

        var inBloc = new HashSet<int>();
        foreach (var state in core) inBloc.Add(state.MapIndex);

        var seed = core[0];
        foreach (var state in core)
            if (state.SecessionPressure > seed.SecessionPressure) seed = state;

        var kept = new List<ScenarioState> { seed };
        var taken = new HashSet<int> { seed.MapIndex };
        var carried = seed.Population;

        while (true)
        {
            ScenarioState next = null;
            foreach (var state in core)
            {
                if (taken.Contains(state.MapIndex) || !Touches(campaign, taken, state.MapIndex)) continue;
                if (carried + state.Population > ceiling) continue;
                if (next is null || state.SecessionPressure > next.SecessionPressure) next = state;
            }
            if (next is null) break;
            kept.Add(next);
            taken.Add(next.MapIndex);
            carried += next.Population;
        }
        return kept;
    }

    /// <summary>Groups of regions that can reach each other over the country's own ground.</summary>
    private static List<List<ScenarioState>> Contiguous(Campaign campaign, List<ScenarioState> states)
    {
        var cache = campaign.Caches.Secession;
        var wanted = new HashSet<int>();
        foreach (var state in states) wanted.Add(state.MapIndex);

        var groups = new List<List<ScenarioState>>();
        var seen = new HashSet<int>();
        var queue = new Queue<int>();
        foreach (var start in states)
        {
            if (!seen.Add(start.MapIndex)) continue;
            var group = new List<ScenarioState> { start };
            queue.Clear();
            queue.Enqueue(start.MapIndex);
            while (queue.Count > 0)
            {
                if (!cache.Adjacent.TryGetValue(queue.Dequeue(), out var neighbours)) continue;
                foreach (var other in neighbours)
                {
                    if (!wanted.Contains(other) || !seen.Add(other)) continue;
                    group.Add(cache.ByRegion[other]);
                    queue.Enqueue(other);
                }
            }
            groups.Add(group);
        }
        return groups;
    }

    /// <summary>
    /// And whatever goes with them.
    ///
    /// Grows outward from the core one ring at a time, taking any region that touches what
    /// is already leaving and is either nearly gone itself or simply has nothing left to
    /// lose. Nationality is not consulted here at all - this is the ground that was next to
    /// the thing that happened, and a border does not ask.
    /// </summary>
    /// <remarks>
    /// Only the core's own neighbours, and only ground that is plausibly theirs: a region where
    /// the seceding people are a real share, or one breaking for the same federal reasons, and
    /// never another country's core. Growing from whatever had already joined walked a secession
    /// off in a line through the angriest regions next door - a Dagestani republic reaching
    /// Kharkiv through Kalmykia, Rostov and Voronezh.
    /// </remarks>
    private static void Accrete(Campaign campaign, Nation parent, ScenarioState[] owned,
        HashSet<int> taken, List<SecessionPiece> leaving, string culture, ref long people)
    {
        var weights = SecessionCore.Weights;
        if (weights.JoinLimit <= 0) return;
        var core = new HashSet<int>(taken);

        var joined = 0;
        var growing = true;
        while (growing && joined < weights.JoinLimit)
        {
            growing = false;
            // The best candidate in the whole ring, not the first one found: whichever
            // region is least attached goes first, so a limit of six takes the six angriest
            // rather than the six the region list happened to be sorted into.
            ScenarioState pick = null;
            var strongest = 0f;
            foreach (var state in owned)
            {
                // The national capital cannot be accreted into a peripheral border secession.
                if (state.MapIndex == parent.CapitalStateMapIndex) continue;
                if (taken.Contains(state.MapIndex)) continue;
                if (!Touches(campaign, core, state.MapIndex)) continue;
                if (!Belongs(campaign, parent, state, culture, weights.JoinPeopleShare)) continue;

                var willing = MathF.Max(
                    state.SecessionPressure >= weights.JoinPressure ? state.SecessionPressure : 0f,
                    SecessionCore.Discontent(campaign, parent, state) >= weights.JoinDiscontent
                        ? SecessionCore.Discontent(campaign, parent, state)
                        : 0f);
                if (willing <= strongest) continue;
                strongest = willing;
                pick = state;
            }
            if (pick is null) break;

            taken.Add(pick.MapIndex);
            people += pick.Population;
            leaving.Add(new SecessionPiece
            {
                MapIndex = pick.MapIndex,
                Name = pick.Name,
                Cause = SecessionCause.Discontent,
                Population = pick.Population
            });
            joined++;
            growing = true;
        }
    }

    /// <summary>Whether a region next to a secession's core is ground that could plausibly go with it.</summary>
    private static bool Belongs(Campaign campaign, Nation parent, ScenarioState state, string culture, float share)
    {
        // Somebody else's core - land the parent conquered - is not the secession's to take.
        if (state.CoreTags.Count > 0 && !state.CoreTags.Contains(parent.Tag, StringComparer.OrdinalIgnoreCase))
            return false;
        if (SecessionCore.IsFederalBreak(campaign, parent, state)) return true;
        if (string.IsNullOrWhiteSpace(culture) || state.Population <= 0) return true;
        var theirs = EconomySystem.CultureSize(state, culture);
        return theirs >= state.Population * (double)share;
    }

    /// <summary>The living state, other than the owner, whose own people this is; null when there is none.</summary>
    internal static Nation KinState(Campaign campaign, Nation owner, string culture)
    {
        foreach (var nation in campaign.Nations)
        {
            if (nation.Id == owner.Id || nation.Population <= 0 || nation.Movement is not null ||
                campaign.Fallen.Contains(nation.Id) || !campaign.HasOwnedLand(nation)) continue;
            if (string.Equals(DemographyCatalog.PrimaryCulture(nation.Tag), culture, StringComparison.OrdinalIgnoreCase))
                return nation;
        }
        return null;
    }

    /// <summary>
    /// Whether a people's own living state is near enough that its ground here is that state's
    /// lost land rather than a new nation's: it borders the owner and its capital lies within
    /// Defines.DiasporaReachKm of these regions.
    /// </summary>
    internal static bool KinNear(Campaign campaign, Nation owner, string culture, IReadOnlyList<ScenarioState> regions)
    {
        ScenarioState seat = null;
        if (regions is not null && regions.Count > 0)
        {
            seat = regions[0];
            for (var i = 1; i < regions.Count; i++) if (regions[i].Population > seat.Population) seat = regions[i];
        }
        return KinNear(campaign, owner, culture, seat);
    }

    internal static bool KinNear(Campaign campaign, Nation owner, string culture, ScenarioState seat)
    {
        var kin = KinState(campaign, owner, culture);
        if (kin is null) return false;
        if (!CampaignDiplomacy.SharesLandBorder(campaign, owner.MapIndex, kin.MapIndex)) return false;
        if (seat is null) return true;
        var (latitude, longitude) = LandAtlas.CentreOf(campaign, seat.MapIndex);
        const float radians = MathF.PI / 180f;
        var dLat = (kin.CapitalLatitude - latitude) * radians;
        var dLon = (kin.CapitalLongitude - longitude) * radians;
        var h = MathF.Sin(dLat / 2f) * MathF.Sin(dLat / 2f) + MathF.Cos(latitude * radians) *
                MathF.Cos(kin.CapitalLatitude * radians) * MathF.Sin(dLon / 2f) * MathF.Sin(dLon / 2f);
        var km = 2f * 6371f * MathF.Asin(MathF.Min(1f, MathF.Sqrt(h)));
        return km <= campaign.Defines.DiasporaReachKm;
    }

    private static bool Touches(Campaign campaign, HashSet<int> taken, int region) =>
        campaign.Caches.Secession.Adjacent.TryGetValue(region, out var neighbours) && neighbours.Any(taken.Contains);

    /// <summary>
    /// Keep it a secession. Past the authored share of the country, the regions that only
    /// came along are given back - largest first, and never the core, which is the thing
    /// this was about.
    /// </summary>
    private static void Trim(Nation parent, List<SecessionPiece> leaving, ref long people)
    {
        var cap = SecessionCore.Weights.MaximumShare;
        if (parent.Population <= 0 || cap <= 0f) return;

        while (people / (float)parent.Population > cap)
        {
            SecessionPiece biggest = null;
            foreach (var piece in leaving)
            {
                if (piece.Cause != SecessionCause.Discontent) continue;
                if (biggest is null || piece.Population > biggest.Population) biggest = piece;
            }
            // Nothing left to give back but the grievance itself, which does not get given
            // back: a people leaving is the thing that happened, whatever share of the
            // country it turns out to be.
            if (biggest is null) return;
            leaving.Remove(biggest);
            people -= biggest.Population;
        }
    }

    /// <summary>Make the country, move the ground, and find out what the old state does.</summary>
    /// <summary>
    /// Which of the three things this was.
    ///
    /// The order is the order the facts rank in. If most of what left went for its own
    /// reasons rather than a people's, it was a revolt about conditions whatever else was
    /// true of it. Otherwise a people that the state is not for is the defining fact. Only
    /// when the people IS the state's own - a secession by the majority's own kin - does the
    /// faith become the thing that explains it, which is what a sectarian split actually is.
    /// </summary>
    private static string RevoltKind(Nation parent, IReadOnlyList<SecessionPiece> leaving,
        string culture, long people)
    {
        long national = 0, federal = 0;
        foreach (var piece in leaving)
        {
            if (piece.Cause == SecessionCause.Nationality) national += piece.Population;
            else if (piece.Cause == SecessionCause.Federal) federal += piece.Population;
        }
        if (people > 0 && federal / (double)people >= 0.5) return "federal";
        if (people <= 0 || national / (double)people < 0.5) return "discontent";

        // Faith, not language, is what separates the remaining two - and the first draft of
        // this asked whether the seceding culture was one of the parent's own, which can
        // never be true: the core is BUILT from a people the state is not for, so that
        // branch was unreachable and `sectarian` was dead in twenty-seven secessions.
        var theirs = DemographyCatalog.PrimaryCultures(parent.Tag);
        var parentFaith = theirs.Count > 0 ? DemographyCatalog.FaithOf(theirs[0]) : null;
        var ourFaith = DemographyCatalog.FaithOf(culture);
        if (parentFaith is { Count: > 0 } && ourFaith is { Count: > 0 } &&
            !string.Equals(parentFaith[0].Religion, ourFaith[0].Religion, StringComparison.OrdinalIgnoreCase))
            return "sectarian";
        return "national";
    }

    /// <summary>
    /// Put it to the player, and take the border as it stands until they answer.
    ///
    /// Accepted is the honest interim state rather than a default: the region HAS left, and
    /// the parent has not yet decided to do anything about it. Choosing to send the army is
    /// what turns that into a war, and until then the world is simply a country smaller than
    /// it was this morning.
    /// </summary>
    private static SecessionOutcome Ask(Campaign campaign, Nation parent, Nation born,
        IReadOnlyList<SecessionPiece> leaving, long people, long was, out string reason)
    {
        var names = string.Join(", ", leaving.Take(4).Select(piece => piece.Name));
        if (leaving.Count > 4) names += $" and {leaving.Count - 4} more";
        SecessionResponse.Ask(campaign, parent, born, names, people, was);
        reason = "put to the player";
        return SecessionOutcome.Accepted;
    }

    private static string Slug(string value) =>
        string.IsNullOrWhiteSpace(value) ? "" : value.Trim().ToLowerInvariant().Replace(' ', '_');

    /// <summary>
    /// One region goes now, by the same road the week takes: founded, given the ground it
    /// stands on, armed, and answered by the country it left. For the console and for a mod's
    /// scripted event - a secession somebody wants to happen rather than one that has built
    /// up. The people who found it are the region's own largest, unless a mod names others.
    /// </summary>
    public static SecessionReport Force(Campaign campaign, ScenarioState state, string culture = null,
        SecessionCause cause = SecessionCause.Nationality)
    {
        SecessionReport report = null;
        foreach (var _ in ForceStages(campaign, state, result => report = result, culture, cause)) { }
        return report;
    }

    internal static IEnumerable<int> ForceStages(Campaign campaign, ScenarioState state,
        Action<SecessionReport> onDone, string culture = null,
        SecessionCause cause = SecessionCause.Nationality)
    {
        if (campaign?.ProvinceMap is null || state is null || LakeRegions.IsWaterState(state)) yield break;
        var parent = campaign.NationByMapIndex(state.NationMapIndex);
        if (parent is null || campaign.StatesOf(parent).Length < 2) yield break;
        if (string.IsNullOrWhiteSpace(culture))
        {
            var byCulture = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var group in state.PopulationGroups)
                byCulture[group.Culture] = byCulture.GetValueOrDefault(group.Culture) + group.Size;
            string topCulture = null;
            var topSize = -1L;
            foreach (var pair in byCulture)
                if (topCulture is null || pair.Value > topSize) { topCulture = pair.Key; topSize = pair.Value; }
            culture = topCulture ?? parent.Tag;
        }
        var piece = new SecessionPiece
        {
            MapIndex = state.MapIndex, Name = state.Name,
            Cause = cause, Population = state.Population
        };
        foreach (var _ in SecedeStages(campaign, parent, new List<SecessionPiece> { piece }, culture, state.Population,
                     onDone, SecessionRoute.Forced))
            yield return 0;
    }

    /// <summary>
    /// A civil war: part of the country under an armed opposition of its own people, not a
    /// nation leaving. The same founding as a secession - ground, militia, defecting
    /// garrisons - but nobody is asked and nobody lets it go: it is a war from the first day,
    /// and the side that rose is named for what it wants rather than for whom it is
    /// (CivilWarOutbreak).
    /// </summary>
    /// <remarks>
    /// <paramref name="countsAsOutbreak"/> false keeps a rising out of the world's yearly count of
    /// civil wars begun (CivilWarOutbreak.Budget): the second and later waves of one state's
    /// collapse (StateFailure) are the same breakdown spreading, not new civil wars somewhere
    /// else, and counting them would let one failing state silence every other country's
    /// outbreak for a year.
    /// </remarks>
    internal static SecessionReport Uprising(Campaign campaign, Nation parent, IReadOnlyList<ScenarioState> regions,
        Action<Nation> shape, bool countsAsOutbreak = true)
    {
        SecessionReport report = null;
        foreach (var _ in UprisingStages(campaign, parent, regions, r => report = r, shape, countsAsOutbreak,
                     SecessionRoute.StateFailureUprising)) { }
        return report;
    }

    internal static IEnumerable<int> UprisingStages(Campaign campaign, Nation parent, IReadOnlyList<ScenarioState> regions,
        Action<SecessionReport> onDone, Action<Nation> shape, bool countsAsOutbreak = true,
        SecessionRoute route = SecessionRoute.CivilWar)
    {
        if (campaign?.ProvinceMap is null || parent is null || regions is null || regions.Count == 0) yield break;
        var leaving = new List<SecessionPiece>(regions.Count);
        long people = 0;
        for (var i = 0; i < regions.Count; i++)
        {
            var state = regions[i];
            leaving.Add(new SecessionPiece
            {
                MapIndex = state.MapIndex, Name = state.Name, Population = state.Population, Cause = SecessionCause.Discontent
            });
            people += state.Population;
        }
        foreach (var _ in SecedeStages(campaign, parent, leaving, "", people, report =>
                 {
                     Recent.Add(report);
                     onDone?.Invoke(report);
                 }, route, shape, fight: true, countsAsOutbreak: countsAsOutbreak))
            yield return 0;
    }

    /// <summary>
    /// A people's own regions leaving a state that is coming apart, by the ordinary road of a
    /// secession: founded for that people, given the ground, armed, and answered by the state
    /// it left the way every secession is answered (SecessionCore.Response, or the player asked).
    /// The weekly secession waits for the pressure to reach the line in each region and for the
    /// state's cooling-off period; a collapsing centre (StateFailure) has stopped being able to
    /// hold either, so this takes the regions it is given as they are.
    /// </summary>
    internal static SecessionReport Breakaway(Campaign campaign, Nation parent, IReadOnlyList<ScenarioState> regions,
        string culture)
    {
        if (campaign?.ProvinceMap is null || parent is null || regions is null || regions.Count == 0 ||
            string.IsNullOrWhiteSpace(culture)) return null;
        var leaving = new List<SecessionPiece>(regions.Count);
        long people = 0;
        for (var i = 0; i < regions.Count; i++)
        {
            var state = regions[i];
            leaving.Add(new SecessionPiece
            {
                MapIndex = state.MapIndex, Name = state.Name, Population = state.Population,
                Cause = SecessionCause.Nationality
            });
            people += state.Population;
        }
        var report = Secede(campaign, parent, leaving, culture, people);
        if (report is not null) Recent.Add(report);
        return report;
    }

    private static SecessionReport Secede(Campaign campaign, Nation parent,
        List<SecessionPiece> leaving, string culture, long people, Action<Nation> shape = null, bool fight = false,
        bool countsAsOutbreak = true)
    {
        SecessionReport report = null;
        foreach (var _ in SecedeStages(campaign, parent, leaving, culture, people, r => report = r,
                     SecessionRoute.CollapseNational, shape, fight, countsAsOutbreak)) { }
        return report;
    }

    private static IEnumerable<int> SecedeStages(Campaign campaign, Nation parent,
        List<SecessionPiece> leaving, string culture, long people, Action<SecessionReport> onDone,
        SecessionRoute route, Action<Nation> shape = null, bool fight = false, bool countsAsOutbreak = true)
    {
        if (!RegionalResourcePartition.ValidAccounts(parent)) yield break;
#if DOF_KERNEL_TELEMETRY
        var audit = new TransferAudit(route, people, leaving.Count,
            SecessionCore.Weights.MinimumPopulation, SecessionCore.Weights.MaximumShare);
#endif
        for (var i = leaving.Count - 1; i >= 0; i--)
            if (RevoltRecovery.DaysLeft(campaign, parent, campaign.StateByMapIndex(leaving[i].MapIndex)) != 0)
                leaving.RemoveAt(i);
        if (leaving.Count == 0) yield break;
        // Political succession cannot repaint a third party's military occupation.
        // Do this before creating a tag, transferring accounts, or drawing a response.
        var provinces = RevoltTerritory.Select(campaign, parent, ref leaving);
        if (provinces.Count == 0 || leaving.Count == 0) yield break;
        yield return 0;
        people = 0;
        for (var i = 0; i < leaving.Count; i++) people += leaving[i].Population;
        if (people <= 0) yield break;
        double residentTotal = 0;
        var parentStates = campaign.StatesOf(parent);
        for (var i = 0; i < parentStates.Length; i++) residentTotal += parentStates[i].Population;
        var was = parent.Population;
        var revolt = RevoltKind(parent, leaving, culture, people);
        var matchingMovement = FindMatchingMovement(campaign, leaving);
        float retainedFund = matchingMovement?.Treasury ?? 0f;
        var resourceShare = (float)Math.Clamp(people / Math.Max(1d, residentTotal), 0d, 1d);
        if (!RegionalResourcePartition.CanRetain(parent, resourceShare, retainedFund)) yield break;
        Nation born;
        if (matchingMovement is not null)
        {
            born = matchingMovement;
            // A government in exile coming home is that country restored, not a rising born today:
            // its birth record stays what it was, or the next time it lost its ground it would be
            // read as never having had a government (MovementFall.HadGovernment). The war's live
            // link to the state it rose against is written below by SecessionResponse.Begin.
            if (!(MovementFall.GovernmentInExile(born.Movement) && MovementFall.HadGovernment(campaign, born)))
            {
                born.FoundedInRevolt = revolt;
                born.SecededFromId = parent.Id;
            }
            // Permanent: the live link may be cleared by a later peace, and this one may not.
            born.RevoltParentId = parent.Id;
            var movementStateName = MovementCatalog.Of(matchingMovement.Movement?.Id)?.StateName;
            if (!string.IsNullOrEmpty(movementStateName)) born.Name = movementStateName;
            var share = parent.Population <= 0 ? 0f : M.Clamp01(people / (float)parent.Population);
            born.Population = people;
            born.Gdp = parent.Gdp * share;
            born.ManpowerReserve = parent.ManpowerReserve * share;
            born.OutputScale = parent.OutputScale;
            born.StandardOfLiving = parent.StandardOfLiving;
            born.Literacy = parent.Literacy;
            born.LiteracyOffset = parent.LiteracyOffset;
            born.Productivity = parent.Productivity;
            born.Urbanisation = parent.Urbanisation;
            born.AgricultureShare = parent.AgricultureShare;
            born.TaxRate = parent.TaxRate;
            born.WelfareSpending = parent.WelfareSpending;
            born.EducationSpending = parent.EducationSpending;
            born.Stability = SecessionCore.Weights.Stability;
            born.WarSupport = SecessionCore.Weights.WarSupport;
            PoliticsCore.SetRegime(campaign, born, "provisional_government", null, RegimeCause.Secession, parent.Id);
            born.PoliticsChangedDay = campaign.ElapsedDays;
            MovementRules.GraduateToStatehood(campaign, born);
            if (!(MovementFall.GovernmentInExile(born.Movement) && MovementFall.HadGovernment(campaign, born)) &&
                SecessionColours.ClashesWithNeighbors(campaign, born, leaving.Select(p => p.MapIndex)))
            {
                born.Color = SecessionColours.Choose(campaign, parent, born.Tag, leaving.Select(p => p.MapIndex));
            }
        }
        else
        {
            born = Found(campaign, parent, leaving, culture, people, revolt);
            if (born is null) yield break;
            born.FoundedInRevolt = revolt;
            born.SecededFromId = parent.Id;
            born.RevoltParentId = parent.Id;
        }
        yield return 0;
        // The land that left is the new country's homeland from its first minute: without
        // this seed the fall flow (MovementFall.Decide) never sees a secession-born country
        // that later loses everything, and it lingers for ever as a stateless ghost with an
        // economy, a militia and no ground.
        //
        // The core, not everything that came along, and added to rather than replaced: a homeland
        // rewritten with whatever left each time drifted across the map with every fall and rise.
        var homeland = new List<int>(leaving.Count);
        for (var i = 0; i < leaving.Count; i++)
            if (leaving[i].Cause != SecessionCause.Discontent) homeland.Add(leaving[i].MapIndex);
        if (homeland.Count == 0)
            for (var i = 0; i < leaving.Count; i++) homeland.Add(leaving[i].MapIndex);
        if (campaign.Homelands.TryGetValue(born.Id, out var earlier) && earlier is { Count: > 0 })
        {
            var merged = new List<int>(earlier.Count + homeland.Count);
            var seenHome = new HashSet<int>();
            for (var i = 0; i < earlier.Count; i++) if (seenHome.Add(earlier[i])) merged.Add(earlier[i]);
            for (var i = 0; i < homeland.Count; i++) if (seenHome.Add(homeland[i])) merged.Add(homeland[i]);
            homeland = merged;
        }
        campaign.Homelands[born.Id] = homeland;
        var coreRegions = new HashSet<int>(homeland);
        // A people taking back its own ground under its own exiled government is that country
        // restored, not the parent's opposition: Ukraine's government rose in occupied Chernihiv,
        // was renamed Russia's "transitional council", won, and became Russia.
        if (matchingMovement is null) shape?.Invoke(born);

        // Partition productive capacity BEFORE changing the parent's resident count:
        // ProductionCapacity already scales its reference by the population still present.
        RegionalResourcePartition.Transfer(parent, born, resourceShare, retainedFund);
        yield return 0;
        // Not a conquest. It is standing on the ground it already lived on, and a state born
        // an international pariah for that would be the wrong answer twice over.
        StatePartition.Annex(campaign, provinces, born, asConquest: false);
        yield return 0;
        RegionalResourcePartition.RecountResidents(campaign, parent, born);
        var departedStates = campaign.StatesOf(born);
        // For a region cut by an occupation, inherit only the residents actually leaving,
        // not the entire region's money, debt, research or production capacity.
        var causes = new Dictionary<int, SecessionCause>(leaving.Count);
        for (var i = 0; i < leaving.Count; i++) causes[leaving[i].MapIndex] = leaving[i].Cause;
        leaving = new List<SecessionPiece>(departedStates.Length);
        for (var i = 0; i < departedStates.Length; i++)
        {
            var state = departedStates[i];
            leaving.Add(new SecessionPiece
            {
                MapIndex = state.MapIndex, Name = state.Name, Population = state.Population,
                Cause = causes.GetValueOrDefault(state.MapIndex,
                    causes.GetValueOrDefault(state.ParentMapIndex, SecessionCause.Discontent))
            });
        }
        people = born.Population;
        CampaignDiplomacy.ForgetBorders();
        SecessionResearch.Inherit(campaign, parent, born, departedStates, was);

        for (var i = 0; i < leaving.Count; i++)
            if (campaign.StateByMapIndex(leaving[i].MapIndex) is { } pieceState)
                pieceState.SecessionPressure = 0f;

        parent.LastSecessionDay = campaign.ElapsedDays;
        born.LastSecessionDay = campaign.ElapsedDays;
        // The capital stands in the core - the people's own ground - not in whichever region that
        // came along is the most populous: a Dagestani state does not govern from Rostov.
        ScenarioState coreSeat = null;
        ScenarioState anySeat = null;
        for (var i = 0; i < departedStates.Length; i++)
        {
            var s = departedStates[i];
            if (anySeat is null || s.Population > anySeat.Population) anySeat = s;
            if ((coreRegions.Contains(s.MapIndex) || coreRegions.Contains(s.ParentMapIndex)) &&
                (coreSeat is null || s.Population > coreSeat.Population))
                coreSeat = s;
        }
        var seat = coreSeat ?? anySeat;
        if (seat is not null)
        {
            CapitalCore.Establish(campaign, born, seat);
            // Its capital is the city Establish put it in, under that city's name. Only a
            // country that got no city goes by its seat region's name - written over the city's,
            // the region's name was what its organisations and its exported definition said.
            if (CapitalCore.City(born) is null) born.CapitalName = seat.Name;
        }
        yield return 0;
        campaign.LocateCapitals(preserveExisting: true);
        yield return 0;
        // A revived movement keeps the name it fell with only while that name still describes
        // the ground it has come back on.
        if (matchingMovement is not null) NationNaming.Refit(campaign, born, "revived");

        // Its baseline is its own. A country that has never been this country before has no
        // institutions to take credit for, so what the formula explains is all there is -
        // which is also what makes a new state fragile in exactly the way it should be.
        born.StabilityBias = 0f;
        born.StabilityBias = born.Stability - StabilityCore.Target(campaign, born);

        var raised = RaiseFoundingMilitia(campaign, born);
        yield return 0;

        // A country nobody is playing answers the way it always has. A country somebody is
        // playing is asked, because this is the largest thing that happens to a state and
        // rolling for it is the game playing that turn instead of the player.
        var reason = "";
        SecessionResponse.Begin(campaign, parent, born);
        var outcome = parent.IsHuman && !campaign.ObserverMode
            ? Ask(campaign, parent, born, leaving, people, was, out reason)
            : fight ? SecessionOutcome.Contested : SecessionCore.Response(campaign, parent, leaving, out reason);
        yield return 0;
        if (outcome == SecessionOutcome.Contested)
        {
            var war = CampaignDiplomacy.DeclareWar(campaign, parent.Id, born.Id,
                leaving[0].MapIndex, fight ? "uprising" : "secession", onOwnInitiative: false);
            // Refused, and unable to do anything about it - a truce, an alliance, no way to
            // reach them. That is an acceptance whatever the cabinet thinks, and recording
            // it as one keeps the state of the world honest.
            if (war is null)
            {
                CampaignDiplomacy.CanDeclareWar(campaign, parent.Id, born.Id, out var refusal);
                reason += $"; could not go to war: {refusal}";
                outcome = SecessionOutcome.Accepted;
            }
            else
            {
                yield return 0;
                // Part of the garrison standing on the ground goes over: the war is fought by
                // soldiers who were the state's last week, not by four companies of militia.
                var provinceSet = new HashSet<int>(provinces);
                var defected = Reintegration.Defect(campaign, parent, born, provinceSet);
                if (defected > 0)
                {
                    FrontPlanner.ReassignAi(campaign, war);
                    if (DiagnosticLogs.Enabled)
                        DiagnosticLogs.Write("simulation", $"SECESSION_DEFECTION born={born.Tag} formations={defected}");
                }
                yield return 0;
                // The loyal rest do not simply stand on the new state's ground and starve: each
                // goes home or digs in as a pocket of resistance (StrandedGarrisons).
                StrandedGarrisons.AtRising(campaign, parent, born, provinces);
            }
        }
        if (outcome == SecessionOutcome.Accepted)
        {
            // A negotiated independence still divides the garrison standing on the ground.
            // The new state is not born with only a militia because the parent signed a paper.
            var provinceSet = new HashSet<int>(provinces);
            var defected = Reintegration.Defect(campaign, parent, born, provinceSet,
                campaign.Defines.PeacefulSecessionDefectionShare);
            if (defected > 0 && DiagnosticLogs.Enabled)
                DiagnosticLogs.Write("simulation",
                    $"SECESSION_PEACEFUL_DEFECTION born={born.Tag} formations={defected}");
        }
        if (outcome == SecessionOutcome.Accepted && (!parent.IsHuman || campaign.ObserverMode))
            parent.DecisionAvailableDay.Remove(SecessionResponse.Prefix + born.Id);
        if (outcome == SecessionOutcome.Accepted && (!parent.IsHuman || campaign.ObserverMode))
            OpinionSystem.Remember(campaign, CampaignDiplomacy.Get(campaign, born.Id, parent.Id), "let_us_go");
        OpinionSystem.Remember(campaign, CampaignDiplomacy.Get(campaign, parent.Id, born.Id), "seceded_from_us");

        if (fight && countsAsOutbreak) CivilWarOutbreak.RecordStart(campaign);
        campaign.Chronicle.Record(campaign, fight ? "civil_war" : outcome == SecessionOutcome.Contested ? "secession_contested" : "secession",
            born.Id, parent.Id, place: leaving[0].Name);
        campaign.MarkStrategicChange();
        DiagnosticLogs.Write("simulation",
            $"SECESSION parent={parent.Tag} born={born.Tag} culture={culture} " +
            $"regions={leaving.Count} core={leaving.Count(p => p.Cause == SecessionCause.Nationality)} " +
            $"people={people} militia={raised} revolt={revolt} outcome={outcome} reason={reason}");

        if (onDone is null) yield break;
        var report = new SecessionReport
        {
            Seceded = born,
            Parent = parent,
            Outcome = outcome,
            Culture = culture,
            Regions = leaving.Count,
            Population = people,
            ParentPopulation = was,
            Reason = reason,
            Revolt = revolt,
            Pieces = leaving
        };
#if DOF_KERNEL_TELEMETRY
        Audits.Add(report, audit);
        campaign.SecessionAuditSink?.Add(report);
#endif
        onDone(report);
    }

    /// <summary>
    /// A tag, a name, a colour, a capital and a politics.
    ///
    /// It does not inherit the arrangement it left: a state founded by people who have just
    /// refused to be governed by somebody is provisional by definition, and what it believes
    /// is the thing it seceded over. What it does inherit is the conditions - how literate
    /// it is, what it can produce, what a week of its economy is worth - because those are
    /// facts about the ground rather than about the flag that was over it.
    /// </summary>
    internal static bool CanFoundSettlement(Campaign c, Nation parent, string culture) =>
        FoundingIdentity(c, culture, parent.Tag, out var mapIndex).Length > 0 && mapIndex > 0;

    internal static Nation FoundSettlement(Campaign c, Nation parent, IReadOnlyList<ScenarioState> regions, string culture) =>
        Found(c, parent, regions.Select(s => new SecessionPiece { MapIndex = s.MapIndex, Name = s.Name,
            Population = s.Population, Cause = SecessionCause.Nationality }).ToList(), culture,
            regions.Sum(s => s.Population), "national");

    internal static Nation FoundReleased(Campaign c, Nation parent, List<SecessionPiece> leaving, string culture, long people) =>
        Found(c, parent, leaving, culture, people);

    private static Nation Found(Campaign campaign, Nation parent, List<SecessionPiece> leaving,
        string culture, long people, string revolt = "")
    {
        var tag = FoundingIdentity(campaign, culture, parent.Tag, out var mapIndex);
        if (tag.Length == 0 || mapIndex <= 0) return null;

        var weights = SecessionCore.Weights;
        var share = parent.Population <= 0 ? 0f : M.Clamp01(people / (float)parent.Population);

        SecessionPiece seat = null;
        foreach (var piece in leaving)
            if (piece.Cause is SecessionCause.Nationality or SecessionCause.Federal &&
                (seat is null || piece.Population > seat.Population)) seat = piece;
        // Otherwise the most populous region that left, not whichever was listed first.
        if (seat is null)
            foreach (var piece in leaving)
                if (seat is null || piece.Population > seat.Population) seat = piece;
        var seatState = campaign.StateByMapIndex(seat.MapIndex);
        var theirs = NamedForItsPeople(campaign, culture, leaving);

        var born = campaign.AddNation(PoliticsCore.Founded(campaign, new Nation
        {
            Tag = tag,
            Iso = tag,
            Name = NameFor(campaign, theirs ? culture : "", seatState?.Id ?? "", seat.Name, parent),
            Continent = parent.Continent,
            Region = parent.Region,
            Color = SecessionColours.Choose(campaign, parent, tag, leaving.Select(p => p.MapIndex),
                theirs ? DemographyCatalog.Culture(culture)?.Colour ?? "" : ""),
            MapIndex = mapIndex,
            CapitalName = seat.Name,
            Population = people,

            // The parent's per-head figures, because they describe the people who just left
            // rather than the government they left. The economy re-derives all of it on the
            // week; these are what it is worth until it does.
            Gdp = parent.Gdp * share,
            Treasury = MathF.Max(0f, parent.Treasury * share),
            ManpowerReserve = parent.ManpowerReserve * share,
            OutputScale = parent.OutputScale,
            StandardOfLiving = parent.StandardOfLiving,
            Literacy = parent.Literacy,
            LiteracyOffset = parent.LiteracyOffset,
            Productivity = parent.Productivity,
            Urbanisation = seatState?.Urbanization ?? parent.Urbanisation,
            AgricultureShare = parent.AgricultureShare,
            TaxRate = parent.TaxRate,
            WelfareSpending = parent.WelfareSpending,
            EducationSpending = parent.EducationSpending,

            // Everything is new and nothing is settled, and the war support of a country on
            // the morning it declared itself is the highest it will ever be.
            Stability = weights.Stability,
            WarSupport = weights.WarSupport,
            DeclaredCulture = culture ?? "",
            PoliticsChangedDay = campaign.ElapsedDays
        }, "provisional_government", "nationalism", RegimeCause.Secession, parent.Id));

        if (!string.IsNullOrEmpty(culture) && !born.FoundedCultures.Contains(culture))
            born.FoundedCultures.Add(culture);

        // The capital is a place, not a coordinate the parent had. Put it in the seat region
        // and let LocateCapitals work the rest out from the ground.
        var capital = CapitalOf(campaign, seatState);
        born.CapitalLatitude = capital.Latitude;
        born.CapitalLongitude = capital.Longitude;

        DeclarePeoples(campaign, born, culture, leaving);
        // The circumstances of the birth decide part of the name: a rising calls itself free,
        // a treaty release does not. Set before naming, because naming reads it.
        if (!string.IsNullOrWhiteSpace(revolt)) born.FoundedInRevolt = revolt;
        using var naming = new Loc.StoredNameScope();
        using var names = new NationNaming.NameScan(campaign, born);
        NationNaming.ApplyWithNames(campaign, born, parent,
            leaving.Select(piece => piece.MapIndex).ToArray(), "auto", culture, names);
        EnsureDistinctSplinterName(campaign, parent, born, seat.Name, names);
        return born;
    }

    /// <summary>
    /// Guarantees a newly founded splinter or civil-war survivor never clones its living parent's
    /// or a sibling splinter's display name (eliminating duplicate "Republic of Russia" x4 clones).
    /// </summary>
    internal static void EnsureDistinctSplinterName(Campaign campaign, Nation parent, Nation born, string seatName,
        NationNaming.NameScan names = default)
    {
        using var naming = new Loc.StoredNameScope();
        if (campaign is null || born is null) return;
        if (born.Name.StartsWith("rising:", StringComparison.Ordinal)) return;
        if (!NameClashesWithLiving(campaign, born, born.Name, names) &&
            (string.IsNullOrWhiteSpace(born.CustomName) || !NameClashesWithLiving(campaign, born, born.CustomName, names)))
            return;

        var cleanSeat = StripAdministrativeSuffix(seatName);
        if (string.IsNullOrWhiteSpace(cleanSeat))
            cleanSeat = StripAdministrativeSuffix(campaign.StatesOf(born).OrderByDescending(s => s.Population).FirstOrDefault()?.Name ?? "");
        if (string.IsNullOrWhiteSpace(cleanSeat)) cleanSeat = born.CapitalName;
        if (string.IsNullOrWhiteSpace(cleanSeat)) cleanSeat = born.Tag;

        var candidate = cleanSeat;
        if (NameClashesWithLiving(campaign, born, candidate, names))
            candidate = $"{IdeologyPrefix(born.Ideology)} {cleanSeat}".Trim();
        if (NameClashesWithLiving(campaign, born, candidate, names))
            candidate = $"Free {cleanSeat}";
        if (NameClashesWithLiving(campaign, born, candidate, names))
            candidate = $"{cleanSeat} ({born.Tag})";

        born.CustomName = "";
        born.FoundNameKind = "region";
        NationNaming.RecordSeatName(campaign, born, parent, candidate);
    }

    /// <summary>
    /// Names a civil-war rising that survived a stalemate without replacing its parent: uses its
    /// actual regional seat + distinct colour instead of copying the parent's name ("Russia" -> x4).
    /// </summary>
    internal static void AssignDistinctSurvivorIdentity(Campaign campaign, Nation survivor, Nation parent, string fallbackLabel)
    {
        using var naming = new Loc.StoredNameScope();
        if (campaign is null || survivor is null) return;
        var seat = campaign.StatesOf(survivor).OrderByDescending(s => s.Population).FirstOrDefault();
        var cleanSeat = CountryNames.SanitizeRisingText(StripAdministrativeSuffix(seat?.Name ?? survivor.CapitalName ?? ""));
        if (CountryNames.HasRisingRecipe(cleanSeat) || NationNaming.LooksLikeKey(cleanSeat)) cleanSeat = "";

        var cleanFallback = (fallbackLabel ?? "").Trim();
        if (cleanFallback.StartsWith("rising:", StringComparison.Ordinal))
            cleanFallback = CountryNames.TryUnwrapRisingBase(cleanFallback, out _, out var unwrapped) ? unwrapped : "";
        else if (CountryNames.HasRisingRecipe(cleanFallback))
            cleanFallback = CountryNames.SanitizeRisingText(cleanFallback);
        if (string.IsNullOrWhiteSpace(cleanFallback) ||
            CountryNames.HasRisingRecipe(cleanFallback) ||
            NationNaming.LooksLikeKey(cleanFallback))
            cleanFallback = "";

        var preferred = !string.IsNullOrWhiteSpace(cleanFallback) && !NameClashesWithLiving(campaign, survivor, cleanFallback)
            ? cleanFallback
            : cleanSeat;
        if (string.IsNullOrWhiteSpace(preferred) || NameClashesWithLiving(campaign, survivor, preferred))
            preferred = !string.IsNullOrWhiteSpace(cleanSeat)
                ? $"{IdeologyPrefix(survivor.Ideology)} {cleanSeat}".Trim()
                : $"{IdeologyPrefix(survivor.Ideology)} {survivor.Tag}".Trim();
        if (NameClashesWithLiving(campaign, survivor, preferred))
            preferred = !string.IsNullOrWhiteSpace(cleanSeat)
                ? $"{cleanSeat} ({survivor.Tag})".Trim()
                : $"{IdeologyPrefix(survivor.Ideology)} {survivor.Tag} ({survivor.Tag})".Trim();

        preferred = CountryNames.SanitizeRisingText(preferred);
        if (string.IsNullOrWhiteSpace(preferred) || CountryNames.HasRisingRecipe(preferred) || NationNaming.LooksLikeKey(preferred))
            preferred = !string.IsNullOrWhiteSpace(cleanSeat)
                ? cleanSeat
                : $"{IdeologyPrefix(survivor.Ideology)} {survivor.Tag}".Trim();

        survivor.CustomName = "";
        survivor.NameProclaimed = true;
        survivor.FoundNameKind = seat is { Id.Length: > 0 } ? "region" : "literal";
        survivor.FoundNameId = seat is { Id.Length: > 0 } ? seat.Id : "";
        NationNaming.RecordSeatName(campaign, survivor, parent, preferred);
        if (parent is not null &&
            (string.Equals(survivor.Color, parent.Color, StringComparison.OrdinalIgnoreCase) ||
             SecessionColours.ClashesWithNeighbors(campaign, survivor)))
            survivor.Color = SecessionColours.Choose(campaign, parent, survivor.Tag,
                campaign.StatesOf(survivor).Select(s => s.MapIndex));
    }

    private static bool NameClashesWithLiving(Campaign campaign, Nation self, string candidate,
        NationNaming.NameScan names = default)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return true;
        var norm = candidate.Trim();
        foreach (var other in campaign.Nations)
        {
            if (other.Id == self.Id || other.Movement is not null) continue;
            if (other.Population <= 0 && campaign.StatesOf(other).Length == 0) continue;
            if (string.Equals(other.Name, norm, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(other.CustomName, norm, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(names.Resolve(other, false), norm, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(names.Resolve(other, true), norm, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static string IdeologyPrefix(string ideology) => (ideology ?? "").ToLowerInvariant() switch
    {
        "communism" => "People's",
        "socialism" => "Socialist",
        "liberalism" or "social_democracy" => "Free",
        "conservatism" => "Constitutional",
        "traditionalism" => "Sovereign",
        "nationalism" => "National",
        "fascism" => "Nationalist",
        "theocratic_rule" => "Sacred",
        _ => "Free"
    };

    /// <summary>
    /// Say who the new country is for, which nothing else can say for it.
    ///
    /// The grievance it was founded on, and then every people that is actually a majority
    /// somewhere inside it - because a country founded on Tatarstan and two Russian-majority
    /// oblasts next door is a country for Tatars and Russians in the same plain sense that
    /// Belgium is a country for two peoples, and calling the second group foreigners in a
    /// state they make up half of would be a lie the whole simulation then acts on.
    ///
    /// Without this a new tag is for nobody: history/countries has never heard of it, so every
    /// person in it counts as a minority of it, and it dissolves into its own provinces
    /// within a few years of being founded.
    /// </summary>
    private static void DeclarePeoples(Campaign campaign, Nation born, string culture,
        List<SecessionPiece> leaving)
    {
        var peoples = new List<string>();
        if (!string.IsNullOrWhiteSpace(culture)) peoples.Add(culture);

        foreach (var piece in leaving)
        {
            var state = campaign.States.Find(candidate => candidate.MapIndex == piece.MapIndex);
            if (state is null || state.Population <= 0) continue;
            var largest = EconomySystem.DominantCulture(state);
            if (largest.Culture is null) continue;
            if (largest.Size * 2 < state.Population) continue;
            if (!peoples.Contains(largest.Culture, StringComparer.OrdinalIgnoreCase))
                peoples.Add(largest.Culture);
        }

        // A country founded on ground with no majority anywhere is still for somebody: the
        // largest single people in it. Better a state that is for its plurality than a state
        // that is for nobody.
        if (peoples.Count == 0)
        {
            var tally = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var piece in leaving)
            {
                var state = campaign.States.Find(candidate => candidate.MapIndex == piece.MapIndex);
                if (state is null) continue;
                foreach (var (people, size) in EconomySystem.Cultures(state))
                    tally[people] = tally.GetValueOrDefault(people) + size;
            }
            var best = "";
            long bestSize = 0;
            foreach (var (people, size) in tally)
                if (size > bestSize) { best = people; bestSize = size; }
            if (best.Length > 0) peoples.Add(best);
        }

        born.FoundedCultures.Clear();
        born.FoundedCultures.AddRange(peoples);
        DemographyCatalog.Declare(born.Tag, peoples);
    }

    /// <summary>
    /// Whether a new country takes its people's name and colour - Kurdistan, Catalonia - or its
    /// seat region's, as Transnistria and Somaliland did.
    ///
    /// A people's name says whose state it is, and that is only true when they are the largest
    /// people on the ground leaving with them. The regions that came along for their own reasons
    /// can outnumber the core many times over: refugees from a war next door became the largest
    /// people of one border region of Egypt, four discontented provinces joined them, and the
    /// country that came out was "Palestine" - twenty-seven million Egyptians under another
    /// people's flag. A secession with nobody along for the ride - one region, or a scripted one
    /// that names its people - keeps the people's name, because there the claim is the point.
    /// </summary>
    public static bool NamedForItsPeople(Campaign campaign, string culture, IReadOnlyList<SecessionPiece> leaving) =>
        !string.IsNullOrWhiteSpace(culture) &&
        !leaving.Any(piece => piece.Cause == SecessionCause.Federal) &&
        (!leaving.Any(piece => piece.Cause == SecessionCause.Discontent) || LeadsTheGround(campaign, culture, leaving));

    /// <summary>Whether this people is the largest on the ground that is leaving, counted region by region.</summary>
    public static bool LeadsTheGround(Campaign campaign, string culture, IReadOnlyList<SecessionPiece> leaving)
    {
        if (campaign is null || string.IsNullOrWhiteSpace(culture) || leaving is null) return false;
        var tally = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var piece in leaving)
        {
            var state = campaign.StateByMapIndex(piece.MapIndex);
            if (state is null) continue;
            EconomySystem.AccumulateCultures(state, tally);
        }
        var theirs = tally.GetValueOrDefault(culture);
        if (theirs <= 0) return false;
        foreach (var (_, size) in tally)
            if (size > theirs) return false;
        return true;
    }

    /// <summary>Where the middle of the new country's largest region is.</summary>
    private static (float Latitude, float Longitude) CapitalOf(Campaign campaign, ScenarioState seat)
    {
        if (seat is null || campaign.ProvinceMap is null) return (0f, 0f);
        var topology = campaign.ProvinceMap;
        double latitude = 0, longitude = 0;
        var counted = 0;
        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            if (topology.ProvinceToState[province] != (ushort)seat.MapIndex) continue;
            var centre = topology.CenterOf(province);
            latitude += centre.Latitude;
            longitude += centre.Longitude;
            counted++;
        }
        return counted == 0 ? (0f, 0f) : ((float)(latitude / counted), (float)(longitude / counted));
    }

    /// <summary>
    /// What to call it (item 42 on the list).
    ///
    /// It used to be the people's adjective: a Tatar secession was a country called "Tatar",
    /// and Koreans leaving South Korea founded "Korean", which is not a country name so much
    /// as a word left over. Now, in order: the name the people's state has where it has one
    /// (`country` in common/cultures - Kurdistan, Catalonia, Ichkeria); otherwise the region
    /// it was founded on, because that is what such a state is called - Tatarstan,
    /// Transnistria, Somaliland - and certainly when the people leaving are the same people
    /// as the country they left, where the adjective would be the country's own; and the
    /// adjective only when there is not even a region name to use.
    /// </summary>
    internal static string NameFor(Campaign campaign, string culture, string regionId, string seat, Nation parent)
    {
        using var naming = new Loc.StoredNameScope();
        using var names = new NationNaming.NameScan(campaign);
        var definition = DemographyCatalog.Culture(culture);
        var country = definition?.Country;
        if (!string.IsNullOrWhiteSpace(country))
        {
            var homeland = definition.CountryRegions.Count == 0 ||
                definition.CountryRegions.Any(prefix => regionId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            var exists = campaign.Nations.Any(n =>
                n != parent &&
                string.Equals(n.Name, country, StringComparison.OrdinalIgnoreCase) &&
                campaign.StatesOf(n).Length > 0);
            // The seat's own name, unless a country already wears it: Nigeria's Niger State
            // does not found a second Niger beside the real one.
            if ((!homeland || exists) && !WornByAState(campaign, StripAdministrativeSuffix(seat), names))
                return StripAdministrativeSuffix(seat);
        }
        var state = campaign.States.Find(candidate =>
            string.Equals(candidate.Id, regionId, StringComparison.OrdinalIgnoreCase));
        var regions = state is null ? Array.Empty<int>() : new[] { state.MapIndex };
        var (kind, id) = NationNaming.SelectBase(campaign, parent, regions, culture, "auto", false, names);
        var composed = new Nation
        {
            Name = parent?.Name ?? "",
            FoundNameKind = kind,
            FoundNameId = id,
            FoundNameBase = StripAdministrativeSuffix(seat),
            FoundNameForm = NationNaming.FormFor("provisional_government", "nationalism", "")
        };
        var name = NationNaming.Render(campaign, composed, false);
        if (!string.IsNullOrWhiteSpace(name)) return name;
        if (!string.IsNullOrWhiteSpace(seat)) return StripAdministrativeSuffix(seat);
        var people = DemographyCatalog.CultureKey(culture);
        return string.IsNullOrWhiteSpace(people) ? parent?.Name ?? "" : people;
    }

    /// <summary>Whether a country that holds ground already goes by this name. A movement that only hopes to does not count.</summary>
    private static bool WornByAState(Campaign campaign, string name, NationNaming.NameScan names)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        foreach (var nation in campaign.Nations)
            if (nation.Movement is null && campaign.StatesOf(nation).Length > 0 &&
                (string.Equals(names.Resolve(nation, false), name, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(names.Resolve(nation, true), name, StringComparison.OrdinalIgnoreCase)))
                return true;
        return false;
    }

    internal static string StripAdministrativeSuffix(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var trimmed = NationNaming.StripRepublicPrefix(name.Trim());
        foreach (var suffix in new[]
        {
            " Governorate", " Oblast", " Krai", " Province", " Prefecture",
            " Department", " Region", " District", " Voivodeship", " County", " Republic"
        })
        {
            if (trimmed.Length > suffix.Length + 2 &&
                trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return trimmed[..^suffix.Length].Trim();
        }
        return trimmed;
    }

    [ThreadStatic] private static Dictionary<int, long> _secedingPopulationByRegion;
    [ThreadStatic] private static HashSet<int> _matchedHomelandRegions;

    internal static Nation FindMatchingMovement(Campaign campaign, IReadOnlyList<SecessionPiece> leaving)
    {
        if (campaign?.ProvinceMap is null || leaving is null || leaving.Count == 0) return null;
        var peopleByRegion = _secedingPopulationByRegion ??= new Dictionary<int, long>();
        peopleByRegion.Clear();
        long all = 0;
        for (var i = 0; i < leaving.Count; i++)
        {
            var piece = leaving[i];
            var people = Math.Max(0L, piece.Population);
            peopleByRegion[piece.MapIndex] = peopleByRegion.GetValueOrDefault(piece.MapIndex) + people;
            all += people;
        }

        var matched = _matchedHomelandRegions ??= new HashSet<int>();
        foreach (var nation in campaign.Nations)
        {
            if (nation.Movement is not { Landless: true } || CountryMerges.IsMerged(nation.Tag)) continue;
            var homeland = Movements.DefinitionOf(nation)?.Homeland;
            if (homeland is null || homeland.Count == 0) continue;

            // A foreign headquarters gives no claim. At least half of those leaving must
            // live in the movement's homeland. Multiple IDs for one region still count once.
            matched.Clear();
            long inside = 0;
            for (var i = 0; i < homeland.Count; i++)
            {
                if (Movements.StateById(campaign, homeland[i]) is { MapIndex: > 0 } region &&
                    peopleByRegion.TryGetValue(region.MapIndex, out var people) && matched.Add(region.MapIndex))
                    inside += people;
            }
            if (inside > 0 && inside * 2 >= all)
                return nation;
        }
        return null;
    }

    /// <summary>
    /// Three letters nothing else is using. The people's own first, because TAT reads as
    /// something; a numbered fallback after, because a tag that collides is a far worse
    /// thing than a tag that is ugly.
    ///
    /// The numbered fallback held ninety-nine tags an initial, and a world split into every
    /// region ran out of them: 125 of 1,510 regions refused with "could not allocate a new
    /// country tag" (docs/STRESS_1000_COUNTRIES_RU.md). After the ninety-nine,
    /// the initial with a letter and a digit, then every other initial numbered. A world that
    /// never used the ninety-ninth tag never reaches these lines, so nothing earlier changes.
    /// </summary>
    internal static string FreeTag(Campaign campaign, string culture, string avoid) =>
        FoundingIdentity(campaign, culture, avoid, out _, needMap: false);

    private static string FoundingIdentity(Campaign campaign, string culture, string avoid,
        out int mapIndex, bool needMap = true)
    {
        var letters = new string((culture ?? "").Where(char.IsLetter).ToArray()).ToUpperInvariant();
        if (letters.Length < 2) letters = (avoid ?? "XX").ToUpperInvariant();
        if (NativeSecession.TryIdentity(campaign, letters, avoid, out var tag, out mapIndex)) return tag;
        tag = AvailableTag(campaign, letters, avoid);
        mapIndex = needMap && tag.Length != 0 ? FreeMapIndex(campaign) : 0;
        return tag;
    }

    private static string AvailableTag(Campaign campaign, string letters, string avoid)
    {
        bool Available(string candidate) =>
            !string.Equals(candidate, avoid, StringComparison.OrdinalIgnoreCase) && campaign.NationByTag(candidate) is null;

        if (letters.Length >= 3)
        {
            var candidate = letters[..3];
            if (Available(candidate)) return candidate;
        }
        if (letters.Length >= 4)
        {
            var candidate = string.Concat(letters[0], letters[2..4]);
            if (Available(candidate)) return candidate;
        }
        var prefix = letters[..1];
        var taken = ReservedTags(campaign, avoid);
        return NumberedTag(taken, prefix) ?? LetterAndDigitTag(taken, prefix) ?? AnyInitialTag(taken);
    }

    // The fallback can try thousands of tags. Include every alias and
    // retired country, just as NationByTag does, for this proposal only.
    private static HashSet<string> ReservedTags(Campaign campaign, string avoid)
    {
        var taken = new HashSet<string>(campaign.Nations.Count + 1, StringComparer.OrdinalIgnoreCase) { avoid };
        foreach (var nation in campaign.Nations)
        {
            taken.Add(nation.Tag);
            taken.Add(nation.Iso);
        }
        return taken;
    }

    private static string NumberedTag(HashSet<string> taken, string prefix)
    {
        for (var suffix = 1; suffix <= 99; suffix++)
        {
            var candidate = $"{prefix}{suffix:00}";
            if (!taken.Contains(candidate)) return candidate;
        }
        return null;
    }

    private static string LetterAndDigitTag(HashSet<string> taken, string prefix)
    {
        for (var second = 'A'; second <= 'Z'; second++)
            for (var digit = 0; digit <= 9; digit++)
            {
                var candidate = $"{prefix}{second}{digit}";
                if (!taken.Contains(candidate)) return candidate;
            }
        return null;
    }

    private static string AnyInitialTag(HashSet<string> taken)
    {
        for (var initial = 'A'; initial <= 'Z'; initial++)
            if (NumberedTag(taken, initial.ToString()) is { } tag) return tag;
        return "";
    }

    /// <summary>The first unused dynamic map index, or zero when the palette is full.</summary>
    internal static int FreeMapIndex(Campaign campaign)
    {
        // N countries can occupy at most N of the first N + 1 slots.
        var slots = Math.Min(ushort.MaxValue - FirstDynamicMapIndex, campaign.Nations.Count + 1);
        var taken = new bool[slots];
        foreach (var nation in campaign.Nations)
        {
            int index = nation.MapIndex;
            if (index >= FirstDynamicMapIndex && index < FirstDynamicMapIndex + slots)
                taken[index - FirstDynamicMapIndex] = true;
        }
        int first = Array.IndexOf(taken, false);
        return first < 0 ? 0 : FirstDynamicMapIndex + first;
    }

    /// <summary>
    /// Where a country the campaign invented starts numbering. The authored table ends at
    /// 261 and a mod would have to declare six hundred countries to reach this, so a new
    /// state can never be handed an index somebody is already painted in.
    /// </summary>
    public const int FirstDynamicMapIndex = 1000;

    /// <summary>
    /// What a new country has instead of an army.
    ///
    /// People who have just declared something are exactly the condition the militia rules
    /// read, so this stands up what those rules would have produced given a few weeks -
    /// now, because the few weeks are the ones it may not be given. Spread across its
    /// regions largest first, so a country of one region does not put four formations in
    /// one province and leave the rest of itself open.
    /// </summary>
    private static int RaiseFoundingMilitia(Campaign campaign, Nation born)
    {
        var wanted = SecessionCore.Weights.MilitiaFormations;
        if (wanted <= 0) return 0;

        var regions = campaign.StatesOf(born.MapIndex)
            .OrderByDescending(state => state.Population)
            .ToList();
        if (regions.Count == 0) return 0;

        var raised = 0;
        for (var attempt = 0; attempt < wanted; attempt++)
            if (MilitiaCore.Found(campaign, born, regions[attempt % regions.Count])) raised++;
        return raised;
    }
}
