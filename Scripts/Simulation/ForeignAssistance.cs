using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace DealOrForce.Simulation;

public enum ForeignAssistanceState { Pending, Granted, Declined, Withdrawn, Expired, Invalidated }
public enum ForeignAssistanceReply { Accept, Decline, Withdraw }
public sealed partial class Defines
{
    public int AidRequestCooldownDays { get; set; } = 45;
    public int AidRequestOfferDays { get; set; } = 21;
    public int AiAidRequestReviewDays { get; set; } = 14;
    public float AiAidRequestWillingness { get; set; } = .45f;
}

public sealed class RequestForeignAssistanceCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int DonorId { get; init; }
    public int WarId { get; init; } = -1;
    public float Amount { get; init; }
    [JsonIgnore] public ForeignAssistanceOutcome Outcome { get; private set; }
    public void Apply(Campaign campaign)
    {
        Outcome = MechanicFeatures.Allows(campaign, this) ? ForeignAssistance.Submit(campaign, IssuerId, DonorId, Amount, WarId) :
            new(0, ForeignAssistanceState.Invalidated, 0, "Foreign assistance is disabled.");
    }
}

public sealed class RespondForeignAssistanceCommand : ICampaignCommand
{
    public int IssuerId { get; init; }
    public int RequestId { get; init; }
    public ForeignAssistanceReply Reply { get; init; }
    public float ApprovedAmount { get; init; } = float.MaxValue;
    [JsonIgnore] public ForeignAssistanceOutcome Outcome { get; private set; }
    public void Apply(Campaign campaign)
    {
        Outcome = MechanicFeatures.Allows(campaign, this) ? ForeignAssistance.Respond(campaign, IssuerId, RequestId, Reply, ApprovedAmount) :
            new(0, ForeignAssistanceState.Invalidated, 0, "Foreign assistance is disabled.");
    }
}
public sealed class ForeignAssistanceCooldown
{
    public int RequesterId, DonorId, ReadyOnDay;
}
public sealed class ForeignAssistanceRequest
{
    public int Id, RequesterId, DonorId, WarId = -1, CreatedDay, ExpiresDay, ClosedDay = -1;
    public float Amount, GrantedAmount;
    public bool HumanConsent;
    public ForeignAssistanceState State;
    public string Reason = "";
}
public readonly record struct ForeignAssistanceOutcome(int RequestId, ForeignAssistanceState State, float GrantedAmount, string Reason);
public readonly record struct ForeignAssistanceAssessment(bool Allowed, float PayableAmount, float Willingness, bool AiWouldGrant, string Reason);
public sealed partial class Campaign
{
    public readonly List<ForeignAssistanceRequest> AssistanceRequests = new();
    public readonly List<ForeignAssistanceCooldown> AssistanceCooldowns = new();
    public int NextAssistanceRequestId = 1;
    public int AssistanceLastTickDay = -1;
}
public static partial class ForeignAssistance
{
    public static ForeignAssistanceRequest Copy(ForeignAssistanceRequest r) => new()
    {
        Id = r.Id, RequesterId = r.RequesterId, DonorId = r.DonorId, WarId = r.WarId,
        CreatedDay = r.CreatedDay, ExpiresDay = r.ExpiresDay, ClosedDay = r.ClosedDay,
        Amount = r.Amount, GrantedAmount = r.GrantedAmount, HumanConsent = r.HumanConsent, State = r.State, Reason = r.Reason ?? ""
    };
    public static ForeignAssistanceCooldown Copy(ForeignAssistanceCooldown c) => new()
    { RequesterId = c.RequesterId, DonorId = c.DonorId, ReadyOnDay = c.ReadyOnDay };
    public static void Restore(Campaign c, IEnumerable<ForeignAssistanceRequest> requests, IEnumerable<ForeignAssistanceCooldown> cooldowns,
        int nextId, int lastTickDay)
    {
        if (c is null) return;
        // Even a damaged payload is bounded before sorting or copying; valid saves carry <=48 papers.
        var papers = (requests ?? Array.Empty<ForeignAssistanceRequest>()).Take(4096).Where(r => r is not null).ToArray();
        var clocks = (cooldowns ?? Array.Empty<ForeignAssistanceCooldown>()).Take(MaxCooldowns * 4).Where(x => x is not null).ToArray();
        c.AssistanceRequests.Clear(); c.AssistanceCooldowns.Clear();
        var ids = new HashSet<int>(); var pendingPairs = new HashSet<(int, int)>(); var pending = 0;
        foreach (var source in papers.OrderBy(r => r.Id))
        {
            if (source.Id <= 0 || source.Id == int.MaxValue || !Enum.IsDefined(source.State) ||
                c.NationById(source.RequesterId) is null || c.NationById(source.DonorId) is null || source.RequesterId == source.DonorId ||
                !float.IsFinite(source.Amount) || source.Amount <= 0 || !float.IsFinite(source.GrantedAmount) ||
                source.GrantedAmount < 0 || source.GrantedAmount > source.Amount || source.WarId < -1 ||
                source.CreatedDay < 0 || source.CreatedDay > c.ElapsedDays || source.ExpiresDay <= source.CreatedDay ||
                (long)source.ExpiresDay - source.CreatedDay > 365 ||
                (source.State == ForeignAssistanceState.Pending ? source.ClosedDay != -1 || source.GrantedAmount != 0 :
                    source.ClosedDay < source.CreatedDay || source.ClosedDay > c.ElapsedDays ||
                    (source.State == ForeignAssistanceState.Granted ? source.GrantedAmount <= 0 : source.GrantedAmount != 0)) ||
                !ids.Add(source.Id)) continue;
            var r = Copy(source); if (r.Reason.Length > 512) r.Reason = r.Reason[..512];
            if (r.State == ForeignAssistanceState.Pending)
            {
                if (r.ExpiresDay <= c.ElapsedDays)
                { r.State = ForeignAssistanceState.Expired; r.ClosedDay = c.ElapsedDays; r.Reason = "The assistance request has expired. No payment was made."; }
                else if (!r.HumanConsent || c.NationById(r.DonorId).IsHuman != true || !Enabled(c))
                { r.State = ForeignAssistanceState.Invalidated; r.ClosedDay = c.ElapsedDays; r.Reason = "The restored request is no longer available. No payment was made."; }
                else if (pending >= MaxActiveRequests || !pendingPairs.Add((Math.Min(r.RequesterId, r.DonorId), Math.Max(r.RequesterId, r.DonorId)))) continue;
                else pending++;
            }
            c.AssistanceRequests.Add(r);
        }
        TrimHistory(c);
        // Reserve pending pairs first, so malformed unrelated clocks cannot steal their anti-spam slots.
        var table = new Dictionary<(int, int), ForeignAssistanceCooldown>();
        foreach (var r in c.AssistanceRequests.Where(r => r.State == ForeignAssistanceState.Pending))
        {
            // A later tuning change must not rewrite a request's already recorded clock.
            // Even an elapsed clock still owns a slot while its paper awaits consent.
            var recorded = clocks.Where(x => x.RequesterId == r.RequesterId && x.DonorId == r.DonorId &&
                x.ReadyOnDay >= 0 && (long)x.ReadyOnDay - c.ElapsedDays <= 365).Select(x => x.ReadyOnDay).DefaultIfEmpty(-1).Max();
            table[(r.RequesterId, r.DonorId)] = new ForeignAssistanceCooldown { RequesterId = r.RequesterId, DonorId = r.DonorId,
                ReadyOnDay = recorded >= 0 ? recorded : (int)Math.Min(int.MaxValue,
                    (long)r.CreatedDay + Math.Clamp(c.Defines.AidRequestCooldownDays, 1, 365)) };
        }
        foreach (var x in clocks.OrderBy(x => x.RequesterId).ThenBy(x => x.DonorId))
        {
            if (x.RequesterId == x.DonorId || c.NationById(x.RequesterId) is null || c.NationById(x.DonorId) is null ||
                x.ReadyOnDay < 0 || (long)x.ReadyOnDay - c.ElapsedDays > 365 ||
                x.ReadyOnDay <= c.ElapsedDays && !table.ContainsKey((x.RequesterId, x.DonorId))) continue;
            if (table.TryGetValue((x.RequesterId, x.DonorId), out var prior)) prior.ReadyOnDay = Math.Max(prior.ReadyOnDay, x.ReadyOnDay);
            else if (table.Count < MaxCooldowns) table[(x.RequesterId, x.DonorId)] = Copy(x);
        }
        c.AssistanceCooldowns.AddRange(table.Values.OrderBy(x => x.RequesterId).ThenBy(x => x.DonorId));
        var minimumNext = c.AssistanceRequests.Count == 0 ? 1 : (int)Math.Min(int.MaxValue, (long)c.AssistanceRequests.Max(r => r.Id) + 1);
        c.NextAssistanceRequestId = Math.Max(minimumNext, Math.Max(1, nextId));
        c.AssistanceLastTickDay = lastTickDay >= -1 && lastTickDay <= c.ElapsedDays ? lastTickDay : -1;
    }
    public static void Tick(Campaign c)
    {
        foreach (var _ in TickStages(c)) { }
    }

    /// <summary>The same assistance pass, yielded between batches of requesters.</summary>
    public static IEnumerable<int> TickStages(Campaign c)
    {
        if (c is null || !c.StepOpensNewDay) yield break;
        for (var i = 0; i < c.AssistanceRequests.Count; i++)
        {
            var request = c.AssistanceRequests[i];
            if (request.State != ForeignAssistanceState.Pending) continue;
            if (request.ExpiresDay <= c.ElapsedDays)
                Close(c, request, ForeignAssistanceState.Expired, "The assistance request has expired. No payment was made.");
            else if (!Enabled(c))
                Close(c, request, ForeignAssistanceState.Invalidated, "Foreign assistance is disabled.");
            else if (!request.HumanConsent || c.NationById(request.DonorId)?.IsHuman != true)
                Close(c, request, ForeignAssistanceState.Invalidated, "The addressed donor is no longer controlled by a player.");
            else
            {
                var assessment = Assess(c, request.RequesterId, request.DonorId, request.Amount, request.WarId);
                if (!assessment.Allowed) Close(c, request, ForeignAssistanceState.Invalidated, assessment.Reason);
            }
        }
        for (var i = c.AssistanceCooldowns.Count - 1; i >= 0; i--)
            if (!CooldownReserved(c, c.AssistanceCooldowns[i])) c.AssistanceCooldowns.RemoveAt(i);
        if (c.AssistanceRequests.Count > MaxHistory + MaxActiveRequests) TrimHistory(c);
        if (c.AssistanceLastTickDay == c.ElapsedDays) yield break;
        c.AssistanceLastTickDay = c.ElapsedDays;
        if (!Enabled(c)) yield break;
        var cadence = Math.Clamp(c.Defines.AiAidRequestReviewDays, 1, 365);
        var threshold = float.IsFinite(c.Defines.AiAidRequestWillingness) ? Math.Clamp(c.Defines.AiAidRequestWillingness, 0, 3) : .45f;
        foreach (var _ in ReviewDonorsStages(c, cadence, threshold)) yield return 0;
    }

    // Assessments stay live: a prior grant can change the next donor's cash.
    // Only traversal is shared within one review. Aid cannot create a country.
    internal static void ReviewDonors(Campaign c, int cadence, float threshold)
    {
        foreach (var _ in ReviewDonorsStages(c, cadence, threshold)) { }
    }

    private sealed class DonorReviewScratch
    {
        public readonly List<Nation> Donors = new();
        public readonly HashSet<int> PendingRequesters = new();
        public readonly HashSet<long> PendingPairs = new();
        public readonly HashSet<long> CooldownPairs = new();
        public int ActivePendingCount;
        public int ReservedCooldownCount;

        public void BuildIndexes(Campaign c)
        {
            PendingRequesters.Clear();
            PendingPairs.Clear();
            CooldownPairs.Clear();
            ActivePendingCount = 0;
            ReservedCooldownCount = 0;
            var elapsed = c.ElapsedDays;
            var requests = c.AssistanceRequests;
            for (var i = 0; i < requests.Count; i++)
            {
                var r = requests[i];
                if (r.State != ForeignAssistanceState.Pending) continue;
                ActivePendingCount++;
                PendingRequesters.Add(r.RequesterId);
                PendingPairs.Add(PairKey(r.RequesterId, r.DonorId));
                if (r.ExpiresDay > elapsed) PendingPairs.Add(PairKey(r.DonorId, r.RequesterId));
            }
            var cooldowns = c.AssistanceCooldowns;
            for (var i = 0; i < cooldowns.Count; i++)
            {
                var x = cooldowns[i];
                if (x.ReadyOnDay > elapsed)
                {
                    CooldownPairs.Add(PairKey(x.RequesterId, x.DonorId));
                    ReservedCooldownCount++;
                }
                else
                {
                    // CooldownReserved: expired cooldowns still count if a request (any state) exists for (Req, Donor)
                    for (var ri = 0; ri < requests.Count; ri++)
                    {
                        var rr = requests[ri];
                        if (rr.State == ForeignAssistanceState.Pending &&
                            rr.RequesterId == x.RequesterId && rr.DonorId == x.DonorId)
                        {
                            ReservedCooldownCount++;
                            break;
                        }
                    }
                }
            }
        }
    }

    private static long PairKey(int a, int b) => ((long)a << 32) | (uint)b;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Campaign, DonorReviewScratch> DonorReviewScratches = new();

    private static int CompareNationId(Nation left, Nation right) => left.Id.CompareTo(right.Id);

    /// <summary>The same donor review, yielded between batches of requesters.</summary>
    internal static IEnumerable<int> ReviewDonorsStages(Campaign c, int cadence, float threshold)
    {
        if (!Enabled(c)) yield break;
        var scratch = DonorReviewScratches.GetOrCreateValue(c);
        scratch.BuildIndexes(c);
        if (scratch.ActivePendingCount >= MaxActiveRequests || scratch.ReservedCooldownCount >= MaxCooldowns) yield break;

        var donors = scratch.Donors;
        donors.Clear();
        var maxShare = float.IsFinite(c.Defines.AidMaxShareOfTreasury) && c.Defines.AidMaxShareOfTreasury >= 0
            ? Math.Min(1d, c.Defines.AidMaxShareOfTreasury) : 0d;
        var reserveShare = float.IsFinite(c.Defines.AiAidReserveOfGdp) && c.Defines.AiAidReserveOfGdp >= 0
            ? (double)c.Defines.AiAidReserveOfGdp : double.NaN;
        if (maxShare <= 0d || !double.IsFinite(reserveShare)) yield break;

        for (var ni = 0; ni < c.Nations.Count; ni++)
        {
            var d = c.Nations[ni];
            if (d is null || (d.Population <= 0 && d.Movement is null) ||
                !float.IsFinite(d.Treasury) || !float.IsFinite(d.Gdp) || d.Gdp < 0 || d.Treasury <= 0.01f)
                continue;
            var cap = Math.Min((double)d.Treasury * maxShare, (double)d.Treasury - (double)d.Gdp * reserveShare);
            if (cap >= 0.01d) donors.Add(d);
        }
        if (donors.Count == 0) yield break;
        if (donors.Count > 1) donors.Sort(CompareNationId);

        var reviewed = 0;
        for (var idx = 0; idx < c.Nations.Count; idx++)
        {
            if (scratch.ActivePendingCount >= MaxActiveRequests || scratch.ReservedCooldownCount >= MaxCooldowns) break;
            if (++reviewed % 8 == 0 || Campaign.StageOverdue()) yield return 0;
            var requester = c.Nations[idx];
            if (!Delegation.ComputerRuns(requester, Delegation.Diplomacy) || requester.Population <= 0 || requester.Movement is not null) continue;
            if (((long)c.ElapsedDays + requester.Id) % cadence != 0) continue;
            if (scratch.PendingRequesters.Contains(requester.Id)) continue;
            var amount = (double)requester.Gdp * c.Defines.AidShareOfRecipientGdp;
            if (!double.IsFinite(amount) || amount < .01 || amount > float.MaxValue) continue;
            var warId = -1;
            if (c.Caches.IsNationAtWar(c, requester.Id))
            {
                var liveWars = Warfare.LiveWars(c);
                for (var wi = 0; wi < liveWars.Count; wi++)
                {
                    var w = liveWars[wi];
                    if (!w.Ended && w.Involves(requester.Id) && (warId < 0 || w.Id < warId)) warId = w.Id;
                }
            }
            // Same predicate as the live payment assessment: without need, no
            // donor can accept. Avoid constructing every impossible assessment.
            if (!HasCurrentNeed(c, requester, warId >= 0)) continue;
            Nation best = null; var bestScore = float.NegativeInfinity;
            // The requester's war is the same for every donor: found once, not once per donor.
            var requesterWar = warId >= 0 ? FindWar(c, requester.Id, warId) : null;
            for (var di = 0; di < donors.Count; di++)
            {
                var donor = donors[di];
                if (donor.Id == requester.Id || donor.Treasury <= donor.Gdp * c.Defines.AiAidReserveOfGdp) continue;
                var pairKey = PairKey(requester.Id, donor.Id);
                if (scratch.PendingPairs.Contains(pairKey) || scratch.CooldownPairs.Contains(pairKey)) continue;
                var assessment = CanSubmitWithPrecheckedState(
                    c, requester.Id, donor.Id, (float)amount, warId,
                    warResolved: true, resolvedWar: requesterWar,
                    pairPending: false, donorOnCooldown: false,
                    activePendingCount: scratch.ActivePendingCount,
                    reservedCooldownCount: scratch.ReservedCooldownCount);
                if (!assessment.Allowed || assessment.Willingness < threshold || assessment.Willingness <= bestScore) continue;
                best = donor; bestScore = assessment.Willingness;
            }
            if (best is not null)
            {
                Submit(c, requester.Id, best.Id, (float)amount, warId);
                scratch.BuildIndexes(c);
            }
        }
    }
    public const int MaxActiveRequests = 16, MaxHistory = 32, MaxCooldowns = 1024;
    public static int Incoming(Campaign c, int nationId)
    {
        if (c is null) return 0;
        var count = 0;
        var requests = c.AssistanceRequests;
        var elapsed = c.ElapsedDays;
        for (var i = 0; i < requests.Count; i++)
        {
            var r = requests[i];
            if (r.State == ForeignAssistanceState.Pending && r.DonorId == nationId && r.ExpiresDay > elapsed) count++;
        }
        return count;
    }

    /// <summary>Submission gates are separate from the live payment preview: a request's own
    /// cooldown must never prevent its addressed donor from answering it.</summary>
    public static ForeignAssistanceAssessment CanSubmit(Campaign c, int requesterId, int donorId, float amount, int warId = -1) =>
        CanSubmit(c, requesterId, donorId, amount, warId, warResolved: false, resolvedWar: null);

    /// <summary>The requester's war found once by a caller that asks about many donors; <paramref name="resolvedWar"/>
    /// is what <see cref="Assess"/> would have found for this requester and <paramref name="warId"/>.</summary>
    private static ForeignAssistanceAssessment CanSubmit(Campaign c, int requesterId, int donorId, float amount, int warId,
        bool warResolved, StrategicWar resolvedWar)
    {
        var assessment = Assess(c, requesterId, donorId, amount, warId, warResolved, resolvedWar);
        if (!assessment.Allowed) return assessment;
        var requests = c.AssistanceRequests;
        var cooldowns = c.AssistanceCooldowns;
        var elapsed = c.ElapsedDays;

        var pairPending = false;
        var activePendingCount = 0;
        for (var i = 0; i < requests.Count; i++)
        {
            var r = requests[i];
            if (r.State != ForeignAssistanceState.Pending) continue;
            activePendingCount++;
            if (!pairPending && r.ExpiresDay > elapsed &&
                ((r.RequesterId == requesterId && r.DonorId == donorId) || (r.RequesterId == donorId && r.DonorId == requesterId)))
                pairPending = true;
        }
        var donorOnCooldown = false;
        var reservedCount = 0;
        if (!pairPending)
        {
            for (var i = 0; i < cooldowns.Count; i++)
            {
                var x = cooldowns[i];
                if (x.RequesterId == requesterId && x.DonorId == donorId && x.ReadyOnDay > elapsed)
                    donorOnCooldown = true;
                if (CooldownReserved(c, x)) reservedCount++;
            }
        }
        return FinishCanSubmit(c, donorId, assessment, pairPending, donorOnCooldown, activePendingCount, reservedCount);
    }

    private static ForeignAssistanceAssessment CanSubmitWithPrecheckedState(
        Campaign c, int requesterId, int donorId, float amount, int warId,
        bool warResolved, StrategicWar resolvedWar,
        bool pairPending, bool donorOnCooldown, int activePendingCount, int reservedCooldownCount)
    {
        var assessment = Assess(c, requesterId, donorId, amount, warId, warResolved, resolvedWar);
        return !assessment.Allowed ? assessment : FinishCanSubmit(c, donorId, assessment, pairPending, donorOnCooldown, activePendingCount, reservedCooldownCount);
    }

    private static ForeignAssistanceAssessment FinishCanSubmit(Campaign c, int donorId, ForeignAssistanceAssessment assessment,
        bool pairPending, bool donorOnCooldown, int activePendingCount, int reservedCount)
    {
        string refusal = null;
        if (pairPending)
        {
            refusal = "A request between these countries already awaits a reply.";
        }
        else if (donorOnCooldown)
        {
            refusal = "This donor was asked recently. Wait before asking again.";
        }
        else if (activePendingCount >= MaxActiveRequests ||
            c.NationById(donorId).IsHuman && Incoming(c, donorId) + DealNegotiations.Incoming(c, donorId) >= Math.Clamp(c.Defines.DealInboxLimit, 1, 16))
        {
            refusal = "The diplomatic request inbox is full. Wait for a reply.";
        }
        else if (reservedCount >= MaxCooldowns)
        {
            refusal = "The assistance request ledger is full. Wait for earlier requests to clear.";
        }
        else if (c.NextAssistanceRequestId <= 0 || c.NextAssistanceRequestId == int.MaxValue)
        {
            refusal = "No further assistance request numbers are available.";
        }
        return refusal is null ? assessment : assessment with { Allowed = false, Reason = refusal };
    }
    private static void RememberRequest(Campaign c, int requesterId, int donorId)
    {
        ForeignAssistanceCooldown clock = null;
        var cooldowns = c.AssistanceCooldowns;
        for (var i = 0; i < cooldowns.Count; i++)
        {
            var x = cooldowns[i];
            if (x.RequesterId == requesterId && x.DonorId == donorId) { clock = x; break; }
        }
        if (clock is null)
        {
            if (cooldowns.Count >= MaxCooldowns) return;
            clock = new ForeignAssistanceCooldown { RequesterId = requesterId, DonorId = donorId };
            cooldowns.Add(clock);
            // Kept in the order a load restores it in (requester, then donor), so a save written
            // before a load and one written after are the same file.
            cooldowns.Sort(static (a, b) => a.RequesterId != b.RequesterId
                ? a.RequesterId.CompareTo(b.RequesterId) : a.DonorId.CompareTo(b.DonorId));
        }
        clock.ReadyOnDay = (int)Math.Min(int.MaxValue, (long)c.ElapsedDays + Math.Clamp(c.Defines.AidRequestCooldownDays, 1, 365));
    }
    private static bool CooldownReserved(Campaign c, ForeignAssistanceCooldown clock)
    {
        if (clock.ReadyOnDay > c.ElapsedDays) return true;
        var requests = c.AssistanceRequests;
        for (var i = 0; i < requests.Count; i++)
        {
            var r = requests[i];
            if (r.State == ForeignAssistanceState.Pending && r.RequesterId == clock.RequesterId && r.DonorId == clock.DonorId)
                return true;
        }
        return false;
    }
    private static ForeignAssistanceOutcome Close(Campaign c, ForeignAssistanceRequest request, ForeignAssistanceState state, string reason)
    {
        request.State = state; request.ClosedDay = c.ElapsedDays; request.Reason = reason;
        RememberRequest(c, request.RequesterId, request.DonorId);
        TrimHistory(c);
        c.MarkStrategicChange();
        return new(request.Id, state, request.GrantedAmount, reason);
    }
    [ThreadStatic] private static List<(int Id, int Index)> _trimHistoryScratch;
    [ThreadStatic] private static HashSet<int> _trimKeepScratch;
    [ThreadStatic] private static List<int> _willingnessEnemiesScratch;

    private static void TrimHistory(Campaign c)
    {
        var list = c.AssistanceRequests;
        var closed = 0;
        for (var i = 0; i < list.Count; i++)
            if (list[i].State != ForeignAssistanceState.Pending) closed++;
        if (closed <= MaxHistory) return;

        var rows = _trimHistoryScratch ??= new List<(int Id, int Index)>(closed);
        rows.Clear();
        for (var i = 0; i < list.Count; i++)
        {
            var r = list[i];
            if (r.State != ForeignAssistanceState.Pending) rows.Add((r.Id, i));
        }
        rows.Sort(static (a, b) => b.Id.CompareTo(a.Id));
        var oldIds = _trimKeepScratch ??= new HashSet<int>();
        oldIds.Clear();
        for (var i = MaxHistory; i < rows.Count; i++) oldIds.Add(rows[i].Id);
        rows.Clear();
        for (var i = list.Count - 1; i >= 0; i--)
            if (oldIds.Contains(list[i].Id)) list.RemoveAt(i);
        oldIds.Clear();
    }
    public static bool Enabled(Campaign c) => c is not null && c.FeatureEnabled("foreign_assistance") && MechanicFeatures.SystemEnabled(c, nameof(ForeignAssistance)) &&
        (!(c.Defines.Features.ContainsKey("diplomacy") || c.FeatureOverrides.ContainsKey("diplomacy")) || c.FeatureEnabled("diplomacy"));
    public static ForeignAssistanceAssessment Assess(Campaign c, int requesterId, int donorId, float amount, int warId = -1) =>
        Assess(c, requesterId, donorId, amount, warId, warResolved: false, resolvedWar: null);

    private static StrategicWar FindWar(Campaign c, int requesterId, int warId)
    {
        if (warId < 0)
        {
            var liveWars = Warfare.LiveWars(c);
            for (var wi = 0; wi < liveWars.Count; wi++)
            {
                var w = liveWars[wi];
                if (!w.Ended && w.Involves(requesterId)) return w;
            }
            return null;
        }
        var wars = c.Wars;
        for (var wi = 0; wi < wars.Count; wi++)
            if (wars[wi].Id == warId) return wars[wi];
        return null;
    }

    private static ForeignAssistanceAssessment Assess(Campaign c, int requesterId, int donorId, float amount, int warId,
        bool warResolved, StrategicWar resolvedWar)
    {
        var requester = c?.NationById(requesterId); var donor = c?.NationById(donorId);
        if (!Enabled(c)) return new(false, 0, 0, false, "Foreign assistance is disabled.");
        if (requester is null || donor is null || requesterId == donorId || !float.IsFinite(amount) || amount <= 0)
            return new(false, 0, 0, false, "Invalid assistance request.");
        if (requester.Population <= 0 && requester.Movement is null || donor.Population <= 0 && donor.Movement is null)
            return new(false, 0, 0, false, "A participant is no longer active.");
        var relationship = CampaignDiplomacy.Peek(c, requesterId, donorId);
        if (relationship?.Stance == DiplomaticStance.AtWar)
            return new(false, 0, 0, false, "The requested donor is at war with us.");
        if (relationship is not null && (long)c.ElapsedDays - relationship.AidSentDay < Math.Clamp(c.Defines.AidIntervalDays, 1, 3650))
            return new(false, 0, 0, false, "These countries exchanged financial aid recently. Wait for the aid interval.");
        if (!float.IsFinite(requester.Treasury) || !float.IsFinite(donor.Treasury) ||
            !float.IsFinite(requester.Gdp) || !float.IsFinite(donor.Gdp) || requester.Gdp < 0 || donor.Gdp < 0 ||
            !float.IsFinite(c.Defines.AidShareOfRecipientGdp) || c.Defines.AidShareOfRecipientGdp < 0 ||
            !float.IsFinite(c.Defines.AidMaxShareOfTreasury) || c.Defines.AidMaxShareOfTreasury < 0 ||
            !float.IsFinite(c.Defines.AiAidReserveOfGdp) || c.Defines.AiAidReserveOfGdp < 0)
            return new(false, 0, 0, false, "The financial inputs are invalid.");
        if (!float.IsFinite(c.Defines.AiAidCrisisTreasuryOfGdp) || c.Defines.AiAidCrisisTreasuryOfGdp < 0 ||
            !float.IsFinite(requester.WeeklyBalance) || !float.IsFinite(requester.PaymentArrears) || !float.IsFinite(requester.DebtArrears))
            return new(false, 0, 0, false, "The financial inputs are invalid.");
        var war = warResolved ? resolvedWar : FindWar(c, requesterId, warId);
        if (warId >= 0 && (war is null || war.Ended || !war.Involves(requesterId)))
            return new(false, 0, 0, false, "The requested war is no longer active.");
        if (!HasCurrentNeed(c, requester, war is not null))
            return new(false, 0, 0, false, "There is no current financial need for assistance.");
        var reserve = (double)donor.Gdp * c.Defines.AiAidReserveOfGdp;
        var payable = Math.Min(amount, Math.Min((double)requester.Gdp * c.Defines.AidShareOfRecipientGdp,
            Math.Min(Math.Max(0, donor.Treasury) * Math.Min(1d, c.Defines.AidMaxShareOfTreasury), Math.Max(0, donor.Treasury - reserve))));
        if (!double.IsFinite(payable) || payable < .01f || payable > float.MaxValue ||
            (double)requester.Treasury + payable > float.MaxValue || (double)requester.Treasury + payable < -float.MaxValue)
            return new(false, 0, 0, false, "The donor cannot spare an affordable package.");
        // Both ledgers are floats. Round down to a shared representable quantum;
        // subtracting a small amount from a huge treasury must never silently do nothing.
        var quantum = Math.Max(Math.Max(Quantum(donor.Treasury), Quantum(requester.Treasury)),
            Math.Max(Quantum((float)(donor.Treasury - payable)), Quantum((float)(requester.Treasury + payable))));
        var payment = (float)(Math.Floor(payable / quantum) * quantum);
        if ((double)payment > payable) payment = MathF.BitDecrement(payment);
        var debit = (double)donor.Treasury - (float)((double)donor.Treasury - payment);
        var credit = (double)(float)((double)requester.Treasury + payment) - requester.Treasury;
        // Crossing an exponent boundary changes a float ledger's spacing. Two
        // genuinely moving accounts can differ by a recipient rounding fraction;
        // reject no-op transfers and bound that error to one quantum AND 10 ppm.
        var roundingLimit = Math.Min(quantum, (double)payment * .00001);
        if (!float.IsFinite(payment) || payment <= 0 || debit <= 0 || credit <= 0 ||
            debit > payable || Math.Abs(debit - credit) > roundingLimit)
            return new(false, 0, 0, false, "The payment is too small for the current ledger precision.");
        var willingness = AiTemper.Willing(c, Willingness(c, requester, donor, war, relationship));
        return new(true, payment, willingness,
            !donor.IsHuman && willingness >= (float.IsFinite(c.Defines.AiAidRequestWillingness) ?
                Math.Clamp(c.Defines.AiAidRequestWillingness, 0, 3) : .45f), "An affordable financial package is available.");
    }
    private static double Quantum(float value)
    {
        var magnitude = MathF.Abs(value);
        var next = MathF.BitIncrement(magnitude);
        return float.IsFinite(next) ? (double)next - magnitude : (double)magnitude - MathF.BitDecrement(magnitude);
    }
    private static bool HasCurrentNeed(Campaign c, Nation requester, bool atWar) =>
        requester.Treasury < Math.Max(.01, (double)requester.Gdp * c.Defines.AiAidCrisisTreasuryOfGdp) &&
        (atWar || requester.WeeklyBalance < 0 || requester.PaymentArrears > 0 || requester.DebtArrears > 0);

    private static float Willingness(Campaign c, Nation requester, Nation donor, StrategicWar war, DiplomaticRelation relation)
    {
        var opinion = relation?.Opinion ?? 0;
        if (!float.IsFinite(opinion) || !float.IsFinite(donor.Stability)) return -2;
        var score = Math.Clamp(opinion / 100, -1, 1) +
            (relation?.Stance == DiplomaticStance.Allied ? .6f : relation?.Stance == DiplomaticStance.Friendly ? .25f : 0) +
            (relation?.GuaranteedBy(donor.Id) == true ? .3f : 0) +
            (requester.OverlordId == donor.Id && !string.IsNullOrEmpty(requester.SubjectType) ? .3f : 0) +
            (Math.Clamp(donor.Stability, 0, 1) - .5f) * .1f;
        if (c.Caches.IsNationAtWar(c, donor.Id)) score -= .3f;
        if (war is not null)
        {
            if (war.AttackerId != requester.Id) score += .15f;
            var enemies = _willingnessEnemiesScratch ??= new List<int>(8);
            enemies.Clear();
            foreach (var enemy in war.EnemiesOf(requester.Id)) enemies.Add(enemy);
            if (enemies.Count > 1) enemies.Sort();
            for (var ei = 0; ei < enemies.Count; ei++)
            {
                var stance = CampaignDiplomacy.Peek(c, donor.Id, enemies[ei])?.Stance;
                if (stance is DiplomaticStance.Rival or DiplomaticStance.AtWar) score += .45f;
                if (stance == DiplomaticStance.Allied) score -= 1;
            }
            enemies.Clear();
        }
        return Math.Clamp(score, -2, 3);
    }
    public static ForeignAssistanceOutcome Respond(Campaign c, int issuerId, int requestId, ForeignAssistanceReply reply, float approvedAmount = float.MaxValue)
    {
        ForeignAssistanceRequest request = null;
        if (c is not null)
        {
            var list = c.AssistanceRequests;
            for (var i = 0; i < list.Count; i++)
                if (list[i].Id == requestId) { request = list[i]; break; }
        }
        if (request is null || request.State != ForeignAssistanceState.Pending || !Enum.IsDefined(reply) ||
            (reply == ForeignAssistanceReply.Withdraw ? issuerId != request.RequesterId : issuerId != request.DonorId))
            return new(0, ForeignAssistanceState.Invalidated, 0, "Only the addressed donor may answer this pending request.");
        if (request.ExpiresDay <= c.ElapsedDays)
            return Close(c, request, ForeignAssistanceState.Expired, "The assistance request has expired. No payment was made.");
        if (reply != ForeignAssistanceReply.Accept)
        {
            return Close(c, request, reply == ForeignAssistanceReply.Withdraw ? ForeignAssistanceState.Withdrawn : ForeignAssistanceState.Declined,
                reply == ForeignAssistanceReply.Withdraw ? "The assistance request was withdrawn. No payment was made." : "The donor declined the request. No payment was made.");
        }
        var donor = c.NationById(request.DonorId); var requester = c.NationById(request.RequesterId);
        if (!request.HumanConsent || donor?.IsHuman != true)
            return Close(c, request, ForeignAssistanceState.Invalidated, "The addressed donor is no longer controlled by a player.");
        if (!float.IsFinite(approvedAmount) || approvedAmount <= 0)
            return Close(c, request, ForeignAssistanceState.Invalidated, "The approved assistance amount is invalid.");
        var assessment = Assess(c, request.RequesterId, request.DonorId, Math.Min(request.Amount, approvedAmount), request.WarId);
        if (!assessment.Allowed)
            return Close(c, request, ForeignAssistanceState.Invalidated, assessment.Reason);
        return Grant(c, request, assessment);
    }
    private static ForeignAssistanceOutcome Grant(Campaign c, ForeignAssistanceRequest request, ForeignAssistanceAssessment assessment)
    {
        var donor = c.NationById(request.DonorId); var requester = c.NationById(request.RequesterId);
        { var ledgerBefore = donor.Treasury; donor.Treasury = (float)((double)donor.Treasury - assessment.PayableAmount); MoneyLedger.Book(donor, MoneyFlow.ForeignAid, donor.Treasury - ledgerBefore); }
        { var ledgerBefore = requester.Treasury; requester.Treasury = (float)((double)requester.Treasury + assessment.PayableAmount); MoneyLedger.Book(requester, MoneyFlow.ForeignAid, requester.Treasury - ledgerBefore); }
        var relationship = CampaignDiplomacy.Get(c, request.RequesterId, request.DonorId);
        relationship.AidSentDay = c.ElapsedDays;
        var full = Math.Max(.0001, (double)requester.Gdp * c.Defines.AidShareOfRecipientGdp);
        OpinionSystem.Remember(c, relationship, "economic_aid", (float)Math.Min(1, assessment.PayableAmount / full));
        ForeignSway.NoteAid(c, donor, requester, assessment.PayableAmount);
        c.Chronicle.Record(c, "aid_sent", donor.Id, requester.Id);
        request.GrantedAmount = assessment.PayableAmount;
        return Close(c, request, ForeignAssistanceState.Granted, "The financial assistance was granted.");
    }
    public static ForeignAssistanceOutcome Submit(Campaign c, int requesterId, int donorId, float amount, int warId = -1)
    {
        var assessment = CanSubmit(c, requesterId, donorId, amount, warId);
        if (!assessment.Allowed) return new(0, ForeignAssistanceState.Invalidated, 0, assessment.Reason);
        c.AssistanceCooldowns.RemoveAll(x => !CooldownReserved(c, x));
        var request = new ForeignAssistanceRequest
        {
            Id = c.NextAssistanceRequestId++, RequesterId = requesterId, DonorId = donorId,
            WarId = warId, Amount = amount, CreatedDay = c.ElapsedDays,
            ExpiresDay = (int)Math.Min(int.MaxValue, (long)c.ElapsedDays + Math.Clamp(c.Defines.AidRequestOfferDays, 1, 365)),
            HumanConsent = c.NationById(donorId).IsHuman, Reason = "Awaiting the donor's reply."
        };
        c.AssistanceRequests.Add(request); c.MarkStrategicChange();
        RememberRequest(c, requesterId, donorId);
        if (request.HumanConsent) return new(request.Id, request.State, 0, request.Reason);
        return assessment.AiWouldGrant ? Grant(c, request, assessment) :
            Close(c, request, ForeignAssistanceState.Declined, "The donor government is unwilling to finance this request.");
    }
}
