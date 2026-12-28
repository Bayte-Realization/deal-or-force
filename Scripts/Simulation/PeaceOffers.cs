using System.Collections.Generic;
using System.Linq;

namespace DealOrForce.Simulation;

/// <summary>
/// A settlement one government has put to another and is waiting on.
///
/// Until now the AI simply refused to talk to a person: the negotiation step began with
/// "if the other side is human, return", so a player's war could only ever end when the
/// player ended it. A country losing to a player fought to the last division without once
/// asking to stop, and a country beating a player annexed nothing and said nothing, because
/// the one thing it knew how to do - sign a treaty on the spot - is not a thing you may do
/// to somebody who is sitting there.
///
/// So it makes an offer instead. The AI writes exactly the same settlement it would have
/// imposed on another AI, and the player is shown it and answers. Nothing is signed until
/// they do; an unanswered offer lapses, which is a refusal that costs nobody a decision.
///
/// The offer lives on the war rather than in a queue of its own, because that is where its
/// lifetime already is: a war that ends takes its offer with it, and a save that restores a
/// war restores what was on the table when it was written.
/// </summary>
public static class PeaceOffers
{
    /// <summary>How long a government waits for an answer before withdrawing the offer.</summary>
    public const int OfferStandsForDays = 60;

    /// <summary>The authority and pending-offer guard shared by execution and the conference preview.</summary>
    public static string DeliveryBlockReason(Campaign campaign, StrategicWar war, Nation proposer, Nation opponent) =>
        DeliveryBlockReason(campaign, war, proposer, opponent, null);

    /// <summary>
    /// The same, knowing the paper. A separate peace is addressed to one country - the one leaving,
    /// or the leader of the side it leaves - and takes out of the war only that country and the
    /// dependencies a computer plays that came in on its orders. Its own rules keep it off a person who
    /// is not at the table: such a dependency stays (SeparatePeace.Bloc), and such a country's ground
    /// cannot be written in (SeparatePeace.BlockReason). So the whole-war rule against settling over a
    /// human ally's head is not needed here.
    /// </summary>
    public static string DeliveryBlockReason(Campaign campaign, StrategicWar war, Nation proposer, Nation opponent,
        PeaceDemand demand)
    {
        if (campaign is null || war is null || war.Ended || proposer is null || opponent is null)
            return Loc.Get("There is no war to end");
        if (demand is { IsSeparate: true })
        {
            if (SeparatePeace.Counterparty(campaign, war, demand)?.Id != opponent.Id)
                return Loc.Get("A separate peace is put to the country leaving, or to the leader of the side it leaves.");
            if (opponent.IsHuman && (war.PendingOffer is not null || war.PendingOfferFromId >= 0))
                return Loc.Get("The offer cannot bypass a human coalition member or replace a pending offer.");
            return "";
        }
        if (!CanAddress(campaign, war, proposer, opponent) ||
            (opponent.IsHuman && (war.PendingOffer is not null || war.PendingOfferFromId >= 0)))
            return Loc.Get("The offer cannot bypass a human coalition member or replace a pending offer.");
        return "";
    }

    /// <summary>
    /// Put a settlement to the other side. Against another AI that is the same act as
    /// signing it, because both answers are computed here; against a person it is left on
    /// the table with the reasoning attached.
    /// </summary>
    public static bool Put(Campaign campaign, StrategicWar war, Nation proposer, Nation opponent,
        PeaceDemand demand)
    {
        if (campaign is null || war is null || war.Ended || proposer is null || opponent is null) return false;
        if (demand is null || demand.ProposerId != proposer.Id || demand.WarId != war.Id) return false;
        if (DeliveryBlockReason(campaign, war, proposer, opponent, demand).Length > 0) return false;
        if (!opponent.IsHuman) return PeaceConference.Resolve(campaign, war, demand);
        if (PeaceConference.BlockReason(campaign, war, demand, out var rounded).Length > 0) return false;

        // Store the same whole-region border that validation priced and acceptance will
        // transfer. The recipient's map and written summary read this saved offer.
        if (!proposer.IsHuman && ToPlayerBlockReason(campaign, war, true, rounded, PeaceTerms.WhitePeace).Length > 0)
            return false;
        war.PendingOffer = rounded;
        war.PendingOfferIsWritten = true;
        war.PendingOfferFromId = proposer.Id;
        war.PendingOfferDay = campaign.ElapsedDays;
        war.PendingOfferExpiresDay = campaign.ElapsedDays + OfferStandsForDays;
        war.LastPeaceProposalDay = campaign.ElapsedDays;
        if (!proposer.IsHuman) war.LastOfferToPlayerDay = campaign.ElapsedDays;
        war.LastNegotiation = demand.IsSeparate
            ? Loc.Format("{0} has put a separate peace to you", proposer.DisplayName)
            : Loc.Format("peace_offer.title", proposer.DisplayName);
        campaign.MarkStrategicChange();
        return true;
    }

    /// <summary>The same, for the terms that come off a menu rather than off the map.</summary>
    public static bool Put(Campaign campaign, StrategicWar war, Nation proposer, Nation opponent,
        PeaceTerms terms)
    {
        if (campaign is null || war is null || war.Ended || proposer is null || opponent is null) return false;
        if (DeliveryBlockReason(campaign, war, proposer, opponent).Length > 0) return false;
        if (!opponent.IsHuman)
        {
            PeaceNegotiation.Resolve(campaign, war, proposer.Id, terms);
            return war.Ended;
        }
        if (PeaceNegotiation.HardBlockReason(campaign, war, proposer.Id, terms).Length > 0) return false;
        if (!proposer.IsHuman && ToPlayerBlockReason(campaign, war, false, null, terms).Length > 0) return false;
        war.PendingOffer = null;
        war.PendingOfferIsWritten = false;
        war.PendingOfferTerms = terms;
        war.PendingOfferFromId = proposer.Id;
        war.PendingOfferDay = campaign.ElapsedDays;
        war.PendingOfferExpiresDay = campaign.ElapsedDays + OfferStandsForDays;
        war.LastPeaceProposalDay = campaign.ElapsedDays;
        if (!proposer.IsHuman) war.LastOfferToPlayerDay = campaign.ElapsedDays;
        war.LastNegotiation = Loc.Format("peace_offer.title", proposer.DisplayName);
        campaign.MarkStrategicChange();
        return true;
    }

    /// <summary>
    /// Why a computer government may not put this settlement to a player in this war today,
    /// or "" when it may.
    ///
    /// Players complained, rightly, of being pestered: a war against a weaker neighbour
    /// produced a letter every few weeks, each one the same terms on a new sheet of paper,
    /// because the proposer's own interval (AiPeaceProposalInterval) restarts at every
    /// refusal and its war score sends it back to the table the moment that runs out. Two
    /// computer governments never notice, because their offers are answered in the same
    /// step; a person has to stop and read every one. So, for a player and only for a
    /// player, two rules on top of the proposer's own:
    ///
    /// - one offer per AiPeaceOfferToPlayerIntervalDays per war, counted from the last offer
    ///   delivered and from the last one refused or left to lapse, whichever is later;
    /// - after a refusal, the next offer has to be materially different from the refused one
    ///   (MateriallyDifferent) - other terms, or a border that has moved - unless
    ///   AiPeaceOfferRepeatRefusedDays have passed, by which time the war may have changed
    ///   enough that asking the same thing again is a fair question.
    ///
    /// Nothing here touches what an offer says, only whether it is sent; the same rules hold
    /// for every country, and a war between two computer governments never reaches here.
    /// </summary>
    public static string ToPlayerBlockReason(Campaign campaign, StrategicWar war, bool written,
        PeaceDemand demand, PeaceTerms terms)
    {
        if (campaign is null || war is null) return Loc.Get("There is no war to end");
        var defines = campaign.Defines;
        var today = campaign.ElapsedDays;
        var lastAsked = System.Math.Max(war.LastOfferToPlayerDay, war.RefusedOfferDay);
        if (lastAsked >= 0 && today - lastAsked < System.Math.Max(0, defines.AiPeaceOfferToPlayerIntervalDays))
            return "interval";
        if (defines is { ForcePeaceOnTotalOccupationOrFullScore: true })
        {
            var att = campaign.NationById(war.AttackerId);
            var def = campaign.NationById(war.DefenderId);
            if ((System.Math.Abs(war.WarScore) >= 99.5f && (!war.CivilConflict || war.Stalled)) ||
                (att is not null && PeaceNegotiation.IsTotallyOccupiedInWar(campaign, war, att)) ||
                (def is not null && PeaceNegotiation.IsTotallyOccupiedInWar(campaign, war, def)))
                return "";
        }
        if (war.RefusedOfferDay >= 0 &&
            !MateriallyDifferent(war.RefusedOfferWasWritten, war.RefusedOffer, war.RefusedOfferTerms,
                written, demand, terms, defines.AiPeaceOfferMaterialProvinceShare) &&
            (defines.AiPeaceOfferRepeatRefusedDays <= 0 || today - war.RefusedOfferDay < defines.AiPeaceOfferRepeatRefusedDays))
            return "already refused";
        return "";
    }

    /// <summary>
    /// Whether a new offer is a different offer from a refused one, as the person reading it
    /// would judge it. A standing term against a written settlement, or one standing term
    /// against another, is always different. Two written settlements are the same paper
    /// unless something in the package changed - the beneficiary, a released country instead
    /// of an annexation, an indemnity, a trade treaty, disarmament, the humiliation, the long
    /// truce, the subject arrangement or a counteroffer - or the ground changed by at least
    /// the given share of the larger of the two province lists. Compare each direction of
    /// transfer independently so a large demand cannot hide a new territorial concession.
    /// </summary>
    public static bool MateriallyDifferent(bool refusedWritten, PeaceDemand refused, PeaceTerms refusedTerms,
        bool written, PeaceDemand offer, PeaceTerms terms, float provinceShare)
    {
        if (refusedWritten != written) return true;
        if (!written) return refusedTerms != terms;
        if (refused is null || offer is null) return (refused is null) != (offer is null);
        if (!SameSettlement(refused, offer) || !SameCounteroffer(refused, offer)) return true;
        return LandChanged(refused.Provinces, offer.Provinces, provinceShare) ||
               LandChanged(refused.OfferProvinces, offer.OfferProvinces, provinceShare);
    }

    private static bool SameSettlement(PeaceDemand a, PeaceDemand b) =>
        a.SeparateMemberId == b.SeparateMemberId && a.SwitchSides == b.SwitchSides &&
        a.BeneficiaryId == b.BeneficiaryId && a.ReleaseRegions == b.ReleaseRegions &&
        (a.Subjugate ?? "") == (b.Subjugate ?? "") && SameTerms(a, b);

    private static bool SameTerms(PeaceDemand a, PeaceDemand b) =>
        a.Reparations == b.Reparations && a.TradeConcessions == b.TradeConcessions &&
        a.Demilitarise == b.Demilitarise && a.Humiliate == b.Humiliate && a.LongTruce == b.LongTruce;

    private static bool SameCounteroffer(PeaceDemand a, PeaceDemand b) =>
        a.OfferReparations == b.OfferReparations && a.OfferTradeConcessions == b.OfferTradeConcessions &&
        a.OfferDemilitarise == b.OfferDemilitarise && a.OfferDropClaims == b.OfferDropClaims &&
        a.OfferLongTruce == b.OfferLongTruce;

    private static bool LandChanged(HashSet<int> refused, HashSet<int> offer, float provinceShare)
    {
        var changed = 0;
        foreach (var province in offer)
            if (!refused.Contains(province)) changed++;
        foreach (var province in refused)
            if (!offer.Contains(province)) changed++;
        if (changed == 0) return false;
        var larger = System.Math.Max(refused.Count, offer.Count);
        var needed = System.Math.Max(1, (int)System.Math.Ceiling(System.Math.Max(0f, provinceShare) * larger));
        return changed >= needed;
    }

    /// <summary>
    /// Keep the offer a player has just refused or let lapse, so that the next one must be a
    /// different offer (ToPlayerBlockReason). Only an offer a computer government made is
    /// remembered: what one player says to another is between them.
    /// </summary>
    private static void RememberRefusal(Campaign campaign, StrategicWar war, int proposerId, bool written,
        PeaceDemand demand, PeaceTerms terms)
    {
        if (campaign?.NationById(proposerId) is not { IsHuman: false }) return;
        war.RefusedOfferDay = campaign.ElapsedDays;
        war.RefusedOfferWasWritten = written;
        war.RefusedOfferTerms = written ? PeaceTerms.WhitePeace : terms;
        war.RefusedOffer = written ? demand : null;
    }

    /// <summary>Whether this war is waiting on an answer from this country.</summary>
    public static bool AwaitingAnswer(StrategicWar war, int nationId) =>
        war is { Ended: false } && war.PendingOfferFromId >= 0 &&
        (war.PendingOfferIsWritten && war.PendingOffer is { IsSeparate: true } separate
            ? Addressee(war, separate) == nationId
            : war.Opposes(war.PendingOfferFromId, nationId));

    /// <summary>
    /// Who answers a separate peace: the country leaving, when the other side wrote it; the leader of
    /// the side it leaves, when the country leaving wrote it. -1 when it has left already.
    /// </summary>
    public static int Addressee(StrategicWar war, PeaceDemand separate)
    {
        if (war is null || separate is not { IsSeparate: true } || !war.Involves(separate.SeparateMemberId)) return -1;
        return separate.ProposerId == separate.SeparateMemberId
            ? war.EnemyLeaderOf(separate.SeparateMemberId)
            : separate.SeparateMemberId;
    }

    // The current offer has one recipient, not a multilateral consent ballot.
    // Do not let AI settle over a human coalition ally's head. Such coalitions
    // can still be settled manually; a full shared approval UI is separate work.
    private static bool CanAddress(Campaign campaign, StrategicWar war, Nation proposer, Nation opponent) =>
        war.Opposes(proposer.Id, opponent.Id) && !campaign.Nations.Any(nation =>
            nation.IsHuman && war.Involves(nation.Id) && nation.Id != proposer.Id && nation.Id != opponent.Id);

    /// <summary>Every offer waiting on this country, in the order they were made.</summary>
    public static List<StrategicWar> AwaitingAnswer(Campaign campaign, int nationId)
    {
        var waiting = new List<StrategicWar>();
        if (campaign is null) return waiting;
        foreach (var war in Warfare.OpenWars(campaign))
            if (AwaitingAnswer(war, nationId))
                waiting.Add(war);
        waiting.Sort((left, right) => left.PendingOfferDay.CompareTo(right.PendingOfferDay));
        return waiting;
    }

    private static string ProposerName(Campaign campaign, StrategicWar war) =>
        campaign?.NationById(war.PendingOfferFromId)?.DisplayName ?? Loc.Get("The other side");

    /// <summary>Presentation only: country names do not need a locale-specific verb agreement.</summary>
    public static string Title(Campaign campaign, StrategicWar war) =>
        Loc.Format(war.PendingOfferIsWritten && war.PendingOffer is { IsSeparate: true }
            ? "peace_offer.title_separate" : "peace_offer.title", ProposerName(campaign, war));

    public static string Deadline(Campaign campaign, StrategicWar war, int waitingCount)
    {
        var days = System.Math.Max(0, war.PendingOfferExpiresDay - campaign.ElapsedDays);
        return waitingCount > 1 ? Loc.Format("peace_offer.deadline_queue", days, waitingCount - 1)
            : Loc.Format("peace_offer.deadline", days);
    }

    /// <summary>
    /// What is being asked for, in the words a foreign minister would use. Regions rather
    /// than province counts, because "eleven provinces" is a number and "Donetsk and most of
    /// Luhansk" is a decision.
    /// </summary>
    public static string Describe(Campaign campaign, StrategicWar war) =>
        DescribeTerms(campaign, war, war?.PendingOffer, "");

    /// <summary>The open letter already has a title. Put exact transfers first and list the other terms once.</summary>
    internal static string DescribeForSigning(Campaign campaign, StrategicWar war, PeaceOutcome outcome)
    {
        if (campaign is null || war is null || war.PendingOfferFromId < 0) return "";
        var details = outcome?.Describe(campaign, campaign.Player, int.MaxValue, out _) ?? "";
        if (war.PendingOfferIsWritten)
            return DescribeTerms(campaign, war, outcome?.Signed ?? war.PendingOffer, details);
        var terms = StandingTerms(campaign, war, war.PendingOfferFromId, war.PendingOfferTerms);
        return details.Length > 0 ? details + "\n" + terms : terms;
    }

    internal static string StandingTerms(Campaign campaign, StrategicWar war, int proposerId, PeaceTerms terms)
    {
        if (terms == PeaceTerms.Ceasefire && !campaign.FeatureEnabled("land_arrangements"))
            return Loc.Get("peace.outcome.ceasefire_return");
        var note = StandingNote(campaign, war, proposerId, terms);
        if (terms is PeaceTerms.Capitulate or PeaceTerms.EnforceDemands or PeaceTerms.EnforceWarGoal)
            note = (note.Length > 0 ? note + " " : "") +
                Loc.Format("peace.outcome.secured", campaign.Defines.OccupationSecureThreshold);
        var description = PeaceNegotiation.Description(terms);
        return note.Length > 0 ? description + "\n" + note : description;
    }

    private static string StandingNote(Campaign campaign, StrategicWar war, int proposerId, PeaceTerms terms) => terms switch
    {
        PeaceTerms.Ceasefire => Loc.Get("peace.outcome.freeze"),
        PeaceTerms.FieldVictory => Loc.Format("peace.offer.field_winner", campaign.NationById(proposerId)?.DisplayName ?? Loc.Get("Unknown")),
        PeaceTerms.StatusQuo => Loc.Get(campaign.Defines.PeaceWholeRegions
            ? "peace.outcome.status_region" : "peace.outcome.status_province"),
        PeaceTerms.Capitulate => Loc.Format("peace.outcome.surrender", campaign.NationById(proposerId)?.DisplayName ?? Loc.Get("Unknown"),
            campaign.NationById(war.EnemyLeaderOf(proposerId))?.DisplayName ?? Loc.Get("Unknown")),
        PeaceTerms.EnforceWarGoal => Loc.Format("peace.outcome.objective",
            campaign.StateByMapIndex(war.ClaimedStateMapIndex)?.DisplayName ?? Loc.Get("Unknown")),
        _ => ""
    };

    private static string DescribeTerms(Campaign campaign, StrategicWar war, PeaceDemand demand, string details)
    {
        if (campaign is null || war is null || war.PendingOfferFromId < 0) return "";
        var name = ProposerName(campaign, war);
        if (!war.PendingOfferIsWritten)
            return Loc.Format("peace_offer.legacy", name,
                StandingTerms(campaign, war, war.PendingOfferFromId, war.PendingOfferTerms));

        var intro = Loc.Format("peace_offer.intro", name);
        if (demand is null) return intro;
        if (demand.IsSeparate)
        {
            var separate = SeparatePeace.Describe(campaign, war, demand);
            return separate.Length > 0 ? separate : intro;
        }

        var lines = new List<string>();
        var beneficiary = PeaceConference.Beneficiary(campaign, demand);
        if (details.Length > 0) lines.Add(details);
        if (ShowBeneficiary(demand, beneficiary, details))
            lines.Add(Loc.Format("Peace beneficiary: {0}.", beneficiary.DisplayName));
        if (details.Length == 0) AddBorders(campaign, war, demand, lines);
        AddConditions(demand, beneficiary, lines);
        AddConcessions(campaign, war, demand, lines);
        if (lines.Count == 0 && demand.Provinces.Count == 0 && demand.OfferProvinces.Count == 0)
            lines.Add(Loc.Get("peace_offer.prewar"));
        var truce = PeaceConference.TruceLine(demand);
        if (truce.Length > 0) lines.Add(truce);
        var text = string.Join("\n", lines);
        return details.Length > 0 ? text : intro + "\n\n" + text;
    }

    private static bool ShowBeneficiary(PeaceDemand demand, Nation beneficiary, string details)
    {
        if (demand.BeneficiaryId < 0 || beneficiary is null) return false;
        return details.Length == 0 || demand.Reparations || demand.TradeConcessions || demand.Subjugate.Length > 0;
    }

    private static void AddBorders(Campaign campaign, StrategicWar war, PeaceDemand demand, List<string> lines)
    {
        if (demand.Provinces.Count > 0 && campaign.ProvinceMap is not null)
        {
            AddRegions(campaign, demand, lines);
            if (!demand.ReleaseRegions && PeaceConference.Beneficiary(campaign, demand) is { } beneficiary)
            {
                var why = PeaceShape.BorderWhy(campaign, beneficiary, demand.Provinces, war);
                if (why.Length > 0) lines.Add(why);
                var transfer = PeaceShape.TransferLine(campaign, beneficiary, demand.Provinces, war);
                if (transfer.Length > 0) lines.Add(transfer);
            }
        }
        if (demand.OfferProvinces.Count > 0 &&
            campaign.NationById(war.EnemyLeaderOf(demand.ProposerId)) is { } receiver)
            lines.Add(Loc.Format("peace.outcome.offered", ProposerName(campaign, war), receiver.DisplayName,
                demand.OfferProvinces.Count));
    }

    private static void AddRegions(Campaign campaign, PeaceDemand demand, List<string> lines)
    {
        var topology = campaign.ProvinceMap;
        var perState = new Dictionary<int, int>();
        foreach (var province in demand.Provinces)
        {
            if (province < 1 || province > topology.ProvinceCount) continue;
            var state = (int)topology.ProvinceToState[province];
            perState[state] = perState.GetValueOrDefault(state) + 1;
        }
        var named = perState.OrderByDescending(entry => entry.Value).Take(6).Select(entry =>
        {
            var whole = topology.ProvincesOfState(entry.Key).Length;
            var label = campaign.StateByMapIndex(entry.Key)?.DisplayName ?? Loc.Format("peace_offer.region_fallback", entry.Key);
            return whole > 0 && entry.Value >= whole ? label : Loc.Format("peace_offer.region_part", label);
        });
        var names = string.Join(", ", named);
        lines.Add(demand.ReleaseRegions ? Loc.Format("They require an independent country in {0}.", names)
            : Loc.Format("peace_offer.provinces", demand.Provinces.Count, names));
        if (perState.Count > 6) lines.Add(Loc.Format("peace_offer.region_more", perState.Count - 6));
    }

    private static void AddConditions(PeaceDemand demand, Nation beneficiary, List<string> lines)
    {
        var extras = new List<string>();
        if (demand.Reparations) extras.Add(Loc.Get("peace_offer.extra_indemnity"));
        if (demand.TradeConcessions) extras.Add(Loc.Get("peace_offer.extra_trade"));
        if (demand.Demilitarise) extras.Add(Loc.Get("peace_offer.extra_demilitarise"));
        if (demand.Humiliate) extras.Add(Loc.Get("peace_offer.extra_humiliate"));
        if (demand.Subjugate.Length > 0)
        {
            var subjectName = Loc.Get(SubjectCatalog.Of(demand.Subjugate)?.Name ?? demand.Subjugate);
            extras.Add(demand.BeneficiaryId >= 0 && beneficiary is not null
                ? Loc.Format("your country to answer to {0} as a {1}", beneficiary.DisplayName, subjectName)
                : Loc.Format("peace_offer.extra_subject", subjectName));
        }
        if (extras.Count > 0) lines.Add(Loc.Format("peace_offer.extras", string.Join(", ", extras)));
    }

    private static void AddConcessions(Campaign campaign, StrategicWar war, PeaceDemand demand, List<string> lines)
    {
        if (!demand.HasOffers || campaign.NationById(demand.ProposerId) is not { } proposer) return;
        if (demand.OfferReparations)
        {
            var payment = PeaceAnnexation.Indemnity(campaign, war, proposer, .03f);
            lines.Add(Loc.Format("peace.offer.payment", proposer.DisplayName, Fmt.Money(payment)));
        }
        if (demand.OfferTradeConcessions) lines.Add(Loc.Get("peace.offer.trade"));
        if (demand.OfferDemilitarise)
            lines.Add(PeaceConference.Demobilise(campaign, proposer, apply: false)
                ? Loc.Format("peace.offer.demobilise", proposer.DisplayName) : Loc.Get("peace.err.cannot_disarm"));
        if (demand.OfferDropClaims) lines.Add(Withdrawal(campaign, war, demand, proposer));
    }

    private static string Withdrawal(Campaign campaign, StrategicWar war, PeaceDemand demand, Nation proposer)
    {
        if (!PeaceLedger.CanRenounceObjective(campaign, war, demand)) return Loc.Get("peace.err.cannot_renounce");
        var goal = war.ClaimedStateMapIndex;
        var name = campaign.StateByMapIndex(goal)?.DisplayName ?? Loc.Format("peace_offer.region_fallback", goal);
        return Loc.Format("peace.offer.renounce", proposer.DisplayName, name);
    }

    /// <summary>Read-only checks shared by the open letter and the signing authority.</summary>
    internal static string SigningBlock(Campaign campaign, StrategicWar war, int answeringNationId)
    {
        if (!AwaitingAnswer(war, answeringNationId)) return Loc.Get("There is no war to end");
        var proposer = campaign?.NationById(war.PendingOfferFromId);
        var opponent = campaign?.NationById(answeringNationId);
        var demand = war.PendingOffer;
        bool separate = war.PendingOfferIsWritten && demand is { IsSeparate: true };
        var addressed = proposer is not null && opponent is not null;
        if (!addressed || (!separate && !CanAddress(campaign, war, proposer, opponent)))
            return Loc.Get("The offer cannot bypass a human coalition member or replace a pending offer.");
        if (!war.PendingOfferIsWritten)
            return PeaceNegotiation.HardBlockReason(campaign, war, proposer.Id, war.PendingOfferTerms);
        return WrittenBlock(campaign, war, demand);
    }

    private static string WrittenBlock(Campaign campaign, StrategicWar war, PeaceDemand demand)
    {
        if (demand is null || demand.ProposerId != war.PendingOfferFromId || demand.WarId != war.Id)
            return Loc.Get("The offer could not be signed.");

        // Put already rounded this paper. A new front can remove just one province,
        // add one back or substitute an indemnity while the revised price is still legal.
        var block = PeaceConference.BlockReason(campaign, war, demand, out var current);
        if (block.Length > 0) return block;
        return SamePaper(demand, current) ? ""
            : Loc.Get("The selected regions changed shape. Send a new offer for the current territory.");
    }

    private static bool SamePaper(PeaceDemand a, PeaceDemand b) =>
        b is not null && a.WarId == b.WarId && a.ProposerId == b.ProposerId &&
        a.Unconditional == b.Unconditional && SameSettlement(a, b) && SameCounteroffer(a, b) &&
        a.Provinces.SetEquals(b.Provinces) && a.OfferProvinces.SetEquals(b.OfferProvinces);

    /// <summary>Sign a still-valid offer, or send it away. A stale or unsafe offer stays on the table.</summary>
    public static bool Answer(Campaign campaign, StrategicWar war, int answeringNationId, bool accept)
    {
        if (!AwaitingAnswer(war, answeringNationId)) return false;
        var written = war.PendingOfferIsWritten;
        var demand = war.PendingOffer;
        var terms = war.PendingOfferTerms;
        var proposerId = war.PendingOfferFromId;
        if (accept && !Sign(campaign, war, answeringNationId)) return false;
        Clear(war);
        if (accept) return true;

        // Refusing costs nothing but time. The proposer waits out its own interval
        // before asking again, which is what LastPeaceProposalDay already does.
        war.LastPeaceProposalDay = campaign.ElapsedDays;
        RememberRefusal(campaign, war, proposerId, written, demand, terms);
        war.LastNegotiation = Loc.Get("peace_offer.history_refused");
        campaign.MarkStrategicChange();
        return true;
    }

    private static bool Sign(Campaign campaign, StrategicWar war, int answeringNationId)
    {
        var block = SigningBlock(campaign, war, answeringNationId);
        if (block.Length > 0)
        {
            war.LastNegotiation = block;
            campaign.MarkStrategicChange();
            return false;
        }
        if (war.PendingOfferIsWritten) return PeaceConference.Resolve(campaign, war, war.PendingOffer);
        // The recipient's own signature accepts a menu offer already put to them.
        PeaceNegotiation.Resolve(campaign, war, war.PendingOfferFromId, war.PendingOfferTerms, requireAcceptance: false);
        return war.Ended;
    }

    /// <summary>Withdraw offers nobody answered. Called once a day; usually does nothing.</summary>
    public static void Expire(Campaign campaign)
    {
        if (campaign is null) return;
        foreach (var war in campaign.Wars)
        {
            if (war.PendingOfferFromId < 0) continue;
            if (!war.Ended && campaign.ElapsedDays < war.PendingOfferExpiresDay) continue;
            var lapsed = !war.Ended;
            // Ignoring a letter is an answer too: the lapsed terms are remembered exactly as
            // refused ones are, so silence is not met with the same letter again.
            if (lapsed)
                RememberRefusal(campaign, war, war.PendingOfferFromId, war.PendingOfferIsWritten,
                    war.PendingOffer, war.PendingOfferTerms);
            Clear(war);
            if (!lapsed) continue;
            war.LastNegotiation = Loc.Get("peace_offer.history_expired");
            campaign.MarkStrategicChange();
        }
    }

    private static void Clear(StrategicWar war)
    {
        war.PendingOffer = null;
        war.PendingOfferIsWritten = false;
        war.PendingOfferFromId = -1;
        war.PendingOfferDay = -1;
        war.PendingOfferExpiresDay = -1;
    }
}

public static partial class CampaignFingerprint
{
    // Review tokens are local to the command. Neither is part of the campaign digest or save.
    internal static ulong OfPeaceLetter(StrategicWar war)
    {
        ulong hash = 14695981039346656037UL;
        MixText(ref hash, "peace_letter");
        Mix(ref hash, war.Id);
        Mix(ref hash, war.StartedDay);
        Mix(ref hash, war.PendingOffer?.BeneficiaryId ?? -1);
        MixWarPeaceOffers(war, ref hash);
        return hash;
    }

    // A refusal only names the letter. A signature also confirms who receives the
    // land and the payment shown when the recipient pressed Sign.
    internal static ulong OfWrittenSignature(Campaign c, StrategicWar war, ulong letter, PeaceOutcome preview = null)
    {
        var paper = war.PendingOffer;
        if (paper is null) return letter;
        var proposer = c.NationById(paper.ProposerId);
        var other = c.NationById(war.EnemyLeaderOf(paper.ProposerId));
        Mix(ref letter, other?.Id ?? -1);
        if (paper.IsSeparate) return SeparateSignature(c, war, paper, letter);

        if (paper.OfferDropClaims) Mix(ref letter, war.ClaimedStateMapIndex);
        if (paper.OfferReparations) MixFloat(ref letter, PeaceAnnexation.Indemnity(c, war, proposer, .03f));
        if (paper.Reparations || paper.TradeConcessions)
            MixFloat(ref letter, PeaceAnnexation.Indemnity(c, war, other, paper.Reparations ? .03f : .015f));
        preview ??= PeaceOutcome.Written(c, war, paper);
        foreach (var (province, row) in preview.Changes.OrderBy(p => p.Key))
        {
            Mix(ref letter, province);
            Mix(ref letter, row.Region);
            Mix(ref letter, row.Owner);
            Mix(ref letter, row.Controller);
            Mix(ref letter, row.NewOwner);
            Mix(ref letter, row.NewController);
        }
        return letter;
    }

    private static ulong SeparateSignature(Campaign c, StrategicWar war, PeaceDemand paper, ulong letter)
    {
        foreach (var (province, receiver) in SeparatePeace.Receivers(c, war, paper).OrderBy(p => p.Key))
        {
            Mix(ref letter, province);
            Mix(ref letter, receiver);
        }
        if (!paper.Reparations && !paper.OfferReparations) return letter;
        var payer = paper.OfferReparations ? c.NationById(paper.ProposerId) : SeparatePeace.Counterparty(c, war, paper);
        var share = payer?.Id == paper.SeparateMemberId
            ? c.Defines.SeparatePeaceIndemnityShare : c.Defines.SeparatePeaceBribeShare;
        MixFloat(ref letter, PeaceAnnexation.Indemnity(c, war, payer, share, .05f));
        return letter;
    }
}

/// <summary>
/// A player's answer to a settlement somebody put to them.
///
/// A command rather than a method call because every other decision a player makes is one:
/// it is what carries the answer across a multiplayer wire, and what keeps two peers ending
/// the same war on the same day.
/// </summary>
public sealed class AnswerPeaceOfferCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int WarId { get; init; }
    public bool Accept { get; init; }
    public ulong? ReviewedBorder { get; init; }

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var war = campaign.Wars.Find(candidate => candidate.Id == WarId);
        if (!PeaceOffers.AwaitingAnswer(war, IssuerId)) return;
        // Old commands carry no review token. They still pass the full stored-paper check in Answer.
        if (ReviewedBorder is { } revision && !StillCurrent(campaign, war, revision)) return;
        PeaceOffers.Answer(campaign, war, IssuerId, Accept);
    }

    private bool StillCurrent(Campaign campaign, StrategicWar war, ulong revision)
    {
        // Older menus attached a border review even to a refusal.
        var letter = CampaignFingerprint.OfPeaceLetter(war);
        if (!Accept && letter == revision) return true;
        if (!war.PendingOfferIsWritten)
            return PeaceReview.StillCurrent(campaign, war, war.PendingOfferFromId, war.PendingOfferTerms, revision);
        if (Accept && CampaignFingerprint.OfWrittenSignature(campaign, war, letter) == revision) return true;
        var block = Accept ? PeaceOffers.SigningBlock(campaign, war, IssuerId) : "";
        war.LastNegotiation = block.Length > 0 ? block : Loc.Get("peace.review.changed");
        campaign.MarkStrategicChange();
        return false;
    }
}
