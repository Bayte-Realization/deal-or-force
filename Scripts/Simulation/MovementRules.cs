using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// Movements: what a rebellion, a resistance, a separatist drive or a civil-rights
/// campaign does, week by week — from leaflets to militias to a state of its own.
///
/// ═══════════════════════════════════════════════════════════════════════════════
/// FOR MODDERS — how movements work, from calm to armed:
/// ═══════════════════════════════════════════════════════════════════════════════
///
/// A MOVEMENT is what a people becomes when it organises against its government:
/// Hamas, the SNP, the Houthi, Scottish independence. It lives in a region, with
/// supporters, cadres, and a "heat" (how much the host state is cracking down).
///
/// THE LADDER (what a movement can do, in escalating order):
///
///   Leaflets     — support grows by itself if the region is angry.
///   Campaign     — a push for support: costs money and heat, raises support.
///   Fundraise    — donations from supporters, in money.
///   Recruit      — converts supporters into cadres (the fighters and organisers).
///   Recognition  — other countries recognise it as legitimate (opens diplomacy).
///   Uprising     — the armed option: needs support ≥ 40%, ≥ 3000 cadres, costs money.
///                 If it succeeds: the region's ground, militias, and a war.
///   Call to arms — a held region raises more militia from its own supporters.
///   Infiltrate   — sends fighters into a region from outside.
///
/// WHAT MOVES SUPPORT: the region's grievances (radicalism, poverty, discrimination,
/// kin across the border), the movement's campaigns, the state's response. Support
/// drifts toward what the grievances make of it — a quiet region stays quiet.
///
/// WHAT THE STATE CAN DO: crack down (raises heat, which can expel the headquarters),
/// list it as terrorist (cuts donations), or address the grievance (support falls).
///
/// WHAT A MOD ADDS: a movement in `game/common/movements/*.json` — who, where,
/// what it wants, its starting supporters and cadres, and optional traits that
/// bend these rules (non-violence, foreign patron, religious base).
/// ═══════════════════════════════════════════════════════════════════════════════
/// </summary>
public sealed partial class Defines
{
    /// <summary>What one supporter gives in a week, in billions (5e-10 is fifty cents).</summary>
    public float MovementDonationPerSupporter { get; set; } = 5e-10f;
    /// <summary>How much a believer of one of its faiths counts for, against one of its own peoples.</summary>
    public float MovementFaithShare { get; set; } = 0.08f;
    /// <summary>How fast support moves towards what the region's grievances make of it, a week.</summary>
    public float MovementSupportDrift { get; set; } = 0.015f;
    /// <summary>Cadres a week per supporter, and the most it can have per supporter.</summary>
    public float MovementRecruitPerSupporter { get; set; } = 4e-5f;
    public float MovementCadresPerSupporter { get; set; } = 0.02f;
    public float MovementHeatDecay { get; set; } = 0.03f;
    /// <summary>Heat at which the host expels the headquarters.</summary>
    public float MovementExpelHeat { get; set; } = 0.85f;
    public int MovementRelocationDays { get; set; } = 30;
    public float MovementRelocationCost { get; set; } = 0.02f;
    public float MovementCampaignCost { get; set; } = 0.012f;
    public float MovementCampaignSupport { get; set; } = 0.06f;
    public float MovementCampaignHeat { get; set; } = 0.05f;
    public int MovementCampaignDays { get; set; } = 30;
    public int MovementFundraiseDays { get; set; } = 90;
    public float MovementFundraiseWeeks { get; set; } = 8f;
    public float MovementRecruitCostPerThousand { get; set; } = 0.015f;
    public int MovementRecruitDays { get; set; } = 30;
    public int MovementRecognitionDays { get; set; } = 120;
    public float MovementRecognitionOpinion { get; set; } = 30f;
    public float MovementUprisingSupport { get; set; } = 0.4f;
    public float MovementUprisingCadres { get; set; } = 3000f;
    public float MovementUprisingCost { get; set; } = 0.05f;
    public int MovementUprisingDays { get; set; } = 180;
    /// <summary>One militia formation for this many cadres when an uprising succeeds, up to MovementUprisingMilitiaMax.</summary>
    public float MovementMilitiaPerCadres { get; set; } = 6000f;
    public int MovementUprisingMilitiaMax { get; set; } = 16;
    /// <summary>And one more for this many of its supporters in the region that rose: the street, not only the cadres.</summary>
    public float MovementMilitiaPerSupporters { get; set; } = 120000f;
    public int MovementTraitActionDays { get; set; } = 60;
    /// <summary>Calling a held region to arms: what it costs in money and cadres, how long until the next, and the most it raises.</summary>
    public float MovementCallToArmsCost { get; set; } = 0.01f;
    public float MovementCallToArmsCadres { get; set; } = 1500f;
    public int MovementCallToArmsDays { get; set; } = 45;
    public int MovementCallToArmsMax { get; set; } = 4;
    /// <summary>Fighters sent into a region at a time, days on the road per degree of distance (and at least the minimum), and the share a week that melts away.</summary>
    public float MovementInfiltrateFighters { get; set; } = 3000f;
    public float MovementInfiltrateDaysPerDegree { get; set; } = 0.8f;
    public int MovementInfiltrateMinimumDays { get; set; } = 7;
    public float MovementInfiltrateDecay { get; set; } = 0.03f;
    /// <summary>What a country that chooses to fund a movement pays it, in billions a year.</summary>
    public float MovementSponsorPerYear { get; set; } = 0.05f;
    /// <summary>What each terrorist listing takes off its donations, and the least it leaves.</summary>
    public float MovementDesignationDonations { get; set; } = 0.06f;
}

/// <summary>
/// What a movement does, week by week and when it is told to (<see cref="MovementActionCommand"/>).
/// The traits in common/movements change these rules for the one that has them.
///
/// The tick schedules the week's work. MovementRules.Weekly settles each
/// following and its finances. PeopleCache and PeopleIndex supply the census.
/// MovementRules.Territory handles exile, graduation and changes of ownership.
/// </summary>
public static partial class MovementRules
{
    // ------------------------------------------------------------------ the week -----

    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The movements' day in stages, one settlement per movement.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (!MechanicFeatures.SystemEnabled(campaign, nameof(MovementRules)) || campaign.ElapsedDays == 0) yield break;
        int week = Math.Max(1, campaign.Defines.EconomyTickDays);
        using (SimProfiler.Measure("movements"))
        using (SimProfiler.Measure("  mov:rules"))
            Movements.RetireDuplicateRepresentations(campaign);
        using (var lifecycle = MovementLifecycle.TickStages(campaign).GetEnumerator())
            while (Advance(lifecycle)) yield return 0;

        // Offset the global review from market day. The homeland snapshot
        // precedes falls, then lost wars, with a pause between each stage.
        if (campaign.ElapsedDays % week == WeeklyFallSlot(week))
        {
            using (SimProfiler.Measure("movements"))
            using (SimProfiler.Measure("  mov:rules"))
            using (SimProfiler.Measure("    mov:homelands"))
            {
                Owners(campaign, rebuild: true);
                MovementFall.RememberHomelands(campaign);
            }
            yield return 0;
            using var review = WeeklyFallStages(campaign).GetEnumerator();
            while (Advance(review, "    mov:fall")) yield return 0;
        }
        yield return 0;

        // An uprising can found a country. Keep today's original roster and
        // recheck each movement when its staggered weekly turn actually comes.
        var active = campaign.ActiveNations;
        bool due = AnyDue(campaign, active, week);
        if (due)
            foreach (var _ in EnsurePeopleIndexedStages(campaign, insideMovRules: true))
                yield return 0;

        var exiles = due ? Kernels.NativeMovementUpdates.Begin(campaign, week) : null;
        for (int i = 0; i < active.Count; i++)
        {
            var nation = active[i];
            if (!Due(campaign, nation, week)) continue;
            if (NeedsPeopleIndex(campaign))
                foreach (var _ in EnsurePeopleIndexedStages(campaign, insideMovRules: true))
                    yield return 0;
            using (var pass = WeekStages(campaign, nation).GetEnumerator())
            {
                var first = campaign;
                while (Advance(pass, "    mov:week", first))
                {
                    first = null;
                    yield return 0;
                }
            }
            using (SimProfiler.Measure("movements"))
            using (SimProfiler.Measure("  mov:rules"))
            using (SimProfiler.Measure("    mov:endure"))
                MovementFall.Endure(campaign, nation, exiles);
            yield return 0;
        }
    }

    // Profiler scopes end before yielding to the caller. Only the first
    // step of a movement's own week needs to warm the ownership lookup.
    private static bool Advance(IEnumerator<int> stages, string name = null, Campaign owners = null)
    {
        using var movements = SimProfiler.Measure("movements");
        using var rules = SimProfiler.Measure("  mov:rules");
        if (owners is not null) Owners(owners);
        if (name is null) return stages.MoveNext();
        using var part = SimProfiler.Measure(name);
        return stages.MoveNext();
    }

    private static bool AnyDue(Campaign campaign, IReadOnlyList<Nation> active, int week)
    {
        for (int i = 0; i < active.Count; i++)
            if (Due(campaign, active[i], week)) return true;
        return false;
    }

    private static bool Due(Campaign campaign, Nation nation, int week) =>
        nation.Movement is { Dissolved: false } && OnItsDay(campaign, nation.Id, week);

    private static IEnumerable<int> WeeklyFallStages(Campaign campaign)
    {
        foreach (var _ in MovementFall.DecideStages(campaign))
            yield return 0;
        yield return 0;
        foreach (var _ in MovementFall.EndLostWarsStages(campaign))
            yield return 0;
    }

    /// <summary>Day-of-cycle slot on which the global weekly fall and homeland snapshot runs (day 4).</summary>
    internal static int WeeklyFallSlot(int cycle) => cycle > 4 ? 4 : cycle > 1 ? cycle - 1 : 0;

    /// <summary>Whether today is this one's day in a cycle of so many days.</summary>
    internal static bool OnItsDay(Campaign campaign, int id, int cycle) =>
        (campaign.ElapsedDays + (id % cycle + cycle) % cycle) % cycle == 0;

    private static readonly Dictionary<int, Nation> EmptyOwners = new();

    internal static Dictionary<int, Nation> Owners(Campaign campaign, bool rebuild = false) =>
        campaign?.NationsByMapIndex() ?? EmptyOwners;

    internal static Nation OwnerOf(Campaign campaign, ScenarioState region) =>
        region is not null && campaign != null ? campaign.NationByMapIndex(region.NationMapIndex) : null;

    // Scope this to one support or campaign search. A nonpositive map index
    // requires a walk of every historical nation, often for the same unclaimed
    // ground. Keep its first answer, including a real match or a missing owner.
    internal struct OwnerLookup
    {
        private bool _known;
        private int _index;
        private Nation _owner;

        internal Nation Of(Campaign campaign, ScenarioState region)
        {
            var index = region.NationMapIndex;
            if (index > 0) return OwnerOf(campaign, region);
            if (!_known || _index != index)
            {
                _known = true;
                _index = index;
                _owner = OwnerOf(campaign, region);
            }
            return _owner;
        }
    }

    [ThreadStatic] private static HashSet<int> _liveRegions;
    [ThreadStatic] private static MovementReach.HomelandScan _weeklyHomelands;
    [ThreadStatic] private static List<int> _staleSupport;
    [ThreadStatic] private static List<int> _sponsorKeysScratch;
    [ThreadStatic] private static List<int> _refugeClaimantsScratch;
    [ThreadStatic] private static List<int> _infiltratedKeys;

    internal static void Week(Campaign campaign, Nation nation)
    {
        foreach (var _ in WeekStages(campaign, nation)) { }
    }

    internal static IEnumerable<int> WeekStages(Campaign campaign, Nation nation)
    {
        var definition = Movements.DefinitionOf(nation);
        if (nation.Movement is null || definition is null) yield break;
        var defines = campaign.Defines;

        // A government that lost its country goes back into exile. A movement
        // that won its own land graduates, including in an older save.
        SynchroniseTerritory(campaign, nation);
        if (nation.Movement is { Landless: false, Exile: false } && campaign.HasOwnedLand(nation))
            GraduateToStatehood(campaign, nation);
        if (nation.Movement is null) yield break;

        var review = new MovementWeek(campaign, nation, definition, defines);
        if (NeedsPeopleIndex(campaign))
        {
            yield return 0;
            foreach (var _ in EnsurePeopleIndexedStages(campaign, insideMovRules: true))
                yield return 0;
            yield return 0;
        }
        review.Arrive();
        var people = review.ReadAudience();
        yield return 0;

        (long Supporters, long Believers) audience;
        using (SimProfiler.Measure("      mov:support"))
            audience = review.UpdateSupport(people);
        review.Settle(audience.Supporters, audience.Believers);
    }

    internal static float Roll(int seed, int nationId, int day, int salt)
    {
        var hash = (uint)seed * 2654435761u ^ (uint)nationId * 2246822519u ^ (uint)day * 3266489917u ^ (uint)salt * 668265263u;
        hash ^= hash >> 15;
        hash *= 2246822519u;
        hash ^= hash >> 13;
        hash *= 3266489917u;
        hash ^= hash >> 16;
        return (hash >> 8) * (1f / 16777216f);
    }

    private static List<int> InfiltratedScratchKeys() => _infiltratedKeys ??= new List<int>();

    private static bool InLiveWar(Campaign campaign, int nationId)
    {
        foreach (var war in Warfare.LiveWars(campaign))
            if (war.Involves(nationId)) return true;
        return false;
    }

    /// <summary>Whether a country is one its peoples would call their own.</summary>
    internal static bool OwnState(Nation owner, MovementDefinition definition)
    {
        var peoples = definition.Peoples;
        var founded = owner.FoundedCultures;
        for (var pi = 0; pi < peoples.Count; pi++)
        {
            var people = peoples[pi];
            if (founded is not null)
            {
                for (var fi = 0; fi < founded.Count; fi++)
                    if (string.Equals(founded[fi], people, StringComparison.OrdinalIgnoreCase)) return true;
            }
            if (DemographyCatalog.IsPrimary(owner.Tag, people)) return true;
        }
        return false;
    }

    /// <summary>The most support a following reaches: somebody always stays at home.</summary>
    public const float MaxSupport = 0.92f;

    /// <summary>Support won by an action, less the more it already has.</summary>
    internal static void Win(MovementState state, int region, float gain)
    {
        var support = state.Support.GetValueOrDefault(region);
        state.Support[region] = M.Clamp(support + gain * (1f - support), 0f, MaxSupport);
    }

    // ------------------------------------------------------------------ being moved on -

    /// <summary>The host has had enough: the headquarters goes to the friendliest country that will have it.</summary>
    internal static void Expel(Campaign campaign, Nation nation)
    {
        var state = nation.Movement;
        var host = Movements.HostOf(campaign, nation);
        var refuge = BestRefuge(campaign, nation, host);
        state.Cadres *= 0.8f;
        state.Heat = 0.2f;
        if (host is not null) OpinionSystem.Remember(campaign, CampaignDiplomacy.Get(campaign, nation.Id, host.Id), "expelled_us");
        if (refuge is null)
        {
            // Out on the street: nowhere to stand until somebody takes it in (MovementFall.Endure).
            state.HeadquartersStateMapIndex = -1;
            state.MovingToStateMapIndex = -1;
            campaign.MovementRevision++;
            state.LastReport = Loc.Format("{0} has expelled the headquarters, and nobody will take it in.", host?.DisplayName ?? "");
            return;
        }
        state.HeadquartersStateMapIndex = refuge.MapIndex;
        state.MovingToStateMapIndex = -1;
        Movements.Place(campaign);
        state.LastReport = Loc.Format("{0} has expelled the headquarters; it has fled to {1}.",
            host?.DisplayName ?? "", refuge.DisplayName);
    }

    /// <summary>
    /// What the host should hear before the headquarters is thrown out. Empty while the
    /// welcome still has room. Reading it does not cool or spend the patience.
    /// </summary>
    public static string Patience(Campaign c, Nation movement)
    {
        if (c is null || movement?.Movement is not
            { Dissolved: false, Landless: true, HeadquartersStateMapIndex: >= 0 } state) return "";
        var line = MathF.Max(0.05f, c.Defines.MovementExpelHeat);
        if (state.Heat < line * 0.45f) return "";
        var armed = MovementMethods.StageOf(c, movement) >= MovementStage.Armed;
        if (state.Heat >= line * 0.75f)
            return armed
                ? "The welcome is almost gone: what it will do on this ground has used it up."
                : "The welcome is almost gone. Another hard week and the headquarters is thrown out.";
        return armed
            ? "The host is losing patience with what this movement is willing to do here."
            : "The host is losing patience. A headquarters that works in the open spends it.";
    }

    /// <summary>A short mark for the province card. Empty while <see cref="Patience"/> is empty.</summary>
    public static string PatienceChip(Campaign c, Nation movement)
    {
        if (Patience(c, movement).Length == 0) return "";
        var state = movement.Movement;
        var line = MathF.Max(0.05f, c.Defines.MovementExpelHeat);
        return state.Heat >= line * 0.75f ? "welcome almost gone" : "welcome wearing thin";
    }

    /// <summary>The headquarters on this country's ground that is closest to being thrown out, if any.</summary>
    public static Nation WornWelcome(Campaign c, Nation host)
    {
        if (c is null || host is null) return null;
        Nation worn = null;
        var heat = -1f;
        var nations = c.Nations;
        for (var i = 0; i < nations.Count; i++)
        {
            var movement = nations[i];
            if (movement.Movement is not { Dissolved: false, Landless: true } state) continue;
            if (Movements.HostOf(c, movement) != host) continue;
            if (Patience(c, movement).Length == 0) continue;
            if (state.Heat <= heat) continue;
            heat = state.Heat;
            worn = movement;
        }
        return worn;
    }

    /// <summary>A region of the friendliest country that is not at war with it, not the one throwing it out.</summary>
    internal static ScenarioState BestRefuge(Campaign campaign, Nation nation, Nation except)
    {
        var def = Movements.DefinitionOf(nation);
        var homeland = def?.Homeland;
        var claimants = RefugeClaimants(campaign, nation, homeland);
        // Where it is from: the middle of the first homeland region, if it has one. A refuge is
        // chosen near that rather than wherever the warmest welcome happens to be - exiles go to
        // the neighbours and to their own part of the world, London and Warsaw, not Havana.
        (float Latitude, float Longitude)? home = null;
        if (homeland is { Count: > 0 } && Movements.StateById(campaign, homeland[0]) is { } homeRegion)
            home = Movements.CentreOf(campaign, homeRegion);
        ScenarioState best = null;
        var bestScore = float.MinValue;
        for (var i = 0; i < campaign.Nations.Count; i++)
        {
            var candidate = campaign.Nations[i];
            if (!CanHostRefuge(campaign, candidate, nation, except)) continue;
            var distancePenalty = home is { } at
                ? MathF.Min(60f, NavalOperations.Distance(at.Latitude, at.Longitude, candidate.CapitalLatitude, candidate.CapitalLongitude) * 0.9f)
                : 0f;
            var score = MovementFall.Warmth(campaign, candidate, nation, claimants) - distancePenalty +
                        (def?.Sponsors.ContainsKey(candidate.Tag) == true ? 60f : 0f) +
                        (nation.Movement?.InvitedBy.Contains(candidate.Id) == true ? 40f : 0f);
            if (score <= bestScore) continue;
            bestScore = score;
            best = MovementFall.SeatRegion(campaign, candidate, nation);
        }
        return best;
    }

    private static bool CanHostRefuge(Campaign campaign, Nation candidate, Nation nation, Nation except) =>
        candidate != except && candidate.Id != nation.Id && candidate.Movement is null &&
        !CampaignDiplomacy.AtWar(campaign, candidate.Id, nation.Id) && campaign.HasOwnedLand(candidate);

    private static List<int> RefugeClaimants(Campaign campaign, Nation nation, List<string> homeland)
    {
        var holders = _refugeClaimantsScratch ??= new List<int>();
        holders.Clear();
        if (homeland is null) return holders;
        foreach (var id in homeland)
        {
            var held = Movements.StateById(campaign, id);
            var holder = OwnerOf(campaign, held);
            if (holder is not null && holder.Id != nation.Id) holders.Add(holder.Id);
        }
        return holders;
    }

    /// <summary>Its last region gone: back to a headquarters, in the friendliest country that will have it.</summary>
    private static void BecomeLandless(Campaign campaign, Nation nation)
    {
        var state = nation.Movement;
        state.Landless = true;
        LandlessFinance.EndState(campaign, nation);
        var refuge = BestRefuge(campaign, nation, null);
        if (refuge is not null) state.HeadquartersStateMapIndex = refuge.MapIndex;
        state.LastReport = Loc.Format("The last of its ground is lost; it goes on from {0}.", refuge?.DisplayName ?? "");
        Movements.Place(campaign);
    }

    /// <summary>Keep the status and refuge together when a treaty changes real ownership.</summary>
    internal static void SynchroniseTerritory(Campaign campaign, Nation nation)
    {
        if (nation?.Movement is not { } state) return;
        var landless = !campaign.HasOwnedLand(nation);
        if (!landless && state.Exile)
        {
            // A government in exile that has come home and holds land of its own resumes
            // full sovereign governance as a regular state.
            Restoration.RestoreExiledNation(campaign, nation);
            return;
        }
        if (state.Landless == landless) return;
        if (landless) BecomeLandless(campaign, nation);
        else
        {
            // Marked here, graduated on its own week (or at the end of the transfer that gave
            // it the ground): this runs on every map change, in the middle of transfers that
            // still need the movement to settle the ground they are handing it.
            state.Landless = false;
            SovereignFinance.NormalizeAccounts(campaign, nation);
            if (state.StatehoodDay < 0) state.StatehoodDay = campaign.ElapsedDays;
        }
        campaign.MovementRevision++;
    }

    /// <summary>The transition the map itself declares: a movement with borders is a state.
    /// The tag, the name, the flag and the wars stay; the movement bookkeeping goes - all of
    /// it. A movement used to keep its movement while it held ground: Silesia governed a
    /// region for years as a party with cadres, recognitions and a terrorist listing, out of
    /// reach of everything a state does and with everything a movement does besides. What it
    /// claimed and does not hold yet stays its homeland, so the new state claims the rest of
    /// it as any state claims its irredenta; and the day it gained itself is the day it last
    /// seceded, which every "too young to do that" rule already reads.</summary>
    internal static void GraduateToStatehood(Campaign campaign, Nation nation, bool restoration = false)
    {
        var state = nation.Movement;
        if (state is null) return;
        var homeland = Movements.DefinitionOf(nation)?.Homeland;
        if (!campaign.Homelands.TryGetValue(nation.Id, out var homes)) campaign.Homelands[nation.Id] = homes = new List<int>();
        if (homeland is not null)
        {
            for (var i = 0; i < homeland.Count; i++)
                if (Movements.StateById(campaign, homeland[i]) is { } region && !homes.Contains(region.MapIndex))
                    homes.Add(region.MapIndex);
        }
        var held = campaign.StatesOf(nation);
        for (var i = 0; i < held.Length; i++)
            if (!homes.Contains(held[i].MapIndex)) homes.Add(held[i].MapIndex);
        state.DesignatedBy.Clear();
        state.RecognisedBy.Clear();
        campaign.Fallen.Remove(nation.Id);
        if (!state.Exile && !state.Id.StartsWith(MovementCatalog.UndergroundPrefix, StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(state.Id))
            nation.GraduatedMovementId = state.Id;
        nation.Movement = null;
        if (!restoration) nation.LastSecessionDay = campaign.ElapsedDays;
        nation.NameProclaimed = true;
        nation.PoliticsChangedDay = campaign.ElapsedDays;
        var seat = LargestPopState(held);
        if (seat is not null)
        {
            CapitalCore.Establish(campaign, nation, seat);
        }
        campaign.LocateCapitals(preserveExisting: true);
        campaign.MovementRevision++;
        campaign.MarkStrategicChange();
        campaign.MarkMapChanged();
        campaign.Chronicle.Record(campaign, "movement_statehood", nation.Id, -1, nation.Name);
        DiagnosticLogs.Write("simulation",
            $"MOVEMENT_STATEHOOD nation={nation.Tag} regions={held.Length} day={campaign.ElapsedDays}");
    }

    internal static string RegionName(Campaign campaign, int mapIndex) =>
        Movements.RegionAt(campaign, mapIndex)?.DisplayName ?? "";
}
