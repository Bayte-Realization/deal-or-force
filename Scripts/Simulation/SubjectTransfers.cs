using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// Deal points per unit of the submission willingness (SubmissionSystem.Willingness) above or below
    /// the bar a country says yes at (SubmissionWillingness). One arithmetic for "become our subject",
    /// whether the protector asks for it or the paper is laid on a deal table.
    /// </summary>
    public float DealSubmissionPoints { get; set; } = 40f;

    /// <summary>
    /// How much more a subject wants out after it was handed from one master to another, and how
    /// much less when the new master is its own people. Its grace period starts again either way.
    /// </summary>
    public float SubjectTransferLibertyShift { get; set; } = 0.1f;
}

/// <summary>
/// A dependency changing hands, let go, or entered by choice - as a term of a deal or an ultimatum.
///
/// SubjectSystem makes and ends subjects; this file only puts the existing two steps together in the
/// order a treaty would (a subject handed over is released by one master and taken by the other, which
/// is what SubjectSystem.Subjugate asks for: "two decisions rather than one silent one"), and prices
/// each for the deal table with the table's own land arithmetic (Ultimatum.RegionWorth). A subject is
/// worth a share of its land to whoever holds it - more for a puppet that pays a quarter of its taxes
/// than for a dominion that pays a twentieth - and less the more it wants out.
///
/// A player's country is never handed from master to master: it chooses its own allegiance. It may
/// become somebody's subject only by its own signature (a deal it proposes or accepts by hand); no
/// standing rule ever signs that for it (DealAnswer.NeverByRule).
/// </summary>
public static class SubjectTransfers
{
    public static bool Enabled(Campaign c) => c is not null && MechanicFeatures.SystemEnabled(c, nameof(SubjectSystem));

    /// <summary>
    /// The kinds a country may choose for itself on a deal table: the three the submission routes make
    /// (protection, money, politics - defines SubmissionProtectionKind and the two after it), as far as
    /// common/subjects knows them.
    /// </summary>
    public static List<string> VoluntaryKinds(Campaign c)
    {
        var kinds = new List<string>(3);
        if (c?.Defines is null) return kinds;
        foreach (var id in new[] { c.Defines.SubmissionProtectionKind, c.Defines.SubmissionEconomicKind, c.Defines.SubmissionPoliticalKind })
            if (SubjectCatalog.Knows(id) && !kinds.Contains(id)) kinds.Add(id);
        return kinds;
    }

    /// <summary>The subjects one country could hand to another today (the picker's list).</summary>
    public static List<Nation> Transferable(Campaign c, Nation giver, Nation receiver)
    {
        var found = new List<Nation>();
        foreach (var subject in SubjectSystem.SubjectsOf(c, giver))
            if (TransferRefusal(c, giver, receiver, subject.Id).Length == 0) found.Add(subject);
        return found;
    }

    static bool InAnyWar(Campaign c, int nationId)
    {
        foreach (var war in Warfare.LiveWars(c))
            if (!war.Ended && war.Involves(nationId)) return true;
        return false;
    }

    /// <summary>Why the giver cannot hand this subject to the receiver, or empty.</summary>
    public static string TransferRefusal(Campaign c, Nation giver, Nation receiver, int subjectId)
    {
        if (c is null || giver is null || receiver is null) return Loc.Get("Invalid target.");
        if (!Enabled(c)) return Loc.Get("Subjects are turned off in this campaign.");
        var subject = c.NationById(subjectId);
        if (subject is null || !subject.AnswersTo(giver.Id))
            return Loc.Format("{0} does not answer to {1}.", subject?.DisplayName ?? "?", giver.DisplayName);
        if (subject.Id == receiver.Id) return Loc.Get("A subject cannot be handed to itself. Ask for its release instead.");
        if (receiver.IsSubject) return Loc.Get("A country that answers to somebody cannot take subjects of its own.");
        if (subject.IsHuman) return Loc.Format("{0} is a player's country and chooses its own master.", subject.DisplayName);
        if (SubjectCatalog.Of(subject.SubjectType) is null) return Loc.Get("There is no such arrangement to impose.");
        if (InAnyWar(c, subject.Id)) return Loc.Format("{0} is at war and cannot change hands until the war ends.", subject.DisplayName);
        return "";
    }

    /// <summary>Why the giver cannot release this subject, or empty.</summary>
    public static string ReleaseRefusal(Campaign c, Nation giver, int subjectId)
    {
        if (c is null || giver is null) return Loc.Get("Invalid target.");
        if (!Enabled(c)) return Loc.Get("Subjects are turned off in this campaign.");
        var subject = c.NationById(subjectId);
        if (subject is null || !subject.AnswersTo(giver.Id))
            return Loc.Format("{0} does not answer to {1}.", subject?.DisplayName ?? "?", giver.DisplayName);
        return "";
    }

    /// <summary>Why the giver cannot become the receiver's subject of this kind, or empty.</summary>
    public static string BecomeRefusal(Campaign c, Nation giver, Nation receiver, string kind)
    {
        if (c is null || giver is null || receiver is null || giver.Id == receiver.Id) return Loc.Get("Invalid target.");
        if (!Enabled(c)) return Loc.Get("Subjects are turned off in this campaign.");
        if (string.IsNullOrEmpty(kind) || !VoluntaryKinds(c).Contains(kind))
            return Loc.Get("That kind of dependency cannot be chosen.");
        if (giver.IsSubject)
            return Loc.Format("{0} already answers to {1}.", giver.DisplayName,
                SubjectSystem.OverlordOf(c, giver)?.DisplayName ?? Loc.Get("Somebody"));
        if (SubjectSystem.SubjectCount(c, giver) > 0)
            return Loc.Format("{0} has subjects of its own, and answers to nobody.", giver.DisplayName);
        if (receiver.IsSubject) return Loc.Get("A country that answers to somebody cannot take subjects of its own.");
        if (InAnyWar(c, giver.Id))
            return Loc.Format("{0} is at war and cannot place itself under another's protection until the war ends.", giver.DisplayName);
        return "";
    }

    /// <summary>
    /// Hand a subject over. Released by one master (who is remembered for selling it) and taken by the
    /// other as the same kind; what it wanted carries over, a little more for being sold, a little less
    /// when the new master is its own people.
    /// </summary>
    public static bool Transfer(Campaign c, Nation giver, Nation receiver, Nation subject)
    {
        if (subject is null || TransferRefusal(c, giver, receiver, subject.Id).Length > 0) return false;
        var kind = subject.SubjectType;
        var liberty = subject.LibertyDesire;
        SubjectSystem.Release(c, subject);
        var oldTie = CampaignDiplomacy.Get(c, subject.Id, giver.Id);
        OpinionSystem.Forget(c, oldTie, "let_us_go");
        OpinionSystem.Remember(c, oldTie, "handed_us_over");
        if (!SubjectSystem.Subjugate(c, receiver, subject, kind, out _)) return false;
        OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, subject.Id, receiver.Id), "took_us_over");
        var shift = float.IsFinite(c.Defines.SubjectTransferLibertyShift) ? Math.Clamp(c.Defines.SubjectTransferLibertyShift, 0f, 1f) : 0.1f;
        var kin = DemographyCatalog.IsPrimary(receiver.Tag, DemographyCatalog.PrimaryCulture(subject.Tag));
        subject.LibertyDesire = Math.Clamp(liberty + (kin ? -shift : shift), 0f, 0.95f);
        DiagnosticLogs.Write("simulation",
            $"SUBJECT_HANDED subject={subject.Tag} from={giver.Tag} to={receiver.Tag} kind={kind} day={c.ElapsedDays}");
        return true;
    }

    /// <summary>Let a subject go as a term of a deal or an ultimatum; a third party that bargained for it is remembered.</summary>
    public static void Release(Campaign c, Nation giver, Nation subject, Nation bargainer)
    {
        if (subject is null || ReleaseRefusal(c, giver, subject.Id).Length > 0) return;
        SubjectSystem.Release(c, subject);
        if (bargainer is not null && bargainer.Id != subject.Id && bargainer.Id != giver.Id)
            OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, subject.Id, bargainer.Id), "won_our_freedom");
    }

    /// <summary>Become the receiver's subject by the giver's own signature: the submission's own two steps.</summary>
    public static bool Become(Campaign c, Nation giver, Nation receiver, string kind)
    {
        if (BecomeRefusal(c, giver, receiver, kind).Length > 0) return false;
        if (!SubjectSystem.Subjugate(c, receiver, giver, kind, out _)) return false;
        OpinionSystem.Remember(c, CampaignDiplomacy.Get(c, receiver.Id, giver.Id), "chose_to_answer_to_us");
        DiagnosticLogs.Write("simulation",
            $"SUBJECT_BY_DEAL subject={giver.Tag} overlord={receiver.Tag} kind={kind} day={c.ElapsedDays}");
        return true;
    }

    /// <summary>
    /// The share of a subject's land its master effectively holds: what the kind takes (tribute and a
    /// half of the manpower levy, on a base of a fifth for the foreign policy itself), less the more the
    /// subject wants out - a subject at the breaking point is half the asset it was on its first day.
    /// </summary>
    public static float HoldShare(SubjectType kind, float liberty) =>
        kind is null ? 0f : Math.Clamp(0.2f + kind.Tribute + 0.5f * kind.Manpower, 0.15f, 0.6f) * (1f - 0.5f * M.Clamp01(liberty));

    /// <summary>
    /// What a subject is worth to a country holding it, or gaining it: its regions as the deal table
    /// prices land (whose people, whose homeland), times the share a master holds of it.
    /// </summary>
    public static float SubjectWorth(Campaign c, Nation holder, Nation subject, bool receiving,
        SubjectType kind = null, float liberty = float.NaN)
    {
        if (c is null || holder is null || subject is null) return 0f;
        kind ??= SubjectCatalog.Of(subject.SubjectType);
        if (float.IsNaN(liberty)) liberty = subject.IsSubject ? subject.LibertyDesire : kind?.LibertyDesire ?? 0f;
        var share = HoldShare(kind, liberty);
        if (share <= 0f) return 0f;
        return LandWorth(c, holder, subject, receiving) * share;
    }

    /// <summary>What its own freedom is worth to a subject: the same share, from its own seat, the more the more it wants out.</summary>
    public static float FreedomWorth(Campaign c, Nation subject)
    {
        if (c is null || subject is null || !subject.IsSubject) return 0f;
        var kind = SubjectCatalog.Of(subject.SubjectType);
        return LandWorth(c, subject, subject, receiving: true) * HoldShare(kind, 0f) * (0.5f + M.Clamp01(subject.LibertyDesire));
    }

    /// <summary>
    /// What a subject's independence is worth to a third country: the diplomatic room the deal table
    /// already gives a released region (a quarter of its worth to the onlooker - more when its people
    /// are the onlooker's own, or its land the onlooker's homeland).
    /// </summary>
    public static float IndependenceWorth(Campaign c, Nation onlooker, Nation subject) =>
        LandWorth(c, onlooker, subject, receiving: true) * .25f;

    static float LandWorth(Campaign c, Nation viewer, Nation owner, bool receiving)
    {
        var sum = 0f;
        var states = c.StatesOf(owner);
        for (var i = 0; i < states.Length; i++)
            sum += Ultimatum.RegionWorth(c, viewer, states[i], receiving);
        return sum;
    }

    /// <summary>
    /// What becoming the receiver's subject of this kind is worth to the giver, in deal points: the
    /// submission system's own willingness (how it regards them, how much stronger they are, what the
    /// kind costs, how near they are, and the route's own reason), measured against the bar it says yes
    /// at. The economic route's bonus for the money the submission system pays is taken out: on a deal
    /// table the money is whatever is on the table. Read-only.
    /// </summary>
    public static float SubmissionPoints(Campaign c, Nation giver, Nation receiver, string kind)
    {
        if (c is null || giver is null || receiver is null) return 0f;
        var defines = c.Defines;
        var route = kind == defines.SubmissionProtectionKind ? SubmissionRoute.Protection
            : kind == defines.SubmissionEconomicKind ? SubmissionRoute.Economic : SubmissionRoute.Political;
        var willingness = SubmissionSystem.Willingness(c, giver, receiver, route, null, refreshAssessment: false);
        if (route == SubmissionRoute.Economic) willingness -= defines.SubmissionEconomicPaymentWeight;
        var scale = float.IsFinite(defines.DealSubmissionPoints) ? Math.Clamp(defines.DealSubmissionPoints, 0f, 1000f) : 40f;
        return (willingness - defines.SubmissionWillingness) * scale;
    }
}
