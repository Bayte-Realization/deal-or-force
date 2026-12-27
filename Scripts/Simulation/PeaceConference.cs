using System;
using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>A written peace may award its package to a surviving belligerent on the proposer's side.</summary>
    public bool PeaceAlliedBenefits { get; set; } = true;
}

/// <summary>
/// A peace a player writes, rather than one they pick off a menu.
///
/// The fixed terms in <see cref="PeaceTerms"/> are still there and still useful - a white
/// peace is a white peace. But every war they cannot express ends badly: a war fought for
/// two provinces has no button, and a war that took half a country has no way to keep the
/// half that matters and hand back the half that does not.
///
/// So a demand is a set of provinces the winner names, plus whatever else they want out of
/// it, and every part of it costs. War score is the budget. Taking ground you never
/// occupied costs several times what taking ground you hold does; taking the capital
/// costs more than taking a marsh; taking what you actually declared war over is cheaper
/// than taking what you did not. When the bill exceeds what the war was worth, the other
/// side says no - and says why, and by how much, so the answer is a negotiation rather
/// than a refusal.
///
/// This is the Paradox shape: a budget, priced demands, and a counterparty with a number.
/// </summary>
public sealed class PeaceDemand
{
    public int WarId = -1;
    public int ProposerId = -1;
    /// <summary>One recipient for the whole package; -1 preserves legacy awards to the proposer.</summary>
    public int BeneficiaryId = -1;

    /// <summary>Provinces the proposer wants the beneficiary to keep, permanently.</summary>
    public readonly HashSet<int> Provinces = new();
    /// <summary>Establish one independent country in these complete, connected regions instead of annexing them.</summary>
    public bool ReleaseRegions;

    /// <summary>An indemnity scaled to the loser's economy.</summary>
    public bool Reparations;

    /// <summary>A compelled bilateral trade agreement.</summary>
    public bool TradeConcessions;

    /// <summary>The defeated armed forces give up equipment and cohesion.</summary>
    public bool Demilitarise;

    /// <summary>A public humbling: lasting war support and stability damage.</summary>
    public bool Humiliate;

    /// <summary>A long truce instead of the ordinary one.</summary>
    public bool LongTruce;

    /// <summary>
    /// The arrangement the loser is to answer under, by its id in `common/subjects`, or
    /// empty for none.
    ///
    /// A string and not a flag, because the kinds are data: the conference can demand
    /// whatever `common/subjects` declares, including a kind that did not exist when this
    /// was written.
    /// </summary>
    public string Subjugate = "";

    /// <summary>
    /// A settlement after a decisive victory, not a bargain: the winner has broken the
    /// loser's army and holds enough of the country that the remaining ground capitulates
    /// with it. Such a demand still has to name real enemy provinces, but it is not priced
    /// against a war score the loser no longer has any say in.
    /// </summary>
    public bool Unconditional;

    // ---- Wave 6J Bilateral Give-and-Take Offers / Concessions from the proposer to offset demands
    /// <summary>Proposer's own non-capital provinces offered to the enemy leader in exchange for peace or demands.</summary>
    public readonly HashSet<int> OfferProvinces = new();
    /// <summary>Proposer pays war reparations to the enemy leader.</summary>
    public bool OfferReparations;
    /// <summary>Proposer grants a favorable trade pact to the enemy leader.</summary>
    public bool OfferTradeConcessions;
    /// <summary>Proposer accepts partial demilitarisation to sweeten the treaty.</summary>
    public bool OfferDemilitarise;
    /// <summary>Proposer formally renounces war claims / reduces post-war resentment.</summary>
    public bool OfferDropClaims;
    /// <summary>Proposer offers a ten-year protected truce.</summary>
    public bool OfferLongTruce;

    /// <summary>
    /// The country this treaty takes out of the war while everybody else fights on, or -1 for a
    /// peace that ends the whole war. A separate peace is written with the same terms as any other
    /// (SeparatePeace.SignWritten): what the other side takes from the country leaving, what the
    /// country leaving takes or gives, and who receives each province.
    /// </summary>
    public int SeparateMemberId = -1;

    /// <summary>In a separate peace: the country leaving joins the other side of the same war at once.</summary>
    public bool SwitchSides;

    public bool IsSeparate => SeparateMemberId >= 0;

    internal bool ImposesTerms => Reparations || TradeConcessions || Demilitarise || Humiliate;
    private bool Takes => Provinces.Count > 0 || ImposesTerms || Subjugate.Length > 0;
    private bool Gives => OfferProvinces.Count > 0 || OfferReparations || OfferTradeConcessions ||
                          OfferDemilitarise || OfferDropClaims;

    public bool HasDemands => Takes || LongTruce;
    public bool HasOffers => Gives || OfferLongTruce;
    internal bool MutualTruceOnly => (LongTruce || OfferLongTruce) && !Takes && !Gives;

    public bool IsEmpty => !HasDemands && !HasOffers;
}

/// <summary>Pricing, acceptance and resolution for a written peace.</summary>
public static class PeaceConference
{
    /// <summary>What one province costs to keep, and why it costs that.</summary>
    public readonly record struct ProvinceCost(int Province, float Cost, string Reason);

    /// <summary>The named recipient, or the proposer for a legacy demand. Does not change campaign state.</summary>
    public static Nation Beneficiary(Campaign campaign, PeaceDemand demand) => demand is null ? null :
        campaign?.NationById(demand.BeneficiaryId == -1 ? demand.ProposerId : demand.BeneficiaryId);

    /// <summary>Eligible recipients on this side, in stable nation-id order. Does not change the demand.</summary>
    public static IReadOnlyList<Nation> Beneficiaries(Campaign campaign, StrategicWar war, int proposerId)
    {
        if (campaign is null || war is null || war.Ended || !war.Involves(proposerId))
            return Array.Empty<Nation>();
        return Array.AsReadOnly(war.Side(war.IsAttacking(proposerId)).Distinct().Select(campaign.NationById)
            .Where(nation => EligibleBeneficiary(campaign, nation) && !war.Opposes(proposerId, nation.Id) &&
                (campaign.Defines.PeaceAlliedBenefits || nation.Id == proposerId))
            .OrderBy(nation => nation.Id).ToArray());
    }

    internal static bool EligibleBeneficiary(Campaign campaign, Nation nation) =>
        campaign.ProvinceMap is not null && nation is { Population: > 0, MapIndex: > 0 } &&
        !nation.Landless && nation.Movement is not { Dissolved: true } &&
        !campaign.Fallen.Contains(nation.Id) && campaign.HasOwnedLand(nation);

    internal static string BeneficiaryBlock(Campaign campaign, StrategicWar war, PeaceDemand demand)
    {
        // Missing recipient fields on old saves and old callers keep the original self-award semantics.
        if (demand is null || demand.BeneficiaryId == -1) return "";
        var beneficiary = Beneficiary(campaign, demand);
        if (campaign is null || war is null || demand.BeneficiaryId < -1 || beneficiary is null)
            return Loc.Get("Choose an existing country to receive the peace terms.");
        if (!war.Involves(demand.ProposerId) || !war.Involves(beneficiary.Id) ||
            war.Opposes(demand.ProposerId, beneficiary.Id))
            return Loc.Get("The beneficiary must be a belligerent on your side of this war.");
        if (!EligibleBeneficiary(campaign, beneficiary))
            return Loc.Get("The beneficiary must be a surviving country with territory of its own.");
        if (beneficiary.Id != demand.ProposerId && !campaign.Defines.PeaceAlliedBenefits)
            return Loc.Get("Awarding peace terms to an ally is disabled in this campaign.");
        if (demand.ReleaseRegions && beneficiary.Id != demand.ProposerId)
            return Loc.Get("An independent country cannot be awarded to a peace beneficiary.");
        return "";
    }

    /// <summary>
    /// The war score a side may actually spend. A war nobody is winning buys nothing;
    /// exhaustion on the other side and the sheer length of the war both buy a little
    /// more, because a country that has been bleeding for three years signs things it
    /// would not have signed in the first month.
    /// </summary>
    public static float Budget(Campaign campaign, StrategicWar war, int proposerId)
    {
        if (war is null || war.Ended || !war.Involves(proposerId)) return 0f;
        var score = war.IsAttacking(proposerId) ? war.WarScore : -war.WarScore;
        var opponentSupport = war.IsAttacking(proposerId) ? war.DefenderWarSupport : war.AttackerWarSupport;
        var exhaustion = (1f - M.Clamp01(opponentSupport)) * 30f;
        var duration = M.Clamp((campaign.ElapsedDays - war.StartedDay) / 30f, 0f, 20f);
        return M.Max(0f, score + exhaustion + duration);
    }

    /// <summary>
    /// How much fight the other side still has, from 0 (broken) to 1 (holding its own).
    ///
    /// War score says who is ahead; it does not say whether the side behind could go on.
    /// A country whose front has stopped moving, whose army is still about the size of the
    /// enemy's, most of whose land nobody has taken and whose people still back the war gives
    /// up the line it lost and not much more - it does not sign away its provinces because a
    /// score says it is behind. A country whose army is gone signs what it is handed.
    /// The same reading prices a player's demand and a computer's.
    /// </summary>
    [ThreadStatic] private static HashSet<int> _resistanceTheirsScratch;
    [ThreadStatic] private static HashSet<int> _resistanceOursScratch;
    [ThreadStatic] private static HashSet<int> _blockEnemyOwnersScratch;

    public static float Resistance(Campaign campaign, StrategicWar war, int proposerId)
    {
        if (campaign is null || war is null || war.Ended || !war.Involves(proposerId)) return 0f;
        var attacking = war.IsAttacking(proposerId);
        var theirs = _resistanceTheirsScratch ??= new HashSet<int>();
        theirs.Clear();
        foreach (var id in war.Side(!attacking)) theirs.Add(id);
        var ours = _resistanceOursScratch ??= new HashSet<int>();
        ours.Clear();
        foreach (var id in war.Side(attacking)) ours.Add(id);
        float their = 0f, our = 0f;
        var armies = campaign.Armies;
        for (var i = 0; i < armies.Count; i++)
        {
            var army = armies[i];
            var power = army.Divisions * army.Strength * army.Organisation;
            if (!float.IsFinite(power) || power <= 0f) continue;
            if (theirs.Contains(army.NationId)) their += power;
            else if (ours.Contains(army.NationId)) our += power;
        }
        theirs.Clear();
        ours.Clear();
        var field = their <= 0f ? 0f : M.Clamp01(their / M.Max(0.01f, our));
        var occupied = attacking ? war.DefenderOccupiedValue : war.AttackerOccupiedValue;
        var support = attacking ? war.DefenderWarSupport : war.AttackerWarSupport;
        // Without an army in the field there is nothing to resist with, whatever the map and the
        // mood say; with one, the land still its own and a people behind it decide how much.
        var resistance = field * (0.6f * (1f - M.Clamp01(occupied * 2f)) + 0.4f * M.Clamp01(support));
        // A front that has stopped moving is a front the other side is holding.
        if (!war.Stalled) resistance *= 0.8f;
        return M.Clamp01(resistance);
    }

    /// <summary>
    /// What making them answer to you is worth, in war score.
    ///
    /// The kind sets the base and their size against yours moves it, because the thing
    /// being bought is not an arrangement in the abstract - it is THIS country's obedience,
    /// and a country your own size does not hand that over for what a minnow charges.
    /// </summary>
    public static float SubjugationCost(Campaign campaign, Nation winner, Nation loser, string kindId)
    {
        var kind = SubjectCatalog.Of(kindId);
        if (kind is null || winner is null || loser is null) return 0f;
        var size = M.Clamp(Math.Max(1L, loser.Population) / (float)Math.Max(1L, winner.Population), 0f, 1.5f);
        return kind.DemandCost * (0.6f + 0.6f * size);
    }

    // The preview and the signed terms share the caps. An empty or already
    // demobilised army cannot finance a claim by offering to disarm again.
    internal static bool Demobilise(Campaign campaign, Nation country, bool apply)
    {
        if (country is null) return false;
        const float equipment = .45f, cohesion = .55f, strength = .72f;
        var changed = false;
        foreach (var division in campaign.Armies)
        {
            if (division.NationId != country.Id ||
                (division.Equipment <= equipment && division.Cohesion <= cohesion && division.Strength <= strength))
                continue;
            if (!apply) return true;
            division.Equipment = MathF.Min(division.Equipment, equipment);
            division.Cohesion = MathF.Min(division.Cohesion, cohesion);
            division.Strength = MathF.Min(division.Strength, strength);
            changed = true;
        }
        return changed;
    }

    /// <summary>What one province costs. Builds a ledger; prefer a ledger for many.</summary>
    public static ProvinceCost Price(Campaign campaign, StrategicWar war, int proposerId, int province,
        int beneficiaryId = -1) => new PeaceLedger(campaign, war, proposerId, beneficiaryId).Price(province);

    /// <summary>The net bill (demands minus bilateral offers). Builds a ledger; prefer a ledger for repeated costing.</summary>
    public static float Cost(Campaign campaign, StrategicWar war, PeaceDemand demand) =>
        demand is null || war is null ? 0f : new PeaceLedger(campaign, war, demand.ProposerId, demand.BeneficiaryId).Cost(demand);

    /// <summary>Gross demand cost before bilateral offer credits.</summary>
    public static float DemandCost(Campaign campaign, StrategicWar war, PeaceDemand demand) =>
        demand is null || war is null ? 0f : new PeaceLedger(campaign, war, demand.ProposerId, demand.BeneficiaryId).DemandCost(demand);

    /// <summary>Warscore credit gained from the proposer's bilateral offers/concessions.</summary>
    public static float OfferCredit(Campaign campaign, StrategicWar war, PeaceDemand demand) =>
        demand is null || war is null ? 0f : new PeaceLedger(campaign, war, demand.ProposerId, demand.BeneficiaryId).OfferCredit(demand);

    /// <summary>Net peace balance (&gt;= 0 means the enemy will accept the give-and-take treaty).</summary>
    public static float NetBalance(Campaign campaign, StrategicWar war, PeaceDemand demand)
    {
        if (campaign is null || war is null || demand is null) return -1f;
        var ledger = new PeaceLedger(campaign, war, demand.ProposerId, demand.BeneficiaryId);
        var rounded = Round(campaign, war, demand);
        return ledger.NetBalance(rounded);
    }

    /// <summary>Non-capital states owned by the proposer that may be offered as bilateral concessions.</summary>
    public static List<ScenarioState> OfferableStates(Campaign campaign, StrategicWar war, int proposerId)
    {
        var result = new List<ScenarioState>();
        if (campaign?.ProvinceMap is null || war is null || war.Ended || !war.Involves(proposerId)) return result;
        var proposer = campaign.NationById(proposerId);
        if (proposer is null) return result;
        var ownStates = campaign.StatesOf(proposer).Where(s => s.Population > 0 && !s.Unclaimed).ToList();
        if (ownStates.Count <= 1) return result;
        for (var i = 0; i < ownStates.Count; i++)
        {
            var st = ownStates[i];
            if (st.MapIndex == proposer.CapitalStateMapIndex) continue;
            result.Add(st);
        }
        result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.Ordinal));
        return result;
    }

    /// <summary>
    /// Why the other side will not sign this, in words a player can act on. An empty
    /// string means they will.
    ///
    /// In the player's language: the conference prints this as it comes, and it used to come
    /// in English whatever the table was set to - the one line on the screen that says what to
    /// do next.
    /// </summary>
    public static string BlockReason(Campaign campaign, StrategicWar war, PeaceDemand demand) =>
        BlockReason(campaign, war, demand, out _);

    internal static string BlockReason(Campaign campaign, StrategicWar war, PeaceDemand demand,
        out PeaceDemand approved)
    {
        approved = null;
        // A separate peace has rules of its own: one country leaves, the war goes on, and an empty
        // treaty is the plainest one there is (leaving on the old lines).
        if (demand is { IsSeparate: true }) return SeparatePeace.BlockReason(campaign, war, demand, out approved);
        if (war is null || war.Ended) return Loc.Get("There is no war to end");
        if (demand is null || demand.IsEmpty) return Loc.Get("The demand is empty; offer a white peace instead");
        if (!war.Involves(demand.ProposerId)) return Loc.Get("You are not a belligerent in this war");
        var beneficiaryBlock = BeneficiaryBlock(campaign, war, demand);
        if (beneficiaryBlock.Length > 0) return beneficiaryBlock;
        var beneficiary = Beneficiary(campaign, demand);

        var topology = campaign.ProvinceMap;
        if (topology is null) return Loc.Get("The map is not ready");

        var proposer = campaign.NationById(demand.ProposerId);
        var enemyOwners = _blockEnemyOwnersScratch ??= new HashSet<int>();
        enemyOwners.Clear();
        foreach (var enemyId in war.EnemiesOf(demand.ProposerId))
            if (campaign.NationById(enemyId) is { } en) enemyOwners.Add(en.MapIndex);
        if (!RestorationOnly(campaign, war, proposer, demand))
            foreach (var province in demand.Provinces)
                if (province <= 0 || province > topology.ProvinceCount ||
                    !enemyOwners.Contains(topology.ProvinceToNation[province]))
                    return Loc.Get("The demand includes ground that is not theirs to give");

        var rounded = Round(campaign, war, demand);
        if (PeaceOccupation.MissingTerms(campaign, war, demand, rounded)) return Loc.Get("peace.err.other_front");
        if (rounded.IsEmpty) return Loc.Get("The demand is empty; offer a white peace instead");
        // A mod or a changed map may contain a region with more than one owner.
        // Rounding must not silently add a neutral or friendly country's ground.
        foreach (var province in rounded.Provinces)
            if (!enemyOwners.Contains(topology.ProvinceToNation[province]))
                return Loc.Get("The demand includes ground that is not theirs to give");
        enemyOwners.Clear();

        var loser = campaign.NationById(war.EnemyLeaderOf(demand.ProposerId));
        if (demand.ReleaseRegions)
        {
            if (demand.Subjugate.Length > 0) return Loc.Get("Independence and subjugation cannot be combined in one settlement.");
            var regions = rounded.Provinces.Select(p => (int)topology.ProvinceToState[p]).Distinct().OrderBy(id => id).ToArray();
            var releaseBlock = Dismantlement.Refusal(campaign, loser, regions, peace: true);
            if (releaseBlock.Length > 0) return releaseBlock;
            if (regions.SelectMany(id => ProvincesOfState(topology, id)).Any(p => !rounded.Provinces.Contains(p)))
                return Loc.Get("Release requires entire regions, not occupied fragments.");
        }

        if (demand.Subjugate.Length > 0)
        {
            if (!SubjectCatalog.Knows(demand.Subjugate))
                return Loc.Format("There is no such arrangement as '{0}'", demand.Subjugate);
            if (loser is null) return Loc.Get("There is nobody left to answer to you");
            if (loser.AnswersTo(beneficiary?.Id ?? demand.ProposerId))
                return beneficiary is not null && beneficiary.Id != demand.ProposerId
                    ? Loc.Format("{0} already answers to {1}", loser.DisplayName, beneficiary.DisplayName)
                    : Loc.Format("{0} already answers to you", loser.DisplayName);
            if (loser.IsSubject)
                return Loc.Format("{0} answers to somebody else; that has to end first", loser.DisplayName);
            if (beneficiary is not null && beneficiary.AnswersTo(loser.Id))
                return Loc.Format("{0} already answers to {1}", beneficiary.DisplayName, loser.DisplayName);
            // A country you have taken entirely is not a country that can answer to you.
            // The demand has to leave something standing for the arrangement to be about.
            if (!Enumerable.Range(1, topology.ProvinceCount).Any(province =>
                    topology.ProvinceToNation[province] == loser.MapIndex && !rounded.Provinces.Contains(province)))
                return Loc.Get("A country you are annexing whole cannot also answer to you");
        }

        // A computer's side of the war of the weak that would go on fighting with no ground at all
        // does not sign away the last of what it owns, whatever the score says: that treaty is its
        // end, and the war is lost in the field, not on points (Factions.FightsOnWithoutGround).
        // Myanmar's armies, the Arakan Army and HTS signed exactly this when the lock on the 2024
        // civil wars opened on day 540 - "Myanmar took four provinces in Southern Sagaing" - and
        // their formations, still in the field, fell with their countries a week later (SimBench
        // 730 --pockets, 17 November 2026). The unconditional settlement of a decided civil war is
        // no exception: it is decided by ground held (AiPeaceOutcomes), and ground is exactly what
        // the war of the weak is not decided by. A side overrun in the field has no army and is
        // not asked this.
        // Every member of the beaten side is asked, not only its leader, which signs for them all;
        // one the treaty takes nothing from has nothing to sign away.
        var beatenId = war.EnemyLeaderOf(demand.ProposerId);
        var beaten = campaign.NationById(beatenId);
        var beatenScore = beaten is null ? 0f : (war.IsAttacking(beatenId) ? war.WarScore : -war.WarScore);
        var beatenTotallyOcc = beaten is not null && PeaceNegotiation.IsTotallyOccupiedInWar(campaign, war, beaten);

        // Total occupation of the war leader alone must NEVER hand over an undefeated ally's
        // territory (e.g. Denmark-Norway) for free. Force-peace waives the warscore bill only
        // when the whole coalition hit -100 score OR every enemy nation ceding ground in this
        // treaty is itself totally occupied.
        var allTargetedOwnersOccupied = beatenTotallyOcc;
        if (rounded.Provinces.Count > 0)
        {
            allTargetedOwnersOccupied = true;
            var checkedOwners = new HashSet<ushort>();
            foreach (var province in rounded.Provinces)
            {
                var ownerCode = topology.ProvinceToNation[province];
                if (!checkedOwners.Add(ownerCode)) continue;
                var ownerNation = campaign.NationByMapIndex(ownerCode);
                if (ownerNation is null || !PeaceNegotiation.IsTotallyOccupiedInWar(campaign, war, ownerNation))
                {
                    allTargetedOwnersOccupied = false;
                    break;
                }
            }
        }
        var forcePeace = campaign.Defines.ForcePeaceOnTotalOccupationOrFullScore &&
            (beatenScore <= -99.5f || (beatenTotallyOcc && allTargetedOwnersOccupied));

        var fieldBlock = PeaceAnnexation.LastGroundFieldBlock(campaign, war, rounded, forcePeace, proposer);
        if (fieldBlock.Length > 0) return fieldBlock;

        // Bilateral give-and-take validation (Wave 6J)
        if (demand.HasOffers)
        {
            if (proposer is null) return Loc.Get("You are not a belligerent in this war");
            if ((demand.Reparations && demand.OfferReparations) ||
                (demand.TradeConcessions && demand.OfferTradeConcessions) ||
                (demand.Demilitarise && demand.OfferDemilitarise) ||
                (demand.LongTruce && demand.OfferLongTruce))
                return Loc.Get("peace.bilateral.err.contradictory_terms");
            if (demand.OfferReparations && (PeaceAnnexation.LimitedFrontier(campaign, war)
                ? PeaceAnnexation.Indemnity(campaign, war, proposer, .03f) <= 0f : proposer.Treasury < 0.05f))
                return Loc.Get("peace.bilateral.err.low_treasury");
            if (rounded.OfferDropClaims && !PeaceLedger.CanRenounceObjective(campaign, war, rounded))
                return Loc.Get("peace.err.cannot_renounce");
            if (rounded.OfferDemilitarise && !Demobilise(campaign, proposer, apply: false))
                return Loc.Get("peace.err.cannot_disarm");
            if (demand.OfferProvinces.Count > 0)
            {
                foreach (var p in demand.OfferProvinces)
                {
                    if (p <= 0 || p > topology.ProvinceCount || topology.ProvinceToNation[p] != (ushort)proposer.MapIndex)
                        return Loc.Get("peace.bilateral.err.not_own_province");
                    if (topology.ProvinceToState[p] == (ushort)proposer.CapitalStateMapIndex)
                        return Loc.Get("peace.bilateral.err.cannot_offer_capital");
                }
                var keepsOwnLand = false;
                for (var p = 1; p <= topology.ProvinceCount; p++)
                    if (topology.ProvinceToNation[p] == (ushort)proposer.MapIndex && !demand.OfferProvinces.Contains(p))
                    { keepsOwnLand = true; break; }
                if (!keepsOwnLand)
                    return Loc.Get("peace.bilateral.err.must_keep_land");
            }
        }

        // The signed border is the priced border. An unconditional or forced peace
        // already passed the territorial checks and has no warscore bill to validate.
        if (!demand.Unconditional && !forcePeace)
        {
            var ledger = new PeaceLedger(campaign, war, demand.ProposerId, demand.BeneficiaryId);
            if (ledger.NetBalance(rounded, out var cost, out var shortfall) < 0f)
            {
                if (shortfall.Points > 0f) return shortfall.Explain(campaign.Defines);
                return beatenTotallyOcc && !allTargetedOwnersOccupied
                    ? Loc.Format("peace.err.ally_unoccupied_cost", cost, ledger.Budget)
                    : Loc.Format("They will not sign: the demand is worth {0:0} and the war is worth {1:0}", cost, ledger.Budget);
            }
        }
        approved = rounded;
        return "";
    }

    /// <summary>
    /// The demand as it would actually be signed: rounded to whole regions.
    ///
    /// Returns a copy. `BlockReason` has to be able to price this without changing the
    /// demand the caller is still editing, and the peace screen calls it on every click.
    /// </summary>
    public static PeaceDemand Round(Campaign campaign, StrategicWar war, PeaceDemand demand) =>
        Round(campaign, war, demand, out _);

    internal static bool ReturnsHome(Campaign c, StrategicWar war, Nation owner, int province) =>
        c?.ProvinceMap is { } map && c.ProvinceController is { } control &&
        province > 0 && province <= map.ProvinceCount && province < control.Length && !map.IsWater(province) &&
        map.ProvinceToNation[province] == owner.MapIndex &&
        war.OriginalController.TryGetValue(province, out var before) && before == owner.MapIndex &&
        c.NationByMapIndex(control[province]) is { } holder && war.Opposes(owner.Id, holder.Id);

    // A repelled invasion names occupied home ground as a military objective.
    // Only that exact return qualifies. A mixed, stale or third-party demand
    // must still pass every ownership check on the original and signed border.
    private static bool RestorationOnly(Campaign c, StrategicWar war, Nation proposer, PeaceDemand demand)
    {
        if (war is null || proposer is null || demand.Provinces.Count == 0 || demand.Unconditional ||
            demand.HasOffers || demand.ReleaseRegions || demand.BeneficiaryId != -1) return false;
        foreach (var p in demand.Provinces)
            if (!ReturnsHome(c, war, proposer, p)) return false;
        return true;
    }

    public static PeaceDemand Round(Campaign campaign, StrategicWar war, PeaceDemand demand, out bool protectedLastRegion)
    {
        protectedLastRegion = false;
        if (demand is null) return null;
        if (demand.IsSeparate) return SeparatePeace.Round(campaign, war, demand, out protectedLastRegion);
        var rounded = CopyTerms(demand);
        foreach (var op in demand.OfferProvinces)
            if (!PeaceOccupation.HeldElsewhere(campaign, war, op)) rounded.OfferProvinces.Add(op);
        var proposer = campaign?.NationById(demand.ProposerId);
        var beneficiary = Beneficiary(campaign, demand);
        if (demand.Provinces.Count == 0 || proposer is null || beneficiary is null)
        {
            foreach (var province in demand.Provinces) rounded.Provinces.Add(province);
            return rounded;
        }
        if (RestorationOnly(campaign, war, proposer, demand)) return rounded;
        var territory = Tidy(campaign, war, ProvincesForRounding(campaign, proposer, demand), beneficiary.MapIndex);
        // AI drafts pass through the same shape gate at signature, not only while the
        // initial demand is being written. Liberation is not annexation: an independent
        // country need not border its sponsor. A player's explicit painted border stays theirs.
        // A capitulation keeps every province it names: reshaping a broken country's last
        // islands out of the treaty is how an annexation leaves a rump nobody asked for.
        if (!proposer.IsHuman && !demand.ReleaseRegions && !demand.Unconditional && campaign.Defines.PeaceWholeRegions)
            territory = PeaceShape.SettleProvinces(campaign, war, territory, beneficiary);
        // The AI's final shape pass expands selected regions again.
        foreach (var province in territory)
            if (!PeaceOccupation.HeldElsewhere(campaign, war, province)) rounded.Provinces.Add(province);
        protectedLastRegion = PeaceAnnexation.KeepLastRegion(campaign, war, rounded.Provinces);
        // Price the fallback before signature. Do not invent a second payment, reverse a
        // bilateral concession or turn a request to release a country into a cash demand.
        if (protectedLastRegion && rounded.IsEmpty && !rounded.ReleaseRegions)
            rounded.Reparations = true;
        return rounded;
    }

    /// <summary>
    /// Both written commands transmit sorted IDs. If two small claims tie, Tidy keeps the
    /// first region it encounters. A human painting them in reverse must see the command's
    /// result. AI drafts retain their own selection order and never pay for this sort.
    /// </summary>
    internal static IEnumerable<int> ProvincesForRounding(Campaign campaign, Nation proposer, PeaceDemand demand)
    {
        if (proposer is not { IsHuman: true } || !campaign.Defines.PeaceWholeRegions) return demand.Provinces;
        var last = 0;
        foreach (var province in demand.Provinces)
        {
            if (province < last) return demand.Provinces.OrderBy(id => id);
            last = province;
        }
        return demand.Provinces;
    }

    /// <summary>Every term of a demand but its two province lists, copied.</summary>
    internal static PeaceDemand CopyTerms(PeaceDemand demand)
    {
        return new PeaceDemand
        {
            WarId = demand.WarId,
            ProposerId = demand.ProposerId,
            BeneficiaryId = demand.BeneficiaryId,
            Subjugate = demand.Subjugate,
            ReleaseRegions = demand.ReleaseRegions,
            Reparations = demand.Reparations,
            LongTruce = demand.LongTruce,
            TradeConcessions = demand.TradeConcessions,
            Demilitarise = demand.Demilitarise,
            Humiliate = demand.Humiliate,
            Unconditional = demand.Unconditional,
            OfferReparations = demand.OfferReparations,
            OfferTradeConcessions = demand.OfferTradeConcessions,
            OfferDemilitarise = demand.OfferDemilitarise,
            OfferDropClaims = demand.OfferDropClaims,
            OfferLongTruce = demand.OfferLongTruce,
            SeparateMemberId = demand.SeparateMemberId,
            SwitchSides = demand.SwitchSides
        };
    }

    /// <summary>
    /// Sign it. The provinces change owner through the ordinary annexation path, so every
    /// region the new border cuts is split exactly as it would be by any other border
    /// change - a written peace is not a special case of the map.
    ///
    /// Which is exactly why the rounding happens here as well as where the demand is
    /// written. Every treaty in the game is signed through this method - the one the AI
    /// wrote for itself, the one a player drew by hand, the one an ally's war handed over -
    /// and a rule enforced at the place each of them is written is a rule with as many holes
    /// as there are places. Enforced at the signature it has none.
    ///
    /// Before the price, not after: rounding a region up adds ground the winner was not
    /// standing on, and a demand priced before that is a demand that gets the difference
    /// free. Tidied first, then priced, then refused if the war was not worth it.
    /// </summary>
    /// <summary>What signed settlements contained, by who wrote them: the --peace bench reads it.</summary>
    public static readonly Dictionary<string, int> Tally = new();

    private static void Count(string who, PeaceDemand demand, StrategicWar war)
    {
        void Add(string key) => Tally[who + ":" + key] = Tally.TryGetValue(who + ":" + key, out var n) ? n + 1 : 1;
        Add("signed");
        if (demand.Provinces.Count > 0) Add(demand.ReleaseRegions ? "release" : "land");
        if (demand.Subjugate.Length > 0) Add("subject_" + demand.Subjugate);
        if (demand.Reparations) Add("reparations");
        if (demand.TradeConcessions) Add("trade");
        if (demand.Demilitarise) Add("demilitarise");
        if (demand.Humiliate) Add("humiliate");
        if (demand.LongTruce) Add("long_truce");
        if (demand.Unconditional) Add("unconditional");
        if (war.CivilConflict) Add("civil");
        if (demand.IsEmpty) Add("empty");
    }

    /// <summary>
    /// Years this written settlement already keeps: ten when the demand asks for the long
    /// truce, otherwise four. <see cref="Resolve"/> writes the same split onto the relation.
    /// </summary>
    public const int StandardTruceYears = 4;
    public const int StandardTruceDays = StandardTruceYears * 365;
    public const int LongTruceYears = 10;
    public const int LongTruceDays = LongTruceYears * 365;

    public static int TruceYears(PeaceDemand demand) =>
        demand is { LongTruce: true } or { OfferLongTruce: true } ? LongTruceYears : StandardTruceYears;

    /// <summary>
    /// That length, in one sentence, or empty when there is no demand. Reading it does not
    /// sign the peace and does not move a province.
    /// </summary>
    public static string TruceLine(PeaceDemand demand)
    {
        if (demand is null) return "";
        return TruceYears(demand) == LongTruceYears
            ? Loc.Get("This settlement keeps a ten-year truce.")
            : Loc.Get("This settlement keeps a four-year truce.");
    }

    public static bool Resolve(Campaign campaign, StrategicWar war, PeaceDemand demand)
    {
        // One country leaving while the war goes on: signed by its own rules (SeparatePeace).
        if (demand is { IsSeparate: true }) return SeparatePeace.SignWritten(campaign, war, demand);
        // A forged or stale recipient must not change even negotiation metadata, let alone a border.
        if (BeneficiaryBlock(campaign, war, demand).Length > 0) return false;
        // Validate before indexing provinces in Round, and leave a refused draft intact.
        var block = BlockReason(campaign, war, demand, out var whole);
        if (war is null) return false;
        war.LastPeaceProposalDay = campaign.ElapsedDays;
        war.LastNegotiation = block.Length == 0 ? "Agreement reached" : block;
        if (block.Length > 0) return false;

        if (demand is not null && demand.Provinces.Count > 0)
        {
            demand.Provinces.Clear();
            foreach (var province in whole.Provinces) demand.Provinces.Add(province);
            demand.Reparations = whole.Reparations;
        }

        var winner = campaign.NationById(demand.ProposerId);
        var beneficiary = Beneficiary(campaign, demand);
        var loser = campaign.NationById(war.EnemyLeaderOf(demand.ProposerId));
        if (winner is null || beneficiary is null || loser is null) return false;
        Count(winner.IsHuman ? "human" : "ai", demand, war);

        // Anything not being kept goes back to whoever held it when the war began.
        if (campaign.ProvinceController is not null)
            foreach (var pair in war.OriginalController)
                if (!demand.Provinces.Contains(pair.Key) && !demand.OfferProvinces.Contains(pair.Key) &&
                    PeaceOccupation.MaySettle(campaign, war, pair.Key))
                    campaign.SetProvinceController(pair.Key, pair.Value);

        var offerBalance = demand.OfferProvinces.Count > 0 ? PeaceTransfers.BeforeOffer(campaign, winner) : default;
        HashSet<ushort> cededOwners = null;
        if (demand.Provinces.Count > 0)
        {
            cededOwners = new HashSet<ushort>();
            foreach (var provId in demand.Provinces) cededOwners.Add(campaign.ProvinceMap.ProvinceToNation[provId]);
            if (demand.ReleaseRegions)
            {
                var regionList = new List<int>();
                var seenRegions = new HashSet<int>();
                var provToState = campaign.ProvinceMap.ProvinceToState;
                foreach (var provId in demand.Provinces)
                {
                    var stId = (int)provToState[provId];
                    if (seenRegions.Add(stId)) regionList.Add(stId);
                }
                regionList.Sort();
                var regions = regionList.ToArray();
                Dismantlement.Apply(campaign, loser, regions, voluntary: false);
                war.AnnexedProvinces = 0; war.CreatedStates = 0;
            }
            else
            {
                // A union of one people, or a civil war ending under one flag, is not a
                // foreign conquest and must not be recorded as one. The world still sees
                // the border move; it does not see a conqueror to organise against.
                var peacefulUnion = beneficiary.Id == winner.Id
                    ? war.Justification == "reunification" || war.CivilConflict || WarAims.IsRebel(winner) ||
                      AnnexationAmbition.IsCivilWarBetween(winner, loser) ||
                      Reintegration.IsBreakawayOf(loser, winner) ||
                      AnnexationAmbition.IsReunification(campaign, winner, loser)
                    : AnnexationAmbition.IsCivilWarBetween(beneficiary, loser) ||
                      Reintegration.ClaimsStateInCivilWar(campaign, war, beneficiary, loser) ||
                      AnnexationAmbition.IsReunification(campaign, beneficiary, loser);
                var peopleBefore = PeaceTransfers.BeforeOwners(campaign, cededOwners);
                var created = StatePartition.Annex(campaign, demand.Provinces, beneficiary, asConquest: !peacefulUnion);
                PeaceTransfers.After(campaign, peopleBefore, beneficiary);
                war.AnnexedProvinces = demand.Provinces.Count;
                war.CreatedStates = created.Count;
            }

            // Losing ground is not a one-day event. The country goes on naming the land
            // for years, which is quieter than a humiliation and lasts longer.
            for (var ni = 0; ni < campaign.Nations.Count; ni++)
            {
                var formerOwner = campaign.Nations[ni];
                if (!cededOwners.Contains((ushort)formerOwner.MapIndex)) continue;
                ModifierSystem.Grant(campaign, formerOwner, "ceded_territory", 0);
                if (!war.CivilConflict && formerOwner.Id != beneficiary.Id && formerOwner.Id != winner.Id)
                {
                    NationalCourses.Shock(campaign, formerOwner, 0.55f, "course.shock.territorial_loss");
                    var formerStates = campaign.StatesOf(formerOwner);
                    for (var si = 0; si < formerStates.Length; si++)
                        formerStates[si].Radicalism = M.Clamp01(formerStates[si].Radicalism + 0.06f);
                }
            }
        }

        // ---- Wave 6J Bilateral Offers / Concessions from proposer to opponent
        if (demand.OfferProvinces.Count > 0)
            PeaceTransfers.TransferOffer(campaign, winner, loser, demand.OfferProvinces, offerBalance);

        if (demand.OfferReparations)
        {
            var offerPay = PeaceAnnexation.Indemnity(campaign, war, winner, .03f);
            if (offerPay > 0f)
            {
                var beforeW = winner.Treasury; winner.Treasury -= offerPay; MoneyLedger.Book(winner, MoneyFlow.Reparations, winner.Treasury - beforeW);
                var beforeL = loser.Treasury; loser.Treasury += offerPay; MoneyLedger.Book(loser, MoneyFlow.Reparations, loser.Treasury - beforeL);
                war.Reparations = offerPay;
            }
        }

        if (demand.OfferTradeConcessions)
        {
            AgreementSystem.Sign(campaign, CampaignDiplomacy.Get(campaign, loser.Id, winner.Id),
                AgreementKind.TradeAgreement, TradeTermsCatalog.Concession(campaign, loser, winner, 10));
            DealTally.Count("trade_agreement.source.peace_conference");
        }

        if (demand.OfferDemilitarise) Demobilise(campaign, winner, apply: true);

        if (demand.OfferDropClaims)
            war.ClaimedStateMapIndex = -1;

        if (demand.Reparations || demand.TradeConcessions)
        {
            var share = demand.Reparations ? 0.03f : 0.015f;
            var payment = PeaceAnnexation.Indemnity(campaign, war, loser, share);
            { var ledgerBefore = loser.Treasury; loser.Treasury -= payment; MoneyLedger.Book(loser, MoneyFlow.Reparations, loser.Treasury - ledgerBefore); }
            { var ledgerBefore = beneficiary.Treasury; beneficiary.Treasury += payment; MoneyLedger.Book(beneficiary, MoneyFlow.Reparations, beneficiary.Treasury - ledgerBefore); }
            war.Reparations = payment;
        }

        if (demand.TradeConcessions)
        {
            // The unequal treaty of a lost war: the loser takes its whole tariff off the winner's
            // goods for ten years and gets nothing back - signed where every agreement is signed.
            AgreementSystem.Sign(campaign, CampaignDiplomacy.Get(campaign, beneficiary.Id, loser.Id),
                AgreementKind.TradeAgreement, TradeTermsCatalog.Concession(campaign, beneficiary, loser, 10));
            DealTally.Count("trade_agreement.source.peace_conference");
        }

        if (demand.Demilitarise) Demobilise(campaign, loser, apply: true);

        if (demand.Humiliate)
        {
            loser.WarSupport = M.Clamp01(loser.WarSupport - 0.18f);
            loser.Stability = M.Clamp01(loser.Stability - 0.10f);
            beneficiary.WarSupport = M.Clamp01(beneficiary.WarSupport + 0.08f);
            ModifierSystem.Grant(campaign, loser, "humiliated", 365 * 3);
        }

        // Last, because it is the term that needs the loser to still exist: whatever was
        // being annexed has been annexed by now, and what is left is what will answer.
        if (demand.Subjugate.Length > 0)
            SubjectSystem.Subjugate(campaign, beneficiary, loser, demand.Subjugate, out _);

        war.Ended = true;
        campaign.MarkWarsChanged();
        war.EndedDay = campaign.ElapsedDays;
        war.PeaceProposerId = demand.ProposerId;
        // A longer ceasefire binds both parties equally. The state that
        // proposed it remains on the record without a military victory.
        war.WinnerId = demand.MutualTruceOnly ? -1 : winner.Id;
        Factions.SettleCivilWarSurvivors(campaign, war);
        war.PeaceSummary = Summary(campaign, war, demand, winner, loser, beneficiary);
        campaign.Chronicle.Record(campaign, "peace_signed", winner.Id, loser.Id);
        Escalation.Settle(campaign, war);
        war.AttackerFront.Clear();
        war.DefenderFront.Clear();
        war.UnopposedProgress.Clear();

        var unfinishedClaim = false;
        if (war.ClaimedStateMapIndex > 0 && campaign.ProvinceMap is { } topology)
        {
            var claimedState = campaign.States.FirstOrDefault(s => s.MapIndex == war.ClaimedStateMapIndex);
            if (claimedState is not null && claimedState.NationMapIndex != winner.MapIndex &&
                !demand.Provinces.Any(p => topology.ProvinceToState[p] == claimedState.MapIndex))
            {
                unfinishedClaim = true;
            }
        }

        // Every pair across the two sides. One war, one settlement, one truce for all of
        // the people who were in it - a coalition that has to sign thirty separate treaties
        // is thirty wars wearing a coat.
        var truceUntil = campaign.ElapsedDays + 365 * TruceYears(demand);
        var bitterness = demand.Provinces.Count > 0 ? -60f : -35f;
        foreach (var attackingId in war.Side(true))
            foreach (var defendingId in war.Side(false))
            {
                if (attackingId == defendingId) continue;
                var relation = CampaignDiplomacy.Get(campaign, attackingId, defendingId);
                if (relation.Stance == DiplomaticStance.Allied) campaign.NoteAllianceChange();
                relation.Stance = DiplomaticStance.Truce;
                relation.TruceUntil = truceUntil;
                relation.LastActionDay = campaign.ElapsedDays;
                relation.Opinion = MathF.Min(relation.Opinion, bitterness);
                if (unfinishedClaim && (attackingId == winner.Id || defendingId == winner.Id))
                    OpinionSystem.Remember(campaign, relation, "unfinished_war_claim");
            }

        var released = new List<Army>();
        for (var ai = 0; ai < campaign.Armies.Count; ai++)
        {
            var army = campaign.Armies[ai];
            if (army.AssignedWarId != war.Id) continue;
            released.Add(army);
            PostwarArmyOrders.Release(army);
        }
        for (var bi = 0; bi < campaign.Battles.Count; bi++)
        {
            var battle = campaign.Battles[bi];
            if (battle.WarId == war.Id && !battle.Ended)
                Warfare.EndBattleWithoutVictory(campaign, battle, "Peace agreement");
        }
        // A division on the whole front goes back to holding it if another war still has one.
        BorderFronts.ReturnToWholeFronts(campaign, released);

        CapitalCore.Tick(campaign);
        PeaceAnnexation.DisbandFullyAnnexedForces(campaign, demand, cededOwners);
        war.PendingOfferFromId = -1;
        PostwarArmyOrders.AfterPeace(campaign, war.Side(true).Concat(war.Side(false)));
        campaign.MarkMapChanged();
        return true;
    }

    /// <summary>Every province the loser still owns, for a conference to paint over.</summary>
    public static List<int> Claimable(Campaign campaign, StrategicWar war, int proposerId)
    {
        var topology = campaign.ProvinceMap;
        var result = new List<int>();
        if (topology is null) return result;

        // Everybody on the other side. With allies in a war, claiming only from the enemy
        // leader would leave an ally's ground unclaimable however much of it was taken.
        var losers = new HashSet<ushort>();
        foreach (var enemyId in war.EnemiesOf(proposerId))
            if (campaign.NationById(enemyId) is { } enemy) losers.Add((ushort)enemy.MapIndex);
        if (losers.Count == 0) return result;

        for (var province = 1; province <= topology.ProvinceCount; province++)
            if (losers.Contains(topology.ProvinceToNation[province]) && !PeaceOccupation.HeldElsewhere(campaign, war, province))
                result.Add(province);
        return result;
    }


    /// <summary>
    /// Round a settlement to the regions it is mostly about.
    ///
    /// Given the provinces a treaty would transfer, this returns the provinces it should
    /// transfer. A region the winner is taking most of is taken as far as the winner's own
    /// soldiers stand in it; a region the winner is barely taking is given back. The war
    /// goal is exempt from being given back - a war fought over one region does not end
    /// with the winner deciding the region was not worth it.
    ///
    /// Why it matters more than it looks: a border that cuts a region in two creates a
    /// second region, permanently. Province-by-province peaces do not only leave the map
    /// looking chewed, they multiply what the map is made of, and every later war starts
    /// from the smaller pieces the last one left.
    /// </summary>
    public static List<int> Tidy(Campaign campaign, StrategicWar war, IEnumerable<int> provinces,
        int winnerMapIndex, bool roundUp = true)
    {
        var topology = campaign?.ProvinceMap;
        var controllers = campaign?.ProvinceController;
        var wanted = new HashSet<int>(provinces is ICollection<int> collection ? collection.Count : 0);
        foreach (var p in provinces ?? Array.Empty<int>())
            if (!PeaceOccupation.HeldElsewhere(campaign, war, p)) wanted.Add(p);
        if (topology is null || controllers is null || wanted.Count == 0) return wanted.ToList();

        var defines = campaign.Defines;
        // Province by province, when the campaign says so: what was named is what is signed.
        if (!defines.PeaceWholeRegions) return wanted.ToList();
        var up = roundUp ? M.Clamp01(defines.PeaceRoundUpShare) : 0f;
        var down = M.Clamp01(defines.PeaceRoundDownShare);
        if (up <= 0f && down <= 0f) return wanted.ToList();

        // Province membership is already indexed in ascending province order.
        // Keep the requested regions in first-encounter order for equal shares.
        var asked = new Dictionary<int, int>();
        var regions = new HashSet<int>();
        foreach (var province in wanted)
        {
            var region = topology.ProvinceToState[province];
            regions.Add(region);
            asked[region] = asked.GetValueOrDefault(region) + 1;
        }
        // A region goes whole or it does not go.
        //
        // This is the only rule that actually removes border gore, and the arithmetic says
        // why: taking any strict subset of a region cuts that region in two, and a region cut
        // in two becomes two regions permanently. Dropping slivers alone got the cuts down by
        // half and cost the winner most of what it had occupied; taking only what touches
        // home left the cuts exactly where they were. Whole regions leave none at all.
        //
        // It is also the convention every game of this shape uses, and for the same reason:
        // an army that has taken most of a province has taken the province, and a treaty
        // that carves it along the line two armies stopped on is a treaty nobody would sign.
        foreach (var region in regions)
        {
            if (region == 0) continue;
            var members = topology.ProvincesOfState(region);
            var size = members.Length;
            var share = asked.GetValueOrDefault(region) / (float)(size <= 0 ? 1 : size);
            var goal = war is not null && region == war.ClaimedStateMapIndex;

            // The region a war was declared over is taken whole for any share of it at all.
            //
            // It used to be exempt from being given back, which is right - a war fought over
            // one region does not end with the winner deciding the region was not worth it -
            // and exempt from being rounded up as well, which is how the one region the war
            // was actually about became the one region the treaty cut in half. Every cut a
            // decade of AI wars still left on the map came through here.
            //
            // The winner pays for the whole region: the demand is priced after this runs and
            // the loser refuses a treaty worth more than the war, so an army that walked one
            // province into its own war goal does not get the other thirty-nine for nothing -
            // it gets a refusal, and asks again when it has won more of the war.
            if (up > 0f && (share >= up || (goal && share > 0f)))
            {
                // Whole. Including ground the winner does not stand on: the border follows
                // the region, which is the entire point, and the alternative is the cut.
                foreach (var province in members)
                    if (!PeaceOccupation.HeldElsewhere(campaign, war, province)) wanted.Add(province);
                continue;
            }
            if (goal && up <= 0f) continue;  // rounding up is forbidden; leave the goal as drawn
            if (share >= down) continue;     // the middle band, left exactly as it was drawn

            if (PeaceOccupation.CoversAvailable(campaign, war, region, wanted)) continue;
            foreach (var province in members) wanted.Remove(province);
        }

        // Never down to nothing, and never down to a fragment either: a country that won a
        // war signs for something, and the something is a whole region. Keeping the scraps
        // instead was the obvious floor and it quietly reintroduced exactly the cut this
        // method exists to prevent.
        if (wanted.Count == 0)
        {
            var bestRegion = -1;
            var bestShare = -1f;
            foreach (var region in regions)
            {
                if (region == 0) continue;
                var size = topology.ProvincesOfState(region).Length;
                var share = asked.GetValueOrDefault(region) / (float)(size <= 0 ? 1 : size);
                if (share <= bestShare) continue;
                bestShare = share;
                bestRegion = region;
            }
            if (bestRegion > 0)
                foreach (var province in topology.ProvincesOfState(bestRegion))
                    if (!PeaceOccupation.HeldElsewhere(campaign, war, province)) wanted.Add(province);
        }

        return wanted.ToList();
    }

    public static List<int> ProvincesOfState(ProvinceTopology topology, int stateMapIndex)
    {
        if (topology is null) return new List<int>();
        var provinces = topology.ProvincesOfState((ushort)stateMapIndex);
        var result = new List<int>(provinces.Length);
        foreach (var province in provinces) result.Add(province);
        return result;
    }

    private static string Summary(Campaign campaign, StrategicWar war, PeaceDemand demand,
        Nation winner, Nation loser, Nation beneficiary)
    {
        var parts = new List<string>();
        if (demand.Provinces.Count > 0)
        {
            var states = demand.Provinces
                .Select(province => campaign.ProvinceMap.ProvinceToState[province])
                .Distinct()
                .Select(index => campaign.States.Find(state => state.MapIndex == index)?.Name)
                .Where(name => !string.IsNullOrEmpty(name))
                .Take(4)
                .ToList();
            var named = states.Count == 0 ? Loc.Get("territory") : string.Join(", ", states.Select(Loc.Get));
            parts.Add(demand.ReleaseRegions ? Loc.Format("An independent country was established in {0}", named)
                : PeaceProvinceText.Took(beneficiary.DisplayName, demand.Provinces.Count, named) +
                  (war.CreatedStates > 0 ? Loc.Format(", splitting {0} regions", war.CreatedStates) : ""));
        }
        if (demand.Reparations) parts.Add(Loc.Format("{0} received {1} in reparations", beneficiary.DisplayName, Fmt.Money(war.Reparations)));
        if (demand.TradeConcessions) parts.Add(Loc.Format("a trade agreement was imposed between {0} and {1}", beneficiary.DisplayName, loser.DisplayName));
        if (demand.Demilitarise) parts.Add(Loc.Format("the {0} armed forces were partially demobilised", loser.DisplayName));
        if (demand.Humiliate) parts.Add(Loc.Format("{0} was publicly humbled", loser.DisplayName));
        if (demand.LongTruce || demand.OfferLongTruce) parts.Add(Loc.Get("a ten-year truce was signed"));
        if (demand.Subjugate.Length > 0 && loser.AnswersTo(beneficiary.Id))
            parts.Add(Loc.Format("{0} became a {1} of {2}", loser.DisplayName,
                Loc.Get(SubjectCatalog.Of(demand.Subjugate)?.Name ?? demand.Subjugate), beneficiary.DisplayName));
        if (demand.OfferProvinces.Count > 0)
            parts.Add(Loc.Format("peace.bilateral.summary.offer_provinces_fmt", winner.DisplayName, demand.OfferProvinces.Count, loser.DisplayName));
        if (demand.OfferReparations)
            parts.Add(Loc.Format("peace.bilateral.summary.offer_reparations_fmt", winner.DisplayName, loser.DisplayName));
        if (demand.OfferTradeConcessions)
            parts.Add(Loc.Format("peace.bilateral.summary.offer_trade_fmt", winner.DisplayName, loser.DisplayName));
        if (demand.OfferDemilitarise)
            parts.Add(Loc.Format("peace.bilateral.summary.offer_demilitarise_fmt", winner.DisplayName));
        if (demand.OfferDropClaims)
            parts.Add(Loc.Format("peace.bilateral.summary.offer_drop_claims_fmt", winner.DisplayName));
        return parts.Count == 0
            ? Loc.Format("{0} and {1} made peace on no terms at all.", winner.DisplayName, loser.DisplayName)
            : char.ToUpperInvariant(parts[0][0]) + parts[0][1..] +
              (parts.Count > 1 ? "; " + string.Join("; ", parts.Skip(1)) : "") + ".";
    }
}

/// <summary>
/// Everything a conference needs to price a demand, worked out once.
///
/// A brush stroke re-prices the whole demand, and the demand can be hundreds of provinces
/// wide, so the parts that do not change between strokes - which region each province is
/// in, how many provinces a region has, where the loser governs from - are found once when
/// the conference opens and read from there. Pricing a province is then a handful of
/// lookups rather than a walk over the whole map.
/// </summary>
public sealed partial class PeaceLedger
{
    private enum LandDiscount { None, Breakaway, CivilHomeland, Homeland, Reunification }
    private readonly record struct LandPriceTerms(LandDiscount Discount, bool Detached);

    private readonly Campaign _campaign;
    private readonly StrategicWar _war;
    private readonly Nation _proposer;
    private readonly Nation _beneficiary;
    private readonly Nation _loser;
    private readonly Dictionary<int, int> _provincesPerState = new();
    private readonly Dictionary<int, long> _statePopulation = new();
    private readonly Dictionary<int, Nation> _enemies = new();
    private readonly HashSet<int> _capitalStates = new();
    private Dictionary<(int Region, int Holder), LandPriceTerms> _demandLandTerms;
    private bool _surveyed;
    private float _resistance = -1f;

    /// <summary>
    /// A separate peace's ledger (SeparatePeace.Ledger): the givers are one side of a pair rather than
    /// the whole enemy coalition, "held" means held by anybody on the proposer's side, and the budget
    /// is not a war score, so the two clauses that cap a bill at the war's budget do not apply.
    /// </summary>
    private readonly bool _separate;
    private readonly HashSet<ushort> _heldBy;
    private readonly Func<float> _resistanceSource;
    [ThreadStatic] private static Dictionary<int, (int Province, float Distance)> _surveyCapitalsScratch;

    /// <summary>How much fight the loser still has (PeaceConference.Resistance), read once per ledger.</summary>
    public float Resistance => _resistance >= 0f ? _resistance
        : _resistance = _resistanceSource is not null ? M.Clamp01(_resistanceSource())
            : PeaceConference.Resistance(_campaign, _war, _proposer?.Id ?? -1);

    public PeaceLedger(Campaign campaign, StrategicWar war, int proposerId, int beneficiaryId = -1)
    {
        _campaign = campaign;
        _war = war;
        _proposer = campaign.NationById(proposerId);
        _beneficiary = campaign.NationById(beneficiaryId == -1 ? proposerId : beneficiaryId);
        _loser = war is null ? null : campaign.NationById(war.EnemyLeaderOf(proposerId));
        if (war is not null)
            foreach (var enemyId in war.EnemiesOf(proposerId))
                if (campaign.NationById(enemyId) is { } enemy) _enemies[enemy.MapIndex] = enemy;
        Budget = PeaceConference.Budget(campaign, war, proposerId);
    }

    /// <summary>The ledger of a separate peace. See <see cref="_separate"/>.</summary>
    internal PeaceLedger(Campaign campaign, StrategicWar war, int proposerId, int beneficiaryId, int loserId,
        IEnumerable<int> givers, IEnumerable<int> heldBy, Func<float> resistance)
    {
        _campaign = campaign;
        _war = war;
        _separate = true;
        _proposer = campaign.NationById(proposerId);
        _beneficiary = campaign.NationById(beneficiaryId == -1 ? proposerId : beneficiaryId);
        _loser = campaign.NationById(loserId);
        if (givers is not null)
            foreach (var id in givers)
                if (campaign.NationById(id) is { } giver) _enemies[giver.MapIndex] = giver;
        _heldBy = new HashSet<ushort>();
        if (heldBy is not null)
            foreach (var id in heldBy)
                if (campaign.NationById(id) is { } holder) _heldBy.Add((ushort)holder.MapIndex);
        _resistanceSource = resistance;
        Budget = 0f;
    }

    /// <summary>
    /// Work out what the loser owns and where their capital is - once, and only if somebody
    /// asks what a province costs.
    ///
    /// This used to happen in the constructor, which meant a walk of all thirty-eight
    /// thousand provinces every time a ledger was made. The AI makes one every time it
    /// wonders whether to negotiate, reads the budget off it, and in nine cases out of ten
    /// throws it away without pricing anything - ten thousand times over a campaign, which
    /// was three hundred and seventy million province reads and most of the AI's garbage.
    /// </summary>
    private void EnsureSurveyed()
    {
        if (_surveyed && _surveyMapRevision == _campaign.MapRevision &&
            _surveyOwnershipRevision == _campaign.OwnershipRevision) return;
        if (_surveyed)
        {
            _provincesPerState.Clear();
            _statePopulation.Clear();
            _capitalStates.Clear();
            _allyOccupation?.Clear();
            _resistance = -1f;
        }
        _surveyed = true;
        _surveyMapRevision = _campaign.MapRevision;
        _surveyOwnershipRevision = _campaign.OwnershipRevision;

        var campaign = _campaign;
        var topology = campaign.ProvinceMap;
        if (topology is null || _loser is null) return;

        var capitals = _surveyCapitalsScratch ??= new Dictionary<int, (int Province, float Distance)>();
        capitals.Clear();
        var control = StartControlSurvey();
        for (var province = 1; province <= topology.ProvinceCount; province++)
        {
            var title = topology.ProvinceToNation[province];
            if (control is not null && province < control.Length && control[province] != title && !topology.IsWater(province))
                ObserveControl(title, control[province], topology.ProvinceToState[province]);
            if (!_enemies.TryGetValue(title, out var owner)) continue;
            if (!_separate && owner.Id != _loser.Id) CountAllyLand(owner, province, topology);
            var state = topology.ProvinceToState[province];
            _provincesPerState[state] = _provincesPerState.GetValueOrDefault(state) + 1;

            var centre = topology.CenterOf(province);
            var latitude = centre.Latitude - owner.CapitalLatitude;
            var longitude = centre.Longitude - owner.CapitalLongitude;
            var distance = latitude * latitude + longitude * longitude;
            if (!capitals.TryGetValue(owner.MapIndex, out var nearest) || distance < nearest.Distance)
                capitals[owner.MapIndex] = (province, distance);
        }
        foreach (var capital in capitals.Values) _capitalStates.Add(topology.ProvinceToState[capital.Province]);
        capitals.Clear();

        var states = campaign.States;
        for (var si = 0; si < states.Count; si++)
        {
            var state = states[si];
            if (_provincesPerState.ContainsKey(state.MapIndex))
                _statePopulation[state.MapIndex] = state.Population;
        }
    }

    /// <summary>War score this side may spend on the whole demand.</summary>
    public float Budget { get; }

    public Nation Loser => _loser;

    /// <summary>Provinces the loser still owns - the ground a conference may paint over.</summary>
    public IReadOnlyDictionary<int, int> ProvincesPerState
    {
        get
        {
            EnsureSurveyed();
            return _provincesPerState;
        }
    }

    public PeaceConference.ProvinceCost Price(int province) => Price(province, _beneficiary);

    private PeaceConference.ProvinceCost Price(int province, Nation beneficiary,
        Dictionary<(int Region, int Holder), LandPriceTerms> landTerms = null, bool explain = true)
    {
        var topology = _campaign.ProvinceMap;
        if (topology is null || _proposer is null || beneficiary is null || _loser is null ||
            province <= 0 || province > topology.ProvinceCount)
            return new PeaceConference.ProvinceCost(province, 0f, "not a province");
        if (!_enemies.TryGetValue(topology.ProvinceToNation[province], out var holder))
            return new PeaceConference.ProvinceCost(province, 0f, "not theirs to give");

        EnsureSurveyed();
        var defines = _campaign.Defines;
        var cost = defines.PeaceCostPerProvince;
        string reason;

        var held = _campaign.ProvinceController is not null &&
                   (_heldBy is not null
                       ? _heldBy.Contains(_campaign.ProvinceController[province])
                       : _campaign.ProvinceController[province] == (ushort)_proposer.MapIndex);
        var secured = _campaign.ProvinceOccupation is not null &&
                      _campaign.ProvinceOccupation[province] >= defines.OccupationSecureThreshold;
        if (held && secured) { cost *= defines.PeaceCostSecuredFactor; reason = explain ? "occupied and secure" : ""; }
        else if (held) { cost *= defines.PeaceCostHeldFactor; reason = explain ? "occupied but not secure" : ""; }
        else
        {
            var resistance = Resistance;
            cost *= defines.PeaceCostUnheldFactor * (1f + M.Max(0f, defines.PeaceResistanceUnheld) * resistance);
            reason = !explain ? "" : resistance >= 0.5f ? "never taken, and they can still fight for it" : "never taken";
            if (!_separate && _loser is not null && holder.Id != _loser.Id && AllyOccupiedShare(holder) < 0.25f)
            {
                cost *= MathF.Max(1f, defines.PeaceCostUntouchedAllyFactor);
                if (explain) reason += Loc.Get("peace.cost.untouched_ally_suffix");
            }
        }

        var stateMapIndex = topology.ProvinceToState[province];
        var key = ((int)stateMapIndex, holder.Id);
        if (landTerms is null || !landTerms.TryGetValue(key, out var terms))
        {
            var discount = DiscountFor(beneficiary, holder, stateMapIndex);
            terms = new LandPriceTerms(discount, DetachedFromBeneficiary(_campaign, _war, beneficiary, province));
            if (landTerms is not null) landTerms.Add(key, terms);
        }
        switch (terms.Discount)
        {
            case LandDiscount.Breakaway:
            case LandDiscount.CivilHomeland:
                cost *= defines.PeaceCostReclaimFactor;
                if (explain) reason += terms.Discount == LandDiscount.Breakaway
                    ? ", our own land held by a breakaway" : ", national territory in a civil war";
                break;
            case LandDiscount.Homeland:
                cost *= Math.Clamp(defines.PeaceCostHomelandFactor, .1f, 1f);
                if (explain) reason += ", remembered homeland";
                break;
            case LandDiscount.Reunification:
                cost *= Math.Clamp(defines.PeaceCostReunificationFactor, .1f, 1f);
                if (explain) reason += ", national reunification";
                break;
        }
        if (_war.ClaimedStateMapIndex >= 0 && stateMapIndex == _war.ClaimedStateMapIndex)
        {
            cost *= defines.PeaceCostWarGoalFactor;
            if (explain) reason += ", inside the declared war goal";
        }

        if (_provincesPerState.TryGetValue(stateMapIndex, out var provinces) && provinces > 0 &&
            _statePopulation.TryGetValue(stateMapIndex, out var population))
        {
            var share = population / (float)provinces;
            cost *= 1f + M.Clamp(share / M.Max(1f, defines.PeaceCostPopulationScale), 0f, 2.5f);
        }

        if (_capitalStates.Contains(stateMapIndex))
        {
            cost *= defines.PeaceCostCapitalFactor;
            if (explain) reason += ", the seat of government";
        }

        // A province the beneficiary cannot walk to from its own ground is an enclave: the confetti
        // a map collects when a war is won on points. Deals already value borders this way
        // (TerritorialCoherence.Penalty); peace demands did not, so a winner could spend its whole
        // war score on islands of somebody else's land and call it a victory. Priced, not banned,
        // and never charged to a state writing back its own territory in a civil war.
        if (terms.Detached)
        {
            cost *= Math.Max(1f, defines.PeaceCostDetachedFactor);
            if (explain) reason += ", detached from our own ground";
        }

        return new PeaceConference.ProvinceCost(province, cost, reason);
    }

    private LandDiscount DiscountFor(Nation beneficiary, Nation holder, int regionId)
    {
        if (Reintegration.ClaimsStateInCivilWar(_campaign, _war, beneficiary, holder))
            return Reintegration.IsBreakawayOf(holder, beneficiary) ? LandDiscount.Breakaway : LandDiscount.CivilHomeland;

        var region = regionId > 0 ? _campaign.StateByMapIndex(regionId)
            : _campaign.States.Find(state => state.MapIndex == regionId);
        if (region is null) return LandDiscount.None;
        if (TerritorialClaims.TitleOf(_campaign, beneficiary, region) == TerritorialTitle.Homeland)
            return LandDiscount.Homeland;
        return Reintegration.IsKindredRegion(_campaign, beneficiary, region) ||
               Reintegration.IsReunificationTarget(_campaign, _war, beneficiary, holder)
            ? LandDiscount.Reunification : LandDiscount.None;
    }

    /// <summary>
    /// Whether taking this province would leave the beneficiary holding a piece of ground it cannot
    /// walk to. A country with no land of its own is not detached from it, and a civil war's map is
    /// meant to be stitched back together patch by patch, so reclaiming is never charged for it.
    /// </summary>
    internal static bool DetachedFromBeneficiary(Campaign campaign, StrategicWar war, Nation beneficiary, int province)
    {
        var topology = campaign?.ProvinceMap;
        if (topology is null || beneficiary is null || province <= 0 || province > topology.ProvinceCount) return false;
        if (!campaign.HasOwnedLand(beneficiary)) return false;
        if (war is not null && Reintegration.Reclaiming(campaign, war, beneficiary.Id)) return false;
        return !TerritorialCoherence.TouchesOwnedGround(campaign, beneficiary, topology.ProvinceToState[province]);
    }

    private Dictionary<int, (int Owned, int Occupied)> _allyOccupation;

    // Measure each co-belligerent once during the same survey as the price list.
    // A changed controller must invalidate the discount as well as local leverage.
    private void CountAllyLand(Nation owner, int province, ProvinceTopology map)
    {
        if (_campaign.ProvinceController is not { } controls || province >= controls.Length || map.IsWater(province)) return;
        _allyOccupation ??= new();
        var (owned, occupied) = _allyOccupation.GetValueOrDefault(owner.Id);
        _allyOccupation[owner.Id] = (owned + 1, occupied + (controls[province] != owner.MapIndex ? 1 : 0));
    }

    private float AllyOccupiedShare(Nation holder) =>
        _allyOccupation?.TryGetValue(holder.Id, out var count) == true && count.Owned > 0
            ? count.Occupied / (float)count.Owned : 0f;

    /// <summary>Gross warscore cost of demands before subtracting bilateral offers.</summary>
    public float DemandCost(PeaceDemand demand) =>
        demand is null ? 0f : WithTerms(demand, LandCost(demand, out _), out _);

    private float LandCost(PeaceDemand demand, out UnoccupiedLand unoccupied)
    {
        unoccupied = default;
        var checkControl = PriceMilitaryClaims(demand);
        var beneficiary = PeaceConference.Beneficiary(_campaign, demand);
        var defines = _campaign.Defines;
        var topology = _campaign.ProvinceMap;
        var loserCode = _loser is not null ? (ushort)_loser.MapIndex : (ushort)0;
        var loserHeldBill = 0f;
        var loserOtherBill = 0f;
        var allyHeldBill = 0f;
        var allyOtherBill = 0f;
        var heldConquest = ContiguousHeld(demand);
        // Region-level price terms are shared within this bill. The same ledger can be
        // reused after a new draft, beneficiary, or change on the map.
        var landTerms = demand.Provinces.Count > 1 ? _demandLandTerms ??= new() : null;
        landTerms?.Clear();
        foreach (var province in demand.Provinces)
        {
            var price = Price(province, beneficiary, landTerms, explain: false).Cost;
            var isLoser = topology is not null && province > 0 && province <= topology.ProvinceCount &&
                          topology.ProvinceToNation[province] == loserCode;
            if (heldConquest.Contains(province))
            {
                if (isLoser) loserHeldBill += price;
                else allyHeldBill += price;
            }
            else
            {
                if (checkControl) CountUnoccupied(ref unoccupied, province, price);
                if (isLoser) loserOtherBill += price;
                else allyOtherBill += price;
            }
        }
        var otherBill = loserOtherBill + allyOtherBill;
        // A country that can still fight gives up a quarter of itself grudgingly and half of
        // itself not at all for ground nobody took from it: past PeaceResistanceShare of its
        // people the price of what was not taken climbs with its resistance. What its enemy
        // already stands on is the line and is not marked up.
        if (otherBill > 0f && Resistance > 0f)
        {
            var taken = PeopleShare(demand);
            var over = taken - M.Clamp01(defines.PeaceResistanceShare);
            if (over > 0f)
            {
                var scale = 1f + Resistance * M.Max(0f, defines.PeaceResistanceShareWeight) * over * 4f;
                loserOtherBill *= scale;
                allyOtherBill *= scale;
                unoccupied.Cost *= scale;
                unoccupied.Unsupported *= scale;
            }
        }
        // Ground the army already holds, joined to the country, has been paid for by the
        // war. Its list price must not be what sends the rest of a finished occupation
        // home. What the army has not taken is still priced in full.
        var heldBill = loserHeldBill + allyHeldBill;
        var score = _war is null || _proposer is null ? -1f
            : _war.IsAttacking(_proposer.Id) ? _war.WarScore : -_war.WarScore;
        var share = Math.Clamp(_campaign.Defines.AiPeaceBudgetShare, 0.05f, 1f);
        var ceiling = Budget * share;
        if (!_separate && Budget > 0f && score >= 0f && heldBill > ceiling)
        {
            var ratio = MathF.Max(0.01f, ceiling) / heldBill;
            loserHeldBill *= ratio;
            allyHeldBill *= ratio;
        }
        var loserTotal = loserHeldBill + loserOtherBill;
        var allyTotal = allyHeldBill + allyOtherBill;
        // Decisive full-annexation budget cap applies ONLY to the beaten war leader's own ground,
        // NEVER to co-belligerent allies' territory — adding an ally's provinces must always spend
        // full warscore on top.
        if (!_separate && loserTotal > Budget && demand.Provinces.Count > 0 && demand.Subjugate.Length == 0 && !demand.ReleaseRegions &&
            _loser is not null && Reintegration.CanAnnexWhole(_campaign, _war, beneficiary, _loser))
        {
            var loserGround = Reintegration.Everything(_campaign, _loser);
            if (loserGround.Count > 0 && loserGround.All(demand.Provinces.Contains))
                loserTotal = MathF.Min(loserTotal, Budget);
        }
        return loserTotal + allyTotal;
    }

    private float WithImposedTerms(PeaceDemand demand, float total)
    {
        var defines = _campaign.Defines;
        if (demand.Reparations) total += defines.PeaceCostReparations;
        if (demand.TradeConcessions) total += defines.PeaceCostTradeConcessions;
        if (demand.Demilitarise) total += defines.PeaceCostDemilitarise;
        if (demand.Humiliate) total += defines.PeaceCostHumiliate;
        return total;
    }

    private float WithTerms(PeaceDemand demand, float total, out float subject)
    {
        total = WithImposedTerms(demand, total);
        if (demand.LongTruce) total += _campaign.Defines.PeaceCostLongTruce;
        subject = demand.Subjugate.Length > 0
            ? PeaceConference.SubjugationCost(_campaign, PeaceConference.Beneficiary(_campaign, demand), _loser, demand.Subjugate)
            : 0f;
        return total + subject;
    }

    /// <summary>Net bill of the treaty (demands minus bilateral offer credits; identical to gross when no offers).</summary>
    public float Cost(PeaceDemand demand) => DemandCost(demand) - OfferCredit(demand);

    /// <summary>Net balance (&gt;= 0 means acceptable): war budget minus net treaty cost and any enemy advantage floor.</summary>
    public float NetBalance(PeaceDemand demand) => NetBalance(demand, out _);

    internal float NetBalance(PeaceDemand demand, out float cost) => NetBalance(demand, out cost, out _);

    /// <summary>The share of the losing side's people the demand would take, by region population.</summary>
    public float PeopleShare(PeaceDemand demand)
    {
        EnsureSurveyed();
        var topology = _campaign.ProvinceMap;
        if (demand is null || topology is null || _statePopulation.Count == 0) return 0f;
        var total = 0f;
        foreach (var population in _statePopulation.Values) total += population;
        if (total <= 0f) return 0f;
        var taken = 0f;
        foreach (var province in demand.Provinces)
        {
            if (province <= 0 || province > topology.ProvinceCount) continue;
            var state = topology.ProvinceToState[province];
            if (_provincesPerState.TryGetValue(state, out var count) && count > 0 &&
                _statePopulation.TryGetValue(state, out var population))
                taken += population / (float)count;
        }
        return M.Clamp01(taken / total);
    }

    /// <summary>
    /// Provinces in the demand the proposer already controls and that touch the proposer's
    /// own country, through each other. A pocket that does not touch home is not this.
    /// </summary>
    internal HashSet<int> ContiguousHeld(PeaceDemand demand)
    {
        var kept = new HashSet<int>();
        var map = _campaign.ProvinceMap;
        var control = _campaign.ProvinceController;
        if (map is null || control is null || _proposer is null || demand is null) return kept;
        var flag = (ushort)_proposer.MapIndex;
        // A separate peace's side holds what any of its countries stands on, joined to any of their ground.
        bool Ours(ushort index) => _heldBy is not null ? _heldBy.Contains(index) : index == flag;
        var held = new HashSet<int>();
        foreach (var province in demand.Provinces)
        {
            if (province <= 0 || province > map.ProvinceCount || province >= control.Length) continue;
            if (!Ours(control[province])) continue;
            if (!_enemies.ContainsKey(map.ProvinceToNation[province])) continue;
            held.Add(province);
        }
        if (held.Count == 0) return kept;
        var queue = new Queue<int>();
        foreach (var province in held)
        {
            var home = false;
            // Drawn borders, not crossings: what a country keeps is ground joined to its own on the
            // map, and a ferry to it is not a border (ProvinceTopology.LandNeighbors).
            foreach (var neighbour in map.LandNeighbors[province])
                if (neighbour > 0 && neighbour <= map.ProvinceCount && Ours(map.ProvinceToNation[neighbour]))
                { home = true; break; }
            if (home && kept.Add(province)) queue.Enqueue(province);
        }
        while (queue.Count > 0)
            foreach (var neighbour in map.LandNeighbors[queue.Dequeue()])
                if (held.Contains(neighbour) && kept.Add(neighbour)) queue.Enqueue(neighbour);
        return kept;
    }
}

/// <summary>
/// Engine-neutral bilateral peace conference command (Wave 6J): carries both Demands
/// from the opponent AND Offers/Concessions from the proposer to reach a balanced deal.
/// </summary>
public sealed class BilateralPeaceCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int WarId;
    public int BeneficiaryId = -1;
    public int[] Provinces = Array.Empty<int>();
    public bool ReleaseRegions, Reparations, TradeConcessions, Demilitarise, Humiliate, LongTruce;
    public string Subjugate = "";
    public int[] OfferProvinces = Array.Empty<int>();
    public bool OfferReparations, OfferTradeConcessions, OfferDemilitarise, OfferDropClaims, OfferLongTruce;
    /// <summary>A separate peace: the country that leaves, or -1 (PeaceDemand.SeparateMemberId).</summary>
    public int SeparateMemberId = -1;
    public bool SwitchSides;
    public bool Delivered { get; private set; }
    public string Note { get; private set; } = "";

    public static BilateralPeaceCommand From(PeaceDemand d) => new()
    {
        IssuerId = d.ProposerId,
        WarId = d.WarId,
        BeneficiaryId = d.BeneficiaryId,
        Provinces = d.Provinces.OrderBy(id => id).ToArray(),
        ReleaseRegions = d.ReleaseRegions,
        Reparations = d.Reparations,
        TradeConcessions = d.TradeConcessions,
        Demilitarise = d.Demilitarise,
        Humiliate = d.Humiliate,
        LongTruce = d.LongTruce,
        Subjugate = d.Subjugate ?? "",
        OfferProvinces = d.OfferProvinces.OrderBy(id => id).ToArray(),
        OfferReparations = d.OfferReparations,
        OfferTradeConcessions = d.OfferTradeConcessions,
        OfferDemilitarise = d.OfferDemilitarise,
        OfferDropClaims = d.OfferDropClaims,
        OfferLongTruce = d.OfferLongTruce,
        SeparateMemberId = d.SeparateMemberId,
        SwitchSides = d.SwitchSides
    };

    public void Apply(Campaign c)
    {
        Delivered = false;
        if (!MechanicFeatures.Allows(c, this))
        {
            Note = Loc.Get("This action is disabled in this campaign.");
            return;
        }
        var war = c.Wars.FirstOrDefault(w => w.Id == WarId);
        var draft = new PeaceDemand
        {
            WarId = WarId,
            ProposerId = IssuerId,
            BeneficiaryId = BeneficiaryId,
            ReleaseRegions = ReleaseRegions,
            Reparations = Reparations,
            TradeConcessions = TradeConcessions,
            Demilitarise = Demilitarise,
            Humiliate = Humiliate,
            LongTruce = LongTruce,
            Subjugate = Subjugate ?? "",
            OfferReparations = OfferReparations,
            OfferTradeConcessions = OfferTradeConcessions,
            OfferDemilitarise = OfferDemilitarise,
            OfferDropClaims = OfferDropClaims,
            OfferLongTruce = OfferLongTruce,
            SeparateMemberId = SeparateMemberId,
            SwitchSides = SwitchSides
        };
        foreach (var p in Provinces ?? Array.Empty<int>()) draft.Provinces.Add(p);
        foreach (var op in OfferProvinces ?? Array.Empty<int>()) draft.OfferProvinces.Add(op);

        Note = PeaceConference.BlockReason(c, war, draft);
        if (Note.Length > 0) return;
        var proposer = c.NationById(IssuerId);
        var opponent = draft.IsSeparate ? SeparatePeace.Counterparty(c, war, draft) : c.NationById(war.EnemyLeaderOf(IssuerId));
        Note = PeaceOffers.DeliveryBlockReason(c, war, proposer, opponent, draft);
        if (Note.Length > 0) return;
        var recordsBefore = war.SeparatePeaces.Count;
        Delivered = PeaceOffers.Put(c, war, proposer, opponent, draft);
        // A separate peace signed at once ends nothing but one country's part in the war - or turns it round
        // to the other side, still in the war: say what it did.
        var leftNow = draft.IsSeparate && war.SeparatePeaces.Count > recordsBefore &&
                      war.SeparatePeaces[^1].NationId == draft.SeparateMemberId;
        Note = Delivered
            ? (war.Ended ? war.PeaceSummary
                : leftNow ? war.SeparatePeaces.LastOrDefault()?.Summary ?? ""
                : Loc.Get("The peace offer is awaiting their answer."))
            : draft.IsSeparate && war.LastNegotiation.Length > 0 ? war.LastNegotiation
            : Loc.Get("The offer cannot bypass a human coalition member or replace a pending offer.");
    }
}
