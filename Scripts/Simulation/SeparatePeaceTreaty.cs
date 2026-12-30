using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class PeaceLedger
{
    internal bool PricesDepartingBloc { private get; init; }
    private bool _overrunMember;

    private void SurveyMemberOccupation() =>
        _overrunMember = PricesDepartingBloc && PeaceNegotiation.IsTotallyOccupiedInWar(_campaign, _war, _loser);

    internal bool OverrunMember
    {
        get
        {
            if (!PricesDepartingBloc) return false;
            EnsureSurveyed();
            return _overrunMember;
        }
    }

    // Keep the land subtotal from the same assessment that prices the written terms.
    internal (float Land, float Demand, float Credit) SeparatePrice(PeaceDemand demand)
    {
        var border = AssessBorder(demand);
        return (border.Land, WithTerms(demand, border.Land, out _), border.Credit);
    }
}

public sealed partial class Defines
{
    /// <summary>A war's leader may make its own peace too, when somebody on its side carries the war on.</summary>
    public bool SeparatePeaceLeaderMayLeave { get; set; } = true;
    /// <summary>A leader wants out less than a member that came in behind it: the war is its own.</summary>
    public float SeparatePeaceLeaderWishPenalty { get; set; } = 20f;
    /// <summary>How much of a member's ground the other side expects to keep by fighting on, per whole of it held.</summary>
    public float SeparatePeaceHoldExpectation { get; set; } = 50f;
    /// <summary>From this wish (0-100) a government nobody plays on the other side writes its own terms for a member.</summary>
    public float SeparatePeaceDemandWish { get; set; } = 70f;
}

/// <summary>
/// A separate peace written out like any other treaty.
///
/// The four standing terms (SeparatePeaceTerms) were all a country leaving a coalition war could
/// ask or be asked: go home, pay, give up what the other side stands on, or be paid. Brest-Litovsk
/// was none of those - Russia gave up Poland, the Baltic and Ukraine, most of it not even occupied,
/// and paid - and neither was the armistice of 1940, which left France standing under terms and a
/// government that answered to the victor. So a separate peace is now a PeaceDemand with
/// <see cref="PeaceDemand.SeparateMemberId"/> set, written on the same table as a peace for a whole
/// war and priced the same way province by province, with three differences:
///
/// - one country leaves, with the dependencies that came in on its orders (its bloc), and the war
///   goes on without them; a leader may leave too, and the strongest member left takes the lead;
/// - the price is the pair's own: how badly the country wants out (Wish), what the other side holds
///   of it and expects to keep, and what splitting the coalition is worth - not the war score;
/// - each country of the other side keeps what it holds: a ceded province goes to whoever on that
///   side stands on it, and the rest to the beneficiary.
///
/// The same treaty is written by players and by governments nobody plays, and answered the same way.
/// </summary>
public static partial class SeparatePeace
{
    // ------------------------------------------------------------------ who

    /// <summary>Whether this country came into the war on its overlord's orders, and so goes home on them.</summary>
    internal static bool FollowsOverlord(StrategicWar war, Nation nation) =>
        nation is { IsSubject: true } && war is not null && war.Involves(nation.OverlordId) &&
        !war.Opposes(nation.Id, nation.OverlordId) &&
        SubjectCatalog.Of(nation.SubjectType) is { } kind && (kind.DraggedIntoWars || kind.JoinsWars);

    /// <summary>
    /// The country leaving and every dependency fighting beside it on its orders, the country first and
    /// the rest by id. They leave together: a dependency that came on its overlord's orders cannot stay
    /// behind any more than it could leave alone (Refusal). A dependency a person plays is not carried
    /// out of a war, or its ground signed away, by somebody else's treaty: it stays, and once its
    /// overlord has gone it may make its own peace.
    /// </summary>
    public static List<int> Bloc(Campaign c, StrategicWar war, int memberId)
    {
        var bloc = new List<int>();
        if (c is null || war is null || !war.Involves(memberId)) return bloc;
        bloc.Add(memberId);
        var followers = new List<int>();
        foreach (var id in war.Side(war.IsAttacking(memberId)))
            if (id != memberId && c.NationById(id) is { } nation && nation.OverlordId == memberId && FollowsOverlord(war, nation) &&
                !(nation.IsHuman && !c.NobodyPlays))
                followers.Add(id);
        followers.Sort();
        bloc.AddRange(followers);
        return bloc;
    }

    /// <summary>
    /// Who leads the side once this country has left: its leader still, when the leader is not leaving;
    /// otherwise the strongest country left on it - by divisions, then people, then the lower id - or -1
    /// when nobody would be left to carry the war on.
    /// </summary>
    public static int Successor(Campaign c, StrategicWar war, int memberId)
    {
        if (c is null || war is null || !war.Involves(memberId)) return -1;
        var attacking = war.IsAttacking(memberId);
        var bloc = Bloc(c, war, memberId);
        var leader = attacking ? war.AttackerId : war.DefenderId;
        if (!bloc.Contains(leader)) return leader;
        var divisions = new Dictionary<int, float>();
        foreach (var army in c.Armies)
            if (army.Divisions > 0) divisions[army.NationId] = divisions.GetValueOrDefault(army.NationId) + army.Divisions;
        var best = -1;
        var bestDivisions = -1f;
        var bestPeople = -1L;
        foreach (var id in war.Side(attacking))
        {
            if (bloc.Contains(id) || c.NationById(id) is not { Population: > 0 } nation) continue;
            // Its own dependencies, a player's among them, are not left holding its war.
            if (nation.OverlordId == memberId && FollowsOverlord(war, nation)) continue;
            var strength = divisions.GetValueOrDefault(id);
            var better = strength > bestDivisions ||
                         (strength == bestDivisions && (nation.Population > bestPeople ||
                                                        (nation.Population == bestPeople && (best < 0 || id < best))));
            if (!better) continue;
            best = id;
            bestDivisions = strength;
            bestPeople = nation.Population;
        }
        return best;
    }

    /// <summary>
    /// Whether this country's leaving takes a side's leader out of the war: it leads, or a dependency that
    /// leaves with it does (Bloc). Priced, asked and refused as a leader's exit.
    /// </summary>
    public static bool TakesLeaderOut(Campaign c, StrategicWar war, int memberId) =>
        war is not null && (IsLeader(war, memberId) || Bloc(c, war, memberId).Any(id => IsLeader(war, id)));

    /// <summary>A country a person plays, in a campaign somebody plays.</summary>
    internal static bool Played(Campaign c, Nation nation) => nation is { IsHuman: true } && !c.NobodyPlays;

    /// <summary>
    /// A dependency a person plays that came into this war on this country's orders, and so stays in it
    /// when the country leaves (Bloc), or null.
    /// </summary>
    public static Nation LeavesPlayedDependency(Campaign c, StrategicWar war, int memberId)
    {
        if (c is null || war is null || !war.Involves(memberId)) return null;
        foreach (var id in war.Side(war.IsAttacking(memberId)).OrderBy(id => id))
            if (id != memberId && c.NationById(id) is { } nation && nation.OverlordId == memberId &&
                FollowsOverlord(war, nation) && Played(c, nation))
                return nation;
        return null;
    }

    /// <summary>Whether the country leaving wrote this treaty itself.</summary>
    public static bool MemberProposes(PeaceDemand demand) => demand is { IsSeparate: true } && demand.ProposerId == demand.SeparateMemberId;

    /// <summary>
    /// Who has to say yes: the leader of the side being left, when the country leaving wrote the treaty;
    /// the country leaving, when the other side wrote it.
    /// </summary>
    public static Nation Counterparty(Campaign c, StrategicWar war, PeaceDemand demand)
    {
        if (c is null || war is null || demand is not { IsSeparate: true }) return null;
        return MemberProposes(demand)
            ? c.NationById(war.EnemyLeaderOf(demand.SeparateMemberId))
            : c.NationById(demand.SeparateMemberId);
    }

    /// <summary>The countries whose ground this treaty may take: the bloc, or everybody the bloc is fighting.</summary>
    public static List<int> Givers(Campaign c, StrategicWar war, PeaceDemand demand) =>
        MemberProposes(demand) ? war.EnemiesOf(demand.SeparateMemberId).ToList() : Bloc(c, war, demand.SeparateMemberId);

    /// <summary>Every province the proposer may write into the treaty, for the table to paint over.</summary>
    public static List<int> Claimable(Campaign c, StrategicWar war, PeaceDemand demand)
    {
        var result = new List<int>();
        var map = c?.ProvinceMap;
        if (map is null || war is null || demand is not { IsSeparate: true }) return result;
        var owners = MapIndices(c, Givers(c, war, demand));
        for (var province = 1; province <= map.ProvinceCount; province++)
            if (owners.Contains(map.ProvinceToNation[province]) && !PeaceOccupation.HeldElsewhere(c, war, province))
                result.Add(province);
        return result;
    }

    private static HashSet<ushort> MapIndices(Campaign c, IEnumerable<int> nationIds)
    {
        var set = new HashSet<ushort>();
        foreach (var id in nationIds)
            if (c.NationById(id) is { MapIndex: > 0 } nation) set.Add((ushort)nation.MapIndex);
        return set;
    }

    // ------------------------------------------------------------------ price

    /// <summary>
    /// How much fight the bloc still has against the side it is leaving, 0 (broken) to 1: its armies
    /// against the share of the other side's that a country of its weight draws, its own land still its
    /// own, and its people behind the war. Prices ground nobody has taken from it (PeaceLedger).
    /// </summary>
    public static float MemberResistance(Campaign c, StrategicWar war, int memberId)
    {
        var member = c?.NationById(memberId);
        if (member is null || war is null || !war.Involves(memberId)) return 0f;
        var bloc = new HashSet<int>(Bloc(c, war, memberId));
        var enemies = new HashSet<int>(war.EnemiesOf(memberId));
        float own = 0f, theirs = 0f;
        foreach (var army in c.Armies)
        {
            var power = army.Divisions * army.Strength * army.Organisation;
            if (!float.IsFinite(power) || power <= 0f) continue;
            if (bloc.Contains(army.NationId)) own += power;
            else if (enemies.Contains(army.NationId)) theirs += power;
        }
        var facing = theirs * M.Max(.15f, Weight(c, war, memberId));
        var field = own <= 0f ? 0f : M.Clamp01(own / M.Max(.01f, facing));
        var occupied = OccupiedShare(c, war, member);
        var resistance = field * (.6f * (1f - M.Clamp01(occupied * 2f)) + .4f * M.Clamp01(member.WarSupport));
        if (!war.Stalled) resistance *= .8f;
        return M.Clamp01(resistance);
    }

    /// <summary>
    /// The conference's ledger for this treaty, from the proposer's chair: the givers are the other half
    /// of the pair, ground stood on by anybody on the proposer's side is "held", and the resistance is
    /// that of whoever is giving ground.
    /// </summary>
    internal static PeaceLedger Ledger(Campaign c, StrategicWar war, PeaceDemand demand)
    {
        var memberId = demand.SeparateMemberId;
        var memberProposes = MemberProposes(demand);
        var bloc = Bloc(c, war, memberId);
        var enemies = war.EnemiesOf(memberId).ToList();
        // Resistance only prices ground nobody stands on, and most drafts have none: worked out when asked.
        return new PeaceLedger(c, war, demand.ProposerId,
            beneficiaryId: memberProposes ? memberId : demand.BeneficiaryId,
            loserId: memberProposes ? war.EnemyLeaderOf(memberId) : memberId,
            givers: memberProposes ? enemies : bloc,
            heldBy: memberProposes ? bloc : enemies,
            resistance: memberProposes ? () => PeaceConference.Resistance(c, war, memberId) : () => MemberResistance(c, war, memberId))
            { PricesDepartingBloc = !memberProposes };
    }

    /// <summary>
    /// What each half of the pair hands the other under these terms, priced as the conference prices, and
    /// how much of what the country leaving gives is ground the other side already stands on.
    /// </summary>
    public readonly record struct Exchange(float ToOtherSide, float ToMember, float HeldOfToOtherSide);

    public static Exchange Exchanged(Campaign c, StrategicWar war, PeaceDemand rounded, PeaceLedger ledger = null) =>
        PricedExchange(c, war, rounded, ledger).Trade;

    private static (Exchange Trade, float Land) PricedExchange(Campaign c, StrategicWar war, PeaceDemand rounded, PeaceLedger ledger)
    {
        if (c is null || war is null || rounded is not { IsSeparate: true }) return default;
        ledger ??= Ledger(c, war, rounded);
        var (land, taken, given) = ledger.SeparatePrice(rounded);
        var memberProposes = MemberProposes(rounded);
        // The country's own ground the other side stands on, in what it gives up.
        var held = 0f;
        var controls = c.ProvinceController;
        if (controls is not null)
        {
            var enemies = MapIndices(c, war.EnemiesOf(rounded.SeparateMemberId));
            if (ledger.OverrunMember && rounded.Provinces.All(p => p > 0 && p < controls.Length && enemies.Contains(controls[p])))
                held = land;
            else if (memberProposes)
            {
                foreach (var province in rounded.OfferProvinces)
                    if (province > 0 && province < controls.Length && enemies.Contains(controls[province]))
                        held += ledger.OfferProvinceCredit(province);
            }
            else
            {
                foreach (var province in rounded.Provinces)
                    if (province > 0 && province < controls.Length && enemies.Contains(controls[province]))
                        held += ledger.Price(province).Cost;
                held = M.Min(held, taken);
            }
        }
        var trade = memberProposes ? new Exchange(given, taken, held) : new Exchange(taken, given, held);
        return (trade, land);
    }

    /// <summary>Whether the other side gives the country leaving anything: ground, money, trade.</summary>
    private static bool OtherSideGives(PeaceDemand rounded) => MemberProposes(rounded)
        ? rounded.Provinces.Count > 0 || rounded.Reparations || rounded.TradeConcessions
        : rounded.OfferProvinces.Count > 0 || rounded.OfferReparations || rounded.OfferTradeConcessions ||
          rounded.OfferDemilitarise || rounded.OfferLongTruce;

    private static ScenarioState GoalRegion(Campaign c, StrategicWar war, Nation member) =>
        war.ClaimedStateMapIndex >= 0 && c.States.Find(s => s.MapIndex == war.ClaimedStateMapIndex) is { } goal &&
        goal.NationMapIndex == member.MapIndex ? goal : null;

    /// <summary>Whether the treaty hands any province of the region the war was declared over to the other side.</summary>
    private static bool CedesGoal(Campaign c, StrategicWar war, PeaceDemand rounded, ScenarioState goal)
    {
        var map = c.ProvinceMap;
        if (map is null || goal is null) return false;
        var ceded = MemberProposes(rounded) ? rounded.OfferProvinces : rounded.Provinces;
        foreach (var province in ceded)
            if (province > 0 && province <= map.ProvinceCount && map.ProvinceToState[province] == goal.MapIndex) return true;
        return false;
    }

    /// <summary>
    /// How willing the side being left is to let the country go before the terms are counted: splitting
    /// a coalition is worth something, the more the stronger the country; an enemy that holds nothing of
    /// ours and asks nothing of us is waved out; what we stand on of its land we expect to keep by
    /// fighting on; and a war declared over its own ground is not given up for nothing. A country that
    /// changes sides as it goes is worth its strength twice.
    /// </summary>
    public static float OtherSideAllowance(Campaign c, StrategicWar war, PeaceDemand rounded)
    {
        var memberId = rounded?.SeparateMemberId ?? -1;
        var member = c?.NationById(memberId);
        var enemyLeader = c?.NationById(war?.EnemyLeaderOf(memberId) ?? -1);
        if (member is null || enemyLeader is null) return -100f;
        var weight = Weight(c, war, memberId);
        float value;
        var leaderExit = TakesLeaderOut(c, war, memberId);
        if (leaderExit)
        {
            // A leader walking out takes most of its side's war with it: the other side prices that the
            // way the whole war's peace is priced, by the score. Ahead, it wants what the war is worth to
            // it; behind, it is glad to see the strongest enemy go.
            var otherScore = war.IsAttacking(memberId) ? -war.WarScore : war.WarScore;
            value = -10f - M.Max(0f, otherScore) + M.Max(0f, -otherScore) * .5f;
        }
        else
        {
            value = weight * 60f - 10f;
            if (!OtherSideGives(rounded) && !HoldsEnemyGround(c, war, member)) value += 15f;
        }
        var relation = CampaignDiplomacy.Peek(c, memberId, enemyLeader.Id);
        value += M.Clamp((relation?.Opinion ?? 0f) / 5f, -10f, 10f);
        value -= OccupiedShare(c, war, member) * M.Max(0f, c.Defines.SeparatePeaceHoldExpectation);
        var goal = GoalRegion(c, war, member);
        if (goal is not null && !CedesGoal(c, war, rounded, goal)) value -= 30f;
        if (rounded.SwitchSides) value += weight * 60f + 10f;
        return value;
    }

    /// <summary>
    /// How willing the country leaving is before the terms are counted: how badly it wants out (Wish)
    /// past the line where a government nobody plays starts asking. Turning on its allies costs it.
    /// Full occupation can set a high starting figure. The terms and all signing restrictions still apply.
    /// </summary>
    public static float MemberAllowance(Campaign c, StrategicWar war, PeaceDemand rounded) =>
        MemberAllowance(c, war, rounded, out _);

    private static float MemberAllowance(Campaign c, StrategicWar war, PeaceDemand rounded, out bool totalOccupationRule)
    {
        totalOccupationRule = false;
        var member = c?.NationById(rounded?.SeparateMemberId ?? -1);
        if (member is null || war is null) return -100f;
        totalOccupationRule = c.Defines.ForcePeaceOnTotalOccupationOrFullScore && PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member);
        if (totalOccupationRule) return 1000f;
        var value = Wish(c, war, member) - (c.Defines.SeparatePeaceAiThreshold - 5f);
        if (rounded.SwitchSides) value -= 20f;
        return value;
    }

    public const int OccupiedPriceDivisor = 4;
    public const float OccupiedShareOfPrice = 1f / OccupiedPriceDivisor;
    public const float OccupiedPriceCap = 20f;

    /// <summary>Prices from the proposer's chair. Agreement is still decided by BlockReason.</summary>
    public readonly record struct SettlementQuote
    {
        public bool MemberProposes { get; }
        public bool TotalOccupationRule { get; }
        public float Allowance { get; }
        public float Demand { get; }
        public float DemandLand { get; }
        public float DiplomaticTerms => Demand - DemandLand;
        public float Offer { get; }
        public float Occupied { get; }
        // Before full occupation, this remainder can include resistance surcharges.
        public float OtherLand => DemandLand - Occupied;
        public float CountedOccupied { get; }
        public float EffectiveDemand { get; }
        public float Balance => Allowance + Offer - EffectiveDemand;

        internal SeparateLandExchange Land { get; init; }
        private SeparateLandSize Territory => Land.Shown;
        public bool ShowingLandOffer => Land.ShowOffer;
        public int LandPoints => Territory.Points;
        public int LandLimit => SeparateLandSize.Limit;
        public bool OverLandLimit => Territory.Over;
        public long LandPeople => Territory.People;
        public double LandKm2 => Territory.Km2;

        internal SettlementQuote((Exchange Trade, float Land) terms, bool memberProposes, float allowance, bool totalOccupationRule = false)
        {
            MemberProposes = memberProposes;
            TotalOccupationRule = totalOccupationRule;
            Allowance = allowance;
            DemandLand = terms.Land;
            Demand = memberProposes ? terms.Trade.ToMember : terms.Trade.ToOtherSide;
            Offer = memberProposes ? terms.Trade.ToOtherSide : terms.Trade.ToMember;
            // Only a departing recipient weighs occupied demands at a quarter of their price.
            Occupied = memberProposes ? 0f : terms.Trade.HeldOfToOtherSide;
            CountedOccupied = M.Min(Occupied * OccupiedShareOfPrice, OccupiedPriceCap);
            EffectiveDemand = memberProposes ? Demand : Demand - Occupied + CountedOccupied;
        }
    }

    private static SettlementQuote OtherSideQuote(Campaign c, StrategicWar war, PeaceDemand rounded, PeaceLedger ledger) =>
        new(PricedExchange(c, war, rounded, ledger), true, OtherSideAllowance(c, war, rounded));

    private static SettlementQuote MemberQuote(Campaign c, StrategicWar war, PeaceDemand rounded, PeaceLedger ledger)
    {
        var terms = PricedExchange(c, war, rounded, ledger);
        var allowance = MemberAllowance(c, war, rounded, out var totalOccupationRule);
        return new(terms, false, allowance, totalOccupationRule);
    }

    public static float OtherSideBalance(Campaign c, StrategicWar war, PeaceDemand rounded, PeaceLedger ledger = null) =>
        OtherSideQuote(c, war, rounded, ledger).Balance;

    public static float MemberBalance(Campaign c, StrategicWar war, PeaceDemand rounded, PeaceLedger ledger = null) =>
        MemberQuote(c, war, rounded, ledger).Balance;

    private static SettlementQuote TermsQuote(Campaign c, StrategicWar war, PeaceDemand rounded, PeaceLedger ledger) =>
        MemberProposes(rounded) ? OtherSideQuote(c, war, rounded, ledger) : MemberQuote(c, war, rounded, ledger);

    public static SettlementQuote Quote(Campaign c, StrategicWar war, PeaceDemand rounded, PeaceLedger ledger = null) =>
        TermsQuote(c, war, rounded, ledger) with { Land = SeparateLandBudget.Read(c, rounded) };

    /// <summary>The answer of whoever has to say yes to this treaty (Counterparty).</summary>
    public static float Balance(Campaign c, StrategicWar war, PeaceDemand rounded, PeaceLedger ledger = null) =>
        TermsQuote(c, war, rounded, ledger).Balance;

    /// <summary>The counterparty's willingness before the terms, for the table's leverage figure.</summary>
    public static float Allowance(Campaign c, StrategicWar war, PeaceDemand rounded) =>
        MemberProposes(rounded) ? OtherSideAllowance(c, war, rounded) : MemberAllowance(c, war, rounded);

    /// <summary>Whether a government nobody plays signs at this balance, moved by the agreeableness dial.</summary>
    public static bool Willing(Campaign c, float balance) => AiTemper.Accepting(c, M.Clamp(50f + balance, 0f, 100f)) >= 50f;

    // ------------------------------------------------------------------ shape

    /// <summary>
    /// The treaty as it would be signed. The ground taken is rounded to whole regions, as every peace's
    /// is (PeaceConference.Tidy), and never beyond the givers' own ground; a government nobody plays
    /// shapes each receiver's share the way the old standing term did (PeaceShape.SettleProvinces).
    /// What the proposer offers of its own is signed as drawn. Returns a copy.
    /// </summary>
    public static PeaceDemand Round(Campaign c, StrategicWar war, PeaceDemand demand) =>
        Round(c, war, demand, out _);

    internal static PeaceDemand Round(Campaign c, StrategicWar war, PeaceDemand demand, out bool protectedLastRegion)
    {
        protectedLastRegion = false;
        if (demand is null) return null;
        var rounded = PeaceConference.CopyTerms(demand);
        foreach (var province in demand.OfferProvinces)
            if (!PeaceOccupation.HeldElsewhere(c, war, province)) rounded.OfferProvinces.Add(province);
        var map = c?.ProvinceMap;
        if (map is null || war is null || demand.Provinces.Count == 0 || !war.Involves(demand.SeparateMemberId))
        {
            foreach (var province in demand.Provinces) rounded.Provinces.Add(province);
            return rounded;
        }
        var givers = MapIndices(c, Givers(c, war, demand));
        var beneficiary = MemberProposes(demand) ? c.NationById(demand.SeparateMemberId) : PeaceConference.Beneficiary(c, demand);
        var proposer = c.NationById(demand.ProposerId);
        var claims = PeaceConference.ProvincesForRounding(c, proposer, demand);
        var territory = PeaceConference.Tidy(c, war, claims, beneficiary?.MapIndex ?? 0)
            .Where(province => province > 0 && province <= map.ProvinceCount && givers.Contains(map.ProvinceToNation[province]))
            .OrderBy(province => province)
            .ToList();
        if (ShapeForGovernment(c, war, demand, territory))
        {
            var shaped = new List<int>();
            var probe = PeaceConference.CopyTerms(demand);
            foreach (var province in territory) probe.Provinces.Add(province);
            foreach (var group in Receivers(c, war, probe).Where(pair => probe.Provinces.Contains(pair.Key))
                         .GroupBy(pair => pair.Value).OrderBy(group => group.Key))
            {
                var receiver = c.NationById(group.Key);
                var share = group.Select(pair => pair.Key).OrderBy(province => province).ToList();
                shaped.AddRange(receiver is null ? share : PeaceShape.SettleProvinces(c, war, share, receiver));
            }
            territory = shaped.Where(province => givers.Contains(map.ProvinceToNation[province])).Distinct().OrderBy(p => p).ToList();
        }
        foreach (var province in territory)
            if (!PeaceOccupation.HeldElsewhere(c, war, province)) rounded.Provinces.Add(province);
        // An empty separate settlement is a valid withdrawal on the old frontier.
        protectedLastRegion = PeaceAnnexation.KeepLastRegion(c, war, rounded.Provinces);
        return rounded;
    }

    /// <summary>
    /// Who receives each province the treaty moves. What the country leaving takes, and what it is
    /// offered, goes to it. What it gives up goes, region by region, to the country on the other side
    /// that stands on most of it (each keeps what it holds), and otherwise to the beneficiary - or to
    /// the leader of the other side, when the country leaving offered it. A campaign without allied
    /// benefits gives everything to that one country. Released regions are nobody's and are not here.
    /// </summary>
    public static Dictionary<int, int> Receivers(Campaign c, StrategicWar war, PeaceDemand rounded)
    {
        var result = new Dictionary<int, int>();
        var map = c?.ProvinceMap;
        if (map is null || war is null || rounded is not { IsSeparate: true }) return result;
        var memberId = rounded.SeparateMemberId;
        var counterpartyId = Counterparty(c, war, rounded)?.Id ?? -1;
        if (MemberProposes(rounded))
        {
            foreach (var province in rounded.Provinces) result[province] = memberId;
            ToHolders(c, war, rounded.OfferProvinces, war.EnemyLeaderOf(memberId), memberId, result, rounded.ProposerId, counterpartyId);
        }
        else
        {
            if (!rounded.ReleaseRegions)
                ToHolders(c, war, rounded.Provinces, PeaceConference.Beneficiary(c, rounded)?.Id ?? rounded.ProposerId, memberId, result,
                    rounded.ProposerId, counterpartyId);
            foreach (var province in rounded.OfferProvinces) result[province] = memberId;
        }
        return result;
    }

    private static void ToHolders(Campaign c, StrategicWar war, IEnumerable<int> provinces, int fallbackId, int memberId,
        Dictionary<int, int> result, int proposerId = -1, int counterpartyId = -1)
    {
        var map = c.ProvinceMap;
        var controls = c.ProvinceController;
        var byMap = c.NationsByMapIndex();
        foreach (var region in provinces.Where(p => p > 0 && p <= map.ProvinceCount)
                     .GroupBy(p => (int)map.ProvinceToState[p]).OrderBy(group => group.Key))
        {
            var counts = new Dictionary<int, int>();
            if (controls is not null && c.Defines.PeaceAlliedBenefits)
                foreach (var province in region)
                    // Every holder keeps what it stands on, a player too: it is that country's gain, and the share
                    // of debt that comes with the ground is its price (PeaceTransfers).
                    if (province < controls.Length && byMap.TryGetValue(controls[province], out var holder) &&
                        war.Opposes(memberId, holder.Id) && PeaceConference.EligibleBeneficiary(c, holder))
                        counts[holder.Id] = counts.GetValueOrDefault(holder.Id) + 1;
            var receiver = counts.Count == 0 ? fallbackId
                : counts.OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key).First().Key;
            foreach (var province in region) result[province] = receiver;
        }
    }

    // ------------------------------------------------------------------ validity

    /// <summary>
    /// Why this separate peace cannot be signed as written, in words a player can act on, or an empty
    /// string when it can. With <paramref name="checkWillingness"/> a counterparty nobody plays also has
    /// to want it (Balance); a person answers for themselves.
    /// </summary>
    public static string BlockReason(Campaign c, StrategicWar war, PeaceDemand demand, bool checkWillingness = true) =>
        BlockReason(c, war, demand, out _, checkWillingness);

    internal static string BlockReason(Campaign c, StrategicWar war, PeaceDemand demand, out PeaceDemand rounded,
        bool checkWillingness = true) => BlockReason(c, war, demand, out rounded, out _, checkWillingness);

    internal static string BlockReason(Campaign c, StrategicWar war, PeaceDemand demand, out PeaceDemand rounded,
        out bool protectedLastRegion, bool checkWillingness = true)
    {
        protectedLastRegion = false;
        rounded = null;
        if (c?.Defines is not { SeparatePeaceEnabled: true }) return Loc.Get("Separate peace is switched off.");
        if (war is null || war.Ended) return Loc.Get("That war is over.");
        if (demand is not { IsSeparate: true } || demand.WarId != war.Id) return Loc.Get("Not in that war.");
        var memberId = demand.SeparateMemberId;
        var refusal = Refusal(c, war, memberId);
        if (refusal.Length > 0) return refusal;
        var member = c.NationById(memberId);
        var proposer = c.NationById(demand.ProposerId);
        if (member is null || proposer is null || !war.Involves(proposer.Id)) return Loc.Get("You are not a belligerent in this war");
        var memberProposes = proposer.Id == memberId;
        // The side being left speaks through its leader, for players and governments nobody plays alike.
        if (!memberProposes && proposer.Id != war.EnemyLeaderOf(memberId))
            return war.Opposes(proposer.Id, memberId)
                ? Loc.Get("The leader of your side speaks for it in a separate peace.")
                : Loc.Get("A separate peace is made with the other side of the war.");
        var map = c.ProvinceMap;
        if (map is null) return Loc.Get("The map is not ready");

        if (memberProposes)
        {
            if (demand.BeneficiaryId != -1 && demand.BeneficiaryId != memberId)
                return Loc.Get("What the country leaving takes, it takes for itself.");
            if (demand.ReleaseRegions || demand.Subjugate.Length > 0 || demand.Demilitarise || demand.Humiliate)
                return Loc.Get("A country leaving the war cannot dictate terms to the side that fights on.");
        }
        else
        {
            var beneficiaryBlock = PeaceConference.BeneficiaryBlock(c, war, demand);
            if (beneficiaryBlock.Length > 0) return beneficiaryBlock;
        }
        if (demand.OfferDropClaims) return Loc.Get("A separate peace leaves the war's claims to those who fight on.");
        if (demand.SwitchSides && (war.CivilConflict || war.Limited))
            return Loc.Get("Nobody changes sides in this war.");
        if (demand.SwitchSides && TakesLeaderOut(c, war, memberId))
            return Loc.Get("A war's leader does not change sides in its own war.");
        if (demand.SwitchSides && LeavesPlayedDependency(c, war, memberId) is { } dependency)
            return Loc.Format("{0} answers to it and stays in this war: it would be fighting its own dependency.", dependency.DisplayName);
        if ((demand.Reparations && demand.OfferReparations) || (demand.TradeConcessions && demand.OfferTradeConcessions) ||
            (demand.Demilitarise && demand.OfferDemilitarise) || (demand.LongTruce && demand.OfferLongTruce))
            return Loc.Get("peace.bilateral.err.contradictory_terms");

        var givers = MapIndices(c, Givers(c, war, demand));
        foreach (var province in demand.Provinces)
            if (province <= 0 || province > map.ProvinceCount || !givers.Contains(map.ProvinceToNation[province]))
                return Loc.Get("The demand includes ground that is not theirs to give");

        rounded = Round(c, war, demand, out protectedLastRegion);
        if (PeaceOccupation.MissingTerms(c, war, demand, rounded)) return Loc.Get("peace.err.other_front");

        // Price transfers once per side, across all recipients. Consent,
        // bilateral offers and the force-peace override cannot waive the territorial limit.
        var land = SeparateLandBudget.Measure(c, rounded);
        if (land.Over) return Loc.Format("peace.separate.land_limit", land.Points, SeparateLandSize.Limit);

        // Nobody signs away the ground of a person who is not at this table, as no whole-war peace may be
        // settled over a player's head (PeaceOffers.CanAddress).
        var tableCounterpartyId = Counterparty(c, war, demand)?.Id ?? -1;
        var byMap = c.NationsByMapIndex();
        foreach (var owner in demand.Provinces.Concat(rounded.Provinces).Select(province => map.ProvinceToNation[province]).Distinct())
            if (byMap.TryGetValue(owner, out var giver) && Played(c, giver) && giver.Id != proposer.Id && giver.Id != tableCounterpartyId)
                return Loc.Format("{0} is played by a person who is not at this table: its ground is theirs to give.", giver.DisplayName);
        // The country leaving does not take the whole of a country that fights on.
        if (memberProposes)
            foreach (var owner in rounded.Provinces.Select(province => map.ProvinceToNation[province]).Distinct())
            {
                var keeps = false;
                for (var province = 1; province <= map.ProvinceCount && !keeps; province++)
                    keeps = map.ProvinceToNation[province] == owner && !rounded.Provinces.Contains(province);
                if (!keeps && byMap.TryGetValue(owner, out var whole))
                    return Loc.Format("A separate peace does not take the whole of {0}, which fights on.", whole.DisplayName);
            }

        if (demand.ReleaseRegions)
        {
            if (demand.Subjugate.Length > 0) return Loc.Get("Independence and subjugation cannot be combined in one settlement.");
            if (rounded.Provinces.Count == 0) return Loc.Get("Select whole regions for an independent settlement.");
            if (rounded.Provinces.Any(province => map.ProvinceToNation[province] != member.MapIndex))
                return Loc.Get("Only populated regions of that country can be released.");
            var regions = rounded.Provinces.Select(province => (int)map.ProvinceToState[province]).Distinct().OrderBy(id => id).ToArray();
            var releaseBlock = Dismantlement.Refusal(c, member, regions, peace: true);
            if (releaseBlock.Length > 0) return releaseBlock;
            var released = rounded.Provinces;
            if (regions.SelectMany(id => PeaceConference.ProvincesOfState(map, id)).Any(province => !released.Contains(province)))
                return Loc.Get("Release requires entire regions, not occupied fragments.");
        }

        if (demand.Subjugate.Length > 0)
        {
            var overlord = PeaceConference.Beneficiary(c, demand);
            if (!SubjectCatalog.Knows(demand.Subjugate)) return Loc.Format("There is no such arrangement as '{0}'", demand.Subjugate);
            if (overlord is null) return Loc.Get("Choose an existing country to receive the peace terms.");
            if (member.IsSubject) return Loc.Format("{0} answers to somebody else; that has to end first", member.DisplayName);
            if (overlord.AnswersTo(member.Id)) return Loc.Format("{0} already answers to {1}", overlord.DisplayName, member.DisplayName);
            var keeps = false;
            for (var province = 1; province <= map.ProvinceCount && !keeps; province++)
                keeps = map.ProvinceToNation[province] == member.MapIndex && !rounded.Provinces.Contains(province);
            if (!keeps) return Loc.Get("A country you are annexing whole cannot also answer to you");
        }

        if (demand.HasOffers)
        {
            if (demand.OfferReparations && proposer.Treasury < 0.05f) return Loc.Get("peace.bilateral.err.low_treasury");
            if (demand.OfferProvinces.Count > 0)
            {
                foreach (var province in demand.OfferProvinces)
                {
                    if (province <= 0 || province > map.ProvinceCount || map.ProvinceToNation[province] != (ushort)proposer.MapIndex)
                        return Loc.Get("peace.bilateral.err.not_own_province");
                    if (map.ProvinceToState[province] == (ushort)proposer.CapitalStateMapIndex)
                        return Loc.Get("peace.bilateral.err.cannot_offer_capital");
                }
                var keepsOwnLand = false;
                for (var province = 1; province <= map.ProvinceCount && !keepsOwnLand; province++)
                    keepsOwnLand = map.ProvinceToNation[province] == (ushort)proposer.MapIndex && !demand.OfferProvinces.Contains(province);
                if (!keepsOwnLand) return Loc.Get("peace.bilateral.err.must_keep_land");
            }
        }

        // A computer's country with an army in the field does not sign away the last of its ground,
        // whatever it is asked (PeaceAnnexation.LastGroundFieldBlock) - unless it has been overrun.
        var overrun = c.Defines.ForcePeaceOnTotalOccupationOrFullScore && PeaceNegotiation.IsTotallyOccupiedInWar(c, war, member);
        if (!memberProposes)
        {
            var fieldBlock = PeaceAnnexation.LastGroundFieldBlock(c, war, rounded, overrun, proposer);
            if (fieldBlock.Length > 0) return fieldBlock;
        }

        if (checkWillingness)
        {
            var counterparty = Counterparty(c, war, rounded);
            if (counterparty is null) return Loc.Get("There is nobody to sign it.");
            if (!counterparty.IsHuman || c.NobodyPlays)
            {
                var balance = Balance(c, war, rounded);
                if (!Willing(c, balance))
                    return Loc.Format("{0} will not sign: these terms fall {1:0} short of what they would take.",
                        counterparty.DisplayName, MathF.Max(1f, -balance));
            }
        }
        return "";
    }

    // ------------------------------------------------------------------ drafts

    /// <summary>
    /// One of the standing terms written out as a treaty. Leaving on the old lines and paying are the
    /// country's own asks; giving up the ground the other side stands on is the other side keeping it,
    /// and being paid to go is the other side's offer. <paramref name="proposerId"/> overrides who writes
    /// it (the other side letting a country go on the old lines, say); -1 keeps the term's own author.
    /// </summary>
    public static PeaceDemand Draft(Campaign c, StrategicWar war, int memberId, SeparatePeaceTerms terms,
        bool switchSides = false, int proposerId = -1)
    {
        var enemyLeaderId = war?.EnemyLeaderOf(memberId) ?? -1;
        var author = proposerId >= 0 ? proposerId
            : terms is SeparatePeaceTerms.Concede or SeparatePeaceTerms.Bought ? enemyLeaderId : memberId;
        var draft = new PeaceDemand { WarId = war?.Id ?? -1, ProposerId = author, SeparateMemberId = memberId, SwitchSides = switchSides };
        var memberWrites = author == memberId;
        switch (terms)
        {
            case SeparatePeaceTerms.Indemnity:
                if (memberWrites) draft.OfferReparations = true; else draft.Reparations = true;
                break;
            case SeparatePeaceTerms.Bought:
                if (memberWrites) draft.Reparations = true; else draft.OfferReparations = true;
                break;
            case SeparatePeaceTerms.Concede:
                draft.ProposerId = enemyLeaderId;
                foreach (var province in HeldGround(c, war, memberId)) draft.Provinces.Add(province);
                break;
        }
        return draft;
    }

    /// <summary>The bloc's provinces that somebody on the other side stands on.</summary>
    public static List<int> HeldGround(Campaign c, StrategicWar war, int memberId)
    {
        var result = new List<int>();
        var map = c?.ProvinceMap;
        var controls = c?.ProvinceController;
        if (map is null || controls is null || war is null) return result;
        var bloc = MapIndices(c, Bloc(c, war, memberId));
        var enemies = MapIndices(c, war.EnemiesOf(memberId));
        for (var province = 1; province <= map.ProvinceCount && province < controls.Length; province++)
            if (bloc.Contains(map.ProvinceToNation[province]) && enemies.Contains(controls[province])) result.Add(province);
        return result;
    }

    /// <summary>
    /// The other side's own terms for a country losing badly, strongest first: the ground its side stands
    /// on; money once the country is desperate; and, near the end, the whole region the war was declared
    /// over. A government nobody plays puts the strongest one the country will sign.
    /// </summary>
    public static IEnumerable<PeaceDemand> Demands(Campaign c, StrategicWar war, int memberId, int proposerId)
    {
        var member = c?.NationById(memberId);
        if (member is null || war is null) yield break;
        var wish = Wish(c, war, member);
        var held = HeldGround(c, war, memberId);
        var goal = GoalRegion(c, war, member);
        var goalGround = goal is null || c.ProvinceMap is null ? new List<int>()
            : PeaceConference.ProvincesOfState(c.ProvinceMap, goal.MapIndex).Where(p => c.ProvinceMap.ProvinceToNation[p] == member.MapIndex).ToList();
        PeaceDemand Make(bool withGoal, bool withMoney)
        {
            var demand = new PeaceDemand { WarId = war.Id, ProposerId = proposerId, SeparateMemberId = memberId, Reparations = withMoney };
            foreach (var province in held) demand.Provinces.Add(province);
            if (withGoal) foreach (var province in goalGround) demand.Provinces.Add(province);
            return demand;
        }
        // Money only from a country that has it: a broke one pays nothing (SignWritten) and must not be priced as if it did.
        var canPay = member.Treasury > member.Gdp * c.Defines.SeparatePeaceIndemnityShare;
        if (wish >= 90f && goalGround.Count > 0) yield return Make(true, canPay);
        if (wish >= 80f && canPay) yield return Make(false, true);
        if (held.Count > 0) yield return Make(false, false);
    }

    /// <summary>A government nobody plays writes its terms for a beaten country nobody plays, and both sign if both want it.</summary>
    private static bool DemandAndSign(Campaign c, StrategicWar war, Nation member, Nation enemyLeader)
    {
        // The ground alone is the standing "Concede", already asked this week once the country is that desperate.
        var concedeTried = Wish(c, war, member) >= 75f && OccupiedShare(c, war, member) > .05f;
        foreach (var demand in Demands(c, war, member.Id, enemyLeader.Id))
        {
            if (concedeTried && !demand.Reparations && demand.Provinces.Count > 0 &&
                demand.Provinces.SetEquals(HeldGround(c, war, member.Id))) continue;
            var rounded = Round(c, war, demand);
            if (rounded.Provinces.Count == 0 && !rounded.Reparations) continue;
            if (OtherSideBalance(c, war, rounded) < 0f) continue;
            if (BlockReason(c, war, demand).Length > 0) continue;
            if (SignWritten(c, war, demand)) return true;
        }
        return false;
    }

    /// <summary>The same terms put to a player as a written offer, which they accept or refuse (PeaceOffers).</summary>
    private static bool PutDemand(Campaign c, StrategicWar war, Nation member, Nation enemyLeader)
    {
        foreach (var demand in Demands(c, war, member.Id, enemyLeader.Id))
        {
            var rounded = Round(c, war, demand);
            if (rounded.Provinces.Count == 0 && !rounded.Reparations) continue;
            if (OtherSideBalance(c, war, rounded) < 0f) continue;
            if (BlockReason(c, war, demand, checkWillingness: false).Length > 0) continue;
            if (PeaceOffers.Put(c, war, enemyLeader, member, demand)) return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ signing

    /// <summary>
    /// Sign a written separate peace. The bloc leaves the war; the ground the treaty moves changes owner
    /// through the ordinary annexation path, each province to its receiver (Receivers); every other
    /// occupation between the bloc and the other side goes back; money, trade, disarmament and the public
    /// humbling are paid; then the allies left behind remember it, the lead passes on if the leader left,
    /// a subject arrangement is put in place, and with <see cref="PeaceDemand.SwitchSides"/> the bloc joins
    /// the other side. With <paramref name="checkWillingness"/> false the answer has already been given.
    /// </summary>
    public static bool SignWritten(Campaign c, StrategicWar war, PeaceDemand demand, bool checkWillingness = true)
    {
        var block = BlockReason(c, war, demand, out var rounded, checkWillingness);
        if (war is null || c is null) return false;
        if (block.Length > 0)
        {
            war.LastNegotiation = block;
            return false;
        }
        var d = c.Defines;
        var memberId = rounded.SeparateMemberId;
        var member = c.NationById(memberId);
        var attacking = war.IsAttacking(memberId);
        var enemyLeader = c.NationById(war.EnemyLeaderOf(memberId));
        var formerLeaderId = attacking ? war.AttackerId : war.DefenderId;
        if (member is null || enemyLeader is null) return false;
        var memberProposes = MemberProposes(rounded);
        var proposer = c.NationById(rounded.ProposerId);
        var beneficiary = memberProposes ? member : PeaceConference.Beneficiary(c, rounded) ?? proposer;
        var bloc = Bloc(c, war, memberId);
        var blocSet = new HashSet<int>(bloc);
        var successor = Successor(c, war, memberId);
        if (successor < 0) return false;
        var leaderLeaves = blocSet.Contains(formerLeaderId);
        var enemies = war.EnemiesOf(memberId).ToArray();
        var allies = war.Side(attacking).Where(id => !blocSet.Contains(id)).ToArray();
        var weight = bloc.Sum(id => Weight(c, war, id));
        var receivers = Receivers(c, war, rounded);
        var record = new SeparatePeaceRecord
        {
            NationId = memberId, WithId = enemyLeader.Id, Day = c.ElapsedDays, SwitchedSides = rounded.SwitchSides,
            Terms = LegacyTerms(rounded)
        };
        var parts = new List<string>();

        // ---- the ground between the bloc and the other side.
        var map = c.ProvinceMap;
        var controls = c.ProvinceController;
        HashSet<ushort> cededOwners = null;
        var groundMoved = false;
        if (map is not null && controls is not null)
        {
            var moving = new HashSet<int>(receivers.Keys);
            if (rounded.ReleaseRegions) moving.UnionWith(rounded.Provinces);
            RestoreOccupations(c, war, moving, (MapIndices(c, bloc), MapIndices(c, enemies)));

            cededOwners = new HashSet<ushort>();
            foreach (var group in receivers.GroupBy(pair => pair.Value).OrderBy(group => group.Key))
            {
                var receiver = c.NationById(group.Key);
                if (receiver is null) continue;
                var provinces = group.Select(pair => pair.Key).OrderBy(province => province).ToList();
                foreach (var province in provinces) cededOwners.Add(map.ProvinceToNation[province]);
                TransferGround(c, war, provinces, receiver);
                foreach (var province in provinces) war.OriginalController.Remove(province);
                if (receiver.Id == memberId) record.ProvincesGained += provinces.Count; else record.ProvincesCeded += provinces.Count;
                parts.Add(PeaceProvinceText.Received(receiver.DisplayName, provinces.Count, RegionNames(c, provinces)));
                groundMoved = true;
            }
            if (rounded.ReleaseRegions && rounded.Provinces.Count > 0)
            {
                var regions = rounded.Provinces.Select(province => (int)map.ProvinceToState[province]).Distinct().OrderBy(id => id).ToArray();
                var named = RegionNames(c, rounded.Provinces);
                var born = Dismantlement.Apply(c, member, regions, voluntary: false);
                foreach (var province in rounded.Provinces) war.OriginalController.Remove(province);
                record.ProvincesCeded += rounded.Provinces.Count;
                parts.Add(born is null ? Loc.Format("An independent country was established in {0}", named)
                    : Loc.Format("{0} became independent in {1}", born.DisplayName, named));
                groundMoved = true;
            }
        }

        // ---- money.
        float Pay(Nation payer, Nation receiver, float share)
        {
            if (payer is null || receiver is null || payer.Id == receiver.Id) return 0f;
            var payment = PeaceAnnexation.Indemnity(c, war, payer, share, .05f);
            if (payment <= 0f) return 0f;
            { var before = payer.Treasury; payer.Treasury -= payment; MoneyLedger.Book(payer, MoneyFlow.Reparations, payer.Treasury - before); }
            { var before = receiver.Treasury; receiver.Treasury += payment; MoneyLedger.Book(receiver, MoneyFlow.Reparations, receiver.Treasury - before); }
            parts.Add(Loc.Format("{0} paid {1} {2}", payer.DisplayName, receiver.DisplayName, Fmt.Money(payment)));
            return payment;
        }
        var memberPays = memberProposes ? rounded.OfferReparations : rounded.Reparations;
        var otherSidePays = memberProposes ? rounded.Reparations : rounded.OfferReparations;
        if (memberPays) record.Payment += Pay(member, memberProposes ? enemyLeader : beneficiary, d.SeparatePeaceIndemnityShare);
        if (otherSidePays) record.Payment += Pay(memberProposes ? enemyLeader : proposer, member, d.SeparatePeaceBribeShare);

        // ---- trade, disarmament, the public humbling.
        void Trade(Nation favoured, Nation conceding)
        {
            if (favoured is null || conceding is null || favoured.Id == conceding.Id) return;
            AgreementSystem.Sign(c, CampaignDiplomacy.Get(c, favoured.Id, conceding.Id),
                AgreementKind.TradeAgreement, TradeTermsCatalog.Concession(c, favoured, conceding, 10));
            DealTally.Count("trade_agreement.source.separate_peace");
            parts.Add(Loc.Format("a trade agreement was imposed between {0} and {1}", favoured.DisplayName, conceding.DisplayName));
        }
        var otherSideTrades = memberProposes ? rounded.OfferTradeConcessions : rounded.TradeConcessions;
        var memberTrades = memberProposes ? rounded.TradeConcessions : rounded.OfferTradeConcessions;
        if (otherSideTrades) Trade(memberProposes ? enemyLeader : beneficiary, member);
        if (memberTrades) Trade(member, memberProposes ? enemyLeader : proposer);
        void Disarm(IEnumerable<int> nationIds, string who)
        {
            var set = new HashSet<int>(nationIds);
            foreach (var division in c.Armies)
            {
                if (!set.Contains(division.NationId)) continue;
                division.Equipment = MathF.Min(division.Equipment, 0.45f);
                division.Cohesion = MathF.Min(division.Cohesion, 0.55f);
                division.Strength = MathF.Min(division.Strength, 0.72f);
            }
            parts.Add(Loc.Format("the {0} armed forces were partially demobilised", who));
        }
        if (memberProposes ? rounded.OfferDemilitarise : rounded.Demilitarise) Disarm(bloc, member.DisplayName);
        if (!memberProposes && rounded.OfferDemilitarise) Disarm(new[] { proposer.Id }, proposer.DisplayName);
        if (!memberProposes && rounded.Humiliate)
        {
            member.WarSupport = M.Clamp01(member.WarSupport - 0.18f);
            member.Stability = M.Clamp01(member.Stability - 0.10f);
            beneficiary.WarSupport = M.Clamp01(beneficiary.WarSupport + 0.08f);
            ModifierSystem.Grant(c, member, "humiliated", 365 * 3);
            parts.Add(Loc.Format("{0} was publicly humbled", member.DisplayName));
        }

        // ---- what was put to, by or about the countries leaving is void. Who wrote a standing-term
        // request is read off the war as it stands before they leave: a request put to a member came from
        // its enemy leader, a request put to a leader came from the member it is about.
        var pendingAddressee = war.PendingOffer is { IsSeparate: true } written ? PeaceOffers.Addressee(war, written) : -1;
        var voidOffer = war.PendingOfferFromId >= 0 &&
                        (blocSet.Contains(war.PendingOfferFromId) || blocSet.Contains(pendingAddressee) ||
                         (war.PendingOffer is { IsSeparate: true } about && blocSet.Contains(about.SeparateMemberId)) ||
                         (leaderLeaves && war.PendingOffer is not { IsSeparate: true }));
        var voidRequests = c.PendingEvents.Where(item => item.Options.Any(option => option.SeparatePeaceWarId == war.Id &&
            (blocSet.Contains(item.NationId) || blocSet.Contains(option.SeparatePeaceMemberId) ||
             (item.NationId == option.SeparatePeaceMemberId && blocSet.Contains(war.EnemyLeaderOf(option.SeparatePeaceMemberId))))))
            .ToList();

        // ---- out of the war, the bloc together.
        foreach (var id in bloc)
        {
            war.AttackerAllies.Remove(id);
            war.DefenderAllies.Remove(id);
        }
        if (leaderLeaves)
        {
            if (attacking) { war.AttackerId = successor; war.AttackerAllies.Remove(successor); }
            else { war.DefenderId = successor; war.DefenderAllies.Remove(successor); }
            // The war goal was the old leader's, or its ground's: neither is the new leader's business.
            war.ClaimedStateMapIndex = -1;
            war.FrontDirty = true;
            parts.Add(Loc.Format("{0} leads the war on", c.NationById(successor)?.DisplayName ?? "?"));
        }
        c.MarkWarsChanged();
        if (voidOffer)
        {
            war.PendingOffer = null;
            war.PendingOfferIsWritten = false;
            war.PendingOfferFromId = -1;
            war.PendingOfferDay = -1;
            war.PendingOfferExpiresDay = -1;
        }
        // A request withdrawn unanswered gives its asker the right to ask again at once.
        foreach (var item in voidRequests)
        {
            c.PendingEvents.Remove(item);
            foreach (var option in item.Options)
                if (option.SeparatePeaceWarId == war.Id && c.NationById(option.SeparatePeaceMemberId) is { } asker)
                    asker.DecisionAvailableDay.Remove("separate_peace/" + war.Id);
        }
        if (rounded.SwitchSides)
            parts.Add(Loc.Format("{0} changed sides and joined the war against its old allies", member.DisplayName));
        record.Summary = Sentence(Loc.Format("{0} made a separate peace with {1}", member.DisplayName, enemyLeader.DisplayName), parts);
        record.SummaryLanguage = Loc.Language;
        war.SeparatePeaces.Add(record);

        var truceDays = rounded.LongTruce || rounded.OfferLongTruce ? PeaceConference.LongTruceDays : Math.Max(30, d.SeparatePeaceTruceDays);
        var truceUntil = c.ElapsedDays + truceDays;
        foreach (var leaverId in bloc)
            foreach (var enemyId in enemies)
            {
                if (enemyId == leaverId) continue;
                var relation = CampaignDiplomacy.Get(c, leaverId, enemyId);
                if (relation.Stance == DiplomaticStance.Allied) c.NoteAllianceChange();
                relation.Stance = DiplomaticStance.Truce;
                relation.TruceUntil = truceUntil;
                relation.LastActionDay = c.ElapsedDays;
                relation.Opinion = Math.Min(relation.Opinion, -10f);
                OpinionSystem.Remember(c, relation, "left_the_war_against_us");
            }

        // ---- the allies it left.
        foreach (var allyId in allies)
        {
            var bond = CampaignDiplomacy.Get(c, memberId, allyId);
            OpinionSystem.Remember(c, bond, rounded.SwitchSides ? "switched_sides_against_us" : "separate_peace_betrayal");
            if (bond.Stance == DiplomaticStance.Allied)
            {
                bond.Stance = DiplomaticStance.Neutral;
                c.NoteAllianceChange();
                OpinionSystem.Forget(c, bond, "alliance");
            }
            if (bond.GuaranteedBy(memberId))
            {
                if (memberId == bond.A) bond.GuaranteeByA = false; else bond.GuaranteeByB = false;
                c.NoteAllianceChange();
                OpinionSystem.Forget(c, bond, "guaranteed_us");
            }
            bond.LastActionDay = c.ElapsedDays;
        }
        foreach (var org in InternationalOrganizations.Memberships(c, memberId))
            if (InternationalOrganizations.Charter(org.CharterId)?.Defence == true && allies.Any(org.Members.Contains))
                org.Cohesion = Math.Max(0f, org.Cohesion - .06f);
        if (attacking) war.AttackerWarSupport = Math.Clamp(war.AttackerWarSupport - weight * d.SeparatePeaceCoalitionMorale, 0f, 1f);
        else war.DefenderWarSupport = Math.Clamp(war.DefenderWarSupport - weight * d.SeparatePeaceCoalitionMorale, 0f, 1f);
        // A home front that wanted out is glad of it; one that still believed resents it.
        member.Stability = Math.Clamp(member.Stability + (member.WarSupport < .5f ? d.SeparatePeaceStabilityShift : -d.SeparatePeaceStabilityShift * .5f), 0f, 1f);

        // ---- the bloc's armies leave the war; those standing on ground they may no longer be on go home (MilitaryAccess.Tick).
        var released = new List<Army>();
        var leavingArmies = new HashSet<int>();
        foreach (var army in c.Armies)
        {
            if (!blocSet.Contains(army.NationId)) continue;
            leavingArmies.Add(army.Id);
            if (army.AssignedWarId != war.Id) continue;
            PostwarArmyOrders.Release(army);
            released.Add(army);
        }
        foreach (var battle in c.Battles.Where(b => b.WarId == war.Id && !b.Ended).ToArray())
        {
            battle.Attackers.RemoveAll(leavingArmies.Contains);
            battle.Defenders.RemoveAll(leavingArmies.Contains);
            foreach (var army in c.Armies)
                if (leavingArmies.Contains(army.Id) && army.BattleId == battle.Id) army.BattleId = -1;
            if (battle.Attackers.Count == 0 || battle.Defenders.Count == 0)
                Warfare.EndBattleWithoutVictory(c, battle, "Separate peace");
        }
        Warfare.RebuildFronts(c);
        FrontPlanner.ReassignAi(c, war);
        BorderFronts.ReturnToWholeFronts(c, released);

        // ---- last, because it needs the country out of this war: a subject arrangement ends every war
        // between the two (SubjectSystem.Subjugate), and this one is not over.
        if (!memberProposes && rounded.Subjugate.Length > 0 &&
            SubjectSystem.Subjugate(c, beneficiary, member, rounded.Subjugate, out _))
        {
            parts.Add(Loc.Format("{0} became a {1} of {2}", member.DisplayName,
                Loc.Get(SubjectCatalog.Of(rounded.Subjugate)?.Name ?? rounded.Subjugate), beneficiary.DisplayName));
            record.Summary = Sentence(Loc.Format("{0} made a separate peace with {1}", member.DisplayName, enemyLeader.DisplayName), parts);
        }

        c.Chronicle.Record(c, rounded.SwitchSides ? "switched_sides" : "separate_peace", memberId, enemyLeader.Id,
            subject: c.NationById(leaderLeaves ? successor : formerLeaderId)?.DisplayName ?? "");
        if (rounded.SwitchSides)
            foreach (var id in bloc)
                CampaignDiplomacy.JoinWar(c, war, id, defending: attacking, "switched_sides_against_us");
        if (groundMoved)
        {
            CapitalCore.Tick(c);
            PeaceAnnexation.DisbandFullyAnnexedForces(c, rounded, cededOwners);
        }
        PostwarArmyOrders.AfterPeace(c, bloc.Concat(war.Side(true)).Concat(war.Side(false)));
        war.LastNegotiation = record.Summary;
        c.MarkWarsChanged();
        c.MarkStrategicChange();
        c.MarkMapChanged();
        return true;
    }

    /// <summary>
    /// Move this ground to one receiver through the ordinary annexation path, with its share of the former
    /// owners' debt (PeaceTransfers) and the memory of the loss the main peace leaves too.
    /// </summary>
    private static void TransferGround(Campaign c, StrategicWar war, List<int> provinces, Nation receiver)
    {
        var map = c.ProvinceMap;
        var owners = new SortedSet<ushort>();
        foreach (var province in provinces) owners.Add(map.ProvinceToNation[province]);
        var byMap = c.NationsByMapIndex();
        // A people united, or a civil war's own land, is not a foreign conquest (PeaceConference.Resolve).
        var peaceful = owners.All(index => byMap.TryGetValue(index, out var former) &&
            (AnnexationAmbition.IsReunification(c, receiver, former) || AnnexationAmbition.IsCivilWarBetween(receiver, former) ||
             Reintegration.IsBreakawayOf(former, receiver)));
        var people = PeaceTransfers.Before(c, provinces);
        StatePartition.Annex(c, provinces, receiver, asConquest: !peaceful);
        PeaceTransfers.After(c, people, receiver);
        foreach (var index in owners)
        {
            if (!byMap.TryGetValue(index, out var former) || former.Id == receiver.Id) continue;
            ModifierSystem.Grant(c, former, "ceded_territory", 0);
            if (war.CivilConflict) continue;
            NationalCourses.Shock(c, former, 0.55f, "course.shock.territorial_loss");
            foreach (var state in c.StatesOf(former))
                state.Radicalism = M.Clamp01(state.Radicalism + 0.06f);
        }
    }

    /// <summary>The standing term nearest to this treaty, for older readers of the record.</summary>
    private static SeparatePeaceTerms LegacyTerms(PeaceDemand rounded)
    {
        var memberProposes = MemberProposes(rounded);
        var cedes = memberProposes ? rounded.OfferProvinces.Count > 0 : rounded.Provinces.Count > 0;
        if (cedes) return SeparatePeaceTerms.Concede;
        if (memberProposes ? rounded.OfferReparations : rounded.Reparations) return SeparatePeaceTerms.Indemnity;
        if (memberProposes ? rounded.Reparations : rounded.OfferReparations) return SeparatePeaceTerms.Bought;
        return SeparatePeaceTerms.WhiteExit;
    }

    private static string RegionNames(Campaign c, IEnumerable<int> provinces)
    {
        var map = c.ProvinceMap;
        var names = provinces.Where(p => p > 0 && p <= map.ProvinceCount)
            .GroupBy(p => (int)map.ProvinceToState[p])
            .OrderByDescending(group => group.Count()).ThenBy(group => group.Key)
            .Select(group => c.States.Find(state => state.MapIndex == group.Key)?.DisplayName)
            .Where(name => !string.IsNullOrEmpty(name))
            .ToList();
        if (names.Count == 0) return Loc.Get("territory");
        return names.Count <= 4 ? string.Join(", ", names)
            : string.Join(", ", names.Take(4)) + " " + Loc.Format("and {0} more", names.Count - 4);
    }

    private static string Sentence(string head, List<string> parts) =>
        parts.Count == 0 ? Loc.Format("{0} on the old lines.", head) : head + DealOrForce.Simulation.Loc.Colon + string.Join("; ", parts) + ".";

    // ------------------------------------------------------------------ words

    /// <summary>
    /// What a separate peace put to a player says, in the words a foreign minister would use: who leaves,
    /// who takes which regions, who pays whom, and the rest.
    /// </summary>
    public static string Describe(Campaign c, StrategicWar war, PeaceDemand demand)
    {
        if (c is null || war is null || demand is not { IsSeparate: true }) return "";
        var member = c.NationById(demand.SeparateMemberId);
        var proposer = c.NationById(demand.ProposerId);
        var enemyLeader = c.NationById(war.EnemyLeaderOf(demand.SeparateMemberId));
        if (member is null || proposer is null || enemyLeader is null) return "";
        var rounded = Round(c, war, demand);
        var memberProposes = MemberProposes(rounded);
        var lines = new List<string>
        {
            memberProposes
                ? Loc.Format("{0} asks for a separate peace: it leaves the war against {1} while its allies fight on.", member.DisplayName, enemyLeader.DisplayName)
                : Loc.Format("{0} offers {1} a separate peace: {1} leaves the war while its allies fight on.", proposer.DisplayName, member.DisplayName)
        };
        if (c.ProvinceMap is not null)
        {
            foreach (var group in Receivers(c, war, rounded).GroupBy(pair => pair.Value).OrderBy(group => group.Key))
                lines.Add(PeaceProvinceText.Takes(c.NationById(group.Key)?.DisplayName ?? "?",
                    group.Count(), RegionNames(c, group.Select(pair => pair.Key))));
            if (rounded.ReleaseRegions && rounded.Provinces.Count > 0)
                lines.Add(Loc.Format("They require an independent country in {0}.", RegionNames(c, rounded.Provinces)));
        }
        var memberPays = memberProposes ? rounded.OfferReparations : rounded.Reparations;
        var otherSidePays = memberProposes ? rounded.Reparations : rounded.OfferReparations;
        if (memberPays) lines.Add(Loc.Format("{0} pays an indemnity.", member.DisplayName));
        if (otherSidePays) lines.Add(Loc.Format("{0} is paid to leave.", member.DisplayName));
        if (memberProposes ? rounded.OfferTradeConcessions : rounded.TradeConcessions)
            lines.Add(Loc.Format("{0} signs a trade agreement it did not want.", member.DisplayName));
        if (memberProposes ? rounded.TradeConcessions : rounded.OfferTradeConcessions)
            lines.Add(Loc.Format("{0} is given a trade agreement on its own terms.", member.DisplayName));
        if (memberProposes ? rounded.OfferDemilitarise : rounded.Demilitarise)
            lines.Add(Loc.Format("{0}'s armed forces give up their equipment.", member.DisplayName));
        if (!memberProposes && rounded.OfferDemilitarise)
            lines.Add(Loc.Format("{0}'s armed forces give up their equipment.", proposer.DisplayName));
        if (!memberProposes && rounded.Humiliate) lines.Add(Loc.Format("The terms are read out in public in {0}.", member.DisplayName));
        if (!memberProposes && rounded.Subjugate.Length > 0)
            lines.Add(Loc.Format("{0} is to answer to {1} as a {2}.", member.DisplayName,
                PeaceConference.Beneficiary(c, rounded)?.DisplayName ?? "?",
                Loc.Get(SubjectCatalog.Of(rounded.Subjugate)?.Name ?? rounded.Subjugate)));
        if (rounded.SwitchSides) lines.Add(Loc.Format("{0} changes sides and joins the war against its old allies.", member.DisplayName));
        if (Successor(c, war, member.Id) is var next && next >= 0 && IsLeader(war, member.Id))
            lines.Add(Loc.Format("{0} leads the war on.", c.NationById(next)?.DisplayName ?? "?"));
        lines.Add(rounded.LongTruce || rounded.OfferLongTruce
            ? Loc.Get("This settlement keeps a ten-year truce.")
            : Loc.Get("This settlement keeps a four-year truce."));
        return string.Join("\n", lines);
    }
}
