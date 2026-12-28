using System;
using System.Buffers;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Whether the computer bargains over subjects: its own people held by somebody else, and a subject's own freedom.</summary>
    public bool AiSubjectDeals { get; set; } = true;

    /// <summary>The liberty desire at which a subject the computer plays offers its master money to let it go.</summary>
    public float AiFreedomLiberty { get; set; } = 0.6f;

    /// <summary>How much of its treasury a subject puts on the table for its freedom.</summary>
    public float AiFreedomTreasuryShare { get; set; } = 0.5f;

    /// <summary>How long the computer waits before asking the same country about the same subject, border or shelter again.</summary>
    public int AiPactRetryDays { get; set; } = 365;

    /// <summary>Whether a country whose land a stronger rival claims offers money for the claim to be given up.</summary>
    public bool AiBorderRecognitionDeals { get; set; } = true;

    /// <summary>Whether a frightened country nobody shelters for free offers money for a guarantee.</summary>
    public bool AiShelterDeals { get; set; } = true;
}

/// <summary>
/// The computer's use of the further deal and ultimatum terms (DealPactTerms). Every paper is priced
/// the way the kindred purchase prices land (Ultimatum.CashToBalance: what the other side still needs,
/// in its own count), never pays more than the terms are worth by its own count, and goes through
/// DealNegotiations.Submit, so a person's country gets the paper on its desk and decides.
///
/// Peace first: each of these settles a question that would otherwise be settled by war or rebellion -
/// our people under a foreign master, a subject that wants out, a stronger rival's claim to our land,
/// a frightened country with nobody behind it.
/// </summary>
public static partial class AiStatecraft
{
    // The subject the last ultimatum asked for, plus one (a thread's static starts at zero, and zero is a country).
    [ThreadStatic] private static int _ultimatumSubjectPlusOne;

    /// <summary>The subject the last ultimatum on this thread demanded, or -1; cleared by reading.</summary>
    static int TakeUltimatumSubject()
    {
        var id = _ultimatumSubjectPlusOne - 1;
        _ultimatumSubjectPlusOne = 0;
        return id;
    }

    static string PactKey(string what, int otherId) => what + "/" + otherId;

    static bool PactWaiting(Campaign c, Nation nation, string key) =>
        nation.DecisionAvailableDay.Count > 0 && nation.DecisionAvailableDay.GetValueOrDefault(key) > c.ElapsedDays;

    // The saved cooldown key stays identical. Only a selected patron
    // needs a new key string to record an offer.
    private static bool ShelterWaiting(Campaign c, Nation nation, int patronId)
    {
        var days = nation.DecisionAvailableDay;
        if (days.Count == 0) return false;
#if NET9_0_OR_GREATER
        const string prefix = "buy_shelter/";
        Span<char> key = stackalloc char[prefix.Length + 11];
        if (days.TryGetAlternateLookup<ReadOnlySpan<char>>(out var lookup) &&
            patronId.TryFormat(key[prefix.Length..], out int written))
        {
            prefix.AsSpan().CopyTo(key);
            lookup.TryGetValue(key[..(prefix.Length + written)], out var until);
            return until > c.ElapsedDays;
        }
#endif
        return PactWaiting(c, nation, PactKey("buy_shelter", patronId));
    }

    static void PactWait(Campaign c, Nation nation, string key, int days) =>
        nation.DecisionAvailableDay[key] = c.ElapsedDays + Math.Max(30, days);

    /// <summary>
    /// Price a paper in which we only ask, with our cheque, and send it. Returns whether the week was spent:
    /// signed, delivered to a player's desk, or answered there by a standing rule.
    /// </summary>
    static bool OfferForCash(Campaign c, Nation buyer, Nation seller, Ultimatum.Deal ask, float budget, string key, string tally)
    {
        PactWait(c, buyer, key, c.Defines.AiPactRetryDays);
        var price = Ultimatum.CashToBalance(c, buyer, seller, ask);
        if (!float.IsFinite(price) || price < 0f) return false;
        // A table that stands with no cheque at all, for a clause that is worth something to the one giving
        // it up, is a table the count misread: the floor is the clause's worth in cash, not a cent.
        var floor = 0.01f;
        if (ask.To.RenounceClaims && price == 0f)
            floor = MathF.Max(floor, MathF.Ceiling(Ultimatum.TitlesWorth(c, seller, buyer) / Ultimatum.CashWeight(seller) * 100f) / 100f);
        var paying = MathF.Max(floor, MathF.Ceiling(price * 1.05f * 100f) / 100f);
        if (paying > budget) return false;
        var deal = ask with { From = ask.From with { Cash = paying } };
        // Our own count of the same table: never pay more than the terms are worth to us.
        var ours = Ultimatum.AssessNegotiatedDeal(c, buyer, seller, deal);
        if (!ours.Valid || ours.FromValue < 0f) return false;
        var outcome = DealNegotiations.Submit(c, buyer, seller, deal);
        if (!outcome.Accepted && outcome.PendingOfferId == 0 && !DealNegotiations.AnsweredByRuleToday(c, buyer.Id, seller.Id))
            return false;
        Count(outcome.Accepted ? tally + "_signed" : tally + "_offered");
        if (DiagnosticLogs.Enabled)
            DiagnosticLogs.Write("ai", $"AI_PACT {tally} {buyer.Tag}->{seller.Tag} cash={paying:0.00} accepted={outcome.Accepted} day={c.ElapsedDays}");
        return true;
    }

    /// <summary>
    /// A subject of our own people, on our border, held by somebody else: ask its master to hand it to
    /// us, for money - or, when we cannot hold subjects, to let it go. The kindred purchase of a region
    /// (TryBuyKindredLand), one level up.
    /// </summary>
    internal static bool TryKindredSubject(Campaign c, Nation buyer, out int holderId) =>
        TryKindredSubject(c, buyer, out holderId, out _);

    /// <param name="subjectId">The subject bargained for: a third country whose master may have changed.</param>
    internal static bool TryKindredSubject(Campaign c, Nation buyer, out int holderId, out int subjectId)
    {
        holderId = -1;
        subjectId = -1;
        if (c?.ProvinceMap is null || buyer is null || !c.Defines.AiSubjectDeals || !c.FeatureEnabled("deals") ||
            !SubjectTransfers.Enabled(c) || c.IsHumanControlled(buyer)) return false;
        var budget = buyer.Treasury * M.Clamp01(c.Defines.AiKindredTreasuryShare);
        if (budget < 0.01f || DemographyCatalog.PrimarySet(buyer.Tag) is not { Count: > 0 }) return false;
        Nation best = null;
        foreach (var subject in c.Nations)
        {
            if (!subject.IsSubject || subject.OverlordId == buyer.Id || subject.Id == buyer.Id || subject.IsHuman) continue;
            if (best is not null && subject.Population <= best.Population) continue;
            if (!DemographyCatalog.IsPrimary(buyer.Tag, DemographyCatalog.PrimaryCulture(subject.Tag))) continue;
            if (PactWaiting(c, buyer, PactKey("kindred_subject", subject.OverlordId))) continue;
            if (!CampaignDiplomacy.SharesLandBorder(c, buyer.MapIndex, subject.MapIndex)) continue;
            best = subject;
        }
        if (best is null) return false;
        var holder = c.NationById(best.OverlordId);
        if (holder is null || !Ultimatum.CanNegotiateDeal(c, buyer, holder, out _)) return false;
        var ask = new Ultimatum.Deal(new Ultimatum.Side(),
            new Ultimatum.Side { SubjectTransfer = true, SubjectTransferId = best.Id });
        if (!Ultimatum.ValidateNegotiatedDeal(c, buyer, holder, ask, out _))
            ask = new Ultimatum.Deal(new Ultimatum.Side(), new Ultimatum.Side { SubjectRelease = true, SubjectReleaseId = best.Id });
        if (!OfferForCash(c, buyer, holder, ask, budget, PactKey("kindred_subject", holder.Id), "kindred_subject")) return false;
        holderId = holder.Id;
        subjectId = best.Id;
        return true;
    }

    /// <summary>
    /// A subject that wants out offers its master money to let it go: the bargain before the rebellion.
    /// The master answers by its own count of what the subject is worth to it.
    /// </summary>
    internal static bool TryBuyFreedom(Campaign c, Nation subject, out int overlordId)
    {
        overlordId = -1;
        if (c?.ProvinceMap is null || subject is null || !subject.IsSubject || !c.Defines.AiSubjectDeals ||
            !c.FeatureEnabled("deals") || !SubjectTransfers.Enabled(c) || c.IsHumanControlled(subject)) return false;
        if (subject.LibertyDesire < c.Defines.AiFreedomLiberty) return false;
        var overlord = SubjectSystem.OverlordOf(c, subject);
        if (overlord is null || PactWaiting(c, subject, PactKey("freedom", overlord.Id))) return false;
        var budget = subject.Treasury * M.Clamp01(c.Defines.AiFreedomTreasuryShare);
        if (budget < 0.01f || !Ultimatum.CanNegotiateDeal(c, subject, overlord, out _)) return false;
        var ask = new Ultimatum.Deal(new Ultimatum.Side(), new Ultimatum.Side { SubjectRelease = true, SubjectReleaseId = subject.Id });
        if (!OfferForCash(c, subject, overlord, ask, budget, PactKey("freedom", overlord.Id), "subject_freedom")) return false;
        overlordId = overlord.Id;
        return true;
    }

    /// <summary>
    /// A stronger rival claims our land: offer money for the claim to be given up, the border recognised,
    /// before the claim becomes the reason for a war.
    /// </summary>
    internal static bool TryRecogniseBorder(Campaign c, Nation holder, Nation claimant)
    {
        if (c?.ProvinceMap is null || holder is null || claimant is null || holder.Id == claimant.Id ||
            !c.Defines.AiBorderRecognitionDeals || !c.FeatureEnabled("deals") || c.IsHumanControlled(holder)) return false;
        var key = PactKey("recognise", claimant.Id);
        if (PactWaiting(c, holder, key) || !Ultimatum.HoldsTitleTo(c, claimant, holder)) return false;
        if (CampaignIntel.EstimatedStrength(c, holder.Id, claimant, false) <= Strength(c, holder)) return false;
        var budget = holder.Treasury * M.Clamp01(c.Defines.AiKindredTreasuryShare);
        if (budget < 0.01f || !Ultimatum.CanNegotiateDeal(c, holder, claimant, out _)) return false;
        var ask = new Ultimatum.Deal(new Ultimatum.Side(), new Ultimatum.Side { RenounceClaims = true });
        return OfferForCash(c, holder, claimant, ask, budget, key, "border_recognition");
    }

    /// <summary>
    /// Frightened, and nobody shelters us for free (AskForShelter found no patron willing): offer the
    /// most willing country strong enough to matter money for a guarantee. Nothing is bought while
    /// somebody already stands behind us against this rival.
    /// </summary>
    internal static bool TryBuyShelter(Campaign c, Nation nation, Nation rival, out int patronId)
    {
        patronId = -1;
        if (c?.ProvinceMap is null || nation is null || rival is null || !c.Defines.AiShelterDeals ||
            !c.FeatureEnabled("deals") || c.IsHumanControlled(nation) || nation.IsSubject) return false;
        var rivalStrength = CampaignIntel.EstimatedStrength(c, nation.Id, rival);
        if (HasCounterweight(c, nation, rivalStrength)) return false;
        var fiscal = AiFiscalPolicy.Assess(c, nation, c.Defines.AiTreasuryFloor);
        var budget = fiscal.DiscretionaryCash;
        if (budget < 0.01f) return false;
        Nation best = null;
        var bestAnswer = float.MinValue;
        // A search reads one world and makes no offers until the best answer
        // is known. Keep only this asker's rivals for the duration of the search.
        int[] rivals = null;
        int rivalCount = 0;
        try
        {
            foreach (var other in c.Nations)
            {
                if (other.Id == nation.Id || other.Id == rival.Id || other.IsSubject || other.Population <= 0) continue;
                if (ShelterWaiting(c, nation, other.Id)) continue;
                var ours = CampaignDiplomacy.Peek(c, nation.Id, other.Id);
                if (ours is { Stance: DiplomaticStance.AtWar or DiplomaticStance.Rival } || ours?.GuaranteedBy(other.Id) == true) continue;
                if (CampaignDiplomacy.Peek(c, other.Id, rival.Id) is { Stance: DiplomaticStance.Allied }) continue;
                if (CampaignIntel.EstimatedStrength(c, nation.Id, other, false) <= rivalStrength) continue;
                if (rivals is null && c.Relations.Count > c.Nations.Count)
                {
                    rivals = ArrayPool<int>.Shared.Rent(c.Nations.Count);
                    rivalCount = Guarantee.GatherShelterRivals(c, nation, rivals);
                }
                var answer = rivals is null ? Guarantee.Willingness(c, other, nation) :
                    Guarantee.ShelterWillingness(c, other, nation, rivals.AsSpan(0, rivalCount));
                if (answer <= bestAnswer) continue;
                bestAnswer = answer;
                best = other;
            }
        }
        finally
        {
            if (rivals is not null) ArrayPool<int>.Shared.Return(rivals);
        }
        if (best is null || !Ultimatum.CanNegotiateDeal(c, nation, best, out _)) return false;
        var ask = new Ultimatum.Deal(new Ultimatum.Side(), new Ultimatum.Side { GuaranteeIndependence = true });
        if (!OfferForCash(c, nation, best, ask, budget, PactKey("buy_shelter", best.Id), "shelter_bought")) return false;
        patronId = best.Id;
        return true;
    }

    /// <summary>
    /// The demand before the war when no region of the target's is ours to ask for: one of its subjects
    /// whose people are ours, or whose land is our homeland - handed to us, or let go when we answer to
    /// somebody ourselves. The same assessment answers it as answers a region.
    /// </summary>
    static bool TrySubjectUltimatum(Campaign c, Nation nation, Nation target, string key)
    {
        if (!c.Defines.AiSubjectDeals || !SubjectTransfers.Enabled(c)) return false;
        Nation best = null;
        foreach (var subject in c.Nations)
        {
            if (!subject.AnswersTo(target.Id) || subject.Id == nation.Id || subject.IsHuman) continue;
            if (best is not null && subject.Population <= best.Population) continue;
            var ours = DemographyCatalog.IsPrimary(nation.Tag, DemographyCatalog.PrimaryCulture(subject.Tag)) ||
                       Ultimatum.HoldsTitleTo(c, nation, subject);
            if (ours) best = subject;
        }
        if (best is null) return false;
        var demand = nation.IsSubject
            ? new Ultimatum.Demand { ReleaseNamed = true, ReleaseSubjectId = best.Id }
            : new Ultimatum.Demand { TransferNamed = true, TransferSubjectId = best.Id };
        var person = c.IsHumanControlled(target);
        var assessment = Ultimatum.Assess(c, nation, target, demand, asIfComputer: person);
        if (!assessment.Valid) return false;
        _ultimatumSubjectPlusOne = best.Id + 1;
        nation.DecisionAvailableDay[key] = c.ElapsedDays + Math.Max(30, c.Defines.AiUltimatumIntervalDays);
        if (person)
        {
            if (!Ultimatum.Deliver(c, nation, target, demand).Accepted) return false;
            Count("ultimatum_delivered");
            return true;
        }
        Ultimatum.Resolve(c, nation, target, demand, assessment.Response);
        Count(assessment.Response == Ultimatum.Answer.Yield ? "ultimatum_subject_yielded" : "ultimatum_subject_refused");
        if (DiagnosticLogs.Enabled)
            DiagnosticLogs.Write("ai", $"AI_ULTIMATUM {nation.Tag}->{target.Tag} subject={best.Tag} answer={assessment.Response}");
        return true;
    }
}
