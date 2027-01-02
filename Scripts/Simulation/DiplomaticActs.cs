using System;
using System.Collections.Generic;
using ActRefusal = DealOrForce.Rules.DiplomaticActRefusal;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>Treasury a cultural, research, attaché, exercise, consular or staff-talks offer costs the asker when it is accepted.</summary>
    public float DiplomaticActCost { get; set; } = 0.35f;

    /// <summary>Cash an accepted subsidy moves from the giver to the receiver. Nothing moves before the signature.</summary>
    public float DiplomaticSubsidy { get; set; } = 1.5f;

    /// <summary>How willing the asked country must be, in the same units as an agreement, before a computer signs.</summary>
    public float DiplomaticActWillingness { get; set; } = 0.2f;

    /// <summary>Days before the same act may be asked of the same country again.</summary>
    public int DiplomaticActCooldownDays { get; set; } = 120;

    /// <summary>How long a paper sits on a human table before it lapses, unsigned.</summary>
    public int DiplomaticActReplyDays { get; set; } = 30;

    /// <summary>Army experience both sides gain from an accepted joint exercise.</summary>
    public float DiplomaticActExerciseExperience { get; set; } = 4f;

    /// <summary>How long a cooperation spirit lasts after it is signed.</summary>
    public int DiplomaticActDays { get; set; } = 365;
}

public enum DiplomaticAct
{
    CulturalCooperation,
    ResearchCooperation,
    MilitaryAttache,
    JointExercise,
    LiftEmbargo,
    Subsidy,
    StaffTalks,
    ConsularConvention,
    // Appended, never inserted: the kind is saved as its number, so an older save's
    // ConsularConvention has to keep meaning ConsularConvention.
    StateVisit,
    PortVisit,
    StudentExchange,
    IntelligenceSharing,
    BorderCommission,
    DisasterRelief,
    TechnologyLicence,
    AirspaceCooperation,
    JointNavalPatrol
}

public enum DiplomaticActStep
{
    Propose,
    Accept,
    Decline
}

public sealed partial class DiplomaticRelation
{
    /// <summary>Who has a cooperation paper waiting, or -1. A human answers it; nothing is signed until they do.</summary>
    public int DiplomaticActBy
    {
        get => CurrentDetails.DiplomaticActBy;
        set { if (NeedsDetails(value, Defaults.DiplomaticActBy)) WritableDetails.DiplomaticActBy = value; }
    }
    public int DiplomaticActDay
    {
        get => CurrentDetails.DiplomaticActDay;
        set { if (NeedsDetails(value, Defaults.DiplomaticActDay)) WritableDetails.DiplomaticActDay = value; }
    }
    public int DiplomaticActKind
    {
        get => CurrentDetails.DiplomaticActKind;
        set { if (NeedsDetails(value, Defaults.DiplomaticActKind)) WritableDetails.DiplomaticActKind = value; }
    }
}

/// <summary>
/// Further bilateral acts on the diplomacy screen the agreements already use.
///
/// Each one is a real command: a price, a refusal, a cooldown, and the same door for the
/// player and the computer. A human who is asked gets a paper in the existing inbox.
/// Land is never on the paper. Cash moves only when the asked side signs a subsidy.
/// </summary>
public static class DiplomaticActs
{
    public static readonly DiplomaticAct[] All =
    {
        DiplomaticAct.CulturalCooperation,
        DiplomaticAct.ResearchCooperation,
        DiplomaticAct.MilitaryAttache,
        DiplomaticAct.JointExercise,
        DiplomaticAct.LiftEmbargo,
        DiplomaticAct.Subsidy,
        DiplomaticAct.StaffTalks,
        DiplomaticAct.ConsularConvention,
        DiplomaticAct.StateVisit,
        DiplomaticAct.PortVisit,
        DiplomaticAct.StudentExchange,
        DiplomaticAct.IntelligenceSharing,
        DiplomaticAct.BorderCommission,
        DiplomaticAct.DisasterRelief,
        DiplomaticAct.TechnologyLicence,
        DiplomaticAct.AirspaceCooperation,
        DiplomaticAct.JointNavalPatrol
    };

    /// <summary>
    /// The acts that are worth a button on the map rather than only in the diplomacy screen:
    /// the ones a government reaches for in the middle of something else.
    /// </summary>
    public static readonly DiplomaticAct[] Quick =
    {
        DiplomaticAct.StateVisit,
        DiplomaticAct.JointExercise,
        DiplomaticAct.PortVisit,
        DiplomaticAct.DisasterRelief
    };

    public static string Name(DiplomaticAct act) => act switch
    {
        DiplomaticAct.CulturalCooperation => "Cultural cooperation",
        DiplomaticAct.ResearchCooperation => "Research cooperation",
        DiplomaticAct.MilitaryAttache => "Military attaché",
        DiplomaticAct.JointExercise => "Joint exercise",
        DiplomaticAct.LiftEmbargo => "Ask them to lift the embargo",
        DiplomaticAct.Subsidy => "Offer a subsidy",
        DiplomaticAct.StaffTalks => "Staff talks",
        DiplomaticAct.ConsularConvention => "Consular convention",
        DiplomaticAct.StateVisit => "State visit",
        DiplomaticAct.PortVisit => "Naval port visit",
        DiplomaticAct.StudentExchange => "Student exchange",
        DiplomaticAct.IntelligenceSharing => "Share intelligence",
        DiplomaticAct.BorderCommission => "Border commission",
        DiplomaticAct.DisasterRelief => "Send disaster relief",
        DiplomaticAct.TechnologyLicence => "Licence a technology",
        DiplomaticAct.AirspaceCooperation => "Airspace cooperation",
        DiplomaticAct.JointNavalPatrol => "Joint naval patrol",
        _ => "Diplomatic act"
    };

    /// <summary>What must be true of their opinion of us before they will even receive it.</summary>
    public static float MinimumOpinion(DiplomaticAct act) =>
        DealOrForce.Rules.DiplomaticActRules.MinimumOpinion((int)act);

    public static bool Pending(Campaign campaign, DiplomaticRelation relation) =>
        campaign is not null && relation is not null && relation.DiplomaticActBy >= 0 &&
        campaign.ElapsedDays - relation.DiplomaticActDay < Math.Max(1, campaign.Defines.DiplomaticActReplyDays);

    public static int Incoming(Campaign campaign, int nationId)
    {
        if (campaign is null) return 0;
        var count = 0;
        foreach (var relation in campaign.Relations.Values)
            if ((relation.A == nationId || relation.B == nationId) && Pending(campaign, relation) &&
                relation.DiplomaticActBy != nationId) count++;
        return count;
    }

    private readonly record struct Request(Nation Asking, Nation Asked, DiplomaticAct Act)
    {
        internal bool Valid => Asking != Asked && Asking is { Population: > 0, Movement: null } &&
            Asked is { Population: > 0, Movement: null };
    }

    public static string Refusal(Campaign campaign, Nation asking, Nation asked, DiplomaticAct act) =>
        Refusal(campaign, new(asking, asked, act), null);

    internal static string ResearchRenewalRefusal(Campaign c, Nation asking, Nation asked, BureauCase paper) =>
        Refusal(c, new(asking, asked, DiplomaticAct.ResearchCooperation), paper.CivilCost);

    private static string Refusal(Campaign campaign, Request request, float? quote)
    {
        if (campaign is null || !request.Valid) return Loc.Get("Invalid target.");
        var (asking, asked, act) = request;
        var relation = CampaignDiplomacy.Peek(campaign, asking.Id, asked.Id);
        var key = CooldownKey(act, asked.Id);
        var price = quote ?? Price(campaign, asking, act);
        var code = DealOrForce.Rules.DiplomaticActRules.EvaluateRefusal(
            true,
            relation?.Stance == DiplomaticStance.AtWar,
            Pending(campaign, relation),
            asking.DecisionAvailableDay.GetValueOrDefault(key),
            campaign.ElapsedDays,
            (int)act,
            relation?.EmbargoBy(asked.Id) == true,
            relation?.TalksUntilDay ?? -9999,
            relation?.Opinion ?? 0f,
            asking.Treasury,
            price);
        return RefusalText.TryGetValue(code, out var reason) ? Loc.Get(reason) : "";
    }

    private static readonly Dictionary<ActRefusal, string> RefusalText = new()
    {
        [ActRefusal.InvalidTarget] = "Invalid target.",
        [ActRefusal.AtWar] = "Already at war.",
        [ActRefusal.PendingOffer] = "They have not answered the last offer yet.",
        [ActRefusal.Cooldown] = "Wait before asking again.",
        [ActRefusal.NotEmbargoing] = "They are not embargoing you.",
        [ActRefusal.TalksAlreadyActive] = "Talks are already under way.",
        [ActRefusal.OpinionTooLow] = "They will not receive it: their opinion of us is too low.",
        [ActRefusal.InsufficientTreasury] = "The treasury cannot afford it."
    };

    public static float Willingness(Campaign campaign, Nation asking, Nation asked, DiplomaticAct act)
    {
        var relation = CampaignDiplomacy.Peek(campaign, asking.Id, asked.Id);
        var stance = relation?.Stance switch
        {
            DiplomaticStance.Friendly => 1,
            DiplomaticStance.Allied => 2,
            DiplomaticStance.Rival => 3,
            DiplomaticStance.AtWar => 4,
            _ => 0
        };
        return DealOrForce.Rules.DiplomaticActRules.Willingness(relation?.Opinion ?? 0f, stance, (int)act);
    }

    /// <summary>
    /// One computer move, using the same refusal a player would hear. Returns false, and
    /// changes nothing, when every act is gated off.
    /// </summary>
    public static bool TryAi(Campaign campaign, Nation asking, Nation asked)
    {
        if (campaign is null || asking is null || asked is null || asking.Id == asked.Id) return false;
        if (asking.IsHuman) return false;
        if (asking.Population <= 0 || asked.Population <= 0 || asking.Movement is not null || asked.Movement is not null)
            return false;
        var relation = CampaignDiplomacy.Peek(campaign, asking.Id, asked.Id);
        if (relation?.Stance == DiplomaticStance.AtWar || Pending(campaign, relation)) return false;

        var opinion = relation?.Opinion ?? 0f;
        var stance = relation?.Stance switch
        {
            DiplomaticStance.Friendly => 1,
            DiplomaticStance.Allied => 2,
            DiplomaticStance.Rival => 3,
            DiplomaticStance.AtWar => 4,
            _ => 0
        };
        var embargoByAsked = relation?.EmbargoBy(asked.Id) == true;
        var talksUntilDay = relation?.TalksUntilDay ?? -9999;
        var hasCooldowns = asking.DecisionAvailableDay.Count > 0;
        var minWillingness = campaign.Defines.DiplomaticActWillingness;
        var elapsedDays = campaign.ElapsedDays;
        // Once per asker, not once per act: the scale reads the budget's week.
        var scale = DiplomacyPrice.Scale(campaign, asking);

        for (var i = 0; i < All.Length; i++)
        {
            var act = All[i];
            var price = DealOrForce.Rules.DiplomaticActRules.Price(
                (int)act, campaign.Defines.DiplomaticActCost, campaign.Defines.DiplomaticSubsidy) * scale;
            if (DealOrForce.Rules.DiplomaticActRules.EvaluateRefusal(
                    true,
                    false,
                    false,
                    0,
                    elapsedDays,
                    (int)act,
                    embargoByAsked,
                    talksUntilDay,
                    opinion,
                    asking.Treasury,
                    price) != DealOrForce.Rules.DiplomaticActRefusal.Allowed)
                continue;
            if (DealOrForce.Rules.DiplomaticActRules.Willingness(opinion, stance, (int)act) + 0.001f < minWillingness)
                continue;
            if (hasCooldowns &&
                DealOrForce.Rules.DiplomaticActRules.EvaluateRefusal(
                    true,
                    false,
                    false,
                    asking.DecisionAvailableDay.GetValueOrDefault(CooldownKey(act, asked.Id)),
                    elapsedDays,
                    (int)act,
                    embargoByAsked,
                    talksUntilDay,
                    opinion,
                    asking.Treasury,
                    price) != DealOrForce.Rules.DiplomaticActRefusal.Allowed)
                continue;
            var command = new DiplomaticActCommand
            {
                IssuerId = asking.Id, TargetId = asked.Id, Act = act, Step = DiplomaticActStep.Propose
            };
            command.Apply(campaign);
            if (command.Result.Length > 0 && !command.Result.StartsWith("Refused", StringComparison.Ordinal))
            {
                AiStatecraft.Tally["diplomatic_act"] = AiStatecraft.Tally.GetValueOrDefault("diplomatic_act") + 1;
                return true;
            }
        }
        return false;
    }

    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    /// <summary>The same daily sweep, yielded between relations so a full ledger of pending
    /// acts does not clear in one frame.</summary>
    public static IEnumerable<int> TickStages(Campaign campaign)
    {
        if (campaign is null || !campaign.StepOpensNewDay) yield break;
        var rows = campaign.Relations.Values.GetEnumerator();
        try
        {
            while (ScanActs(campaign, ref rows))
            {
                yield return 0;
                ReviewAct(campaign, rows.Current);
            }
        }
        finally { rows.Dispose(); }
    }

    // Keep the cursor local to the batch. As in MilitaryAccess, the 512th
    // pair may change during the pause and must be checked on resumption.
    private static bool ScanActs(Campaign campaign, ref Dictionary<long, DiplomaticRelation>.ValueCollection.Enumerator rows)
    {
        var cursor = rows;
        for (int i = 1; i < 512; i++)
        {
            if (!cursor.MoveNext()) return false;
            var pair = cursor.Current;
            if (pair.DiplomaticActBy >= 0) ReviewAct(campaign, pair);
        }
        rows = cursor;
        return rows.MoveNext();
    }

    private static void ReviewAct(Campaign campaign, DiplomaticRelation pair)
    {
        if (pair.DiplomaticActBy < 0 || Pending(campaign, pair)) return;
        pair.DiplomaticActBy = -1;
        pair.DiplomaticActKind = -1;
        campaign.DealInboxRevision++;
    }

    /// <summary>What this act costs the asking treasury. Public because the diplomacy list shows
    /// the price before it is asked, and a price nobody can see is not a choice.</summary>
    public static float Cost(Campaign campaign, Nation asking, DiplomaticAct act) => Price(campaign, asking, act);

    /// <summary>What the act costs the player, for a list that has no asker in hand.</summary>
    public static float Cost(Campaign campaign, DiplomaticAct act) => Price(campaign, campaign?.Player, act);

    /// <summary>
    /// The listed price (DiplomaticActCost, DiplomaticSubsidy) scaled to the asker's income
    /// (DiplomacyPrice): the same act costs Poland what it costs the United States in proportion,
    /// not in billions. A subsidy is scaled to the giver, as a gift is measured by who gives it.
    /// </summary>
    private static float Price(Campaign campaign, Nation asking, DiplomaticAct act) =>
        DealOrForce.Rules.DiplomaticActRules.Price(
            (int)act, campaign.Defines.DiplomaticActCost, campaign.Defines.DiplomaticSubsidy) *
        DiplomacyPrice.Scale(campaign, asking);

    private static readonly string[][] CooldownKeyCache = BuildCooldownKeys();

    private static string[][] BuildCooldownKeys()
    {
        var values = (DiplomaticAct[])Enum.GetValues(typeof(DiplomaticAct));
        var max = 0;
        for (var i = 0; i < values.Length; i++)
            if ((int)values[i] > max) max = (int)values[i];
        var cache = new string[max + 1][];
        for (var i = 0; i < values.Length; i++)
        {
            var act = values[i];
            var prefix = "diplomatic_act/" + act + "/";
            var row = new string[384];
            for (var id = 0; id < row.Length; id++) row[id] = prefix + id;
            cache[(int)act] = row;
        }
        return cache;
    }

    internal static int AvailableDay(Nation asking, DiplomaticAct act, int targetId) =>
        asking.DecisionAvailableDay.GetValueOrDefault(CooldownKey(act, targetId));

    private static string CooldownKey(DiplomaticAct act, int targetId)
    {
        var ai = (int)act;
        if ((uint)ai < (uint)CooldownKeyCache.Length)
        {
            var row = CooldownKeyCache[ai];
            if (row is not null && (uint)targetId < (uint)row.Length) return row[targetId];
        }
        return "diplomatic_act/" + act + "/" + targetId;
    }

    internal static bool Accept(Campaign campaign, DiplomaticRelation relation, Nation asking, Nation asked, DiplomaticAct act) =>
        Sign(campaign, relation, new(asking, asked, act), Price(campaign, asking, act));

    internal static bool RenewResearch(Campaign c, Nation buyer, Nation partner, BureauCase paper) =>
        paper.Step == BureauRule.Civil && paper.Customer == buyer.Id && paper.Partner == partner.Id &&
        Sign(c, CampaignDiplomacy.Get(c, buyer.Id, partner.Id),
            new(buyer, partner, DiplomaticAct.ResearchCooperation), paper.CivilCost);

    // In these agreements both ministers receive the same modifier and its id
    // also names the reason in the bilateral opinion history.
    private static readonly Dictionary<DiplomaticAct, string> SharedModifiers = new()
    {
        [DiplomaticAct.CulturalCooperation] = "cultural_cooperation",
        [DiplomaticAct.ResearchCooperation] = "research_cooperation",
        [DiplomaticAct.MilitaryAttache] = "military_attache",
        [DiplomaticAct.ConsularConvention] = "consular_convention",
        [DiplomaticAct.StudentExchange] = "student_exchange",
        [DiplomaticAct.IntelligenceSharing] = "intelligence_sharing",
        [DiplomaticAct.BorderCommission] = "border_commission",
        [DiplomaticAct.AirspaceCooperation] = "airspace_cooperation"
    };

    private static void Book(Nation country, float amount)
    {
        float before = country.Treasury;
        country.Treasury += amount;
        MoneyLedger.Book(country, MoneyFlow.Diplomacy, country.Treasury - before);
    }

    private static string ApplyTerms(Campaign campaign, DiplomaticRelation relation, Request request, float price)
    {
        var (asking, asked, act) = request;
        if (SharedModifiers.TryGetValue(act, out string spirit))
        {
            ModifierSystem.Grant(campaign, asking, spirit, campaign.Defines.DiplomaticActDays);
            ModifierSystem.Grant(campaign, asked, spirit, campaign.Defines.DiplomaticActDays);
            return spirit;
        }
        switch (act)
        {
            case DiplomaticAct.LiftEmbargo:
                if (asked.Id == relation.A) relation.EmbargoByA = false;
                else relation.EmbargoByB = false;
                return "embargo_lifted";
            case DiplomaticAct.Subsidy:
                Book(asked, price);
                return "subsidy_paid";
            case DiplomaticAct.DisasterRelief:
                Book(asked, price);
                asked.Stability = Math.Clamp(asked.Stability + 0.01f, 0f, 1f);
                return "disaster_relief";
            case DiplomaticAct.TechnologyLicence:
                // The licence fee goes to the owner of the drawings.
                Book(asked, price);
                ModifierSystem.Grant(campaign, asking, "technology_licence", campaign.Defines.DiplomaticActDays);
                return "technology_licence";
            default:
                return ApplyJointAction(campaign, relation, request);
        }
    }

    private static string ApplyJointAction(Campaign c, DiplomaticRelation relation, Request request)
    {
        var (asking, asked, act) = request;
        var rules = c.Defines;
        switch (act)
        {
            case DiplomaticAct.StaffTalks:
                relation.TalksUntilDay = c.ElapsedDays + Math.Max(14, rules.TalksDays);
                return "staff_talks";
            case DiplomaticAct.JointExercise:
                asking.ArmyExperience += rules.DiplomaticActExerciseExperience;
                asked.ArmyExperience += rules.DiplomaticActExerciseExperience;
                return "joint_exercise";
            case DiplomaticAct.StateVisit:
                asking.Stability = Math.Clamp(asking.Stability + 0.004f, 0f, 1f);
                asked.Stability = Math.Clamp(asked.Stability + 0.002f, 0f, 1f);
                return "state_visit";
            case DiplomaticAct.PortVisit:
                asking.NavalExperience += rules.DiplomaticActExerciseExperience * 0.5f;
                asked.NavalExperience += rules.DiplomaticActExerciseExperience * 0.5f;
                return "port_visit";
            case DiplomaticAct.JointNavalPatrol:
                asking.NavalExperience += rules.DiplomaticActExerciseExperience;
                asked.NavalExperience += rules.DiplomaticActExerciseExperience;
                return "joint_naval_patrol";
            default:
                return null;
        }
    }

    private static bool Sign(Campaign campaign, DiplomaticRelation relation, Request request, float price)
    {
        var (asking, asked, act) = request;
        if (asking.Treasury + 0.001f < price) return false;
        Book(asking, -price);
        string reason = ApplyTerms(campaign, relation, request, price);
        if (reason != null) OpinionSystem.Remember(campaign, relation, reason);
        if (act == DiplomaticAct.ResearchCooperation)
            ResearchBureaus.Accepted(campaign, relation, new(asking, asked));
        asking.DecisionAvailableDay[CooldownKey(act, asked.Id)] =
            campaign.ElapsedDays + Math.Max(1, campaign.Defines.DiplomaticActCooldownDays);
        relation.LastActionDay = campaign.ElapsedDays;
        campaign.MarkStrategicChange();
        return true;
    }
}

public sealed class DiplomaticActCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public DiplomaticAct Act { get; init; }
    public DiplomaticActStep Step { get; init; }
    public string Result { get; private set; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        var issuer = campaign.NationById(IssuerId);
        var target = campaign.NationById(TargetId);
        if (issuer is null || target is null || issuer == target) { Result = "Invalid target."; return; }
        if (Step == DiplomaticActStep.Propose)
        {
            Result = DiplomaticActs.Refusal(campaign, issuer, target, Act);
            if (Result.Length > 0) return;
            var relation = CampaignDiplomacy.Get(campaign, IssuerId, TargetId);
            if (target.IsHuman)
            {
                relation.DiplomaticActBy = IssuerId;
                relation.DiplomaticActDay = campaign.ElapsedDays;
                relation.DiplomaticActKind = (int)Act;
                campaign.DealInboxRevision++;
                campaign.MarkStrategicChange();
                Result = "Sent for signature.";
                return;
            }
            if (DiplomaticActs.Willingness(campaign, issuer, target, Act) + 0.001f < campaign.Defines.DiplomaticActWillingness)
            {
                issuer.DecisionAvailableDay["diplomatic_act/" + Act + "/" + target.Id] =
                    campaign.ElapsedDays + Math.Max(1, campaign.Defines.DiplomaticActCooldownDays);
                Result = "Refused.";
                return;
            }
            Result = DiplomaticActs.Accept(campaign, relation, issuer, target, Act) ? "Signed." : "Refused.";
            return;
        }

        var paper = CampaignDiplomacy.Peek(campaign, IssuerId, TargetId);
        if (paper is null || !DiplomaticActs.Pending(campaign, paper) || paper.DiplomaticActBy == IssuerId)
        {
            Result = "Nothing is waiting for an answer.";
            return;
        }
        var asker = campaign.NationById(paper.DiplomaticActBy);
        var act = (DiplomaticAct)paper.DiplomaticActKind;
        if (Step == DiplomaticActStep.Decline || asker is null)
        {
            paper.DiplomaticActBy = -1;
            paper.DiplomaticActKind = -1;
            campaign.DealInboxRevision++;
            campaign.MarkStrategicChange();
            Result = "Declined.";
            return;
        }
        if (!DiplomaticActs.Accept(campaign, paper, asker, issuer, act))
        {
            Result = "The treasury cannot afford it.";
            return;
        }
        paper.DiplomaticActBy = -1;
        paper.DiplomaticActKind = -1;
        campaign.DealInboxRevision++;
        Result = "Signed.";
    }
}
