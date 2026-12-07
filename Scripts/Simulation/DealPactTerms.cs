using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// Deal points per unit of the guarantee willingness (Guarantee.Willingness) above or below the
    /// bar a patron promises at (GuaranteeWillingness). The same arithmetic answers a plea for shelter.
    /// </summary>
    public float DealGuaranteePoints { get; set; } = 30f;

    /// <summary>
    /// What a title to a region (homeland or claim) is worth against the region itself, when it is
    /// given up on a deal table or an ultimatum: a quarter, the share the table already gives the
    /// diplomatic room of an independence it does not own.
    /// </summary>
    public float DealClaimTitleShare { get; set; } = .25f;
}

/// <summary>
/// The deal table's further terms: a subject handed over or released, a country choosing to answer to
/// another, a guarantee of independence, and a border recognised by giving up every title to the other
/// side's land. Each is a term of one side, written from the side that gives it, so the same five
/// checkboxes stand in "you give" and "you ask" and the computer reads them from either seat.
///
/// Every term goes through the machinery that already owns the thing: SubjectSystem (through
/// SubjectTransfers) for subjects, GuaranteeCommand for the guarantee, TerritorialClaims.Renounce for
/// titles. The prices are the table's own: land by RegionWorth, the submission and the guarantee by the
/// willingness their own systems already compute, mapped onto points around the same bar.
/// </summary>
public static partial class Ultimatum
{
    /// <summary>Whether a side puts any of these terms on the table.</summary>
    public static bool HasPactTerms(Side side) => side is not null &&
        (side.SubjectTransfer || side.SubjectRelease || side.BecomeSubject || side.GuaranteeIndependence || side.RenounceClaims);

    /// <summary>
    /// Why one of these terms cannot be given by <paramref name="giver"/> to <paramref name="receiver"/>,
    /// or empty: the same sentence the composer greys a checkbox with and the validation refuses by.
    /// </summary>
    /// <param name="termId">subject_transfer, subject_release, become_subject, guarantee or renounce_claims.</param>
    public static string PactTermRefusal(Campaign c, Nation giver, Nation receiver, string termId, int subjectId = -1, string kind = "")
    {
        if (c?.ProvinceMap is null || giver is null || receiver is null || giver.Id == receiver.Id)
            return Loc.Get("Invalid target.");
        switch (termId)
        {
            case "subject_transfer": return SubjectTransfers.TransferRefusal(c, giver, receiver, subjectId);
            case "subject_release": return SubjectTransfers.ReleaseRefusal(c, giver, subjectId);
            case "become_subject": return SubjectTransfers.BecomeRefusal(c, giver, receiver, kind);
            case "guarantee":
                return CampaignDiplomacy.Peek(c, giver.Id, receiver.Id)?.GuaranteedBy(giver.Id) == true
                    ? Loc.Format("{0} already guarantees {1}.", giver.DisplayName, receiver.DisplayName) : "";
            case "renounce_claims":
                return HoldsTitleTo(c, giver, receiver) ? ""
                    : Loc.Format("{0} holds no title to land {1} holds.", giver.DisplayName, receiver.DisplayName);
            default: return "";
        }
    }

    /// <summary>Whether the claimant holds a homeland or a claim to any region the holder holds.</summary>
    public static bool HoldsTitleTo(Campaign c, Nation claimant, Nation holder)
    {
        if (c is null || claimant is null || holder is null) return false;
        var states = c.StatesOf(holder);
        for (var i = 0; i < states.Length; i++)
            if (TerritorialClaims.TitleOf(c, claimant, states[i]) != TerritorialTitle.None) return true;
        return false;
    }

    static string SideRefusal(Campaign c, Nation giver, Nation receiver, Side side)
    {
        string why;
        if (side.SubjectTransfer && (why = PactTermRefusal(c, giver, receiver, "subject_transfer", side.SubjectTransferId)).Length > 0) return why;
        if (side.SubjectRelease && (why = PactTermRefusal(c, giver, receiver, "subject_release", side.SubjectReleaseId)).Length > 0) return why;
        if (side.BecomeSubject && (why = PactTermRefusal(c, giver, receiver, "become_subject", kind: side.SubjectKind)).Length > 0) return why;
        if (side.GuaranteeIndependence && (why = PactTermRefusal(c, giver, receiver, "guarantee")).Length > 0) return why;
        if (side.RenounceClaims && (why = PactTermRefusal(c, giver, receiver, "renounce_claims")).Length > 0) return why;
        if (side.SubjectTransfer && side.SubjectRelease && side.SubjectTransferId == side.SubjectReleaseId)
            return Loc.Get("One subject cannot be both handed over and released in the same deal.");
        return "";
    }

    /// <summary>The whole table's refusal for these terms, or empty: each side, then how the two sides meet.</summary>
    internal static string PactTermsRefusal(Campaign c, Nation from, Nation to, Deal deal)
    {
        if (!HasPactTerms(deal.From) && !HasPactTerms(deal.To)) return "";
        var why = SideRefusal(c, from, to, deal.From);
        if (why.Length > 0) return why;
        why = SideRefusal(c, to, from, deal.To);
        if (why.Length > 0) return why;
        if (deal.From.BecomeSubject && deal.To.BecomeSubject) return Loc.Get("Only one side may offer this term.");
        // Becoming a subject and taking one at the same signature is the chain of masters the
        // submission system already refuses (a subject cannot hold subjects).
        if ((deal.From.BecomeSubject && deal.To.SubjectTransfer) || (deal.To.BecomeSubject && deal.From.SubjectTransfer))
            return Loc.Get("A country cannot become a subject and take one in the same deal.");
        return "";
    }

    /// <summary>
    /// What these terms are worth to <paramref name="recipient"/>, which receives <paramref name="receive"/>
    /// and gives <paramref name="give"/>. Subjects and sovereignty are counted with the land; the
    /// guarantee and the recognised border with the treaties. Read-only: previews call it.
    /// </summary>
    static void ValuePactTerms(Campaign c, Nation recipient, Nation counterparty, Side receive, Side give, float trust,
        ref float land, ref float treaties, List<(string Label, float Points)> breakdown)
    {
        if (!HasPactTerms(receive) && !HasPactTerms(give)) return;
        void Line(string key, float v) => breakdown?.Add((Loc.Get(key), v));

        if (receive.SubjectTransfer && c.NationById(receive.SubjectTransferId) is { } gained)
        {
            var v = SubjectTransfers.SubjectWorth(c, recipient, gained, receiving: true);
            land += v; Line("deal.clause.subject_transfer", v);
        }
        if (give.SubjectTransfer && c.NationById(give.SubjectTransferId) is { } handed)
        {
            var v = -SubjectTransfers.SubjectWorth(c, recipient, handed, receiving: false);
            land += v; Line("deal.clause.subject_transfer", v);
        }
        if (receive.SubjectRelease && c.NationById(receive.SubjectReleaseId) is { } freed)
        {
            // Its own freedom to the subject itself; diplomatic room to anybody else.
            var v = freed.Id == recipient.Id ? SubjectTransfers.FreedomWorth(c, recipient)
                : SubjectTransfers.IndependenceWorth(c, recipient, freed);
            land += v; Line("deal.clause.subject_release", v);
        }
        if (give.SubjectRelease && c.NationById(give.SubjectReleaseId) is { } lost)
        {
            var v = -SubjectTransfers.SubjectWorth(c, recipient, lost, receiving: false);
            land += v; Line("deal.clause.subject_release", v);
        }
        if (receive.BecomeSubject && SubjectCatalog.Of(receive.SubjectKind) is { } newKind)
        {
            // The new subject as it would stand on its first day: the kind's own wish to be free.
            var v = SubjectTransfers.SubjectWorth(c, recipient, counterparty, receiving: true, newKind, newKind.LibertyDesire);
            land += v; Line("deal.clause.become_subject", v);
        }
        if (give.BecomeSubject)
        {
            var v = SubjectTransfers.SubmissionPoints(c, recipient, counterparty, give.SubjectKind);
            land += v; Line("deal.clause.become_subject", v);
        }
        if (receive.GuaranteeIndependence)
        {
            var v = GuaranteeWorth(c, recipient, counterparty) * trust;
            treaties += v; Line("deal.clause.guarantee", v);
        }
        if (give.GuaranteeIndependence)
        {
            var v = GuaranteeCost(c, recipient, counterparty);
            treaties += v; Line("deal.clause.guarantee", v);
        }
        if (receive.RenounceClaims)
        {
            var v = RecognitionWorth(c, recipient, counterparty) * trust;
            treaties += v; Line("deal.clause.renounce_claims", v);
        }
        if (give.RenounceClaims)
        {
            var v = -TitlesWorth(c, recipient, counterparty);
            treaties += v; Line("deal.clause.renounce_claims", v);
        }
    }

    /// <summary>
    /// What a guarantee received is worth: a little for the promise itself, more the larger the danger
    /// it is against (the strongest country it fears, SubmissionSystem.GreatestThreat, as a multiple of
    /// its own strength) and the better the guarantor can match that danger.
    /// </summary>
    public static float GuaranteeWorth(Campaign c, Nation protectee, Nation guarantor)
    {
        if (c is null || protectee is null || guarantor is null) return 0f;
        var fear = SubmissionSystem.GreatestThreat(c, protectee, guarantor, out var feared, refreshAssessment: false);
        var cover = 0f;
        if (feared is not null)
            cover = M.Clamp01(CampaignIntel.EstimatedStrength(c, protectee.Id, guarantor, false) /
                              MathF.Max(.01f, CampaignIntel.EstimatedStrength(c, protectee.Id, feared, false)));
        return 3f + 6f * M.Clamp(fear - 1f, 0f, 2f) * cover;
    }

    /// <summary>
    /// What giving a guarantee is worth to the guarantor: the patron's own willingness to promise
    /// (Guarantee.Willingness - its regard for the asker, its steadiness, a shared rival, a war, a
    /// rivalry) against the bar it promises at. Above the bar the promise is something it wants to make.
    /// </summary>
    public static float GuaranteeCost(Campaign c, Nation guarantor, Nation protectee)
    {
        if (c is null || guarantor is null || protectee is null) return 0f;
        var scale = float.IsFinite(c.Defines.DealGuaranteePoints) ? Math.Clamp(c.Defines.DealGuaranteePoints, 0f, 1000f) : 30f;
        return (Guarantee.Willingness(c, guarantor, protectee) - c.Defines.GuaranteeWillingness) * scale;
    }

    static float TitleShare(Campaign c) =>
        float.IsFinite(c.Defines.DealClaimTitleShare) ? Math.Clamp(c.Defines.DealClaimTitleShare, 0f, 1f) : .25f;

    /// <summary>
    /// What its titles to the holder's land are worth to a claimant: a share of each region it holds a
    /// title to, priced the way it would price getting the region back (homeland and claim weigh in).
    /// </summary>
    public static float TitlesWorth(Campaign c, Nation claimant, Nation holder)
    {
        if (c is null || claimant is null || holder is null) return 0f;
        var sum = 0f;
        var states = c.StatesOf(holder);
        for (var i = 0; i < states.Length; i++)
            if (TerritorialClaims.TitleOf(c, claimant, states[i]) != TerritorialTitle.None)
                sum += RegionWorth(c, claimant, states[i], receiving: true);
        return sum * TitleShare(c);
    }

    /// <summary>
    /// What a recognised border is worth to the holder: the same share of the regions the claimant gives
    /// up its title to, priced as the holder would price giving them, and up to twice that when the
    /// claimant is the stronger: a claim is only as dangerous as the army behind it.
    /// </summary>
    public static float RecognitionWorth(Campaign c, Nation holder, Nation claimant)
    {
        if (c is null || holder is null || claimant is null) return 0f;
        var sum = 0f;
        var states = c.StatesOf(holder);
        for (var i = 0; i < states.Length; i++)
            if (TerritorialClaims.TitleOf(c, claimant, states[i]) != TerritorialTitle.None)
                sum += RegionWorth(c, holder, states[i], receiving: false);
        if (sum <= 0f) return 0f;
        var ratio = CampaignIntel.EstimatedStrength(c, holder.Id, claimant, false) / MathF.Max(.01f, AiStatecraft.StrengthOf(c, holder));
        return sum * TitleShare(c) * (1f + .5f * M.Clamp(ratio - 1f, 0f, 2f));
    }

    /// <summary>Carry out these terms once the table is signed. Validation has already passed for all of them.</summary>
    static void ApplyPactTerms(Campaign c, Nation from, Nation to, Deal deal)
    {
        if (!HasPactTerms(deal.From) && !HasPactTerms(deal.To)) return;
        // Releases first, then hand-overs, then a new master: none can stand in another's way.
        foreach (var (giver, receiver, side) in new[] { (from, to, deal.From), (to, from, deal.To) })
            if (side.SubjectRelease) SubjectTransfers.Release(c, giver, c.NationById(side.SubjectReleaseId), receiver);
        foreach (var (giver, receiver, side) in new[] { (from, to, deal.From), (to, from, deal.To) })
            if (side.SubjectTransfer) SubjectTransfers.Transfer(c, giver, receiver, c.NationById(side.SubjectTransferId));
        foreach (var (giver, receiver, side) in new[] { (from, to, deal.From), (to, from, deal.To) })
        {
            if (side.BecomeSubject) SubjectTransfers.Become(c, giver, receiver, side.SubjectKind);
            if (side.GuaranteeIndependence)
                new GuaranteeCommand { IssuerId = giver.Id, TargetId = receiver.Id, Guarantee = true }.Apply(c);
            if (side.RenounceClaims) RenounceTitles(c, giver, receiver, remember: true);
        }
    }

    /// <summary>
    /// The claimant gives up every title it holds to land the holder holds - the same renunciation the
    /// "let it go" answer to a lost homeland makes, region by region. Returns how many regions it covered.
    /// </summary>
    internal static int RenounceTitles(Campaign c, Nation claimant, Nation holder, bool remember)
    {
        var count = 0;
        foreach (var state in c.StatesOf(holder))
        {
            if (TerritorialClaims.TitleOf(c, claimant, state) == TerritorialTitle.None) continue;
            TerritorialClaims.Renounce(c, claimant, state);
            count++;
        }
        if (count > 0 && remember)
            OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, claimant.Id, holder.Id), "recognised_our_border");
        if (count > 0)
            DiagnosticLogs.Write("simulation",
                $"TITLES_RENOUNCED claimant={claimant.Tag} holder={holder.Tag} regions={count} day={c.ElapsedDays}");
        return count;
    }

    /// <summary>One line per term for the summary the chronicle, the ledger and the inbox read.</summary>
    static void DescribePactTerms(Campaign c, Nation giver, Nation receiver, Side side, List<string> parts)
    {
        if (!HasPactTerms(side)) return;
        string Name(int id) => c.NationById(id)?.DisplayName ?? "?";
        if (side.SubjectTransfer)
            parts.Add(Loc.Format("deal.summary.subject_transfer_fmt", giver.DisplayName, Name(side.SubjectTransferId), receiver.DisplayName));
        if (side.SubjectRelease)
            parts.Add(Loc.Format("deal.summary.subject_release_fmt", giver.DisplayName, Name(side.SubjectReleaseId)));
        if (side.BecomeSubject)
            parts.Add(Loc.Format("deal.summary.become_subject_fmt", giver.DisplayName,
                Loc.Get(SubjectCatalog.Of(side.SubjectKind)?.Name ?? side.SubjectKind ?? ""), receiver.DisplayName));
        if (side.GuaranteeIndependence)
            parts.Add(Loc.Format("deal.summary.guarantee_fmt", giver.DisplayName, receiver.DisplayName));
        if (side.RenounceClaims)
            parts.Add(Loc.Format("deal.summary.renounce_claims_fmt", giver.DisplayName, receiver.DisplayName));
    }
}
