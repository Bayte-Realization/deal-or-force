using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// Foreign sway (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, Part II): the presence one country
    /// keeps in another. false leaves the world exactly as it was before step 9 of the design: no
    /// stake is kept, no term enters opinion, the fingerprint is the old one bit for bit.
    /// </summary>
    public bool ForeignSwayEnabled { get; set; } = true;

    /// <summary>Days between two reviews of one country's stakes; each country on its own day, (day + id) % this == 0.</summary>
    public int SwayReviewDays { get; set; } = 7;

    /// <summary>Every how many weekly reviews a country's passive base is worked out again (about a month); spread by id.</summary>
    public int SwayPassiveReviewWeeks { get; set; } = 4;

    /// <summary>What a stake above its passive level loses a week, as a share of the excess (II.3.1).</summary>
    public float SwayDecay { get; set; } = 0.02f;

    /// <summary>What a stake below its passive level gains a week, as a share of the gap (II.3.1, pull).</summary>
    public float SwayPassivePull { get; set; } = 0.1f;

    /// <summary>The highest a passive level goes: past it only programmes raise a stake (II.3.2).</summary>
    public float SwayPassiveCap { get; set; } = 25f;

    /// <summary>The thresholds (II.3.4): presence, weight, sphere; sphere also needs a lead over the next power.</summary>
    public float SwayPresenceAt { get; set; } = 15f;
    public float SwayWeightAt { get; set; } = 35f;
    public float SwaySphereAt { get; set; } = 60f;
    public float SwaySphereLead { get; set; } = 20f;

    /// <summary>A threshold is lost this many points below where it was gained, so it does not flicker.</summary>
    public float SwayHysteresis { get; set; } = 5f;

    /// <summary>How many powers keep a stake in one country (II.2).</summary>
    public int SwayMaxStakes { get; set; } = 6;

    /// <summary>A seventh power takes the place of a stake below this, and only then (II.3.7).</summary>
    public float SwayEvictionFloor { get; set; } = 5f;

    /// <summary>A stake with no source left goes when it has decayed below this.</summary>
    public float SwayDropBelow { get; set; } = 0.5f;

    /// <summary>Aid in a year, as a share of the receiver's GDP, that gives the whole of the aid's passive part (II.3.2).</summary>
    public float AidFullShare { get; set; } = 0.005f;

    /// <summary>What is left of the remembered aid after a week: 0.98018 a week is 11/12 a month (II.3.2).</summary>
    public float SwayAidWeeklyKeep { get; set; } = 0.98018f;

    /// <summary>Below this opinion of the power a stake does not grow (II.3.1).</summary>
    public float SwayNoGrowthOpinion { get; set; } = -50f;

    /// <summary>
    /// The opinion term of one direction (II.3.4): clamp((S − From) · Max / Span, 0, Max); the pair's
    /// term is the mean of both directions, so presence on one side alone gives half.
    /// </summary>
    public float SwayOpinionFrom { get; set; } = 15f;
    public float SwayOpinionSpan { get; set; } = 45f;
    public float SwayOpinionMax { get; set; } = 10f;

    /// <summary>
    /// The era's norm <c>sponsorship_mult</c> (docs/PLAN_0_10_3_0_RU.md): how much a week of
    /// influence achieves. Read here until the eras line brings the norm itself; 1 is today's world.
    /// </summary>
    public float SponsorshipMult { get; set; } = 1f;
}

/// <summary>Where a power's passive presence in a country comes from (II.3.2), in the order of <see cref="ForeignSway.PassiveParts"/>.</summary>
public enum SwaySource : byte
{
    TradeAgreement, Mission, Organisations, Overlord, Aid, ProxySponsor, Identity, Esteem
}

/// <summary>
/// One power's presence in one country (docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md, II.2): who (the
/// actor), on whom (the country that keeps the list), through whom (a backed party) and what (the
/// programmes, a mask) - the one structure the plan for 0.10.3.0 asks for. Kept only by the target,
/// at most <see cref="Defines.SwayMaxStakes"/> to a country, in order of the actor's id. Step 9 fills
/// the stake and its passive base; the fields of the programmes, the backed party and the
/// countermeasures are the next steps' and stay at their defaults until then.
/// </summary>
public sealed class SwayStake
{
    public int Actor;
    /// <summary>0..100.</summary>
    public float Stake;
    /// <summary>The level the stake goes to without programmes, worked out about once a month, at most <see cref="Defines.SwayPassiveCap"/>.</summary>
    public float Passive;
    /// <summary>The change at the last weekly review, for the dossier.</summary>
    public float WeeklyDelta;
    /// <summary>The programmes run (step 10), a mask of their kinds.</summary>
    public int Programmes;
    public int ProgrammesSinceDay = -1;
    public byte InvestmentWeeksLeft;
    /// <summary>The party or rising backed (steps 10-11); "" for none.</summary>
    public string BackedPartyId = "";
    /// <summary>0 none, 1 presence, 2 weight, 3 sphere (II.3.4), held with hysteresis.</summary>
    public byte Tier;
    /// <summary>Aid given in about a year, as a share of the receiver's GDP; 11/12 of it is kept a month.</summary>
    public float AidRecent;
    public int SinceDay;
    public int LastPaidDay = -1;
    public byte UnpaidWeeks;
    public int BlockedUntilDay = -1;
    public int CounteredUntilDay = -1;
    public int BacklashUntilDay = -1;

    // ---- step 12 (II.12): the thresholds at work -------------------------------------------------
    /// <summary>The money the power has lent the country and is still owed (the investment's half paid into its treasury): the creditor's edge of the debt leverage.</summary>
    public float Lent;
    /// <summary>DebtLeverage = Lent / max(a year's income, all debt), worked out with the passive base about once a month.</summary>
    public float DebtLeverage;
    /// <summary>Whether the power holds the country's arms (a base by lease or its advisers there), worked out with the passive base.</summary>
    public bool MilLeverage;
    /// <summary>The day this power last put an influence ask here (-1: never); the same power waits before asking again.</summary>
    public int LastAskDay = -1;
    /// <summary>The day the country refused this power's ask (-1: never): the power's casus belli runs from it.</summary>
    public int RefusedDay = -1;
    /// <summary>The sponsor's stake in a country born of a rising it backed was raised once, at its first review.</summary>
    public bool SplinterBacked;
}

public sealed partial class Nation
{
    /// <summary>
    /// The powers present in this country (ForeignSway): at most <see cref="Defines.SwayMaxStakes"/>,
    /// in order of the actor's id. Null when none has ever been.
    /// </summary>
    public List<SwayStake> SwayStakes;

    /// <summary>The day the stakes were last reviewed, and the day their passive base was last worked out; -1 before.</summary>
    public int SwayReviewDay = -1;
    public int SwayPassiveDay = -1;

    /// <summary>
    /// Regional alarm (II.12): the last power that brought a country of this one's region under it
    /// without a war (-1: none), and until which day the alarm lasts. Its asks find this country
    /// less ready, and its rivals' programmes here grow faster.
    /// </summary>
    public int InfluenceAlarmHolder = -1;
    public int InfluenceAlarmUntilDay = -1;
}

public sealed partial class Campaign
{
    /// <summary>The version of the sway data (II.8): 0 in a world or save from before step 9; the first pass fills the passive stakes and sets 1.</summary>
    public int SwayVersion;

    /// <summary>Which countries hold a trade agreement or a mission with which (ForeignSway.TieIndex). Built when first asked; not saved.</summary>
    internal ForeignSway.TieIndex SwayTies;

    /// <summary>Whether a pair's sway term may stand; the pass clears them all once when the system is switched off. Not saved.</summary>
    internal bool SwayTermsLive = true;
}

public sealed partial class DiplomaticRelation
{
    /// <summary>
    /// The pair's sway term of opinion (II.3.4): the mean of what each direction's stake gives, written
    /// by ForeignSway on either country's day and added to the opinion by the batch and by Explain
    /// through <see cref="ForeignSway.OpinionTerm"/>.
    /// </summary>
    public float SwayOpinion;
}

/// <summary>
/// Foreign sway, step 9 of docs/PARTIES_AND_INFLUENCE_DESIGN_RU.md: the state and the passive base.
///
/// Each country keeps the stakes of up to six powers. Once a month, on its own week, the passive
/// level of each is worked out from what ties the two (a trade agreement, a mission, an overlord,
/// aid of the last year, a proxy war backed in it; shared organisations, identity and esteem add to
/// those and create none), and each week the stake moves towards it: it grows by a tenth of the gap
/// (times the era's norm) unless the two are at war or the country thinks badly of the power, and
/// falls by a fiftieth of what stands above it. The largest stakes cross the thresholds of presence,
/// weight and sphere with hysteresis, and presence enters the pair's opinion as one term.
///
/// Same rules for every country, played or not, and every country is reviewed (no level of detail).
/// Nothing is drawn. No pair of countries is walked: candidates come from the country's own stakes,
/// the index of its trade agreements and missions (built once, kept by the commands that make them),
/// its overlord and the proxy wars backed in it.
/// </summary>
public static partial class ForeignSway
{
    /// <summary>The <see cref="Campaign.SwayVersion"/> this build writes.</summary>
    public const int CurrentVersion = 1;

    public const int SourceCount = 8;

    public static bool Enabled(Campaign c) => c is not null && c.Defines.ForeignSwayEnabled &&
        MechanicFeatures.SystemEnabled(c, nameof(ForeignSway)) && MechanicFeatures.OnUnlessOff(c, "foreign_sway");

    /// <summary>
    /// The pair's term of opinion, as the batch settle (OpinionSystem, BaseReasonSum) and Explain both
    /// add it: one number per pair, written by the pass, read here and nowhere else.
    /// </summary>
    public static float OpinionTerm(DiplomaticRelation relation) => relation?.SwayOpinion ?? 0f;

    /// <summary>The era's norm the weekly growth is multiplied by (<c>sponsorship_mult</c>).</summary>
    public static float SponsorshipNorm(Campaign c) => c is null ? 1f : MathF.Max(0f, c.Defines.SponsorshipMult);

    // ---- reading ---------------------------------------------------------------------------------

    /// <summary>The stake of one power in a country, or null.</summary>
    public static SwayStake StakeOf(Nation target, int actorId)
    {
        var stakes = target?.SwayStakes;
        if (stakes is null) return null;
        for (var i = 0; i < stakes.Count; i++)
            if (stakes[i].Actor == actorId) return stakes[i];
        return null;
    }

    /// <summary>How much of a country one power holds, 0..100.</summary>
    public static float Stake(Nation target, int actorId) => StakeOf(target, actorId)?.Stake ?? 0f;

    /// <summary>The largest stake in a country (the lower actor's id first among equals), or null.</summary>
    public static SwayStake Largest(Nation target)
    {
        var stakes = target?.SwayStakes;
        if (stakes is null) return null;
        SwayStake best = null;
        for (var i = 0; i < stakes.Count; i++)
            if (best is null || stakes[i].Stake > best.Stake) best = stakes[i];
        return best;
    }

    /// <summary>What one direction's stake gives the pair's opinion before the two are averaged.</summary>
    public static float DirectionTerm(Defines d, float stake)
    {
        var span = MathF.Max(1e-3f, d.SwayOpinionSpan);
        var max = MathF.Max(0f, d.SwayOpinionMax);
        return Math.Clamp((stake - d.SwayOpinionFrom) * max / span, 0f, max);
    }

    /// <summary>
    /// The threshold a stake holds (II.3.4): the one it has reached, or the one it held while it
    /// stays within <see cref="Defines.SwayHysteresis"/> of it. Sphere is the largest stake's alone
    /// and needs its lead over the next power.
    /// </summary>
    public static byte TierFor(Defines d, float stake, bool largest, float lead, byte held)
    {
        var h = MathF.Max(0f, d.SwayHysteresis);
        byte reached = stake >= d.SwaySphereAt && largest && lead >= d.SwaySphereLead ? (byte)3
            : stake >= d.SwayWeightAt ? (byte)2 : stake >= d.SwayPresenceAt ? (byte)1 : (byte)0;
        byte kept = stake >= d.SwaySphereAt - h && largest && lead >= d.SwaySphereLead - h ? (byte)3
            : stake >= d.SwayWeightAt - h ? (byte)2 : stake >= d.SwayPresenceAt - h ? (byte)1 : (byte)0;
        return Math.Max(reached, Math.Min(held, kept));
    }

    // ---- the index of ties ----------------------------------------------------------------------

    /// <summary>
    /// For each country, the countries it has a trade agreement or a mission with: the candidates the
    /// passive base looks at besides the country's own stakes. Built by one walk of the relations
    /// when first asked, kept by the two commands that make such a tie (<see cref="NoteTie"/>) and
    /// pruned as each country's review finds a tie gone. Always holds every live tie, so a run and the
    /// same run saved and loaded find the same candidates; the order inside a list is never read.
    /// </summary>
    internal sealed class TieIndex
    {
        public List<int>[] ByNation = Array.Empty<List<int>>();

        public void Add(int a, int b)
        {
            if (a < 0 || b < 0 || a == b) return;
            var needed = Math.Max(a, b) + 1;
            if (ByNation.Length < needed) Array.Resize(ref ByNation, Math.Max(needed, ByNation.Length * 2));
            AddOne(a, b);
            AddOne(b, a);
        }

        private void AddOne(int owner, int other)
        {
            var list = ByNation[owner] ??= new List<int>(4);
            if (!list.Contains(other)) list.Add(other);
        }

        public List<int> Of(int id) => (uint)id < (uint)ByNation.Length ? ByNation[id] : null;
    }

    internal static TieIndex Ties(Campaign c)
    {
        if (c.SwayTies is { } built) return built;
        var index = new TieIndex();
        foreach (var relation in c.Relations.Values) AddIfTied(index, relation);
        foreach (var relation in c.DormantRelations.Values) AddIfTied(index, relation);
        c.SwayTies = index;
        return index;
    }

    private static void AddIfTied(TieIndex index, DiplomaticRelation relation)
    {
        if (relation.TradeAgreement || relation.MissionByA is not null || relation.MissionByB is not null)
            index.Add(relation.A, relation.B);
    }

    /// <summary>A trade agreement was signed or a mission sent between the two: the index learns the pair.</summary>
    public static void NoteTie(Campaign c, int a, int b) => c?.SwayTies?.Add(a, b);

    // ---- the pass --------------------------------------------------------------------------------

    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    /// <summary>
    /// The daily pass (SimulationPass.ForeignSway, right after the covert operations): the countries
    /// whose day it is, (day + id) % <see cref="Defines.SwayReviewDays"/> == 0, have their stakes
    /// reviewed, and every fourth week of each (spread by id) their passive base first. A world from
    /// before step 9 is filled on its first day (<see cref="Fill"/>). Yields every sixteen countries
    /// and when the frame is overdue.
    /// </summary>
    public static IEnumerable<int> TickStages(Campaign c)
    {
        if (c is null) yield break;
        if (!Enabled(c))
        {
            if (c.SwayTermsLive) ClearTerms(c);
            yield break;
        }
        c.SwayTermsLive = true;
        if (c.SwayVersion < CurrentVersion)
        {
            foreach (var _ in FillStages(c)) yield return 0;
            yield break;
        }
        var interval = Math.Clamp(c.Defines.SwayReviewDays, 1, 28);
        var day = c.ElapsedDays;
        var nations = c.Nations;
        var done = 0;
        Prepare(c, Scratch);
        for (var id = (interval - (day % interval + interval) % interval) % interval; id < nations.Count; id += interval)
        {
            var nation = nations[id];
            if (nation is null || nation.Id != id) continue;
            if (!IsCountry(c, nation))
            {
                if (nation.SwayStakes is { Count: > 0 }) Forget(c, nation);
                continue;
            }
            if (nation.SwayReviewDay == day) continue;
            using (SimProfiler.Measure("  sway:reviews"))
                Review(c, nation, PassiveDue(c, nation, day, interval));
            if (++done % 16 == 0 || Campaign.StageOverdue())
            {
                yield return 0;
                // Read again into the scratch of the thread that goes on: a step begun on the simulation
                // thread is finished on the main thread when a command is written (BackgroundSimRunner.RunWrite),
                // and the scratch is the thread's own. Without this the rest of the day's reviews read the
                // other thread's lists - stale or empty - and the world depended on when the player clicked.
                Prepare(c, Scratch);
            }
        }
        // Then the computer's month (step 10): the countries whose day of the cycle it is choose,
        // start and stop programmes through the player's own command (ForeignSway.Programmes.cs).
        if (!ProgrammesOn(c)) yield break;
        var cycle = Math.Clamp(c.Defines.SwayAiCycleDays, 7, 365);
        for (var id = (cycle - (day % cycle + cycle) % cycle) % cycle; id < nations.Count; id += cycle)
        {
            var actor = nations[id];
            if (actor is null || actor.Id != id || !IsCountry(c, actor) || c.IsHumanControlled(actor)) continue;
            using (SimProfiler.Measure("  sway:computer"))
                AiMonth(c, actor);
            // Step 12 (II.12): then its influence asks and, pressed itself, a counterweight.
            if (ThresholdsOn(c))
                using (SimProfiler.Measure("  sway:asks"))
                    InfluenceAsks.AiMonth(c, actor);
            if (++done % 16 == 0 || Campaign.StageOverdue()) yield return 0;
        }
    }

    private static bool PassiveDue(Campaign c, Nation nation, int day, int interval)
    {
        if (nation.SwayPassiveDay < 0) return true;
        // The countries of one day stand a week apart in this count, so each day's share of passive
        // reviews is a quarter of its countries, every week alike.
        var weeks = Math.Clamp(c.Defines.SwayPassiveReviewWeeks, 1, 52);
        return (day + nation.Id) / interval % weeks == 0;
    }

    /// <summary>A country that keeps stakes and holds them elsewhere: alive, not a movement, not retired.</summary>
    internal static bool IsCountry(Campaign c, Nation n) =>
        n is not null && n.Population > 0 && n.Movement is null && !c.IsRetired(n);

    /// <summary>
    /// A world from before step 9 (<see cref="Campaign.SwayVersion"/> 0), new or loaded, is filled once:
    /// each country's passive stakes worked out and taken as they are, with nothing drawn and no
    /// programme (II.8). Then the version is set and the weekly reviews take over.
    /// </summary>
    public static void Fill(Campaign c)
    {
        foreach (var _ in FillStages(c)) { }
    }

    private static IEnumerable<int> FillStages(Campaign c)
    {
        if (c is null || !Enabled(c) || c.SwayVersion >= CurrentVersion) yield break;
        var day = c.ElapsedDays;
        var nations = c.Nations;
        Prepare(c, Scratch);
        for (var id = 0; id < nations.Count; id++)
        {
            var nation = nations[id];
            if (nation is null || nation.Id != id || !IsCountry(c, nation)) continue;
            PassiveReview(c, nation, fill: true);
            Scratch.Removed.Clear();
            Tiers(c.Defines, nation.SwayStakes);
            nation.SwayReviewDay = day;
            if ((id + 1) % 32 == 0)
            {
                yield return 0;
                // Read again after each yield, whatever id comes next: the step may go on on another
                // thread (TickStages above), and nothing in between may have left its own lists here.
                Prepare(c, Scratch);
            }
        }
        // The terms once every list is filled: each reads both directions.
        for (var id = 0; id < nations.Count; id++)
        {
            var nation = nations[id];
            if (nation?.SwayStakes is not { Count: > 0 } stakes || nation.Id != id) continue;
            for (var i = 0; i < stakes.Count; i++) WritePairTerm(c, nation, stakes[i].Actor);
        }
        c.SwayVersion = CurrentVersion;
    }

    /// <summary>
    /// After a load: the index is built again from the loaded relations when first asked. A save from
    /// before step 9 (version 0) is not touched here - a world loads as the world that was saved - and
    /// is filled by the first day's pass, with nothing drawn (II.8).
    /// </summary>
    public static void AfterLoad(Campaign c) => AfterLoad(c, null);

    /// <summary>
    /// After a load: the indexes are built again from the loaded world when first asked, and the
    /// programmes' masks are read in the order of kinds the save was written in (<paramref name="programmeOrder"/>,
    /// null in a save from before step 10, which has none).
    /// </summary>
    public static void AfterLoad(Campaign c, string[] programmeOrder)
    {
        if (c is null) return;
        c.SwayTies = null;
        c.SwayHeld = null;
        c.SwayTermsLive = true;
        RemapProgrammes(c, programmeOrder);
    }

    /// <summary>The system switched off: every pair's term back to nothing; the stakes are kept as they stand.</summary>
    private static void ClearTerms(Campaign c)
    {
        foreach (var relation in c.Relations.Values) relation.SwayOpinion = 0f;
        foreach (var relation in c.DormantRelations.Values) relation.SwayOpinion = 0f;
        c.SwayTermsLive = false;
    }

    /// <summary>A country gone (no people, retired): its stakes go, and the terms of its pairs with them (II.3.7).</summary>
    private static void Forget(Campaign c, Nation nation)
    {
        var stakes = nation.SwayStakes;
        if (stakes is null) return;
        var removed = Scratch.Removed;
        removed.Clear();
        for (var i = 0; i < stakes.Count; i++)
        {
            removed.Add(stakes[i].Actor);
            NoteUnheld(c, stakes[i].Actor, nation.Id);
        }
        stakes.Clear();
        for (var i = 0; i < removed.Count; i++) WritePairTerm(c, nation, removed[i]);
        removed.Clear();
    }

    // ---- one country's review --------------------------------------------------------------------

    /// <summary>
    /// Scratch for the reviews: one set per thread, grown never per review. <see cref="Prepare"/> fills
    /// what a day's reviews share - the proxy wars' backers by country, and two switches - so each
    /// review reads them instead of walking the sponsorships and the switch tables again.
    /// </summary>
    private sealed class ReviewScratch
    {
        public readonly List<int> Candidates = new(16);
        public readonly List<int> Removed = new(8);
        public readonly List<InternationalOrganization> Organisations = new(8);
        public readonly List<int> Sponsors = new(4);
        public readonly List<(int Actor, float Passive)> Entering = new(8);
        public readonly float[] Parts = new float[SourceCount];
        /// <summary>The week's growth from programmes and what the others' growth erodes, by the stake's place (step 10).</summary>
        public readonly float[] Gains = new float[16];
        public readonly float[] Erosion = new float[16];
        /// <summary>The computer's candidates for a programme: (country, value), at most <see cref="Defines.SwayAiCandidates"/> kept.</summary>
        public readonly List<(int Id, float Value)> AiCandidates = new(32);
        /// <summary>How many programmes of each kind the computer's power runs, counted once a month.</summary>
        public readonly int[] KindsRun = new int[32];
        /// <summary>What each kind is worth in the candidate weighed, before its price and risk.</summary>
        public readonly float[] KindWorth = new float[32];
        /// <summary>The countries where the computer stopped a programme this month: none is started there the same month.</summary>
        public readonly List<int> AiStopped = new(8);
        /// <summary>(country, backer) for every proxy backing in force, in the campaign's order.</summary>
        public readonly List<(int Target, int Sponsor)> Backing = new(32);
        /// <summary>(owner, tenant) of every lease in force (step 12: a base is a military leverage), read once a run.</summary>
        public readonly List<(int Owner, int Holder)> Leases = new(16);
        public bool ImagesOn, OrganisationsOn, ThresholdsOn;
    }

    [ThreadStatic] private static ReviewScratch _scratch;
    private static ReviewScratch Scratch => _scratch ??= new ReviewScratch();

    /// <summary>What a run of reviews shares, read once: the backers of proxy wars by country and two switches.</summary>
    private static void Prepare(Campaign c, ReviewScratch scratch)
    {
        scratch.ImagesOn = SocialMemory.ImagesEnabled(c);
        scratch.OrganisationsOn = c.FeatureEnabled("organizations");
        CollectBacking(c, scratch.Backing);
        scratch.ThresholdsOn = ThresholdsOn(c);
        CollectLeases(c, scratch.ThresholdsOn, scratch.Leases);
    }

    /// <summary>What a run of reviews shares, read now (the tests' single reviews; the pass reads it itself).</summary>
    internal static void PrepareReviews(Campaign c) => Prepare(c, Scratch);

    internal static void Review(Campaign c, Nation target, bool passive)
    {
        var scratch = Scratch;
        scratch.Removed.Clear();
        if (passive) PassiveReview(c, target, fill: false);
        WeeklyUpdate(c, target);
        target.SwayReviewDay = c.ElapsedDays;
        var removed = scratch.Removed;
        for (var i = 0; i < removed.Count; i++) WritePairTerm(c, target, removed[i]);
        removed.Clear();
    }

    /// <summary>
    /// The passive base of one country (II.3.2): the candidates are its stakes, its ties (trade
    /// agreements and missions), its overlord and the backers of a proxy war in it; each gets the
    /// passive level its sources give, up to <see cref="Defines.SwayPassiveCap"/>. A stake with no
    /// source left keeps decaying and goes below <see cref="Defines.SwayDropBelow"/>; a new candidate
    /// enters while there is room, or in place of a stake under <see cref="Defines.SwayEvictionFloor"/>.
    /// With <paramref name="fill"/> a new stake starts at its passive level (the migration of II.8).
    /// </summary>
    private static void PassiveReview(Campaign c, Nation target, bool fill)
    {
        var scratch = Scratch;
        var d = c.Defines;
        var firstReview = target.SwayPassiveDay < 0;
        var candidates = scratch.Candidates;
        candidates.Clear();
        var stakes = target.SwayStakes;
        if (stakes is not null)
            for (var i = 0; i < stakes.Count; i++) candidates.Add(stakes[i].Actor);
        var ties = Ties(c).Of(target.Id);
        if (ties is not null)
        {
            // A tie the relation no longer has is pruned here; one still held is a candidate.
            for (var i = ties.Count - 1; i >= 0; i--)
            {
                var other = ties[i];
                var relation = CampaignDiplomacy.Peek(c, target.Id, other);
                if (relation is null || !(relation.TradeAgreement || DiplomaticOutreach.Of(relation, other) is not null ||
                                          DiplomaticOutreach.Of(relation, target.Id) is not null))
                {
                    ties.RemoveAt(i);
                    continue;
                }
                if (!candidates.Contains(other)) candidates.Add(other);
            }
        }
        if (target.IsSubject && !candidates.Contains(target.OverlordId)) candidates.Add(target.OverlordId);
        SponsorsOf(scratch.Backing, target.Id, scratch.Sponsors);
        for (var i = 0; i < scratch.Sponsors.Count; i++)
            if (!candidates.Contains(scratch.Sponsors[i])) candidates.Add(scratch.Sponsors[i]);
        CollectOrganisations(c, target, scratch.OrganisationsOn, scratch.Organisations);

        var entering = scratch.Entering;
        entering.Clear();
        for (var i = 0; i < candidates.Count; i++)
        {
            var actorId = candidates[i];
            var actor = c.NationById(actorId);
            var held = StakeOf(target, actorId);
            if (actor is null || actor.Id == target.Id || !IsCountry(c, actor))
            {
                if (held is not null) held.Passive = 0f;
                continue;
            }
            var level = Passive(c, target, actor, held, scratch.Organisations, scratch.Sponsors, scratch.ImagesOn, scratch.Parts);
            // Step 12: the leverages are worked out on the same month and raise the level the stake
            // goes to, past the passive cap (II.12: debt up to +15, arms +10).
            if (held is not null) held.Passive = scratch.ThresholdsOn ? level + Leverage(c, target, held, scratch.Leases) : level;
            else if (level > 0f) entering.Add((actorId, level));
        }

        // The gone first: an actor no longer a country, or a stake with nothing behind it that has decayed away.
        if (stakes is not null)
        {
            for (var i = stakes.Count - 1; i >= 0; i--)
            {
                var stake = stakes[i];
                var actor = c.NationById(stake.Actor);
                var gone = actor is null || !IsCountry(c, actor);
                if (!gone && (stake.Passive > 0f || stake.Programmes != 0 || stake.Stake >= d.SwayDropBelow ||
                    Restricted(c, stake))) continue;
                stakes.RemoveAt(i);
                scratch.Removed.Add(stake.Actor);
                NoteUnheld(c, stake.Actor, target.Id);
            }
        }

        // Then the new, the largest passive first (the lower id among equals).
        if (entering.Count > 1)
            entering.Sort(static (x, y) => x.Passive != y.Passive ? y.Passive.CompareTo(x.Passive) : x.Actor.CompareTo(y.Actor));
        for (var i = 0; i < entering.Count; i++)
        {
            var (actorId, level) = entering[i];
            var stake = Admit(c, target, actorId, level);
            if (stake is null) break;
            stake.Passive = level;
            if (fill) stake.Stake = level;
        }
        entering.Clear();
        // Step 12 (II.12): a country born of a rising a power backed starts with that power's stake high.
        if (scratch.ThresholdsOn && firstReview && !fill) SplinterBorn(c, target);
        target.SwayPassiveDay = c.ElapsedDays;
    }

    /// <summary>
    /// A new stake of a power in a country, in its place by the actor's id: while there is room, or in
    /// place of the smallest stake under <see cref="Defines.SwayEvictionFloor"/> (II.3.7) whose passive
    /// level is below the newcomer's <paramref name="claim"/> - so two powers with the same ties do not
    /// take each other's place month after month while each is still small. Null when there is no such
    /// stake. The evicted actor is noted for its pair's term.
    /// </summary>
    private static SwayStake Admit(Campaign c, Nation target, int actorId, float claim)
    {
        var d = c.Defines;
        var max = Math.Clamp(d.SwayMaxStakes, 1, 16);
        var stakes = target.SwayStakes ??= new List<SwayStake>(Math.Min(max, 6));
        if (stakes.Count >= max)
        {
            var weakest = -1;
            for (var i = 0; i < stakes.Count; i++)
                if (CanDisplace(c, stakes[i]) && stakes[i].Passive < claim &&
                    (weakest < 0 || stakes[i].Stake < stakes[weakest].Stake)) weakest = i;
            if (weakest < 0) return null;
            Scratch.Removed.Add(stakes[weakest].Actor);
            NoteUnheld(c, stakes[weakest].Actor, target.Id);
            stakes.RemoveAt(weakest);
        }
        var stake = new SwayStake { Actor = actorId, SinceDay = c.ElapsedDays };
        var at = 0;
        while (at < stakes.Count && stakes[at].Actor < actorId) at++;
        stakes.Insert(at, stake);
        NoteHeld(c, actorId, target.Id);
        return stake;
    }

    /// <summary>
    /// The week (II.3.1 without programmes): each stake moves towards its passive level - up by
    /// <see cref="Defines.SwayPassivePull"/> of the gap times the era's norm, unless the two are at
    /// war or the country's opinion of the power is under <see cref="Defines.SwayNoGrowthOpinion"/>;
    /// down by <see cref="Defines.SwayDecay"/> of the excess. Then the thresholds, then each pair's term.
    /// </summary>
    private static void WeeklyUpdate(Campaign c, Nation target)
    {
        var stakes = target.SwayStakes;
        if (stakes is not { Count: > 0 }) return;
        var d = c.Defines;
        var pull = MathF.Max(0f, d.SwayPassivePull) * SponsorshipNorm(c);
        var decay = Math.Clamp(d.SwayDecay, 0f, 1f);
        var keep = Math.Clamp(d.SwayAidWeeklyKeep, 0f, 1f);
        // Step 10: the programmes pay their week and give their growth, and each growth takes a share
        // of the others' stakes (II.3.1). Without a programme here nothing below changes: the week is
        // step 9's to the bit.
        var gains = Scratch.Gains;
        var erosion = Scratch.Erosion;
        var moving = ProgrammesOn(c) && ProgrammeWeek(c, target, stakes, gains, erosion);
        for (var i = 0; i < stakes.Count; i++)
        {
            var stake = stakes[i];
            var before = stake.Stake;
            var relation = CampaignDiplomacy.Peek(c, target.Id, stake.Actor);
            var grows = relation is null || (relation.Stance != DiplomaticStance.AtWar && relation.Opinion >= d.SwayNoGrowthOpinion);
            var up = grows ? pull * MathF.Max(0f, stake.Passive - before) : 0f;
            var down = decay * MathF.Max(0f, before - stake.Passive);
            if (stake.BlockedUntilDay >= 0 && stake.BlockedUntilDay <= c.ElapsedDays) stake.BlockedUntilDay = -1;
            if (stake.CounteredUntilDay >= 0 && RenewCounter(c, target, stake))
                down = MathF.Min(before - stake.Passive, down * CounterMultiplier(d));
            stake.Stake = moving && i < gains.Length
                ? Math.Clamp(before + gains[i] + up - down - erosion[i], 0f, 100f)
                : Math.Clamp(before + up - down, 0f, 100f);
            stake.WeeklyDelta = stake.Stake - before;
            if (stake.Lent > 0f && ThresholdsOn(c)) RepayWeek(c, target, stake);
            if (stake.AidRecent > 0f)
            {
                stake.AidRecent *= keep;
                if (stake.AidRecent < 1e-7f) stake.AidRecent = 0f;
            }
        }
        Tiers(d, stakes);
        for (var i = 0; i < stakes.Count; i++) WritePairTerm(c, target, stakes[i].Actor);
    }

    /// <summary>Each stake's threshold: the largest (lower id among equals) may hold the sphere, by its lead over the next.</summary>
    private static void Tiers(Defines d, List<SwayStake> stakes)
    {
        if (stakes is not { Count: > 0 }) return;
        var top = 0;
        for (var i = 1; i < stakes.Count; i++)
            if (stakes[i].Stake > stakes[top].Stake) top = i;
        var second = 0f;
        for (var i = 0; i < stakes.Count; i++)
            if (i != top && stakes[i].Stake > second) second = stakes[i].Stake;
        var lead = stakes[top].Stake - second;
        for (var i = 0; i < stakes.Count; i++)
            stakes[i].Tier = TierFor(d, stakes[i].Stake, i == top, lead, stakes[i].Tier);
    }

    /// <summary>
    /// The term of the pair (target, actor), from both directions: what the actor holds in the target
    /// and what the target holds in the actor, averaged. Written on the relation; a pair with no
    /// relation gets one only when its term is not nothing, a sleeping pair only nothing.
    /// </summary>
    private static void WritePairTerm(Campaign c, Nation target, int actorId)
    {
        var d = c.Defines;
        var actor = c.NationById(actorId);
        var value = (DirectionTerm(d, Stake(target, actorId)) + DirectionTerm(d, Stake(actor, target.Id))) * 0.5f;
        var relation = CampaignDiplomacy.Peek(c, target.Id, actorId, out var awake);
        if (relation is null)
        {
            if (value == 0f || actor is null || !IsCountry(c, actor) || !IsCountry(c, target)) return;
            relation = CampaignDiplomacy.Get(c, target.Id, actorId);
            if (relation is null) return;
        }
        else if (!awake && value != 0f) return;
        relation.SwayOpinion = value;
    }

    // ---- the passive sources ---------------------------------------------------------------------

    /// <summary>
    /// The passive level of one power in one country (II.3.2), its parts written into
    /// <paramref name="parts"/> in the order of <see cref="SwaySource"/>. A trade agreement, a mission,
    /// the overlord, aid of the last year and a proxy war backed in the country create a level;
    /// shared organisations, a shared declared faith or people and the country's esteem only add to
    /// one. 0 when nothing creates it. The review and the dossier both read it here.
    /// </summary>
    internal static float Passive(Campaign c, Nation target, Nation actor, SwayStake held,
        List<InternationalOrganization> targetOrganisations, List<int> sponsors, bool imagesOn, float[] parts)
    {
        Array.Clear(parts);
        var d = c.Defines;
        var relation = CampaignDiplomacy.Peek(c, target.Id, actor.Id);
        if (relation is { TradeAgreement: true }) parts[(int)SwaySource.TradeAgreement] = ForeignSwayCatalog.TradeAgreement;
        if (DiplomaticOutreach.Of(relation, actor.Id) is not null) parts[(int)SwaySource.Mission] = ForeignSwayCatalog.Mission;
        if (target.IsSubject && target.OverlordId == actor.Id) parts[(int)SwaySource.Overlord] = ForeignSwayCatalog.Overlord;
        if (held is { AidRecent: > 0f })
        {
            var aid = ForeignSwayCatalog.AidFull * MathF.Min(1f, held.AidRecent / MathF.Max(1e-6f, d.AidFullShare));
            if (aid >= 0.05f) parts[(int)SwaySource.Aid] = aid;
        }
        if (sponsors.Contains(actor.Id)) parts[(int)SwaySource.ProxySponsor] = ForeignSwayCatalog.ProxySponsor;
        var created = 0f;
        for (var i = 0; i < SourceCount; i++) created += parts[i];
        if (created <= 0f) return 0f;

        var shared = 0;
        for (var i = 0; i < targetOrganisations.Count; i++)
            if (targetOrganisations[i].Members.Contains(actor.Id)) shared++;
        if (shared > 0)
            parts[(int)SwaySource.Organisations] = MathF.Min(ForeignSwayCatalog.OrganisationCap, ForeignSwayCatalog.OrganisationEach * shared);
        // StateIdentity.Affinity runs from 0 to 1.5 times its weight (the same faith 1, the same people 0.5).
        var weight = d.IdentityOpinionWeight;
        if (weight > 0f)
        {
            var affinity = StateIdentity.Affinity(c, target, actor) / (1.5f * weight);
            if (affinity > 0f) parts[(int)SwaySource.Identity] = ForeignSwayCatalog.IdentityMax * MathF.Min(1f, affinity);
        }
        // The country's esteem of the power (SocialMemory.Esteem with its switch read once by the
        // caller) runs from -1 to 1; only the good part counts.
        if (imagesOn)
        {
            var esteem = SocialMemory.Image(target, SocialMemory.NationKey(actor))?.Esteem ?? 0f;
            if (esteem > 0f) parts[(int)SwaySource.Esteem] = ForeignSwayCatalog.EsteemMax * MathF.Min(1f, esteem);
        }
        var total = 0f;
        for (var i = 0; i < SourceCount; i++) total += parts[i];
        return MathF.Min(MathF.Max(0f, d.SwayPassiveCap), total);
    }

    /// <summary>The organisations the country belongs to, alive, in the campaign's order; none with the switch off.</summary>
    private static void CollectOrganisations(Campaign c, Nation target, bool on, List<InternationalOrganization> into)
    {
        into.Clear();
        if (!on) return;
        var all = c.Organizations;
        for (var i = 0; i < all.Count; i++)
            if (!all[i].Dissolved && all[i].Members.Contains(target.Id)) into.Add(all[i]);
    }

    /// <summary>
    /// Every proxy backing in force as (country, backer) (II.3.2): the client's own country, and for a
    /// rising (ProxyWars.IsRebel) each state of the other side of its war that it rises against.
    /// Once per run of reviews: the sponsorships and their wars are walked here, not per country.
    /// </summary>
    private static void CollectBacking(Campaign c, List<(int Target, int Sponsor)> into)
    {
        into.Clear();
        var all = c.Sponsorships;
        for (var i = 0; i < all.Count; i++)
        {
            var s = all[i];
            if (s.Ended) continue;
            into.Add((s.ClientId, s.SponsorId));
            if (s.WarId < 0) continue;
            var war = c.WarById(s.WarId);
            if (war is null || war.Ended || !war.Involves(s.ClientId)) continue;
            var client = c.NationById(s.ClientId);
            var other = war.Side(!war.IsAttacking(s.ClientId));
            foreach (var id in other)
                if (id != s.ClientId && ProxyWars.IsRebel(client, c.NationById(id))) into.Add((id, s.SponsorId));
        }
    }

    /// <summary>The backers of a proxy war in one country, from <see cref="CollectBacking"/>'s list; never the country itself.</summary>
    private static void SponsorsOf(List<(int Target, int Sponsor)> backing, int targetId, List<int> into)
    {
        into.Clear();
        for (var i = 0; i < backing.Count; i++)
            if (backing[i].Target == targetId && backing[i].Sponsor != targetId && !into.Contains(backing[i].Sponsor))
                into.Add(backing[i].Sponsor);
    }

    /// <summary>
    /// The passive level of a power in a country and its parts, worked out now as the review would
    /// (for the dossier). Allocates; never called by the simulation.
    /// </summary>
    public static float PassiveParts(Campaign c, Nation target, Nation actor, float[] parts)
    {
        if (c is null || target is null || actor is null || parts is null || parts.Length < SourceCount) return 0f;
        var organisations = new List<InternationalOrganization>();
        var backing = new List<(int Target, int Sponsor)>();
        var sponsors = new List<int>();
        CollectOrganisations(c, target, c.FeatureEnabled("organizations"), organisations);
        CollectBacking(c, backing);
        SponsorsOf(backing, target.Id, sponsors);
        return Passive(c, target, actor, StakeOf(target, actor.Id), organisations, sponsors, SocialMemory.ImagesEnabled(c), parts);
    }

    // ---- aid ---------------------------------------------------------------------------------------

    [ThreadStatic] private static List<(int Target, int Sponsor)> _aidBacking;

    /// <summary>
    /// Aid sent (SendAidCommand, ForeignAssistance): its share of the receiver's GDP is remembered on
    /// the giver's stake there, which is made if there is room (II.3.2, II.3.7), and the stake's
    /// passive level is worked out again at once. Uses lists of its own: a command between two
    /// stages of the day's pass leaves the pass's lists as they were.
    /// </summary>
    public static void NoteAid(Campaign c, Nation giver, Nation receiver, double amount)
    {
        if (!Enabled(c) || giver is null || receiver is null || giver.Id == receiver.Id || !(amount > 0) ||
            !(receiver.Gdp > 0f) || !IsCountry(c, giver) || !IsCountry(c, receiver)) return;
        var scratch = Scratch;
        var removedBefore = scratch.Removed.Count;
        var share = (float)(amount / receiver.Gdp);
        // A newcomer's claim to a place is what this aid alone would give it.
        var claim = ForeignSwayCatalog.AidFull * MathF.Min(1f, share / MathF.Max(1e-6f, c.Defines.AidFullShare));
        var stake = StakeOf(receiver, giver.Id) ?? Admit(c, receiver, giver.Id, claim);
        if (stake is not null)
        {
            stake.AidRecent += share;
            var organisations = new List<InternationalOrganization>(4);
            var sponsors = new List<int>(2);
            var backing = _aidBacking ??= new List<(int Target, int Sponsor)>(32);
            CollectOrganisations(c, receiver, c.FeatureEnabled("organizations"), organisations);
            CollectBacking(c, backing);
            SponsorsOf(backing, receiver.Id, sponsors);
            stake.Passive = Passive(c, receiver, giver, stake, organisations, sponsors, SocialMemory.ImagesEnabled(c),
                new float[SourceCount]) + (ThresholdsOn(c) ? LeverageStake(c.Defines, stake) : 0f);
        }
        for (var i = scratch.Removed.Count - 1; i >= removedBefore; i--)
        {
            WritePairTerm(c, receiver, scratch.Removed[i]);
            scratch.Removed.RemoveAt(i);
        }
    }

    // ---- the bench's and the tests' census -----------------------------------------------------------

    /// <summary>How many stakes in the world name each source among their passive parts, now. Allocates; diagnostics only.</summary>
    public static int[] SourceCensus(Campaign c, out int stakesCounted)
    {
        var counts = new int[SourceCount];
        stakesCounted = 0;
        var parts = new float[SourceCount];
        foreach (var target in c.Nations)
        {
            if (target?.SwayStakes is not { Count: > 0 } stakes || !IsCountry(c, target)) continue;
            foreach (var stake in stakes)
            {
                var actor = c.NationById(stake.Actor);
                if (actor is null) continue;
                stakesCounted++;
                if (PassiveParts(c, target, actor, parts) <= 0f) continue;
                for (var i = 0; i < SourceCount; i++) if (parts[i] > 0f) counts[i]++;
            }
        }
        return counts;
    }
}
