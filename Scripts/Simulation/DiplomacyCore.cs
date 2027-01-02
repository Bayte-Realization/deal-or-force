using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public enum DiplomaticStance
{
    Neutral,
    Friendly,
    Allied,
    Rival,
    AtWar,
    Truce
}

public sealed partial class DiplomaticRelation
{
    private static int _allianceStanceVersion;
    private static int _protectorMutationVersion;
    private static int _treatyMutationVersion;
    private static int _routeAccessMutationVersion;
    internal static int AllianceStanceVersion => System.Threading.Volatile.Read(ref _allianceStanceVersion);
    internal static int ProtectorMutationVersion => System.Threading.Volatile.Read(ref _protectorMutationVersion);
    internal static int TreatyMutationVersion => System.Threading.Volatile.Read(ref _treatyMutationVersion);
    internal static int RouteAccessMutationVersion => System.Threading.Volatile.Read(ref _routeAccessMutationVersion);

    // The daily signing and protection scans each read one byte per relation.
    // Saves still use the public stance and the four independent treaty properties.
    [Flags]
    private enum TreatyFlags : byte
    {
        None = 0,
        Trade = 1,
        NonAggression = 2,
        GuaranteeByA = 4,
        GuaranteeByB = 8,
        Allied = 16,
        Protection = Allied | GuaranteeByA | GuaranteeByB
    }

    private DiplomaticStance _stance;
    private TreatyFlags _treaties;

    internal bool HasSignedTreaty => _treaties != TreatyFlags.None;
    internal bool HasProtection => (_treaties & TreatyFlags.Protection) != 0;

    private void SetTreaty(TreatyFlags flag, bool enabled)
    {
        if (((_treaties & flag) != 0) == enabled) return;
        _treaties ^= flag;
        if ((flag & TreatyFlags.Protection) != 0)
            System.Threading.Interlocked.Increment(ref _protectorMutationVersion);
        System.Threading.Interlocked.Increment(ref _treatyMutationVersion);
    }

    // An alliance preview also sets the stance, without invalidating the live tables.
    private void StoreStance(DiplomaticStance value)
    {
        _stance = value;
        if (value == DiplomaticStance.Allied) _treaties |= TreatyFlags.Allied;
        else _treaties &= ~TreatyFlags.Allied;
    }

    public int A;
    public int B;
    public float Opinion;
    public DiplomaticStance Stance
    {
        get => _stance;
        set
        {
            if (value == _stance) return;
            var changedAlliance = value == DiplomaticStance.Allied || _stance == DiplomaticStance.Allied;
            var changedHostility = value == DiplomaticStance.AtWar || _stance == DiplomaticStance.AtWar;
            StoreStance(value);
            if (changedHostility) System.Threading.Interlocked.Increment(ref _routeAccessMutationVersion);
            if (changedAlliance)
            {
                System.Threading.Interlocked.Increment(ref _allianceStanceVersion);
                System.Threading.Interlocked.Increment(ref _protectorMutationVersion);
                System.Threading.Interlocked.Increment(ref _treatyMutationVersion);
            }
        }
    }
    public int TruceUntil;
    public int LastActionDay = -30;
    public bool TradeAgreement
    {
        get => (_treaties & TreatyFlags.Trade) != 0;
        set => SetTreaty(TreatyFlags.Trade, value);
    }
    public bool NonAggressionPact
    {
        get => (_treaties & TreatyFlags.NonAggression) != 0;
        set => SetTreaty(TreatyFlags.NonAggression, value);
    }

    /// <summary>
    /// Whether each side refuses to trade with the other. Directional, because sanctions
    /// usually are: the country imposing them is rarely the one that needs the goods.
    ///
    /// A is always the lower id - see <see cref="CampaignDiplomacy.Get"/> - so these are
    /// read through <see cref="EmbargoBy"/> rather than by remembering which is which.
    /// </summary>
    public bool EmbargoByA;
    public bool EmbargoByB;

    /// <summary>Whether each side has promised to fight for the other if it is attacked.</summary>
    public bool GuaranteeByA
    {
        get => (_treaties & TreatyFlags.GuaranteeByA) != 0;
        set => SetTreaty(TreatyFlags.GuaranteeByA, value);
    }
    public bool GuaranteeByB
    {
        get => (_treaties & TreatyFlags.GuaranteeByB) != 0;
        set => SetTreaty(TreatyFlags.GuaranteeByB, value);
    }

    /// <summary>
    /// An alliance somebody has offered and nobody has answered: who asked, and when.
    ///
    /// Only ever set when the country being asked is a player's, because the computer
    /// answers where it stands. It is a field on the relationship rather than a queue
    /// somewhere else for the same reason the truce is: it is a fact about these two
    /// countries, and it has to survive a save, a snapshot and a reconnect without anybody
    /// remembering to carry it.
    /// </summary>
    public int AllianceOfferedBy
    {
        get => CurrentDetails.AllianceOfferedBy;
        set { if (NeedsDetails(value, Defaults.AllianceOfferedBy)) WritableDetails.AllianceOfferedBy = value; }
    }
    public int AllianceOfferedDay
    {
        get => CurrentDetails.AllianceOfferedDay;
        set { if (NeedsDetails(value, Defaults.AllianceOfferedDay)) WritableDetails.AllianceOfferedDay = value; }
    }

    /// <summary>When they last said no, so that asking again is a decision and not a habit.</summary>
    public int AllianceRefusedDay
    {
        get => CurrentDetails.AllianceRefusedDay;
        set { if (NeedsDetails(value, Defaults.AllianceRefusedDay)) WritableDetails.AllianceRefusedDay = value; }
    }

    /// <summary>When the current alliance was signed, for the screen that shows it.</summary>
    public int AllianceSinceDay
    {
        get => CurrentDetails.AllianceSinceDay;
        set { if (NeedsDetails(value, Defaults.AllianceSinceDay)) WritableDetails.AllianceSinceDay = value; }
    }
    public float AllianceCohesion
    {
        get => CurrentDetails.AllianceCohesion;
        set { if (NeedsDetails(value, Defaults.AllianceCohesion)) WritableDetails.AllianceCohesion = value; }
    }
    public int AllianceAssessmentDay
    {
        get => CurrentDetails.AllianceAssessmentDay;
        set { if (NeedsDetails(value, Defaults.AllianceAssessmentDay)) WritableDetails.AllianceAssessmentDay = value; }
    }
    public int AllianceStrainedDays
    {
        get => CurrentDetails.AllianceStrainedDays;
        set { if (NeedsDetails(value, Defaults.AllianceStrainedDays)) WritableDetails.AllianceStrainedDays = value; }
    }
    public int AllianceReaffirmedDay
    {
        get => CurrentDetails.AllianceReaffirmedDay;
        set { if (NeedsDetails(value, Defaults.AllianceReaffirmedDay)) WritableDetails.AllianceReaffirmedDay = value; }
    }
    // One sponsor-funded contribution per bilateral alliance. These terms are captured
    // at signature, so editing a catalogue cannot rewrite an existing saved promise.
    public string AllianceProgram
    {
        get => CurrentDetails.AllianceProgram;
        set { if (NeedsDetails(value, Defaults.AllianceProgram)) WritableDetails.AllianceProgram = value; }
    }
    public int AllianceProgramSponsor
    {
        get => CurrentDetails.AllianceProgramSponsor;
        set { if (NeedsDetails(value, Defaults.AllianceProgramSponsor)) WritableDetails.AllianceProgramSponsor = value; }
    }
    public int AllianceProgramStarted
    {
        get => CurrentDetails.AllianceProgramStarted;
        set { if (NeedsDetails(value, Defaults.AllianceProgramStarted)) WritableDetails.AllianceProgramStarted = value; }
    }
    public int AllianceProgramLastPaid
    {
        get => CurrentDetails.AllianceProgramLastPaid;
        set { if (NeedsDetails(value, Defaults.AllianceProgramLastPaid)) WritableDetails.AllianceProgramLastPaid = value; }
    }
    public int AllianceProgramDuration
    {
        get => CurrentDetails.AllianceProgramDuration;
        set { if (NeedsDetails(value, Defaults.AllianceProgramDuration)) WritableDetails.AllianceProgramDuration = value; }
    }
    public int AllianceProgramPaidWeeks
    {
        get => CurrentDetails.AllianceProgramPaidWeeks;
        set { if (NeedsDetails(value, Defaults.AllianceProgramPaidWeeks)) WritableDetails.AllianceProgramPaidWeeks = value; }
    }
    public float AllianceProgramWeeklyCost
    {
        get => CurrentDetails.AllianceProgramWeeklyCost;
        set { if (NeedsDetails(value, Defaults.AllianceProgramWeeklyCost)) WritableDetails.AllianceProgramWeeklyCost = value; }
    }
    public float AllianceProgramTrustBudget
    {
        get => CurrentDetails.AllianceProgramTrustBudget;
        set { if (NeedsDetails(value, Defaults.AllianceProgramTrustBudget)) WritableDetails.AllianceProgramTrustBudget = value; }
    }
    public bool AllianceProgramRelief
    {
        get => CurrentDetails.AllianceProgramRelief;
        set { if (NeedsDetails(value, Defaults.AllianceProgramRelief)) WritableDetails.AllianceProgramRelief = value; }
    }
    public int AllianceProgramPausedDay
    {
        get => CurrentDetails.AllianceProgramPausedDay;
        set { if (NeedsDetails(value, Defaults.AllianceProgramPausedDay)) WritableDetails.AllianceProgramPausedDay = value; }
    }

    /// <summary>When one of them last asked the other to answer to it and was told no (SubmissionSystem).</summary>
    public int SubmissionAskedDay
    {
        get => CurrentDetails.SubmissionAskedDay;
        set { if (NeedsDetails(value, Defaults.SubmissionAskedDay)) WritableDetails.SubmissionAskedDay = value; }
    }

    /// <summary>When a trade agreement or a pact was last asked for and refused - see AgreementSystem.</summary>
    public int AgreementRefusedDay
    {
        get => CurrentDetails.AgreementRefusedDay;
        set { if (NeedsDetails(value, Defaults.AgreementRefusedDay)) WritableDetails.AgreementRefusedDay = value; }
    }

    /// <summary>
    /// An offer of one, waiting on an answer - -1 is nobody.
    ///
    /// Read exactly the way AllianceOfferedBy is (AllianceCore.OfferedTo): the offer is on the
    /// table until it is answered or lapses, and the date is what the offer is, not a flag beside
    /// it. A save written before this field existed loads as -1, which is "no offer".
    /// </summary>
    public int AgreementOfferedBy
    {
        get => CurrentDetails.AgreementOfferedBy;
        set { if (NeedsDetails(value, Defaults.AgreementOfferedBy)) WritableDetails.AgreementOfferedBy = value; }
    }
    public AgreementKind AgreementOfferedKind
    {
        get => CurrentDetails.AgreementOfferedKind;
        set { if (NeedsDetails(value, Defaults.AgreementOfferedKind)) WritableDetails.AgreementOfferedKind = value; }
    }
    public int AgreementOfferedDay
    {
        get => CurrentDetails.AgreementOfferedDay;
        set { if (NeedsDetails(value, Defaults.AgreementOfferedDay)) WritableDetails.AgreementOfferedDay = value; }
    }

    /// <summary>
    /// Whose agreement offer last lapsed on the other's table unanswered, and when - -1 is
    /// nobody. That asker waits AgreementLapseCooldownDays before asking again (AgreementSystem),
    /// so an ignored offer does not return every thirty days. Only a player's table holds an offer
    /// long enough to lapse.
    /// </summary>
    public int AgreementLapsedBy
    {
        get => CurrentDetails.AgreementLapsedBy;
        set { if (NeedsDetails(value, Defaults.AgreementLapsedBy)) WritableDetails.AgreementLapsedBy = value; }
    }
    public int AgreementLapsedDay
    {
        get => CurrentDetails.AgreementLapsedDay;
        set { if (NeedsDetails(value, Defaults.AgreementLapsedDay)) WritableDetails.AgreementLapsedDay = value; }
    }

    /// <summary>When the last aid package went between the two.</summary>
    public int AidSentDay
    {
        get => CurrentDetails.AidSentDay;
        set { if (NeedsDetails(value, Defaults.AidSentDay)) WritableDetails.AidSentDay = value; }
    }

    public bool EmbargoBy(int nationId) => nationId == A ? EmbargoByA : EmbargoByB;
    public bool GuaranteedBy(int nationId) => nationId == A ? GuaranteeByA : GuaranteeByB;

    /// <summary>
    /// Why this country feels the way it does - see OpinionCore. <see cref="Opinion"/> is
    /// the sum of these, not a number anybody sets directly.
    /// </summary>
    public readonly List<OpinionReason> Reasons = new();

    // Most loaded pairs never appear in a panel. Only the score and reasons belong
    // to the simulation. Keep the same explanation alive once a reader asks for it.
    [NonSerialized] private Breakdown _opinionDrivers;

    [System.Text.Json.Serialization.JsonIgnore]
    public Breakdown OpinionDrivers
    {
        get => _opinionDrivers ?? System.Threading.LazyInitializer.EnsureInitialized(
            ref _opinionDrivers, static () => new Breakdown());
        set => _opinionDrivers = value;
    }

    internal bool HasOpinionBreakdown => _opinionDrivers is not null;

    public int Other(int nationId) => nationId == A ? B : A;
}

/// <summary>
/// The hash for a table keyed by a pair of countries, (lower id << 32) | higher id.
///
/// A long hashes by folding its two halves together with XOR, so every pair with the same
/// `a ^ b` shares one hash code: five hundred countries make 124 750 pairs and 511 codes
/// between them, and a lookup walked a chain of other pairs' entries before it found its
/// own. Measured on a save from 2050 with 64 000 relations: one CampaignDiplomacy.Peek cost
/// 0.7 microseconds, and the weekly diplomacy pass, the opinion pass, trade partners, public
/// reputation and every willingness sum are made of them. Timed on their own, the lookups of
/// the weekly pass alone fell from 43 ms to 7 ms over fourteen days.
///
/// Multiplying by a large odd constant and keeping the top half spreads both ids over the
/// whole code. Only the buckets move: a dictionary lists its entries in the order they were
/// added, whatever the hash, so every walk of the relations - and the save file - is in the
/// order it always was (Tools/FormableTests --relation-table-only holds it to that).
/// </summary>
internal sealed class PairKeyComparer : IEqualityComparer<long>
{
    internal static readonly PairKeyComparer Instance = new();

    public bool Equals(long left, long right) => left == right;

    public int GetHashCode(long key) => unchecked((int)(((ulong)key * 0x9E3779B97F4A7C15UL) >> 32));
}

public static class CampaignDiplomacy
{
    internal static long PairKey(int a, int b) =>
        a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

    public static DiplomaticRelation Get(Campaign campaign, int a, int b)
    {
        if (a == b || a < 0 || b < 0) return null;
        var low = Math.Min(a, b);
        var high = Math.Max(a, b);
        var key = ((long)low << 32) | (uint)high;
        if (campaign.Relations.TryGetValue(key, out var relation)) return relation;
        // A sleeping relation (RelationDormancy) wakes when anything means to write to it.
        if (campaign.DormantRelations.Count > 0 && RelationDormancy.Wake(campaign, key) is { } woken) return woken;
        relation = new DiplomaticRelation { A = low, B = high };
        campaign.ActiveOrder.Insert(campaign.Relations, key, relation);
        campaign.RelationTableRevision++;
        campaign.RelationCreateRevision++;
        MovementAi.NoteNewRelation(campaign, relation);
        campaign.RelationInsertSink?.Add(relation);
        return relation;
    }

    /// <summary>
    /// The relation between two countries, or null if they have never had one.
    ///
    /// <see cref="Get"/> creates on demand, which is right for anything that is about to
    /// write to it and disastrous for anything that only wants to look: the trade pass asks
    /// about a hundred thousand pairs a week, and creating a relation object for each would
    /// leave the world holding tens of thousands of empty relationships forever - every one
    /// of them then settled, weekly, by the opinion pass.
    /// </summary>
    public static DiplomaticRelation Peek(Campaign campaign, int a, int b)
    {
        if (a == b || a < 0 || b < 0) return null;
        var key = PairKey(a, b);
        return campaign.Relations.TryGetValue(key, out var relation) ||
               campaign.DormantRelations.TryGetValue(key, out relation)
            ? relation
            : null;
    }

    /// <summary>
    /// The same read, saying whether the relation is awake. An awake relation is the very
    /// object <see cref="Get"/> would return, so a caller that goes on to write can keep it
    /// instead of looking the pair up a second time; a sleeping one still has to be woken
    /// through <see cref="Get"/>.
    /// </summary>
    internal static DiplomaticRelation Peek(Campaign campaign, int a, int b, out bool awake)
    {
        awake = false;
        if (a == b || a < 0 || b < 0) return null;
        var key = PairKey(a, b);
        if (campaign.Relations.TryGetValue(key, out var relation)) { awake = true; return relation; }
        return campaign.DormantRelations.TryGetValue(key, out relation) ? relation : null;
    }

    /// <summary>
    /// Read an existing relation or an unrecorded neutral baseline for a preview.
    /// Never registers the fallback in the campaign. Call Get before writing a decision;
    /// the existing object returned here is borrowed for reading, not a detached copy.
    /// </summary>
    public static DiplomaticRelation ReadOrNeutral(Campaign campaign, int a, int b) =>
        a == b || a < 0 || b < 0 ? null : Peek(campaign, a, b)
            ?? new DiplomaticRelation { A = Math.Min(a, b), B = Math.Max(a, b) };

    public static bool AtWar(Campaign campaign, int a, int b)
    {
        var wars = Warfare.LiveWars(campaign);
        for (var index = 0; index < wars.Count; index++)
            if (!wars[index].Ended && wars[index].Opposes(a, b)) return true;
        return false;
    }

    /// <summary>The war these two are fighting each other in, or null.</summary>
    public static StrategicWar WarBetween(Campaign campaign, int a, int b)
    {
        var wars = Warfare.LiveWars(campaign);
        for (var index = 0; index < wars.Count; index++)
            if (!wars[index].Ended && wars[index].Opposes(a, b)) return wars[index];
        return null;
    }

    /// <param name="onOwnInitiative">
    /// False when the country is not choosing: answering a call to arms, or dragged along by
    /// the overlord it answers to. A dependency with no foreign policy of its own may still
    /// be brought into somebody else's war - that is most of what having one is for.
    /// </param>
    public static bool CanDeclareWar(Campaign campaign, int attackerId, int defenderId, out string reason,
        bool onOwnInitiative = true)
    {
        reason = "";
        var attacker = campaign.NationById(attackerId);
        var defender = campaign.NationById(defenderId);
        if (attacker is null || defender is null || attacker == defender) { reason = Loc.Get("Invalid target."); return false; }
        if (!campaign.HasOwnedLand(attacker) || !campaign.HasOwnedLand(defender))
        { reason = Loc.Get("A country without territory cannot begin or receive a territorial war."); return false; }
        // A movement with no ground fights by rising, and nobody can march on a headquarters.
        if (attacker.Landless || defender.Landless)
        {
            reason = Loc.Get("A movement with no ground of its own cannot be at war.");
            return false;
        }
        if (AtWar(campaign, attackerId, defenderId)) { reason = Loc.Get("Already at war."); return false; }
        var relation = Peek(campaign, attackerId, defenderId);
        // Two different questions share one answer here. `responding` is the fresh window in
        // which the cabinet is asked about a break that has just happened; `reclaiming` is the
        // standing right of a state to its own breakaway, which no peace it signed while the
        // rebels held the ground can extinguish (SecessionResponse.Reclaiming). Both mean the
        // same thing to every treaty check below: paper between two countries does not decide
        // whose ground this is.
        var responding = SecessionResponse.CanContest(campaign, attacker, defender);
        var reclaiming = responding || SecessionResponse.Reclaiming(attacker, defender);
        if (!reclaiming && relation?.Stance == DiplomaticStance.Allied) { reason = Loc.Get("Break the alliance first."); return false; }
        if (!reclaiming && relation?.NonAggressionPact == true) { reason = Loc.Get("A non-aggression pact is active."); return false; }
        if (!reclaiming && relation?.TruceUntil > campaign.ElapsedDays) { reason = Loc.Format("Truce: {0} days remain.", relation.TruceUntil - campaign.ElapsedDays); return false; }
        if (!reclaiming && InternationalOrganizations.HasDefencePartner(campaign, attackerId, defenderId))
        { reason = Loc.Get("Leave the shared collective-defence organization first."); return false; }
        if (attacker.IsSubject)
        {
            // A country that answers to another one does not have a foreign policy of its
            // own, which is the whole of what the arrangement means. The kind says how much
            // of one it keeps.
            var overlord = campaign.NationById(attacker.OverlordId);
            if (attacker.AnswersTo(defenderId))
            {
                reason = Loc.Format("{0} answers to {1}, and has to stop first.", attacker.Tag, defender.Tag);
                return false;
            }
            if (onOwnInitiative && SubjectCatalog.Of(attacker.SubjectType) is { MayDeclareWar: false } kind)
            {
                reason = $"A {kind.Name.ToLowerInvariant()} of {overlord?.Tag ?? "somebody"} " +
                         "does not declare its own wars.";
                return false;
            }
        }
        // An armed rising is already a domestic war, even if an existing foreign
        // occupation separates the two administrations. This does NOT grant transit
        // through that occupier or let ordinary declarations bypass military reach.
        var newbornUprising = !onOwnInitiative && defender.SecededFromId == attacker.Id &&
            defender.LastSecessionDay == campaign.ElapsedDays;
        if (!responding && !newbornUprising && !SharesLandBorder(campaign, attacker.MapIndex, defender.MapIndex))
        {
            // Force can be projected across water by a country that has ships to project it
            // with. This used to be a flat refusal, which made every island in the world
            // permanently safe and left a navy with nothing to do.
            var carriers = 0;
            foreach (var fleet in campaign.Fleets)
                if (fleet.NationId == attackerId) carriers += fleet.Hulls;
            if (carriers <= 0)
            {
                reason = Loc.Get("No shared land front, and no fleet to reach them with.");
                return false;
            }
        }
        return true;
    }

    /// <summary>Transition expired truces out of Truce into Rival or Neutral once elapsed days pass TruceUntil.</summary>
    internal static bool RefreshExpiredTruce(Campaign campaign, DiplomaticRelation relation)
    {
        if (campaign is null || relation is null || relation.Stance != DiplomaticStance.Truce) return false;
        if (relation.TruceUntil > campaign.ElapsedDays) return false;
        if (AtWar(campaign, relation.A, relation.B)) return false;
        var left = campaign.NationById(relation.A);
        var right = campaign.NationById(relation.B);
        var becomesRival = relation.Opinion <= campaign.Defines.AiRivalryThreshold ||
                           OpinionSystem.GrievanceWeight(campaign, relation) > 15f ||
                           (left is not null && right is not null &&
                            (LostLands.HasClaimedLand(campaign, left, right) ||
                             LostLands.HasClaimedLand(campaign, right, left) ||
                             TerritorialClaims.HoldsOurHomeland(campaign, left, right) ||
                             TerritorialClaims.HoldsOurHomeland(campaign, right, left)));
        relation.Stance = becomesRival ? DiplomaticStance.Rival : DiplomaticStance.Neutral;
        return true;
    }

    internal static bool CanDeclareWarQuiet(Campaign campaign, int attackerId, int defenderId,
        bool onOwnInitiative = true) =>
        CanDeclareWarQuietCore(campaign, attackerId, defenderId, onOwnInitiative,
            checkAtWar: true, knownSharesLandBorder: null, attackerHasFleets: null);

    internal static bool CanDeclareWarQuietFast(Campaign campaign, int attackerId, int defenderId,
        bool checkAtWar, bool knownSharesLandBorder, bool attackerHasFleets, bool onOwnInitiative = true) =>
        CanDeclareWarQuietCore(campaign, attackerId, defenderId, onOwnInitiative,
            checkAtWar, knownSharesLandBorder, attackerHasFleets);

    private static bool CanDeclareWarQuietCore(Campaign campaign, int attackerId, int defenderId,
        bool onOwnInitiative, bool checkAtWar, bool? knownSharesLandBorder, bool? attackerHasFleets)
    {
        var attacker = campaign.NationById(attackerId);
        var defender = campaign.NationById(defenderId);
        if (attacker is null || defender is null || attacker == defender) return false;
        if (!campaign.HasOwnedLand(attacker) || !campaign.HasOwnedLand(defender)) return false;
        if (attacker.Landless || defender.Landless) return false;
        if (checkAtWar && AtWar(campaign, attackerId, defenderId)) return false;
        var relation = Peek(campaign, attackerId, defenderId);
        var responding = SecessionResponse.CanContest(campaign, attacker, defender);
        var reclaiming = responding || SecessionResponse.Reclaiming(attacker, defender);
        if (!reclaiming && relation?.Stance == DiplomaticStance.Allied) return false;
        if (!reclaiming && relation?.NonAggressionPact == true) return false;
        if (!reclaiming && relation?.TruceUntil > campaign.ElapsedDays) return false;
        if (!reclaiming && InternationalOrganizations.HasDefencePartner(campaign, attackerId, defenderId)) return false;
        if (attacker.IsSubject)
        {
            if (attacker.AnswersTo(defenderId)) return false;
            if (onOwnInitiative && SubjectCatalog.Of(attacker.SubjectType) is { MayDeclareWar: false }) return false;
        }
        var newbornUprising = !onOwnInitiative && defender.SecededFromId == attacker.Id &&
            defender.LastSecessionDay == campaign.ElapsedDays;
        if (!responding && !newbornUprising &&
            !(knownSharesLandBorder ?? SharesLandBorder(campaign, attacker.MapIndex, defender.MapIndex)))
        {
            if (attackerHasFleets.HasValue)
            {
                if (!attackerHasFleets.Value) return false;
            }
            else
            {
                var carriers = 0;
                var fleets = campaign.Fleets;
                for (var i = 0; i < fleets.Count; i++)
                    if (fleets[i].NationId == attackerId) carriers += fleets[i].Hulls;
                if (carriers <= 0) return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Who may fight in a civil war besides the two sides: a state that the side answers to, or
    /// one that answers to it. Everybody else backs a side instead (ProxyWars).
    /// </summary>
    public static bool MayJoinCivilWar(Campaign campaign, StrategicWar war, Nation joiner, bool defending)
    {
        var leader = campaign.NationById(defending ? war.DefenderId : war.AttackerId);
        if (leader is null || joiner is null) return false;
        if (leader.AnswersTo(joiner.Id)) return true;
        // A junior may itself rise later. Its senior cannot conscript it to suppress
        // another junior and leave it fighting both for and against the same senior.
        return joiner.AnswersTo(leader.Id) && (defending || !war.SubjectRebellion);
    }

    /// <summary>
    /// Bring a country into a war that is already being fought.
    ///
    /// This is what answering a call to arms does now. It used to be a fresh declaration -
    /// every member of an alliance opening its own private war against the same aggressor,
    /// thirty wars for one attack on one NATO member - and the whole reason it was written
    /// that way is in the comment it replaces: so that nothing downstream had to learn
    /// about wars with more than two sides. Downstream has learned.
    ///
    /// Everybody it is now fighting learns about it, because a stance is a fact between two
    /// countries and the war is only where the fighting is organised.
    /// </summary>
    public static bool JoinWar(Campaign campaign, StrategicWar war, int nationId, bool defending,
        string opinionNote = null)
    {
        if (campaign is null || war is null || war.Ended) return false;
        var joiner = campaign.NationById(nationId);
        if (joiner is null || war.Involves(nationId)) return false;
        if ((war.CivilConflict || war.Limited) && !MayJoinCivilWar(campaign, war, joiner, defending)) return false;

        (defending ? war.DefenderAllies : war.AttackerAllies).Add(nationId);
        campaign.MarkWarsChanged();

        foreach (var enemyId in war.EnemiesOf(nationId))
        {
            if (enemyId == nationId) continue;
            var relation = Get(campaign, nationId, enemyId);
            if (relation.Stance == DiplomaticStance.Allied) campaign.NoteAllianceChange();
            relation.Stance = DiplomaticStance.AtWar;
            relation.LastActionDay = campaign.ElapsedDays;
            if (opinionNote is not null) OpinionSystem.Remember(campaign, relation, opinionNote);
            OpinionSystem.Remember(campaign, relation, "fought_a_war");
        }

        Warfare.RebuildFronts(campaign);
        // Joining changes access. Share failed searches only within this single,
        // non-yielding reassignment, then discard them before another ally joins.
        using (new ProvinceTopology.RouteBatch(campaign.ProvinceMap, campaign.ProvinceController))
            FrontPlanner.ReassignAi(campaign, war);
        campaign.MarkStrategicChange();
        return true;
    }

    /// <summary>
    /// Declare a war, and pay for it with everybody who is not in it.
    ///
    /// The justification is what the attacker tells the world. Passing null means "work it
    /// out", which is what any caller that is not deliberately staging something wants:
    /// <see cref="Statecraft.CasusBelli"/> answers it out of state the game already keeps -
    /// land taken from us and not forgotten, our own people living on the other side of the
    /// border, a friend already being attacked. An empty answer is a war nobody accepts a
    /// reason for, and that is where notoriety comes from.
    /// </summary>
    public static StrategicWar DeclareWar(Campaign campaign, int attackerId, int defenderId,
        int claimedStateMapIndex = -1, string justification = null, bool onOwnInitiative = true,
        bool limited = false) =>
        DeclareWarCore(campaign, attackerId, defenderId,
            new WarOpening(claimedStateMapIndex, justification, onOwnInitiative, limited));

    private readonly record struct WarOpening(int Claim, string Cause, bool Initiative, bool Limited)
    {
        public bool SubjectRebellion { get; init; }
    }

    internal static StrategicWar DeclareSubjectRebellion(Campaign campaign, Nation senior, Nation local)
    {
        var claim = campaign.StatesOf(local).FirstOrDefault()?.MapIndex ?? -1;
        var opening = new WarOpening(claim, "secession", false, false) { SubjectRebellion = true };
        return DeclareWarCore(campaign, senior.Id, local.Id, opening);
    }

    private static StrategicWar DeclareWarCore(Campaign campaign, int attackerId, int defenderId, WarOpening opening)
    {
        var (claimedStateMapIndex, justification, onOwnInitiative, limited) = opening;
        if (!CanDeclareWar(campaign, attackerId, defenderId, out _, onOwnInitiative)) return null;
        var attacker = campaign.NationById(attackerId);
        var defender = campaign.NationById(defenderId);
        var relation = Get(campaign, attackerId, defenderId);
        if (SecessionResponse.CanContest(campaign, attacker, defender) || SecessionResponse.Reclaiming(attacker, defender))
        {
            // A war for your own breakaway voids the peace signed while it held the ground:
            // a dead truce left on the pair would keep blocking the next declaration with a
            // treaty nobody is honouring any more.
            relation.NonAggressionPact = false;
            relation.TruceUntil = 0;
            attacker.DecisionAvailableDay.Remove(SecessionResponse.Prefix + defender.Id);
            campaign.PendingEvents.RemoveAll(e => e.NationId == attacker.Id && e.Options.Any(o => o.SecessionTargetId == defender.Id));
        }
        // Worked out once, BEFORE recording "declared_war_on_us" on the pair or adding the war,
        // so the declaration itself is never misread as the pre-war casus belli. It is what the
        // attacker's standing is charged for and what the player is owed when asking why the map
        // moved — the same string answers both, so the ledger cannot say one thing and notoriety
        // have been paid for another.
        var cause = justification ?? Statecraft.CasusBelli(campaign, attacker, defender);
        if (relation.Stance == DiplomaticStance.Allied) campaign.NoteAllianceChange();
        relation.Stance = DiplomaticStance.AtWar;
        OpinionSystem.Remember(campaign, relation, "declared_war_on_us");
        OpinionSystem.Remember(campaign, relation, "fought_a_war");
        relation.LastActionDay = campaign.ElapsedDays;
        var war = new StrategicWar
        {
            Id = campaign.Wars.Count == 0 ? 0 : campaign.Wars.Max(other => other.Id) + 1,
            Name = $"{attacker.DisplayName}–{defender.DisplayName} War",
            AttackerId = attackerId,
            DefenderId = defenderId,
            StartedDay = campaign.ElapsedDays,
            CivilConflict = justification is "secession" or "uprising" or "civil_war" or "revolution" ||
                Reintegration.IsBreakawayOf(attacker, defender) || Reintegration.IsBreakawayOf(defender, attacker),
            AiNegotiationUnlockDay = justification is "secession" or "uprising"
                ? campaign.ElapsedDays + Math.Max(0, campaign.Defines.CivilWarNegotiationDays) : 0,
            ClaimedStateMapIndex = ResolveWarGoal(campaign, defender.MapIndex, claimedStateMapIndex),
            Limited = limited,
            SubjectRebellion = opening.SubjectRebellion
        };
        campaign.Wars.Add(war);
        campaign.MarkWarsChanged();
        campaign.Chronicle.Record(campaign, "war_started", attackerId, defenderId);
        war.Justification = cause;
        Statecraft.RecordDeclaration(campaign, attacker, defender, cause);
        Warfare.RebuildFronts(campaign);
        FrontPlanner.ReassignAi(campaign, war);
        campaign.MarkStrategicChange();

        // And everybody who promised to stand by the country just attacked is asked whether
        // they meant it. They answer with their own declarations, through this same path, so
        // nothing downstream has to learn about wars with more than two sides.
        Statecraft.CallToArms(campaign, war);
        if (onOwnInitiative && !attacker.IsHuman)
            WarDeclarationPlanning.InviteAiAllies(campaign, war);
        return war;
    }

    private static int ResolveWarGoal(Campaign campaign, int defenderMapIndex, int requestedState)
    {
        var selected = campaign.StateByMapIndex(requestedState);
        if (selected is not null && selected.NationMapIndex == defenderMapIndex) return selected.MapIndex;
        ScenarioState best = null;
        var states = campaign.States;
        for (var i = 0; i < states.Count; i++)
        {
            var state = states[i];
            if (state.NationMapIndex != defenderMapIndex) continue;
            if (best is null || state.Population > best.Population ||
                (state.Population == best.Population && state.MapIndex < best.MapIndex))
                best = state;
        }
        return best?.MapIndex ?? -1;
    }

    // Who borders whom. This used to be answered by walking all 37 807 provinces and
    // their neighbours for every question, which is fine when a player asks it once and
    // ruinous when an AI asks it twelve thousand times a year. It is built once per change
    // to the map and read from there.
    //
    // The table itself lives on the campaign it describes. It used to be one shared
    // dictionary stamped with the last campaign that asked, and "at most once a day" then
    // meant "once per day per process": a second world stepping beside the first got its
    // borders rebuilt at whatever hour its own tick reached, after captures the first
    // world had already seen and the solo run had not - the same march-pace divergence
    // MovementPace had, one floor up.
    private static readonly Dictionary<int, HashSet<int>> UnmappedBorders = new();

    /// <summary>
    /// Bumped whenever the map's nations change shape - a secession, a restoration, a
    /// partition - so every campaign's table is rebuilt on its next ask. Per-campaign
    /// tables cannot share one invalidation stamp, so the stamp is global and cheap:
    /// rebuilding reads live controllers and is always the right answer.
    /// </summary>
    private static long _borderForgetStamp;
    [ThreadStatic] private static List<int> _borderSortScratch;

    public static bool SharesLandBorder(Campaign campaign, int mapA, int mapB) =>
        Borders(campaign).TryGetValue(mapA, out var set) && set.Contains(mapB);

    /// <summary>Every country each country can walk to.</summary>
    public static IReadOnlyCollection<int> Neighbours(Campaign campaign, int mapIndex) =>
        Borders(campaign).TryGetValue(mapIndex, out var set)
            ? set
            : (IReadOnlyCollection<int>)Array.Empty<int>();

    /// <summary>
    /// Who a diplomacy screen should open on when the player has chosen nobody: the land
    /// neighbour they are on worst terms with, and the largest country in the world if they
    /// have no land neighbour at all.
    ///
    /// Never the player's own country. Every panel on that screen is a comparison, and a
    /// country compared with itself is a screen of zeroes - which is what it used to open on.
    /// Ties go to the larger country, and then to the lower id, so the answer is the same on
    /// every machine that runs the same world.
    /// </summary>
    public static Nation DefaultPartner(Campaign campaign, Nation player)
    {
        if (campaign is null || player is null) return null;
        Nation worst = null;
        var worstOpinion = float.MaxValue;
        if (Borders(campaign).TryGetValue(player.MapIndex, out var borderSet) && borderSet.Count > 0)
        {
            foreach (var nation in campaign.Nations)
            {
                if (nation.Id == player.Id || nation.Population <= 0 || nation.Movement is not null) continue;
                if (!borderSet.Contains(nation.MapIndex)) continue;
                var opinion = Peek(campaign, player.Id, nation.Id)?.Opinion ?? 0f;
                if (worst is not null &&
                    (opinion > worstOpinion ||
                     (opinion == worstOpinion && (nation.Population < worst.Population ||
                      (nation.Population == worst.Population && nation.Id > worst.Id))))) continue;
                worst = nation;
                worstOpinion = opinion;
            }
        }
        if (worst is not null) return worst;
        foreach (var nation in campaign.Nations)
        {
            if (nation.Id == player.Id || nation.Population <= 0 || nation.Movement is not null) continue;
            if (worst is null || nation.Population > worst.Population ||
                (nation.Population == worst.Population && nation.Id < worst.Id)) worst = nation;
        }
        return worst;
    }

    /// <summary>How many times the border table has been rebuilt. Diagnostic only.</summary>
    public static int Rebuilds;

    /// <summary>
    /// The table is a day old by design, which is wrong exactly once: the moment a country is
    /// born on somebody's ground. A region that seceded or rose that morning bordered nobody
    /// until the next day, so the war its parent declared on it was refused for want of a
    /// front - "no shared land front, and no fleet to reach them with" - and recorded as the
    /// parent letting it go. Every war of independence for fifteen years went that way.
    /// </summary>
    public static void ForgetBorders()
    {
        _borderForgetStamp++;
    }

    private static Dictionary<int, HashSet<int>> Borders(Campaign campaign)
    {
        // At most once a day, and only if the map actually moved.
        //
        // This was keyed on the map revision alone, and the map revision changes every time
        // a province changes hands - seven or eight times a day in a world at war. So every
        // AI heuristic that asks who it borders was paying for a walk of all thirty-eight
        // thousand provinces, several times a day each. Measured in the running game that
        // was forty-five of the fifty milliseconds a campaign day cost, and it is why
        // pressing play gave five days a second instead of the thirty asked for.
        //
        // Nothing needs it fresher. Which countries a country touches is an input to
        // decisions it takes weekly and monthly; a day out of date cannot change one.
        var table = campaign?.BorderSets;
        if (table is not null && campaign.BorderForgetStamp == _borderForgetStamp)
        {
            if (campaign.BorderDay == campaign.ElapsedDays) return table;
            if (campaign.BorderRevision == campaign.MapRevision)
            {
                campaign.BorderDay = campaign.ElapsedDays;
                return table;
            }
        }

        // The table and its sets are emptied and refilled rather than thrown away and
        // rebuilt: handing the collector a dictionary of two hundred and sixty fresh hash
        // sets each time was the AI's whole allocation cost.
        var topology = campaign?.ProvinceMap;
        var controllers = campaign?.ProvinceController;
        // Nothing to build from. Do not stamp the cache - a campaign whose map has not been
        // attached yet would otherwise be told for the rest of the day that it has no
        // neighbours at all, which is exactly the sort of answer nobody thinks to doubt.
        // Bootstrap markets may ask before their world has a map. Never lend them
        // the previous world's real borders; that changes their starting suppliers.
        if (campaign is null || topology is null || controllers is null) return UnmappedBorders;

        Rebuilds++;
        table ??= campaign.BorderSets = new Dictionary<int, HashSet<int>>();
        foreach (var set in table.Values) set.Clear();
        campaign.BorderRevision = campaign.MapRevision;
        campaign.BorderDay = campaign.ElapsedDays;
        campaign.BorderForgetStamp = _borderForgetStamp;

        if (topology.Neighbors is not null &&
            topology.Neighbors.Length == topology.ProvinceCount + 1 &&
            Kernels.NativeProvinceGraph.ForMap(topology) is { } nativeGraph &&
            nativeGraph.TryBorderPairs(controllers, out var pairs))
        {
            var tApplyBp = Kernels.KernelTelemetry.Begin();
            var lastOwner = 0;
            HashSet<int> lastSet = null;
            for (var i = 0; i < pairs.Length; i++)
            {
                var packed = pairs[i];
                var owner = (int)(packed >> 16);
                var other = (int)(packed & 0xFFFFu);
                if (owner != lastOwner)
                {
                    lastOwner = owner;
                    if (!table.TryGetValue(owner, out lastSet)) table[owner] = lastSet = new HashSet<int>();
                }
                lastSet.Add(other);
            }
            Kernels.KernelTelemetry.EndApply(Kernels.KernelId.GraphBorderPairs, tApplyBp);
            return table;
        }

        var fallbackLastOwner = 0;
        var fallbackLastOther = 0;
        HashSet<int> fallbackLastSet = null;
        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            var owner = controllers[province];
            if (owner == 0) continue;
            var neighbours = topology.Neighbors[province];
            for (var ni = 0; ni < neighbours.Length; ni++)
            {
                var other = controllers[neighbours[ni]];
                if (other == 0 || other == owner) continue;
                if (owner != fallbackLastOwner)
                {
                    fallbackLastOwner = owner;
                    fallbackLastOther = 0;
                    if (!table.TryGetValue(owner, out fallbackLastSet)) table[owner] = fallbackLastSet = new HashSet<int>();
                }
                if (other == fallbackLastOther) continue;
                fallbackLastSet.Add(other);
                fallbackLastOther = other;
            }
        }
        // Native TryBorderPairs emits pairs sorted ascending by (owner, other); canonicalise
        // each multi-neighbour fallback set in ascending order so HashSet<int> iteration matches
        // bit-for-bit across DOF_KERNELS_DISABLE=0 and 1.
        var sortBuf = _borderSortScratch ??= new List<int>(16);
        foreach (var set in table.Values)
        {
            if (set.Count <= 1) continue;
            sortBuf.Clear();
            foreach (var item in set) sortBuf.Add(item);
            sortBuf.Sort();
            set.Clear();
            for (var i = 0; i < sortBuf.Count; i++) set.Add(sortBuf[i]);
        }
        sortBuf.Clear();
        return table;
    }
}

public sealed class ImproveRelationsCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public bool Active { get; init; } = true;
    public bool Changed { get; private set; }
    public string Refusal { get; private set; } = "";
    public void Apply(Campaign campaign)
    {
        Changed = false; Refusal = "";
        if (!MechanicFeatures.Allows(campaign, this)) return;
        Refusal = DiplomaticOutreach.Refusal(campaign, IssuerId, TargetId, Active);
        if (Refusal.Length != 0) return;
        if (campaign.Defines.DiplomaticMissionsEnabled || !Active)
        { Changed = DiplomaticOutreach.Set(campaign, IssuerId, TargetId, Active); return; }
        var relation = CampaignDiplomacy.Get(campaign, IssuerId, TargetId);
        var nation = campaign.NationById(IssuerId);
        if (relation is null || nation is null || campaign.ElapsedDays - relation.LastActionDay < 14 || nation.Treasury < 0.1f) return;
        nation.Treasury -= 0.1f;
        OpinionSystem.Remember(campaign, relation, "improved_relations");
        relation.LastActionDay = campaign.ElapsedDays;
        Changed = true;
        if (relation.Opinion >= 35f &&
            relation.Stance is (DiplomaticStance.Neutral or DiplomaticStance.Rival))
            relation.Stance = DiplomaticStance.Friendly;
    }
}

public sealed class DenounceCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        if (IssuerId == TargetId || CampaignDiplomacy.AtWar(campaign, IssuerId, TargetId)) return;
        var relation = CampaignDiplomacy.Get(campaign, IssuerId, TargetId);
        if (relation is null) return;
        CampaignDiplomacy.RefreshExpiredTruce(campaign, relation);
        if (relation.Stance == DiplomaticStance.Truce && campaign.ElapsedDays < relation.TruceUntil) return;
        if (campaign.ElapsedDays - relation.LastActionDay < 14) return;
        OpinionSystem.Remember(campaign, relation, "denounced");
        OpinionSystem.Explain(campaign, relation, updateOpinion: true);
        campaign.Chronicle.Record(campaign, "denunciation", IssuerId, TargetId);
        relation.LastActionDay = campaign.ElapsedDays;
        if (relation.Opinion <= campaign.Defines.AiRivalryThreshold &&
            relation.Stance is (DiplomaticStance.Neutral or DiplomaticStance.Friendly))
            relation.Stance = DiplomaticStance.Rival;
    }
}

/// <summary>
/// Refuse to trade with somebody, or stop refusing.
///
/// The first thing between a stiff note and a declaration of war, and until trade became
/// bilateral there was no way to express it: with one anonymous world market there was
/// nobody to cut off. Now an embargo removes a real supplier from a real buyer, and since
/// the world's surplus of any one good is finite - rare earths sit at barely three per cent
/// above what the world uses - a large exporter refusing to sell is felt within the month.
///
/// It costs the country that imposes it too, which is why it is a decision rather than a
/// free move: the trade it gives up was also its own, and the other side remembers.
/// </summary>
public sealed class SetEmbargoCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public bool Embargo { get; init; } = true;

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var relation = CampaignDiplomacy.Get(campaign, IssuerId, TargetId);
        if (relation is null) return;
        var already = relation.EmbargoBy(IssuerId);
        if (already == Embargo) return;
        if (IssuerId == relation.A) relation.EmbargoByA = Embargo;
        else relation.EmbargoByB = Embargo;
        relation.LastActionDay = campaign.ElapsedDays;
        if (Embargo) OpinionSystem.Remember(campaign, relation, "embargoed_us");
        // Only when nobody is refusing any more: the pair shares one reason, and one side
        // lifting its embargo used to wipe the grievance of the other side's, still in force.
        else if (!relation.EmbargoByA && !relation.EmbargoByB) OpinionSystem.Forget(campaign, relation, "embargoed_us");
        campaign.Chronicle.Record(campaign, Embargo ? "embargo_started" : "embargo_ended", IssuerId, TargetId);
        campaign.MarkStrategicChange();
    }
}

/// <summary>
/// Promise to fight for somebody who has not asked you to be their ally.
///
/// A guarantee is the cheap half of an alliance and the useful half of being a great power:
/// it commits nothing until somebody attacks the country guaranteed, and then it commits
/// everything. It is what lets a large country make a small one not worth invading without
/// tying its own foreign policy to it.
/// </summary>
public sealed class GuaranteeCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public bool Guarantee { get; init; } = true;

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var relation = CampaignDiplomacy.Get(campaign, IssuerId, TargetId);
        if (relation is null || relation.Stance == DiplomaticStance.AtWar) return;
        if (relation.GuaranteedBy(IssuerId) == Guarantee) return;
        if (IssuerId == relation.A) relation.GuaranteeByA = Guarantee;
        else relation.GuaranteeByB = Guarantee;
        campaign.NoteAllianceChange();
        relation.LastActionDay = campaign.ElapsedDays;
        // A promise given to the country that asked for it is that question answered: nobody is
        // still waiting, and leaving the request standing would block the next one for a month.
        if (Guarantee && relation.GuaranteeRequestedBy == TargetId)
        {
            relation.GuaranteeRequestedBy = -1;
            relation.GuaranteeRequestedDay = -9999;
        }
        if (Guarantee)
        {
            // The country that tore the promise up is the one that can stitch it back.
            // The other side's grievance stays until they do.
            if (relation.GuaranteeBrokenBy == IssuerId)
            {
                relation.GuaranteeBrokenBy = -1;
                OpinionSystem.Forget(campaign, relation, "withdrew_guarantee");
            }
            OpinionSystem.Remember(campaign, relation, "guaranteed_us");
        }
        else
        {
            relation.GuaranteeBrokenBy = IssuerId;
            OpinionSystem.Forget(campaign, relation, "guaranteed_us");
            OpinionSystem.Remember(campaign, relation, "withdrew_guarantee");
        }
        campaign.MarkStrategicChange();
    }
}

public sealed class DeclareWarCampaignCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public int ClaimedStateMapIndex { get; init; } = -1;
    /// <summary>Optional invitations selected in the declaration review. Old commands remain valid.</summary>
    public int[] InvitedNationIds { get; init; } = Array.Empty<int>();
    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        // Create the war once, then recheck invitations against the new coalition. A stale
        // dialog, duplicate click or forged country id must never create extra wars.
        var war = CampaignDiplomacy.DeclareWar(campaign, IssuerId, TargetId, ClaimedStateMapIndex);
        if (war is not null)
            WarDeclarationPlanning.InviteSelected(campaign, war, IssuerId, InvitedNationIds);
    }
}

/// <summary>
/// Ask an ally to come into a war already being fought.
///
/// The automatic call happens when war is declared and is over in the same breath. This is
/// the other case, and the one a player actually wants: a war that has gone badly, an ally
/// who was under no obligation, and a government deciding to go and ask.
/// </summary>
public sealed class CallAllyToWarCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int WarId { get; init; }
    public int AllyId { get; init; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var war = campaign.Wars.Find(candidate => candidate.Id == WarId);
        if (war is null || war.Ended || !war.Involves(IssuerId)) return;
        Statecraft.AskAllyToJoin(campaign, war, IssuerId, AllyId, out var answer);
        war.LastNegotiation = answer;
    }
}
