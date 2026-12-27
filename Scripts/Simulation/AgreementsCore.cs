using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// What a country wants before it signs a trade agreement, in the alliance's units (how it
    /// regards the asker / 100, plus the reasons below). The computer signs its own at the same
    /// point: AiTradeThreshold / 100.
    /// </summary>
    public float TradeAgreementWillingness { get; set; } = 0.18f;

    /// <summary>How much the trade already running between them argues for writing it down, per whole of the asked country's trade.</summary>
    public float TradeAgreementTradeWeight { get; set; } = 0.5f;

    /// <summary>What a country wants before it promises not to attack: AiPactThreshold / 100 for the computer's own.</summary>
    public float NonAggressionPactWillingness { get; set; } = 0.42f;

    /// <summary>How much a country already fighting somebody else wants its other borders quiet.</summary>
    public float NonAggressionPactWarBonus { get; set; } = 0.1f;

    /// <summary>What a rival's offer is worth less, for either agreement.</summary>
    public float AgreementRivalPenalty { get; set; } = 0.2f;

    /// <summary>How much an asker's notoriety counts against its word, per point, at most AgreementNotorietyCap.</summary>
    public float AgreementNotorietyWeight { get; set; } = 0.005f;

    public float AgreementNotorietyCap { get; set; } = 0.3f;

    /// <summary>How long a country will not be asked again - by the same country - after saying no.</summary>
    public int AgreementRefusalDays { get; set; } = 180;

    /// <summary>
    /// How long an offer waits on a player's table before it lapses.
    ///
    /// The same thirty days an alliance offer gets (AllianceOfferDays): a question a player never
    /// got round to answering should stop occupying the tie, and the offer is not a refusal, so
    /// nothing is held against them for it.
    /// </summary>
    public int AgreementReplyDays { get; set; } = 30;

    /// <summary>What breaking a non-aggression pact does to the breaker's name with everybody else.</summary>
    public float NonAggressionPactBreakNotoriety { get; set; } = 8f;

    /// <summary>An aid package, as a share of the receiving country's GDP.</summary>
    public float AidShareOfRecipientGdp { get; set; } = 0.01f;

    /// <summary>And never more than this share of the giver's treasury.</summary>
    public float AidMaxShareOfTreasury { get; set; } = 0.1f;

    /// <summary>How often one country may send another a package.</summary>
    public int AidIntervalDays { get; set; } = 90;
}

public enum AgreementKind
{
    TradeAgreement,
    NonAggressionPact
}

public enum AgreementResult
{
    NotAsked,
    Signed,
    Refused,
    NotAllowed,
    /// <summary>Put on a player's table. Nobody has signed anything; they answer it themselves.</summary>
    Offered
}

/// <summary>
/// The agreements short of an alliance, as something a player can ask for (item 65).
///
/// The computer has signed trade agreements and non-aggression pacts all along - with its
/// friends, and with players - and a player could do neither: not ask for one, and not get
/// out of one. The second was the worse half. A pact forbids a declaration of war, the
/// computer could sign one with a player without asking, and nothing anywhere could end it,
/// so a country could find a neighbour it was never going to be allowed to fight.
///
/// Asking is answered on the spot, the way an alliance is: how the asked country regards the
/// asker, and a few named reasons, against a bar a mod can move (common/defines). The bar is
/// the one the computer signs its own at, so a player gets the same answer it would. Breaking
/// is always possible and never free: the opinion the agreement bought goes, a grudge comes,
/// and breaking a promise not to attack costs the breaker's name with everybody.
///
/// The other direction is the same offer. A computer that wants an agreement with a country a
/// player answers for does not sign it and does not silently lose the turn: the offer goes on
/// that player's table and waits (AgreementResult.Offered), the way an alliance offer does.
///
/// Aid is the third thing a player can do here: money from the treasury for goodwill, scaled to
/// what the money is to the country receiving it.
/// </summary>
public static class AgreementSystem
{
    public static bool Signed(DiplomaticRelation relation, AgreementKind kind) =>
        relation is not null && (kind == AgreementKind.TradeAgreement ? relation.TradeAgreement : relation.NonAggressionPact);

    /// <summary>Whether this country may ask for this at all today, and if not, why not.</summary>
    public static bool CanPropose(Campaign campaign, Nation asking, Nation asked, AgreementKind kind, out string reason,
        bool preview = false)
    {
        reason = "";
        if (campaign is null || asking is null || asked is null || asking == asked)
        {
            reason = Loc.Get("Invalid target.");
            return false;
        }
        var relation = preview ? CampaignDiplomacy.Peek(campaign, asking.Id, asked.Id)
            : CampaignDiplomacy.Get(campaign, asking.Id, asked.Id);
        if (relation is not null)
        {
            if (relation.Stance == DiplomaticStance.AtWar) { reason = Loc.Get("Already at war."); return false; }
            if (Signed(relation, kind)) { reason = Loc.Get("Already signed."); return false; }
            // An offer on a player's table is a question, not a signature. It blocks a second ask -
            // from either side, which is what stops a computer and a player asking each other in
            // circles - and it lapses on its own (AgreementReplyDays).
            if (OfferPending(campaign, relation))
            {
                reason = relation.AgreementOfferedBy == asking.Id
                    ? Loc.Get("They have not answered the last offer yet.")
                    : Loc.Get("They have an offer on your table; answer that one first.");
                return false;
            }
        }
        var since = campaign.ElapsedDays - (relation?.AgreementRefusedDay ?? -9999);
        if (since < campaign.Defines.AgreementRefusalDays)
        {
            reason = Loc.Format("They said no {0} day(s) ago; they will hear it again in {1}.",
                since, campaign.Defines.AgreementRefusalDays - since);
            return false;
        }
        var lapsed = LapseWait(campaign, relation, asking.Id);
        if (lapsed > 0)
        {
            reason = Loc.Format("Our last offer to them lapsed unanswered; it can be made again in {0} day(s).", lapsed);
            return false;
        }
        var busy = campaign.ElapsedDays - (relation?.LastActionDay ?? -30);
        if (busy < 14)
        {
            reason = Loc.Format("A mission to them is still under way: {0} day(s).", 14 - busy);
            return false;
        }
        return true;
    }

    internal static bool CanProposeQuiet(Campaign campaign, Nation asking, Nation asked, AgreementKind kind,
        bool preview = false)
    {
        if (campaign is null || asking is null || asked is null || asking == asked) return false;
        var relation = preview ? CampaignDiplomacy.Peek(campaign, asking.Id, asked.Id)
            : CampaignDiplomacy.Get(campaign, asking.Id, asked.Id);
        return CanProposeQuietWith(campaign, relation, kind) && LapseWait(campaign, relation, asking.Id) <= 0;
    }

    /// <summary>
    /// Days this asker still waits because its last offer lapsed unanswered, or 0. Read only for
    /// the country that asked: the one who let it lapse may still ask for itself.
    /// </summary>
    internal static int LapseWait(Campaign campaign, DiplomaticRelation relation, int askingId)
    {
        if (relation is null || relation.AgreementLapsedBy < 0 || relation.AgreementLapsedBy != askingId) return 0;
        var since = (long)campaign.ElapsedDays - relation.AgreementLapsedDay;
        var wait = Math.Clamp(campaign.Defines.AgreementLapseCooldownDays, 0, 3650);
        return since < wait ? (int)(wait - since) : 0;
    }

    /// <summary>
    /// The same answer for a caller that already holds the pair's relation (or knows there is
    /// none). The supply hedge asks this of every country with a surplus, and looking the same
    /// pair up three times - here, in the willingness, and in its own gate - was most of what
    /// that scan cost on a late save with sixty-four thousand relations.
    /// </summary>
    internal static bool CanProposeQuietWith(Campaign campaign, DiplomaticRelation relation, AgreementKind kind)
    {
        if (relation is not null)
        {
            if (relation.Stance == DiplomaticStance.AtWar || Signed(relation, kind)) return false;
            if (OfferPending(campaign, relation)) return false;
        }
        if (campaign.ElapsedDays - (relation?.AgreementRefusedDay ?? -9999) < campaign.Defines.AgreementRefusalDays) return false;
        if (campaign.ElapsedDays - (relation?.LastActionDay ?? -30) < 14) return false;
        return true;
    }

    /// <summary>The asked country's answer, as a number against <see cref="Needed"/>, and what it is made of.</summary>
    public static float Willingness(Campaign campaign, Nation asked, Nation asking, AgreementKind kind,
        Breakdown why = null, bool preview = false)
    {
        why?.Begin("Whether they would sign", "share");
        if (campaign is null || asked is null || asking is null) return 0f;
        var relation = preview ? CampaignDiplomacy.Peek(campaign, asked.Id, asking.Id)
            : CampaignDiplomacy.Get(campaign, asked.Id, asking.Id);
        return WillingnessWith(campaign, asked, asking, kind, relation, why);
    }

    /// <summary>
    /// The same sum over a relation the caller already looked up. Nothing here opens one:
    /// a read-only scan passes what <see cref="CampaignDiplomacy.Peek"/> gave it, null included.
    /// </summary>
    internal static float WillingnessWith(Campaign campaign, Nation asked, Nation asking, AgreementKind kind,
        DiplomaticRelation relation, Breakdown why = null)
    {
        var defines = campaign.Defines;

        var opinion = relation?.Opinion ?? 0f;
        var willingness = opinion / 100f;
        why?.Add("How they regard us", opinion / 100f);

        if (relation is { Stance: DiplomaticStance.Rival })
        {
            willingness -= defines.AgreementRivalPenalty;
            why?.Add("We are rivals", -defines.AgreementRivalPenalty);
        }

        var name = MathF.Min(defines.AgreementNotorietyCap, MathF.Max(0f, asking.Notoriety) * defines.AgreementNotorietyWeight);
        if (name > 0.0001f)
        {
            willingness -= name;
            why?.Add("Our notoriety", -name);
        }
        var prestige = PrestigeSystem.DiplomaticBonus(asking);
        if (prestige > 0.0001f)
        {
            willingness += prestige;
            why?.Add("Diplomatic prestige", prestige);
        }

        if (kind == AgreementKind.TradeAgreement)
        {
            // Trade already moving between them is the argument for writing it down: the
            // agreement makes the route cheaper, and the route is already there to be cheaper.
            var interest = asked.TradeDependenceOn(asking.Id) * defines.TradeAgreementTradeWeight;
            if (interest > 0.0001f)
            {
                willingness += interest;
                why?.Add("The trade already between us", interest);
            }
        }
        else
        {
            foreach (var war in Warfare.LiveWars(campaign))
            {
                if (war.Ended || !war.Involves(asked.Id) || war.Involves(asking.Id)) continue;
                willingness += defines.NonAggressionPactWarBonus;
                why?.Add("They are fighting somebody else", defines.NonAggressionPactWarBonus);
                break;
            }
        }
        if (!asked.IsHuman && AiTemper.Agreeableness(campaign) != 1f)
        {
            var dialled = AiTemper.Willing(campaign, willingness);
            why?.Add("Agreeableness setting", dialled - willingness);
            willingness = dialled;
        }
        return willingness;
    }

    public static float Needed(Campaign campaign, AgreementKind kind) =>
        kind == AgreementKind.TradeAgreement
            ? campaign.Defines.TradeAgreementWillingness
            : campaign.Defines.NonAggressionPactWillingness;

    /// <summary>
    /// Write it down between the two, with what that is worth to how each regards the other.
    ///
    /// The only writer of a trade agreement: the deal table, the button, a peace conference, a peace
    /// offer, an ultimatum and a union all come here, so the flag and its terms cannot part. Terms
    /// already in force are replaced (a renewal or a revision) without the opinion being bought twice.
    /// No terms means the ordinary ones - half the tariff off everything, for good.
    /// </summary>
    public static void Sign(Campaign campaign, DiplomaticRelation relation, AgreementKind kind, TradeTerms terms = null)
    {
        if (kind == AgreementKind.TradeAgreement)
        {
            var renewing = relation.TradeAgreement;
            var t = TradeTerms.Copy(terms) ?? TradeTerms.Legacy();
            if (TradeTerms.Sanitize(t, relation.A, relation.B).Length > 0) t = TradeTerms.Legacy();
            t.Renewal = false;
            t.SignedDay = campaign.ElapsedDays;
            t.EndsDay = t.Years > 0 ? (int)Math.Min(int.MaxValue, (long)campaign.ElapsedDays + 365L * t.Years) : -1;
            t.Delivered = 1f;
            t.ShortWeeks = 0;
            t.GuarantorShortWeeks = 0;
            t.RenewalOfferedDay = -9999;
            relation.Trade = t;
            relation.TradeAgreement = true;
            ForeignSway.NoteTie(campaign, relation.A, relation.B);
            if (!renewing)
            {
                OpinionSystem.Forget(campaign, relation, "cancelled_trade_agreement");
                OpinionSystem.Remember(campaign, relation, "trade_agreement");
            }
            // Counted for the bench (DealTally), never read by the world.
            DealTally.Count($"trade_terms.{(renewing ? "renewed" : "signed")}.preset.{(t.Preset is { Length: > 0 } p ? p : "custom")}");
            DealTally.Count($"trade_terms.{(renewing ? "renewed" : "signed")}.years.{t.Years}");
            if (!renewing)
            {
                if (t.HasGuarantee) DealTally.Count("trade_terms.signed.with_guarantee");
                if (t.GoodsA.Length > 0 || t.GoodsB.Length > 0) DealTally.Count("trade_terms.signed.with_goods_list");
            }
        }
        else
        {
            relation.NonAggressionPact = true;
            OpinionSystem.Remember(campaign, relation, "non_aggression_pact");
        }
        relation.LastActionDay = campaign.ElapsedDays;
        campaign.MarkStrategicChange();
    }

    /// <summary>How a trade agreement came to an end, which decides what it costs and whom.</summary>
    public enum TradeEnd { Cancelled, Sanctioned, Expired }

    /// <summary>What walking out of the trade agreement in force would cost this country now.</summary>
    public readonly record struct TradeExitCost(bool Free, string Opinion, float Scale, float Notoriety);

    public static TradeExitCost ExitCost(Campaign campaign, DiplomaticRelation relation, int issuerId)
    {
        var t = TradeTerms.Of(relation);
        if (t is null) return new(true, "", 0f, 0f);
        var partnerId = relation.Other(issuerId);
        // They did not deliver what they promised: the one who was let down owes nothing.
        if (t.HasGuarantee && t.GuarantorId == partnerId &&
            t.ShortWeeks >= TradeTermsCatalog.FreeExitWeeks(campaign.Defines))
            return new(true, "", 0f, 0f);
        var notoriety = 0f;
        if (t.HasGuarantee && t.GuarantorId == issuerId && t.TryGuaranteeGood(out var good) &&
            campaign.NationById(partnerId) is { } partner && partner.Market.TryGetValue(good, out var q) && q.IsShortage)
            notoriety = MathF.Max(0f, campaign.Defines.TradeGuaranteeBreakNotoriety);
        if (t.EndsDay < 0) return new(false, "cancelled_trade_agreement", 1f, notoriety);
        var span = Math.Max(1, t.EndsDay - t.SignedDay);
        var left = M.Clamp01((t.EndsDay - campaign.ElapsedDays) / (float)span);
        return new(false, TradeTermsCatalog.Spec.ExitOpinion,
            MathF.Max(TradeTermsCatalog.BreakOpinionMin(campaign.Defines), left), notoriety);
    }

    /// <summary>
    /// The only way a trade agreement ends. A cancellation pays the exit cost above; a sanction and
    /// an expiry cost nobody anything - the first is the organisation's act, the second is the term
    /// doing what it said. Either way the opinion the agreement bought goes with it.
    /// </summary>
    public static void End(Campaign campaign, DiplomaticRelation relation, TradeEnd reason, int issuerId = -1)
    {
        if (campaign is null || relation is null || !relation.TradeAgreement && relation.Trade is null) return;
        if (reason == TradeEnd.Cancelled && issuerId >= 0)
        {
            var cost = ExitCost(campaign, relation, issuerId);
            if (!cost.Free && cost.Opinion.Length > 0) OpinionSystem.Remember(campaign, relation, cost.Opinion, cost.Scale);
            if (campaign.NationById(issuerId) is { } issuer)
            {
                if (cost.Notoriety > 0f) issuer.Notoriety += cost.Notoriety;
                if (!cost.Free) PrestigeSystem.Adjust(issuer, -12f);
            }
            DealTally.Count(cost.Free ? "trade_terms.exit.free" : "trade_terms.exit.paid");
        }
        else DealTally.Count("trade_terms.end." + reason.ToString().ToLowerInvariant());
        relation.TradeAgreement = false;
        relation.Trade = null;
        OpinionSystem.Forget(campaign, relation, "trade_agreement");
        relation.LastActionDay = campaign.ElapsedDays;
        if (reason == TradeEnd.Expired) campaign.Chronicle.Record(campaign, "trade_agreement_expired", relation.A, relation.B);
        campaign.MarkStrategicChange();
    }

    /// <summary>Whether an offer is still on this tie, from either side.</summary>
    public static bool OfferPending(Campaign campaign, DiplomaticRelation relation) =>
        campaign is not null && relation is not null && relation.AgreementOfferedBy >= 0 &&
        campaign.ElapsedDays - relation.AgreementOfferedDay < Math.Max(1, campaign.Defines.AgreementReplyDays);

    /// <summary>The offer one country has on another's table, if it is still waiting.</summary>
    public static bool OfferedBy(Campaign campaign, Nation asked, int proposerId, out AgreementKind kind)
    {
        kind = AgreementKind.TradeAgreement;
        if (campaign is null || asked is null) return false;
        var relation = CampaignDiplomacy.Peek(campaign, asked.Id, proposerId);
        if (relation is null || relation.AgreementOfferedBy != proposerId) return false;
        if (!OfferPending(campaign, relation)) return false;
        kind = relation.AgreementOfferedKind;
        return true;
    }

    /// <summary>The offers waiting on this country's table, oldest first.</summary>
    public static List<(Nation Proposer, AgreementKind Kind)> OfferedTo(Campaign campaign, Nation asked)
    {
        var found = new List<(Nation, AgreementKind)>();
        if (campaign is null || asked is null) return found;
        foreach (var relation in campaign.Relations.Values)
        {
            if (relation.A != asked.Id && relation.B != asked.Id) continue;
            var proposerId = relation.AgreementOfferedBy;
            if (proposerId < 0 || proposerId == asked.Id) continue;
            if (!OfferPending(campaign, relation)) continue;
            var proposer = campaign.NationById(proposerId);
            if (proposer is null) continue;
            found.Add((proposer, relation.AgreementOfferedKind));
        }
        return found;
    }

    /// <summary>
    /// Answer one. Accepting is the player's own signature, so it is the same <see cref="Sign"/>
    /// the computer would have made - after checking the tie is still askable at all, since they
    /// may have gone to war with each other while the offer sat there.
    /// </summary>
    public static AgreementResult Answer(Campaign campaign, Nation answering, int proposerId, bool accept,
        out string outcome)
    {
        outcome = "";
        if (!OfferedBy(campaign, answering, proposerId, out var kind))
        {
            outcome = Loc.Get("They have not offered anything.");
            return AgreementResult.NotAsked;
        }
        var relation = CampaignDiplomacy.Get(campaign, answering.Id, proposerId);
        var offeredTerms = relation.AgreementOfferedTrade;
        relation.AgreementOfferedBy = -1;
        relation.AgreementOfferedKind = AgreementKind.TradeAgreement;
        relation.AgreementOfferedDay = -9999;
        relation.AgreementOfferedTrade = null;
        relation.LastActionDay = campaign.ElapsedDays;

        var proposer = campaign.NationById(proposerId);
        var name = kind == AgreementKind.TradeAgreement ? Loc.Get("trade agreement") : Loc.Get("non-aggression pact");
        if (!accept)
        {
            // A refusal, not a grudge: asking is not an insult. It does buy the asker the same
            // silence a refusal always buys it.
            relation.AgreementRefusedDay = campaign.ElapsedDays;
            campaign.MarkStrategicChange();
            outcome = Loc.Format("{0} declined the {1}.", answering.DisplayName, name);
            DiagnosticLogs.Write("simulation",
                $"AGREEMENT_REFUSED by={answering.Tag} from={proposer?.Tag} kind={kind} day={campaign.ElapsedDays}");
            return AgreementResult.Refused;
        }

        if (relation.Stance == DiplomaticStance.AtWar || Signed(relation, kind))
        {
            campaign.MarkStrategicChange();
            outcome = Loc.Get("The offer no longer stands.");
            return AgreementResult.NotAllowed;
        }
        Sign(campaign, relation, kind, kind == AgreementKind.TradeAgreement ? offeredTerms : null);
        outcome = Loc.Format("{0} signed the {1}.", answering.DisplayName, name);
        DiagnosticLogs.Write("simulation",
            $"AGREEMENT_SIGNED by={answering.Tag} with={proposer?.Tag} kind={kind} day={campaign.ElapsedDays}");
        return AgreementResult.Signed;
    }

    /// <summary>Let the unanswered ones lapse. A lapsed offer is not a refusal and costs nobody anything.</summary>
    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    // The campaign runs these passes consecutively with no commands in between. Guarantee
    // expiry only clears request fields. Collect offers AND both forms of trade here, in
    // ledger order, but wait until every guarantee is settled before expiring any offer.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, List<DiplomaticRelation>>
        AgreementScratch = new();

    internal static IEnumerable<int> TickWithGuarantees(Campaign campaign, AllianceReviewBatch batch = null)
    {
        if (batch?.Current == true)
        {
            foreach (var step in batch.ExpireGuarantees()) yield return step;
            foreach (var step in TickStages(campaign, batch.Agreements)) yield return step;
            yield break;
        }
        var candidates = AgreementScratch.GetOrCreateValue(campaign);
        candidates.Clear();
        try
        {
            foreach (var step in Guarantee.TickStages(campaign, candidates)) yield return step;
            foreach (var step in TickStages(campaign, candidates)) yield return step;
        }
        finally { candidates.Clear(); }
    }

    /// <summary>Standalone calls review all offers independently of the guarantee pass.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign) => TickStages(campaign, null);

    private static IEnumerable<int> TickStages(Campaign campaign, IEnumerable<DiplomaticRelation> candidates)
    {
        if (campaign is null) yield break;
        var scanned = 0;
        foreach (var relation in candidates ?? campaign.Relations.Values)
        {
            if (++scanned % 512 == 0) yield return 0;
            if (relation.AgreementOfferedBy < 0) continue;
            if (OfferPending(campaign, relation)) continue;
            // Not a refusal, so no grudge and no refusal date - but the same asker does not put
            // the same question on the table again the next morning.
            if (campaign.Defines.AgreementLapseCooldownDays > 0)
            {
                relation.AgreementLapsedBy = relation.AgreementOfferedBy;
                relation.AgreementLapsedDay = campaign.ElapsedDays;
            }
            relation.AgreementOfferedBy = -1;
            relation.AgreementOfferedKind = AgreementKind.TradeAgreement;
            relation.AgreementOfferedDay = -9999;
            relation.AgreementOfferedTrade = null;
        }
        // Offers that waited before a player set a standing answer (DealAnswer).
        foreach (var step in DealAnswer.TickAgreements(campaign))
        {
            // A standing answer can sign terms or wake another pair. Use the resulting
            // ledger, including any newly created relationships, after even one answer.
            candidates = null;
            yield return step;
        }
        foreach (var step in TradeTermsLifecycle.TickStages(campaign, candidates)) yield return step;
    }

    /// <summary>What an aid package from this country to that one would be worth, or zero if it cannot be sent.</summary>
    public static float AidAmount(Campaign campaign, Nation giving, Nation receiving, out string reason, bool preview = false)
    {
        reason = "";
        if (campaign is null || giving is null || receiving is null || giving == receiving)
        {
            reason = Loc.Get("Invalid target.");
            return 0f;
        }
        var relation = preview ? CampaignDiplomacy.Peek(campaign, giving.Id, receiving.Id)
            : CampaignDiplomacy.Get(campaign, giving.Id, receiving.Id);
        if (relation is { Stance: DiplomaticStance.AtWar }) { reason = Loc.Get("Already at war."); return 0f; }
        var since = campaign.ElapsedDays - (relation?.AidSentDay ?? -9999);
        if (since < campaign.Defines.AidIntervalDays)
        {
            reason = Loc.Format("The last package arrived {0} day(s) ago; the next can go in {1}.",
                since, campaign.Defines.AidIntervalDays - since);
            return 0f;
        }
        var amount = MathF.Min(receiving.Gdp * campaign.Defines.AidShareOfRecipientGdp,
            MathF.Max(0f, giving.Treasury) * campaign.Defines.AidMaxShareOfTreasury);
        if (amount < 0.01f)
        {
            reason = Loc.Get("The treasury cannot spare a package worth sending.");
            return 0f;
        }
        return amount;
    }
}

/// <summary>Ask for a trade agreement or a non-aggression pact. Answered on the spot.</summary>
public sealed class ProposeAgreementCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public AgreementKind Kind { get; init; }
    /// <summary>
    /// The trade terms asked for (A is the lower country id), or null for the ordinary ones. The
    /// button on a country page sends none; "Terms..." and the computer's composer send their own.
    /// </summary>
    public TradeTerms Trade { get; init; }

    public AgreementResult Result { get; private set; } = AgreementResult.NotAsked;
    public string Reason { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var asking = campaign.NationById(IssuerId);
        var asked = campaign.NationById(TargetId);
        if (!AgreementSystem.CanPropose(campaign, asking, asked, Kind, out var refusal))
        {
            Result = AgreementResult.NotAllowed;
            Reason = refusal;
            Tally(asking, asked);
            return;
        }
        if (Kind == AgreementKind.TradeAgreement)
        {
            ApplyTrade(campaign, asking, asked);
            Tally(asking, asked);
            return;
        }
        var relation = CampaignDiplomacy.Get(campaign, IssuerId, TargetId);
        // A player signs for themselves. The offer is put on their table and waits, and this
        // command's one action is spent either way - the same turn an offer to a computer costs.
        if (asked.IsHuman)
        {
            relation.AgreementOfferedBy = IssuerId;
            relation.AgreementOfferedKind = Kind;
            relation.AgreementOfferedDay = campaign.ElapsedDays;
            relation.LastActionDay = campaign.ElapsedDays;
            campaign.MarkStrategicChange();
            Result = AgreementResult.Offered;
            Reason = Loc.Format("{0} will consider it.", asked.DisplayName);
            DiagnosticLogs.Write("simulation",
                $"AGREEMENT_OFFER from={asking.Tag} to={asked.Tag} kind={Kind} day={campaign.ElapsedDays}");
            // The player's standing answer, if one is set, answers at once - as a deal paper's does.
            var ruled = DealAnswer.AnswerAgreementByRule(campaign, asked, asking, Kind, out var answer);
            if (ruled != AgreementResult.Offered)
            {
                Result = ruled;
                Reason = answer;
            }
            Tally(asking, asked);
            return;
        }
        if (DealAnswer.GovernmentSignsAgreement(campaign, asked, asking, Kind))
        {
            AgreementSystem.Sign(campaign, relation, Kind);
            Result = AgreementResult.Signed;
            Tally(asking, asked);
            return;
        }
        // Asked and refused: remembered as a date rather than a grudge. Asking is not an insult.
        relation.AgreementRefusedDay = campaign.ElapsedDays;
        relation.LastActionDay = campaign.ElapsedDays;
        Result = AgreementResult.Refused;
        Tally(asking, asked);
    }

    /// <summary>
    /// The trade agreement button is a deal with one term: the same terms, valued by the same count
    /// (TradeTermsValue) and answered by the same <see cref="DealAnswer.Decide(Campaign, Nation, Nation, Ultimatum.Deal, Ultimatum.DealAssessment)"/>
    /// the deal table uses, so the button and the table cannot give two answers to one question.
    /// </summary>
    private void ApplyTrade(Campaign campaign, Nation asking, Nation asked)
    {
        var terms = Trade is null ? TradeTermsCatalog.Ordinary(campaign, asking, asked) : TradeTerms.Copy(Trade);
        terms.Renewal = false;
        var problem = TradeTerms.Sanitize(terms, Math.Min(asking.Id, asked.Id), Math.Max(asking.Id, asked.Id));
        if (problem.Length > 0)
        {
            Result = AgreementResult.NotAllowed;
            Reason = problem;
            return;
        }
        var relation = CampaignDiplomacy.Get(campaign, IssuerId, TargetId);
        if (asked.IsHuman)
        {
            relation.AgreementOfferedBy = IssuerId;
            relation.AgreementOfferedKind = Kind;
            relation.AgreementOfferedDay = campaign.ElapsedDays;
            relation.AgreementOfferedTrade = terms;
            relation.LastActionDay = campaign.ElapsedDays;
            campaign.MarkStrategicChange();
            Result = AgreementResult.Offered;
            Reason = Loc.Format("{0} will consider it.", asked.DisplayName);
            DiagnosticLogs.Write("simulation",
                $"AGREEMENT_OFFER from={asking.Tag} to={asked.Tag} kind={Kind} day={campaign.ElapsedDays}");
            var ruled = DealAnswer.AnswerAgreementByRule(campaign, asked, asking, Kind, out var answer);
            if (ruled != AgreementResult.Offered)
            {
                Result = ruled;
                Reason = answer;
            }
            return;
        }
        var signs = DealAnswer.GovernmentSignsTrade(campaign, asked, asking, terms, out var assessment);
        // A table that cannot be laid for a reason of its own (say, at war) is not a refusal.
        if (!signs && !assessment.Valid && Ultimatum.CanOfferDeal(campaign, asking, asked, out _))
        {
            Result = AgreementResult.NotAllowed;
            Reason = assessment.Reason;
            return;
        }
        if (signs)
        {
            AgreementSystem.Sign(campaign, relation, Kind, terms);
            Result = AgreementResult.Signed;
            return;
        }
        relation.AgreementRefusedDay = campaign.ElapsedDays;
        relation.LastActionDay = campaign.ElapsedDays;
        Result = AgreementResult.Refused;
        Reason = assessment.Valid ? assessment.Reason : Loc.Format("{0} declined the {1}.", asked.DisplayName, Loc.Get("trade agreement"));
    }

    // Counted for the bench (DealTally), never read by the world.
    private void Tally(Nation asking, Nation asked) =>
        DealTally.Count($"agreement.{Kind}.{DealTally.Seat(asking)}>{DealTally.Seat(asked)}.{Result}");
}

/// <summary>Answer an offer that is on your table. Nothing is signed until somebody says yes.</summary>
public sealed class AnswerAgreementCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public bool Accept { get; init; }

    public AgreementResult Result { get; private set; } = AgreementResult.NotAsked;
    public string Reason { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var answering = campaign.NationById(IssuerId);
        if (answering is null || campaign.NationById(TargetId) is null) return;
        Result = AgreementSystem.Answer(campaign, answering, TargetId, Accept, out var outcome);
        Reason = outcome;
    }
}

/// <summary>End a trade agreement or break a non-aggression pact. Always possible, never free.</summary>
public sealed class CancelAgreementCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public AgreementKind Kind { get; init; }

    public bool Cancelled { get; private set; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var issuer = campaign.NationById(IssuerId);
        if (issuer is null || campaign.NationById(TargetId) is null) return;
        var relation = CampaignDiplomacy.Get(campaign, IssuerId, TargetId);
        if (!AgreementSystem.Signed(relation, Kind)) return;
        if (Kind == AgreementKind.TradeAgreement)
            AgreementSystem.End(campaign, relation, AgreementSystem.TradeEnd.Cancelled, IssuerId);
        else
        {
            relation.NonAggressionPact = false;
            OpinionSystem.Forget(campaign, relation, "non_aggression_pact");
            OpinionSystem.Remember(campaign, relation, "broke_non_aggression_pact");
            issuer.Notoriety += campaign.Defines.NonAggressionPactBreakNotoriety;
            PrestigeSystem.Adjust(issuer, -12f);
        }
        relation.LastActionDay = campaign.ElapsedDays;
        Cancelled = true;
        DealTally.Count($"agreement.{Kind}.{DealTally.Seat(issuer)}.cancelled");
        campaign.MarkStrategicChange();
    }
}

/// <summary>Send a package of money from the treasury, for goodwill.</summary>
public sealed class SendAidCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }

    public float Sent { get; private set; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var giving = campaign.NationById(IssuerId);
        var receiving = campaign.NationById(TargetId);
        var amount = AgreementSystem.AidAmount(campaign, giving, receiving, out _);
        if (amount <= 0f) return;
        var relation = CampaignDiplomacy.Get(campaign, IssuerId, TargetId);
        giving.Treasury -= amount;
        receiving.Treasury += amount;
        // A full package - a hundredth of what the country makes in a year - is the whole of
        // the modifier; a package the giver could only half afford is half of it.
        var full = MathF.Max(0.0001f, receiving.Gdp * campaign.Defines.AidShareOfRecipientGdp);
        OpinionSystem.Remember(campaign, relation, "economic_aid", MathF.Min(1f, amount / full));
        relation.AidSentDay = campaign.ElapsedDays;
        // Aid is remembered on the giver's stake in the receiver: part of its passive presence (II.3.2).
        ForeignSway.NoteAid(campaign, giving, receiving, amount);
        Sent = amount;
        campaign.Chronicle.Record(campaign, "aid_sent", IssuerId, TargetId);
        campaign.MarkStrategicChange();
    }
}
