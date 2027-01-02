using System;
using System.Collections.Generic;
using DealOrForce.Simulation.Kernels;
using Cause = DealOrForce.Simulation.Kernels.NativeAllianceReview.Cause;

namespace DealOrForce.Simulation;

public sealed partial class Defines
{
    /// <summary>
    /// When false, an existing ally or guarantor is not moved to rivalry by the facts below.
    /// The alliance button already on the diplomacy screen still works.
    /// </summary>
    public bool AllyRivalShift { get; set; } = true;

    /// <summary>Days after a shift, a refusal, or a lapsed letter before the same pair is considered again.</summary>
    public int AllyRivalShiftCooldownDays { get; set; } = 180;

    /// <summary>Days a letter sits with a human before it lapses unsigned. Their alliance does not end on its own.</summary>
    public int AllyRivalShiftPaperDays { get; set; } = 30;
}

public sealed partial class DiplomaticRelation
{
    /// <summary>Who last withdrew a guarantee on this pair, or -1. A repaired guarantee clears it.</summary>
    public int GuaranteeBrokenBy
    {
        get => CurrentDetails.GuaranteeBrokenBy;
        set { if (NeedsDetails(value, Defaults.GuaranteeBrokenBy)) WritableDetails.GuaranteeBrokenBy = value; }
    }

    /// <summary>The day this pair last shifted, refused, or let the letter lapse, or -9999.</summary>
    public int RivalShiftDay
    {
        get => CurrentDetails.RivalShiftDay;
        set { if (NeedsDetails(value, Defaults.RivalShiftDay)) WritableDetails.RivalShiftDay = value; }
    }

    /// <summary>
    /// Who raised the rivalry: the computer that sent the letter, or the side named in the
    /// chronicle after it happens. -1 when nobody has. A letter is pending only while
    /// <see cref="RivalShiftPaperDay"/> is set.
    /// </summary>
    public int RivalShiftPaperBy
    {
        get => CurrentDetails.RivalShiftPaperBy;
        set { if (NeedsDetails(value, Defaults.RivalShiftPaperBy)) WritableDetails.RivalShiftPaperBy = value; }
    }

    /// <summary>The day the letter was delivered, or -9999 when there is no letter.</summary>
    public int RivalShiftPaperDay
    {
        get => CurrentDetails.RivalShiftPaperDay;
        set { if (NeedsDetails(value, Defaults.RivalShiftPaperDay)) WritableDetails.RivalShiftPaperDay = value; }
    }

    /// <summary>guarantee, friend, land, or opinion. Empty when this pair has not been asked.</summary>
    public string RivalShiftReason
    {
        get => CurrentDetails.RivalShiftReason;
        set { if (NeedsDetails(value, Defaults.RivalShiftReason)) WritableDetails.RivalShiftReason = value; }
    }
}

/// <summary>
/// An ally or a guarantor becomes a rival when a fact already on the relationship says so.
///
/// The facts are a withdrawn guarantee (or a protection abandoned while the memory is still
/// fresh), a war against the other side's ally or guarantor, land one holds that the other
/// lost, and opinion at or under <see cref="Defines.AiRivalryThreshold"/>. A healthy regard,
/// an unbroken promise, and the cooldown each refuse the shift. Two computers change stance.
/// A human is handed a letter in the diplomatic inbox and the alliance stays until they end
/// it. No province changes owner and no direct order is rewritten.
/// </summary>
public static class AllyRivalShift
{
    public const string Guarantee = "guarantee";
    public const string Friend = "friend";
    public const string Land = "land";
    public const string Opinion = "opinion";
    public const string EndedText = "The partnership is over. No land changed hands.";
    public const string KeptText = "The partnership stays. No land changed hands.";

    public static bool Pending(Campaign campaign, DiplomaticRelation relation) =>
        campaign is not null && relation is not null && relation.RivalShiftPaperBy >= 0 &&
        relation.RivalShiftPaperDay >= 0 &&
        campaign.ElapsedDays - relation.RivalShiftPaperDay < Math.Max(1, campaign.Defines.AllyRivalShiftPaperDays);

    public static int Incoming(Campaign campaign, int nationId)
    {
        if (campaign is null || nationId < 0) return 0;
        var count = 0;
        foreach (var relation in campaign.Relations.Values)
            if (Pending(campaign, relation) && relation.RivalShiftPaperBy != nationId &&
                (relation.A == nationId || relation.B == nationId)) count++;
        return count;
    }

    /// <summary>The one sentence a chronicle line or a relation tooltip shows. Empty when nothing was asked.</summary>
    public static string Line(Campaign campaign, DiplomaticRelation relation)
    {
        if (campaign is null || relation is null || string.IsNullOrEmpty(relation.RivalShiftReason)) return "";
        var speakerId = relation.RivalShiftPaperBy >= 0 ? relation.RivalShiftPaperBy : Math.Min(relation.A, relation.B);
        var speaker = campaign.NationById(speakerId);
        var other = campaign.NationById(speakerId == relation.A ? relation.B : relation.A);
        if (speaker is null || other is null) return "";
        return Pending(campaign, relation)
            ? PaperSentence(speaker, relation.RivalShiftReason)
            : ChronicleSentence(speaker, other, relation.RivalShiftReason);
    }

    public static string PaperSentence(Nation speaker, string code) =>
        Loc.Format("paper.ally_rival_" + code, speaker?.DisplayName ?? "");

    public static string ChronicleSentence(Nation actor, Nation other, string code) =>
        Loc.Format("chronicle.alliance_rival_" + code, actor?.DisplayName ?? "", other?.DisplayName ?? "");

    public static void Tick(Campaign campaign)
    {
        foreach (var _ in TickStages(campaign)) { }
    }

    public static IEnumerable<int> TickStages(Campaign campaign) => TickStages(campaign, null);

    internal static IEnumerable<int> TickStages(Campaign campaign, AllianceReviewBatch batch)
    {
        if (campaign is null || !campaign.Defines.AllyRivalShift ||
            !MechanicFeatures.SystemEnabled(campaign, nameof(AllyRivalShift))) yield break;
        bool prepared = batch?.Current == true;
        Expire(campaign, prepared ? batch.Papers : null);
        var interval = Math.Max(1, campaign.Defines.AllianceReviewDays);
        if (campaign.ElapsedDays % interval != 0) yield break;

        int count = prepared && batch.UseKernel ? batch.Kernel.PlanShifts(campaign, batch.Partnerships) : -1;
        if (count < 0)
        {
            foreach (var step in ReviewManaged(campaign, prepared ? batch : null)) yield return step;
            yield break;
        }
        for (int i = 0; i < count; i++)
        {
            yield return 0;
            var decision = batch.Kernel.ShiftAt(i);
            if (decision.Cause == Cause.None) continue;
            long start = KernelTelemetry.Begin();
            Apply(campaign, batch.Partnerships[decision.Row], decision);
            KernelTelemetry.EndApply(KernelId.AllianceShifts, start);
        }
        yield return 0;
    }

    private static void Apply(Campaign c, DiplomaticRelation relation, in NativeAllianceReview.Shift decision)
    {
        string code = decision.Cause switch
        {
            Cause.Guarantee => Guarantee,
            Cause.Friend => Friend,
            Cause.Land => Land,
            Cause.Opinion => Opinion,
            _ => ""
        };
        var first = c.NationById(relation.A);
        var second = c.NationById(relation.B);
        if (first.IsHuman || second.IsHuman) Deliver(c, relation, first.IsHuman ? second.Id : first.Id, code);
        else Commit(c, relation, code, decision.Actor, relation.Other(decision.Actor));
    }

    private static IEnumerable<int> ReviewManaged(Campaign campaign, AllianceReviewBatch batch)
    {
        // Re-read live fields after maintenance. Every former ally and every
        // guarantee (even a pair on cooldown) is still represented here.
        var board = batch is null ? new ShiftBoard() : batch.Shifts ??= new ShiftBoard();
        IEnumerable<DiplomaticRelation> candidates = batch is null ? campaign.Relations.Values : batch.Partnerships;
        board.Rebuild(campaign, candidates);
        var due = board.Due;
        if (due.Count > 1) due.Sort((x, y) => x.A != y.A ? x.A.CompareTo(y.A) : x.B.CompareTo(y.B));
        for (var index = 0; index < due.Count; index++)
        {
            yield return 0;
            Consider(campaign, due[index], board);
        }
        yield return 0;
    }

    public static void Answer(Campaign campaign, AnswerAllyRivalCommand command)
    {
        if (command is null) return;
        if (campaign is null || !campaign.Defines.AllyRivalShift)
        {
            command.Result = "The offer has expired.";
            return;
        }
        var relation = CampaignDiplomacy.Peek(campaign, command.IssuerId, command.TargetId);
        if (relation is null || !Pending(campaign, relation) || command.IssuerId == relation.RivalShiftPaperBy ||
            (command.IssuerId != relation.A && command.IssuerId != relation.B))
        {
            command.Result = "Only the addressed country may answer.";
            return;
        }
        if (!command.Accept)
        {
            relation.RivalShiftDay = campaign.ElapsedDays;
            ClearLetter(relation, keepSpeaker: false);
            campaign.DealInboxRevision++;
            campaign.MarkStrategicChange();
            command.Result = KeptText;
            return;
        }
        var speaker = relation.RivalShiftPaperBy;
        var listener = speaker == relation.A ? relation.B : relation.A;
        Commit(campaign, relation, relation.RivalShiftReason, speaker, listener);
        command.Result = EndedText;
    }

    private static void Expire(Campaign campaign, List<DiplomaticRelation> papers)
    {
        var term = Math.Max(1, campaign.Defines.AllyRivalShiftPaperDays);
        if (papers is null)
        {
            foreach (var relation in campaign.Relations.Values) ExpireLetter(campaign, relation, term);
            return;
        }
        foreach (var relation in papers) ExpireLetter(campaign, relation, term);
    }

    private static void ExpireLetter(Campaign campaign, DiplomaticRelation relation, int term)
    {
        if (relation.RivalShiftPaperBy < 0 || relation.RivalShiftPaperDay < 0) return;
        if (campaign.ElapsedDays - relation.RivalShiftPaperDay < term) return;
        relation.RivalShiftDay = campaign.ElapsedDays;
        ClearLetter(relation, keepSpeaker: false);
        campaign.DealInboxRevision++;
        campaign.MarkStrategicChange();
    }

    private static bool Due(Campaign campaign, DiplomaticRelation relation)
    {
        if (relation.Stance is DiplomaticStance.AtWar or DiplomaticStance.Rival or DiplomaticStance.Truce) return false;
        if (relation.RivalShiftDay >= 0 &&
            campaign.ElapsedDays - relation.RivalShiftDay < Math.Max(1, campaign.Defines.AllyRivalShiftCooldownDays)) return false;
        if (Pending(campaign, relation)) return false;
        return relation.Stance == DiplomaticStance.Allied || relation.GuaranteeByA || relation.GuaranteeByB ||
            relation.GuaranteeBrokenBy >= 0 || FreshAbandoned(campaign, relation);
    }

    private static void Consider(Campaign campaign, DiplomaticRelation relation, ShiftBoard board = null)
    {
        var first = campaign.NationById(relation.A);
        var second = campaign.NationById(relation.B);
        if (first is null || second is null || first.Population <= 0 || second.Population <= 0) return;
        if (first.Movement is not null || second.Movement is not null || first.IsSubject || second.IsSubject) return;
        if (first.IsHuman && second.IsHuman) return;
        if ((first.IsHuman || second.IsHuman) && campaign.ObserverMode) return;
        if (!TryCause(campaign, relation, first, second, board, out var code, out var actor, out var other)) return;
        if (first.IsHuman || second.IsHuman)
        {
            var speaker = first.IsHuman ? second.Id : first.Id;
            Deliver(campaign, relation, speaker, code);
            return;
        }
        Commit(campaign, relation, code, actor, other, board);
    }

    private static bool TryCause(Campaign campaign, DiplomaticRelation relation, Nation first, Nation second, ShiftBoard board,
        out string code, out int actor, out int other)
    {
        code = "";
        actor = -1;
        other = -1;
        if (BrokenPromise(campaign, relation))
        {
            var breaker = relation.GuaranteeBrokenBy == first.Id || relation.GuaranteeBrokenBy == second.Id
                ? relation.GuaranteeBrokenBy : Math.Min(first.Id, second.Id);
            code = Guarantee;
            actor = breaker == first.Id ? second.Id : first.Id;
            other = breaker;
            return true;
        }
        if (WarOnFriend(campaign, first.Id, second.Id, board, out var offended, out var aggressor))
        {
            code = Friend;
            actor = offended;
            other = aggressor;
            return true;
        }
        if (Stolen(campaign, relation, first, second, out var loser, out var holder))
        {
            code = Land;
            actor = loser;
            other = holder;
            return true;
        }
        var underlyingOpinion = relation.Opinion -
            (OpinionSystem.Has(relation, "alliance")
                ? (OpinionCatalog.Find("alliance")?.Opinion ?? 34f)
                : 0f);
        var ideologicalGap = PoliticsCore.IdeologicalDistance(first, second);
        var courseClash = (first.NationalCourse.Dominant is "isolationism" or "armed_neutrality" &&
                           second.NationalCourse.Dominant is "global_integration" or "interventionism") ||
                          (second.NationalCourse.Dominant is "isolationism" or "armed_neutrality" &&
                           first.NationalCourse.Dominant is "global_integration" or "interventionism");
        var realignmentSour = campaign.ElapsedDays >= 730 &&
                              GeopoliticalCycle.BilateralRealignmentBias(campaign, first, second) <= -0.40f;
        var deepDivergence = (ideologicalGap >= 0.45f || courseClash) &&
                             !OpinionSystem.Has(relation, "guaranteed_us") &&
                             underlyingOpinion <= 0f;
        if (relation.Opinion <= campaign.Defines.AiRivalryThreshold ||
            underlyingOpinion <= campaign.Defines.AiRivalryThreshold ||
            deepDivergence ||
            (realignmentSour && underlyingOpinion < 15f && !OpinionSystem.Has(relation, "guaranteed_us")))
        {
            code = Opinion;
            actor = Math.Min(first.Id, second.Id);
            other = Math.Max(first.Id, second.Id);
            return true;
        }
        return false;
    }

    private static bool BrokenPromise(Campaign c, DiplomaticRelation r) =>
        r.GuaranteeBrokenBy == r.A || r.GuaranteeBrokenBy == r.B ||
        OpinionSystem.Has(r, "withdrew_guarantee") || FreshAbandoned(c, r);

    // Check only concrete contradictions, after the two ministries have
    // already agreed on the merits. A human can negotiate a contested pact.
    internal static bool WouldRepudiate(Campaign c, DiplomaticRelation bond, Nation first, Nation second)
    {
        if (!c.Defines.AllyRivalShift || first.IsHuman || second.IsHuman ||
            !MechanicFeatures.SystemEnabled(c, nameof(AllyRivalShift))) return false;
        if (bond is not null && BrokenPromise(c, bond)) return true;
        if (Stolen(c, bond, first, second, out _, out _)) return true;
        var wars = Warfare.LiveWars(c);
        for (var i = 0; i < wars.Count; i++)
        {
            var war = wars[i];
            if (war.Ended) continue;
            if (FightingPartner(c, war, first.Id, second.Id) || FightingPartner(c, war, second.Id, first.Id))
                return true;
        }
        return false;
    }

    // Joining opposite sides suspends protection for this review. A saved promise to
    // one's own enemy is no reason to blame an ally fighting that same enemy.
    internal static bool ActiveGuarantee(DiplomaticRelation relation, int patron) =>
        relation.Stance != DiplomaticStance.AtWar && relation.GuaranteedBy(patron);

    private static bool FightingPartner(Campaign c, StrategicWar war, int combatant, int other)
    {
        if (!war.Involves(combatant)) return false;
        foreach (var id in war.EnemiesOf(combatant))
        {
            if (id == other || id == combatant || c.NationById(id) is not { Population: > 0 }) continue;
            var pledge = CampaignDiplomacy.Peek(c, other, id);
            if (pledge is not null && (pledge.Stance == DiplomaticStance.Allied || ActiveGuarantee(pledge, other))) return true;
        }
        return false;
    }

    internal static bool FreshAbandoned(Campaign campaign, DiplomaticRelation relation)
    {
        var window = Math.Max(1, campaign.Defines.AllyRivalShiftCooldownDays);
        for (var index = 0; index < relation.Reasons.Count; index++)
        {
            var reason = relation.Reasons[index];
            if (!string.Equals(reason.Id, "abandoned_us", StringComparison.OrdinalIgnoreCase)) continue;
            return campaign.ElapsedDays - reason.GrantedDay <= window;
        }
        return false;
    }

    /// <summary>
    /// The protection and hostility tables for one weekly review. Building them once avoids
    /// asking for every third country's relation and every live war again for every due pair;
    /// on a long campaign that was most of the alliance pass. A rupture removes its pair at once,
    /// so later reviews in the same sorted pass still see the same world as the old scan.
    /// </summary>
    internal sealed class ShiftBoard
    {
        private readonly Dictionary<int, HashSet<int>> _protected = new();
        private readonly Dictionary<int, HashSet<int>> _enemies = new();
        internal readonly List<DiplomaticRelation> Due = new();
        internal bool Fighting { get; private set; }

        internal void Rebuild(Campaign campaign, IEnumerable<DiplomaticRelation> candidates)
        {
            Due.Clear();
            Fighting = false;
            foreach (var group in _protected.Values) group.Clear();
            foreach (var group in _enemies.Values) group.Clear();
            var wars = Warfare.LiveWars(campaign);
            for (var index = 0; index < wars.Count; index++)
            {
                var war = wars[index];
                if (war.Ended) continue;
                Fighting = true;
                foreach (var attacker in war.Side(true))
                    foreach (var defender in war.Side(false))
                    {
                        Add(_enemies, attacker, defender);
                        Add(_enemies, defender, attacker);
                    }
            }
            foreach (var relation in candidates)
            {
                if (AllyRivalShift.Due(campaign, relation)) Due.Add(relation);
                if (relation.Stance == DiplomaticStance.Allied)
                {
                    Add(_protected, relation.A, relation.B);
                    Add(_protected, relation.B, relation.A);
                    continue;
                }
                if (ActiveGuarantee(relation, relation.A)) Add(_protected, relation.A, relation.B);
                if (ActiveGuarantee(relation, relation.B)) Add(_protected, relation.B, relation.A);
            }
        }

        internal bool AtWar(int first, int second) =>
            _enemies.TryGetValue(first, out var enemies) && enemies.Contains(second);

        internal HashSet<int> ProtectedOf(int patron) =>
            _protected.TryGetValue(patron, out var protectedIds) ? protectedIds : null;

        internal HashSet<int> EnemiesOf(int nationId) =>
            _enemies.TryGetValue(nationId, out var enemies) ? enemies : null;

        internal void Forget(int first, int second)
        {
            if (_protected.TryGetValue(first, out var firstProtected)) firstProtected.Remove(second);
            if (_protected.TryGetValue(second, out var secondProtected)) secondProtected.Remove(first);
        }

        private static void Add(Dictionary<int, HashSet<int>> table, int key, int value)
        {
            if (!table.TryGetValue(key, out var values)) table[key] = values = new HashSet<int>();
            values.Add(value);
        }
    }

    private static bool WarOnFriend(Campaign campaign, int first, int second, ShiftBoard board, out int offended, out int aggressor)
    {
        offended = -1;
        aggressor = -1;
        if (board is null || !board.Fighting) return false;
        var firstBest = FirstCommonLiving(campaign, first, second, board.ProtectedOf(first), board.EnemiesOf(second));
        var secondBest = FirstCommonLiving(campaign, first, second, board.ProtectedOf(second), board.EnemiesOf(first));
        if (firstBest < 0 && secondBest < 0) return false;
        if (firstBest >= 0 && (secondBest < 0 || firstBest <= secondBest))
        {
            offended = first;
            aggressor = second;
        }
        else
        {
            offended = second;
            aggressor = first;
        }
        return true;
    }

    private static int FirstCommonLiving(Campaign campaign, int first, int second, HashSet<int> prot, HashSet<int> enemies)
    {
        if (prot is null || enemies is null || prot.Count == 0 || enemies.Count == 0) return -1;
        var small = prot.Count <= enemies.Count ? prot : enemies;
        var large = ReferenceEquals(small, prot) ? enemies : prot;
        var best = int.MaxValue;
        foreach (var id in small)
        {
            if (id == first || id == second || id >= best || !large.Contains(id)) continue;
            var third = campaign.NationById(id);
            if (third is not null && third.Population > 0) best = id;
        }
        return best == int.MaxValue ? -1 : best;
    }

    private static bool Stolen(Campaign campaign, DiplomaticRelation relation, Nation first, Nation second,
        out int loser, out int holder)
    {
        loser = -1;
        holder = -1;
        if (campaign.States.Count > 0)
        {
            var firstLost = LostLands.HasAllianceDispute(campaign, first, second);
            var secondLost = LostLands.HasAllianceDispute(campaign, second, first);
            if (firstLost || secondLost)
            {
                loser = firstLost && !secondLost ? first.Id : secondLost && !firstLost ? second.Id : Math.Min(first.Id, second.Id);
                holder = loser == first.Id ? second.Id : first.Id;
                return true;
            }
        }
        if (relation is null || !OpinionSystem.Has(relation, "took_our_land")) return false;
        loser = Math.Min(first.Id, second.Id);
        holder = Math.Max(first.Id, second.Id);
        return true;
    }

    private static void Deliver(Campaign campaign, DiplomaticRelation relation, int speaker, string code)
    {
        relation.RivalShiftReason = code;
        relation.RivalShiftPaperBy = speaker;
        relation.RivalShiftPaperDay = campaign.ElapsedDays;
        campaign.DealInboxRevision++;
        campaign.MarkStrategicChange();
    }

    private static void Commit(Campaign campaign, DiplomaticRelation relation, string code, int actor, int other, ShiftBoard board = null)
    {
        var left = campaign.NationById(actor);
        var right = campaign.NationById(other);
        if (left is null || right is null || string.IsNullOrEmpty(code)) return;
        if (relation.Stance == DiplomaticStance.Allied)
            AllianceSystem.Break(campaign, left, right, out _, peaceful: false);
        if (relation.GuaranteeByA || relation.GuaranteeByB)
        {
            relation.GuaranteeByA = false;
            relation.GuaranteeByB = false;
            campaign.NoteAllianceChange();
            OpinionSystem.Forget(campaign, relation, "guaranteed_us");
        }
        board?.Forget(relation.A, relation.B);
        relation.Stance = DiplomaticStance.Rival;
        relation.RivalShiftReason = code;
        relation.RivalShiftDay = campaign.ElapsedDays;
        relation.RivalShiftPaperBy = actor;
        relation.RivalShiftPaperDay = -9999;
        relation.LastActionDay = campaign.ElapsedDays;
        campaign.Chronicle.Record(campaign, "alliance_rival_" + code, actor, other);
        campaign.DealInboxRevision++;
        campaign.MarkStrategicChange();
    }

    private static void ClearLetter(DiplomaticRelation relation, bool keepSpeaker)
    {
        if (!keepSpeaker) relation.RivalShiftPaperBy = -1;
        relation.RivalShiftPaperDay = -9999;
        relation.RivalShiftReason = "";
    }
}

/// <summary>A human answers the letter. Accepting ends their own partnership. Declining leaves it.</summary>
public sealed class AnswerAllyRivalCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int TargetId { get; init; }
    public bool Accept { get; init; }
    public string Result { get; set; } = "";

    public void Apply(Campaign campaign)
    {
        if (!MechanicFeatures.Allows(campaign, this)) return;
        AllyRivalShift.Answer(campaign, this);
    }
}
